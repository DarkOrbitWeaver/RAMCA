using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Protocols;

/// <summary>A temporary, memory-only capability for one trusted workspace. The ambient
/// scope flows into nested registry calls, execute-once operations and Task.Run jobs.
/// This is a tool-level boundary, not an OS sandbox for approved executables.</summary>
public sealed class UniversalAgentAccess
{
    private static readonly AsyncLocal<UniversalAgentAccess?> Ambient = new();
    private readonly byte[] _hash;
    private readonly CancellationTokenSource _revoked = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _logs = new(StringComparer.Ordinal);
    private readonly Queue<string> _logOrder = new();
    private long _minute;
    private int _requests;

    public static UniversalAgentAccess? Current => Ambient.Value;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Workspace { get; }
    public DateTimeOffset ExpiresUtc { get; }
    public CancellationToken Cancellation => _revoked.Token;
    public bool IsActive => !_revoked.IsCancellationRequested && DateTimeOffset.UtcNow < ExpiresUtc;

    private UniversalAgentAccess(string workspace, string key, TimeSpan lifetime)
    {
        Workspace = WorkspaceGuard.NormalizeRoot(workspace);
        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        ExpiresUtc = DateTimeOffset.UtcNow.Add(lifetime);
        _revoked.CancelAfter(lifetime);
    }

    public static (UniversalAgentAccess Access, string Key) Create(string workspace, TimeSpan lifetime)
    {
        // Use the existing redaction prefix. Never persist or log the plaintext.
        string key = "lib_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        return (new UniversalAgentAccess(workspace, key, lifetime), key);
    }

    public bool Verify(string? key) => IsActive && key is { Length: 68 } &&
        CryptographicOperations.FixedTimeEquals(_hash, SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public void Revoke()
    {
        try { _revoked.Cancel(); } catch (AggregateException) { }
    }

    public bool Admit(int requestsPerMinute)
    {
        lock (_gate)
        {
            long minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
            if (_minute != minute) { _minute = minute; _requests = 0; }
            return IsActive && _requests < requestsPerMinute && ++_requests <= requestsPerMinute;
        }
    }

    public IDisposable Enter()
    {
        var previous = Ambient.Value;
        Ambient.Value = this;
        return new Scope(previous);
    }

    private sealed class Scope(UniversalAgentAccess? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }

    public static bool Allows(ToolDefinition tool) => tool.Name switch
    {
        "workspace_status" or "project_context" or "tool_read" or
        "job_start" or "job_status" or "job_events" or "job_result_slice" or "job_cancel" or
        "execute_once" or "operation_status" or "workflow_run" or "workflow_status" or
        "workflow_cancel" or "read_log" => true,
        _ => tool.RequiresWorkspace && tool.Category is "editing" or "code_intel" or
            "git" or "build" or "execution" or "test"
    };

    public bool SameWorkspace(string? root) => root is not null && string.Equals(
        WorkspaceGuard.NormalizeRoot(root), Workspace,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public ToolResult? Check(ToolDefinition tool, JsonObject args, StateDatabase db, ToolRegistry registry)
    {
        if (!IsActive) return ToolResult.Fail("authorization_required", "Universal connection expired or was revoked.");
        if (!Allows(tool)) return ToolResult.Fail("authorization_required", "This tool is not available through a workspace-scoped connection.");

        // Every nested invocation is checked again, including dynamically bound workflow arguments.
        if (tool.Name is "job_start" or "execute_once" or "tool_read")
        {
            if (args["tool"] is not JsonValue value || !value.TryGetValue<string>(out var name) ||
                registry.Find(name) is not { } target || !Allows(target))
                return ToolResult.Fail("authorization_required", "The requested nested tool is not available through this connection.");
        }
        if (tool.Name is "job_status" or "job_events" or "job_result_slice" or "job_cancel")
        {
            if (!SameWorkspace(db.GetJob(args.RequireString("jobId"), includeResult: false)?.Workspace))
                return ToolResult.Fail("not_found", "No job in the authorized workspace matches this ID.");
        }
        if (tool.Name is "workflow_status" or "workflow_cancel")
        {
            if (!SameWorkspace(db.GetWorkflow(args.RequireString("workflowId"))?.Workspace))
                return ToolResult.Fail("not_found", "No workflow in the authorized workspace matches this ID.");
        }
        if (tool.Name == "operation_status")
        {
            if (!SameWorkspace(db.GetOperation(args.RequireString("operationId"))?.Workspace))
                return ToolResult.Fail("not_found", "No operation in the authorized workspace matches this ID.");
        }
        if (tool.Name == "read_log")
        {
            var id = args.RequireString("execId");
            lock (_gate)
                if (!_logs.Contains(id))
                    return ToolResult.Fail("not_found", "Only execution logs produced by this connection are available.");
        }
        // The legacy unqualified edit list is shared across workspaces. Exact edit
        // inspection is already validated against the selected root by EditingTools.
        if (tool.Name == "inspect_diff" && string.IsNullOrWhiteSpace(args.OptionalString("editId")))
            return ToolResult.Fail("authorization_required", "Supply an exact editId from this workspace.");
        return null;
    }

    public void Observe(ToolResult result)
    {
        if (result.ExecutionId is not { Length: > 0 } id) return;
        lock (_gate)
        {
            if (!_logs.Add(id)) return;
            _logOrder.Enqueue(id);
            while (_logOrder.Count > 1024) _logs.Remove(_logOrder.Dequeue());
        }
    }
}
