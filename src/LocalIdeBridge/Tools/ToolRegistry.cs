using System.Diagnostics;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

/// <summary>
/// Single authoritative tool execution engine shared across MCP, HTTPS API, CLI, TUI, and workflows.
/// Enforces pause state, workspace write locks, structured error mapping, bounded audit persistence,
/// and credential redaction.
/// </summary>
public sealed record ToolCompletionReceipt(
    long CallId, string SessionId, string Workspace, string ToolName,
    ToolResult Result, long DurationMs, DateTimeOffset CompletedAtUtc);

public sealed class ToolRegistry
{
    private readonly Dictionary<string, ToolDefinition> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ToolDefinition> _ordered = [];
    private readonly WorkspaceGuard _guard;
    private readonly StateDatabase _db;
    private readonly RedactingLogger _logger;
    private readonly CredentialStore _credentials;
    private volatile bool _isPaused;
    private long _totalInvocations;
    private long _totalErrors;
    // One fixed-size counter per registered tool. No history or raw arguments
    // retained in memory; metrics survive only for the current host lifetime.
    private readonly Dictionary<string, ToolTiming> _timings = new(StringComparer.OrdinalIgnoreCase);

    private sealed class ToolTiming
    {
        private readonly object _sync = new();
        private long _count, _errors;
        private double _handlerMs, _auditMs, _maxHandlerMs, _maxAuditMs;
        private readonly long[] _totalBuckets = new long[12];
        private static readonly double[] Bounds = [1, 2, 5, 10, 25, 50, 100, 250, 500, 1000, 5000];

        public void Add(double handler, double audit, bool success)
        {
            lock (_sync)
            {
                _count++;
                if (!success) _errors++;
                _handlerMs += handler;
                _auditMs += audit;
                _maxHandlerMs = Math.Max(_maxHandlerMs, handler);
                _maxAuditMs = Math.Max(_maxAuditMs, audit);
                var index = 0;
                while (index < Bounds.Length && handler + audit > Bounds[index]) index++;
                _totalBuckets[index]++;
            }
        }

        public bool HasCalls => Interlocked.Read(ref _count) != 0;

        public object Snapshot(string name)
        {
            lock (_sync)
            {
                var threshold = (long)Math.Ceiling(_count * 0.95);
                long seen = 0;
                double? p95UpperMs = null;
                if (_count > 0)
                    for (var i = 0; i < _totalBuckets.Length; i++)
                    {
                        seen += _totalBuckets[i];
                        if (seen < threshold) continue;
                        p95UpperMs = i < Bounds.Length ? Bounds[i] : null;
                        break;
                    }
                return new { tool = name, calls = _count, errors = _errors,
                    meanHandlerMs = _count == 0 ? 0 : Math.Round(_handlerMs / _count, 3),
                    meanAuditMs = _count == 0 ? 0 : Math.Round(_auditMs / _count, 3),
                    maxHandlerMs = Math.Round(_maxHandlerMs, 3), maxAuditMs = Math.Round(_maxAuditMs, 3),
                    p95HandlerAndAuditUpperMs = p95UpperMs };
            }
        }
    }

    public IReadOnlyList<object> GetTimings(string? toolName = null, bool includeUnused = true) =>
        _timings.Where(kv => toolName is null ? includeUnused || kv.Value.HasCalls : kv.Key.Equals(toolName, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value.Snapshot(kv.Key)).ToArray();

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;
            _logger.Info("supervisor", value ? "Execution paused by local user." : "Execution resumed by local user.");
        }
    }

    public long TotalInvocations => Interlocked.Read(ref _totalInvocations);
    public long TotalErrors => Interlocked.Read(ref _totalErrors);
    public IReadOnlyList<ToolDefinition> All => _ordered;

    public event Action<string, ToolResult, long>? OnToolCompleted;
    public event Action<ToolCompletionReceipt>? OnToolCompletedExact;

    public ToolRegistry(WorkspaceGuard guard, StateDatabase db, RedactingLogger logger, CredentialStore credentials)
    {
        _guard = guard;
        _db = db;
        _logger = logger;
        _credentials = credentials;
    }

    public void Register(ToolDefinition tool, bool advertise = true)
    {
        if (_tools.ContainsKey(tool.Name))
            throw new InvalidOperationException($"Duplicate tool registration: {tool.Name}");
        _tools[tool.Name] = tool;
        if (advertise) _ordered.Add(tool);
        _timings.Add(tool.Name, new ToolTiming());
    }

    public void RegisterRange(IEnumerable<ToolDefinition> tools)
    {
        foreach (var t in tools) Register(t);
    }

    public ToolDefinition? Find(string name)
        => _tools.TryGetValue(name, out var def) ? def : null;

    // Shared remote-call entry point. An operation ID belongs to the logical
    // action, not the JSON-RPC request ID (which clients may reuse).
    public Task<ToolResult> InvokeClientAsync(
        string toolName, JsonObject? arguments, string? workspace, string? operationId,
        CancellationToken ct = default, Action<string>? workspaceSelection = null)
    {
        var definition = Find(toolName);
        if (definition is null)
            return Task.FromResult(ToolResult.Fail("unknown_tool", $"Unknown tool '{toolName}'."));
        if (definition.Name == WorkspaceApprovals.ToolName)
            return Task.FromResult(ToolResult.Fail("use_execute_once", "Request a workspace via execute_once with a stable operationId, only at the user's request."));
        var approvalRequest = definition.Name == "execute_once" &&
            arguments?["tool"] is JsonValue target && target.TryGetValue<string>(out var targetName) &&
            string.Equals(targetName, WorkspaceApprovals.ToolName, StringComparison.OrdinalIgnoreCase);
        string? root = null;
        try
        {
            // A ChatGPT connection may be shared or stateless. Never infer an agent's
            // project from the host's mutable default or from a previous request.
            if (definition.Name == "session_switch" && _guard.TrustedWorkspaceCount > 1)
                return Task.FromResult(ToolResult.Fail("authorization_required", "Session history is shared. Switch it only in the local supervisor."));
            if (definition.Name != "workspace_select" && !approvalRequest)
            {
                if (arguments is not null && arguments.TryGetPropertyValue("workspace", out var node))
                {
                    if (node is not JsonValue value || !value.TryGetValue<string>(out var requested) || string.IsNullOrWhiteSpace(requested))
                        return Task.FromResult(ToolResult.Fail("invalid_arguments", "workspace must be a nonempty trusted alias or path."));
                    root = _guard.ResolveTrustedWorkspace(requested);
                    if (workspace is not null && !SameWorkspace(root, _guard.ResolveTrustedWorkspace(workspace)))
                        return Task.FromResult(ToolResult.Fail("workspace_conflict", "Workspace argument and transport metadata disagree. Nothing executed."));
                    arguments = (JsonObject)arguments.DeepClone();
                    arguments.Remove("workspace");
                }
                else if (workspace is not null)
                    root = _guard.ResolveTrustedWorkspace(workspace);
                else if (definition.RequiresWorkspace || operationId is not null)
                {
                    var only = _guard.OnlyTrustedWorkspace();
                    if (only is null)
                        return Task.FromResult(ToolResult.Fail("workspace_required", "Pass workspace (trusted alias or path) in this call. No shared default is used."));
                    root = _guard.ResolveTrustedWorkspace(only);
                }
            }
        }
        catch (WorkspaceViolationException ex)
        {
            return Task.FromResult(ToolResult.Fail("workspace_violation", _credentials.Redact(ex.Message)));
        }
        // Even stateless workspace_select validates only; it cannot switch the host.
        var context = new ToolExecutionContext(_db.ActiveSessionId, WorkspaceRoot: root,
            WorkspaceSelection: workspaceSelection ?? (_ => { }));
        if (operationId is null)
            return InvokeAsync(definition.Name, arguments, context, ct);
        if (root is null)
            return Task.FromResult(ToolResult.Fail("workspace_violation", "Select a trusted workspace before using an operation ID."));
        if (definition.Name is "execute_once" or "workspace_select" or "session_switch")
            return Task.FromResult(ToolResult.Fail("invalid_arguments", "Operation IDs cannot wrap workspace/session selection or execute_once."));
        var envelope = new JsonObject
        {
            ["operationId"] = operationId,
            ["tool"] = definition.Name,
            ["arguments"] = arguments?.DeepClone() ?? new JsonObject()
        };
        return InvokeAsync("execute_once", envelope, context, ct);
    }

    private static bool SameWorkspace(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public async Task<ToolResult> InvokeAsync(
        string toolName,
        JsonObject? arguments,
        ToolExecutionContext? context = null,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _totalInvocations);
        var sw = Stopwatch.StartNew();

        if (!_tools.TryGetValue(toolName, out var tool))
        {
            Interlocked.Increment(ref _totalErrors);
            return ToolResult.Fail("unknown_tool", $"Unknown tool '{toolName}'. Discover available tools via tools/list or GET /api/v1/tools.");
        }

        var args = arguments ?? new JsonObject();
        // Build-mode diagnostics may write bin/obj. Explicit Roslyn mode is read-only.
        var diagnosticRoslyn = tool.Name.Equals("compiler_diagnostics", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(args.OptionalString("mode", "build"), "roslyn", StringComparison.OrdinalIgnoreCase);
        var boardRead = (tool.Name == "board_task" || tool.Name == "board_pin") &&
            string.Equals(args.OptionalString("action"), "list", StringComparison.OrdinalIgnoreCase);
        var effectiveReadOnly = tool.IsReadOnly || diagnosticRoslyn || boardRead || tool.Name=="agent_policy" && args["denied"] is null;
        if (_isPaused && !effectiveReadOnly &&
            tool.Name is not ("job_cancel" or "workflow_cancel" or "revert_edit"))
        {
            Interlocked.Increment(ref _totalErrors);
            return ToolResult.Fail("host_paused", "LocalIdeBridge execution is currently paused by the local supervisor. Read-only inspection remains available.");
        }

        var ctx = context ?? new ToolExecutionContext(_db.ActiveSessionId);
        var universal = UniversalAgentAccess.Current;
        if (universal?.AgentId is { } agentId)
            ctx = ctx with { SessionId = agentId };
        using var sessionScope = _db.UseInvocationSession(ctx.SessionId);
        var workspace = tool.Name == "workspace_select" ? null :
            ctx.WorkspaceRoot ?? (ctx.WorkspaceSelection is null ? _guard.ActiveWorkspace : null);
        if (universal is not null)
        {
            if (workspace is not null && !universal.MatchesExecutionWorkspace(workspace))
                return ToolResult.Fail("workspace_conflict", "This connection is pinned to its authorized workspace.");
            workspace = universal.ExecutionWorkspace;
        }
        ctx = ctx with { WorkspaceRoot = workspace };
        ToolResult result;
        using var accessCancellation = universal is null ? null :
            CancellationTokenSource.CreateLinkedTokenSource(ct, universal.Cancellation);
        if (accessCancellation is not null) ct = accessCancellation.Token;

        try
        {
            if (universal is not null)
            {
                if (universal.Check(tool, args, _db, this) is { } denied)
                    return denied;
                args = universal.BindBoardArguments(tool, args);
            }
            // Nested jobs, workflows and replay envelopes inherit their outer root.
            // A nested workspace argument can confirm it, but never redirect it.
            if (tool.Name != "workspace_select" && args.TryGetPropertyValue("workspace", out var nestedWorkspace))
            {
                if (nestedWorkspace is not JsonValue value || !value.TryGetValue<string>(out var requested) || string.IsNullOrWhiteSpace(requested))
                    return ToolResult.Fail("invalid_arguments", "workspace must be a nonempty trusted alias or path.");
                var requestedRoot = _guard.ResolveTrustedWorkspace(requested);
                if (workspace is null || !SameWorkspace(workspace, requestedRoot))
                    return ToolResult.Fail("workspace_conflict", "Nested workspace differs from the pinned execution workspace. Nothing executed.");
                args = (JsonObject)args.DeepClone();
                args.Remove("workspace");
            }
            using var workspaceScope = workspace is null ? null : _guard.UseInvocationWorkspace(workspace);
            var needsWriteLock = !effectiveReadOnly && !ctx.SkipWriteLock &&
                workspace is not null &&
                (tool.Category is "editing" or "git" or "build" or "execution" or "test" ||
                 tool.Name.Equals("compiler_diagnostics", StringComparison.OrdinalIgnoreCase) ||
                 tool.Name is "board_join" or "board_task" or "agent_join" or "candidate_create" or "candidate_submit" or "candidate_integrate" or "candidate_reconcile" or "agent_policy" or "agent_role" or "candidate_decide");

            if (needsWriteLock)
            {
                using var _ = await _guard.AcquireWriteLockAsync(workspace!, ct).ConfigureAwait(false);
                if (universal is not null && universal.Check(tool,args,_db,this) is { } stale)
                    return stale;
                ct.ThrowIfCancellationRequested();
                if (_isPaused && !effectiveReadOnly && tool.Name is not ("job_cancel" or "workflow_cancel" or "revert_edit"))
                    return ToolResult.Fail("host_paused", "The supervisor paused execution while this operation waited for the write lock.");
                result = await tool.Handler(args, ctx, ct).ConfigureAwait(false);
            }
            else
            {
                result = await tool.Handler(args, ctx, ct).ConfigureAwait(false);
            }
        }
        catch (WorkspaceViolationException ex)
        {
            result = ToolResult.Fail("workspace_violation", _credentials.Redact(ex.Message));
        }
        catch (ArgumentException ex)
        {
            result = ToolResult.Fail("invalid_arguments", _credentials.Redact(ex.Message));
        }
        catch (FileNotFoundException ex)
        {
            result = ToolResult.Fail("not_found", _credentials.Redact(ex.Message));
        }
        catch (DirectoryNotFoundException ex)
        {
            result = ToolResult.Fail("not_found", _credentials.Redact(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            result = ToolResult.Fail("not_found", _credentials.Redact(ex.Message));
        }
        catch (UnauthorizedAccessException ex)
        {
            result = ToolResult.Fail("authorization_required", _credentials.Redact(ex.Message));
        }
        catch (OperationCanceledException)
        {
            result = ToolResult.Fail("cancelled", $"Tool '{tool.Name}' was cancelled.");
        }
        catch (Exception ex)
        {
            result = ToolResult.Fail("execution_error", _credentials.Redact($"{ex.GetType().Name}: {ex.Message}"));
        }
        finally
        {
            sw.Stop();
        }

        if (tool.Name == "agent_join" && universal?.AgentId is { } joinedAgent)
            ctx = ctx with { SessionId = joinedAgent };
        universal?.Observe(result);
        if (!result.Success)
            Interlocked.Increment(ref _totalErrors);

        var ws = workspace ?? "";
        long recordedCallId;
        var auditStart = Stopwatch.GetTimestamp();
        try
        {
            recordedCallId = _db.RecordToolCall(tool.Name, tool.Category, ws, result.Success, sw.ElapsedMilliseconds, result.Summary, result.ErrorCode, ctx.SessionId);
        }
        catch (Exception ex)
        {
            _timings[tool.Name].Add(sw.Elapsed.TotalMilliseconds, Stopwatch.GetElapsedTime(auditStart).TotalMilliseconds, false);
            // The handler has already run. Do not hide that result behind an
            // exception and invite blind replay of a potentially committed edit.
            var message = _credentials.Redact(ex.Message);
            try { _logger.Error("audit", $"Tool '{tool.Name}' executed, but its call record failed: {message}"); } catch { }
            return ToolResult.Fail("audit_outcome_unrecorded",
                $"Tool '{tool.Name}' already executed, but its audit record could not be saved. Do NOT retry automatically. Original success={result.Success}. {message}",
                new { executedResult = result }, result.ExecutionId);
        }

        _timings[tool.Name].Add(sw.Elapsed.TotalMilliseconds, Stopwatch.GetElapsedTime(auditStart).TotalMilliseconds, result.Success);
        if (result.Success)
            _logger.Info(tool.Category, $"{tool.Name}: {result.Summary}", null, sw.ElapsedMilliseconds);
        else
            _logger.Error(tool.Category, $"{tool.Name} failed [{result.ErrorCode}]: {result.ErrorMessage}", null, sw.ElapsedMilliseconds);

        try { OnToolCompletedExact?.Invoke(new ToolCompletionReceipt(
            recordedCallId, ctx.SessionId, ws, tool.Name, result, sw.ElapsedMilliseconds, DateTimeOffset.UtcNow)); } catch { }
        try { OnToolCompleted?.Invoke(tool.Name, result, sw.ElapsedMilliseconds); } catch { }
        return result;
    }
}
