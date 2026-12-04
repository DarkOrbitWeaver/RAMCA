using System.Diagnostics;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Core;

// Owner-controlled, bounded approval gate. No polling when idle.
public sealed class WorkspaceApprovals(WorkspaceGuard guard, TimeSpan? timeout = null)
{
    public const string ToolName = "workspace_request_add";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    public sealed record Request(string Id, string Path, string Alias, long Started, string Kind = "workspace", string? Details = null);
    private sealed record PendingRequest(Request Request, TaskCompletionSource<ToolResult> Completion, CancellationToken Cancellation);
    private readonly object _gate = new();
    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;
    private PendingRequest? _pending;
    private bool _interactive;
    private bool _blocked;
    public event Action? Changed;
    public Request? Pending { get { lock (_gate) return _pending?.Request; } }
    public bool Blocked { get { lock (_gate) return _blocked; } }
    public TimeSpan Remaining(Request request) => _timeout - Stopwatch.GetElapsedTime(request.Started);

    public void SetInteractive(bool available)
    {
        lock (_gate)
        {
            _interactive = available;
            if (!available && _pending is { } pending)
                FinishLocked(pending, Stop("workspace_approval_unavailable", "Local approval UI closed."), true);
        }
        Notify();
    }

    public void Rearm()
    {
        lock (_gate) { if (_interactive) _blocked = false; }
        Notify();
    }

    public async Task<ToolResult> RequestAsync(string path, string? alias, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length > 1024 || path.Any(char.IsControl))
            return ToolResult.Fail("invalid_arguments", "Provide a full existing folder path, without control characters.");
        var full = WorkspaceGuard.NormalizeRoot(path);
        guard.ValidateTrustableDirectory(full);
        if (!Directory.Exists(full))
            return ToolResult.Fail("not_found", "The folder must already exist. The owner may create it with A in RAMCA.");
        var name = string.IsNullOrWhiteSpace(alias) ? Path.GetFileName(full) : alias.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl))
            return ToolResult.Fail("invalid_arguments", "Alias must be 1–80 characters, without control characters.");
        PendingRequest pending;
        lock (_gate)
        {
            if (ct.IsCancellationRequested) return Stop("workspace_approval_cancelled", "Request cancelled.");
            if (!_interactive) return Stop("workspace_approval_unavailable", "No interactive local supervisor is available.");
            if (_blocked) return Stop("workspace_approval_blocked", "Owner must press U in RAMCA before another request.");
            if (_pending is not null) return Stop("workspace_approval_busy", "Another workspace request is awaiting local approval.");
            pending = new PendingRequest(new Request(Guid.NewGuid().ToString("N"), full, name, Stopwatch.GetTimestamp()),
                new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously), ct);
            _pending = pending;
        }
        Notify();
        try { return await pending.Completion.Task.WaitAsync(_timeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { Cancel(pending, "workspace_approval_timeout", "Owner did not approve before the deadline."); }
        catch (OperationCanceledException) { Cancel(pending, "workspace_approval_cancelled", "Request disconnected or cancelled."); }
        return await pending.Completion.Task.ConfigureAwait(false);
    }

    // Same local owner gate; approval binds an exact prepared integration.
    // No remote tool can decide it or change the displayed proposal.
    public async Task<ToolResult> RequestIntegrationAsync(string project,string candidate,string details,CancellationToken ct)
    {
        if (project.Any(char.IsControl) || candidate.Any(char.IsControl) || details.Any(c=>char.IsControl(c)&&c!='\n') ||
            project.Length>1024 || candidate.Length>128 || details.Length>1500)
            return ToolResult.Fail("invalid_arguments","Invalid integration approval description.");
        PendingRequest pending;
        lock(_gate)
        {
            if(ct.IsCancellationRequested || !_interactive)
                return ToolResult.Fail("approval_unavailable","Local owner approval unavailable. Do not retry automatically.");
            if(_pending is not null)
                return ToolResult.Fail("approval_busy","Another owner approval is pending.");
            pending=new PendingRequest(new Request(Guid.NewGuid().ToString("N"),project,candidate,
                Stopwatch.GetTimestamp(),"integration",details),
                new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously),ct);
            _pending=pending;
        }
        Notify();
        try { return await pending.Completion.Task.WaitAsync(_timeout,ct).ConfigureAwait(false); }
        catch(TimeoutException) { Cancel(pending,"integration_approval_timeout","Owner did not approve the candidate before the deadline."); }
        catch(OperationCanceledException) { Cancel(pending,"integration_approval_cancelled","Candidate approval cancelled."); }
        return await pending.Completion.Task.ConfigureAwait(false);
    }

    public bool Decide(string id, bool approve)
    {
        lock (_gate)
        {
            if (!_interactive || _pending is not { } pending || pending.Request.Id != id) return false;
            if (pending.Cancellation.IsCancellationRequested)
                FinishLocked(pending, Stop("workspace_approval_cancelled", "Request disconnected or cancelled."), true);
            else if (Remaining(pending.Request) <= TimeSpan.Zero)
                FinishLocked(pending, Stop("workspace_approval_timeout", "Approval expired."), true);
            else if (!approve)
                FinishLocked(pending, pending.Request.Kind=="integration"
                    ? ToolResult.Fail("integration_approval_denied","Owner declined the candidate. Do not retry automatically.")
                    : Stop("workspace_approval_denied", "Owner declined the workspace."), true);
            else if (pending.Request.Kind=="integration")
                FinishLocked(pending,ToolResult.Ok("Owner approved the exact integration proposal."),false);
            else
            {
                try
                {
                    var name = guard.RegisterLiveWorkspace(pending.Request.Path, pending.Request.Alias);
                    FinishLocked(pending, ToolResult.Ok($"Owner approved workspace '{name}'.",
                        new { workspace = name, path = pending.Request.Path }), false);
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    FinishLocked(pending, Stop("workspace_approval_failed", ex.Message), true);
                }
            }
        }
        Notify();
        return true;
    }

    private void Cancel(PendingRequest pending, string code, string message)
    {
        lock (_gate) { if (ReferenceEquals(_pending, pending)) FinishLocked(pending,
            pending.Request.Kind=="integration"?ToolResult.Fail(code,message+" Do not retry automatically."):Stop(code, message), true); }
        Notify();
    }

    private void FinishLocked(PendingRequest pending, ToolResult result, bool block)
    {
        _pending = null;
        _blocked |= block && pending.Request.Kind=="workspace";
        pending.Completion.TrySetResult(result);
    }

    private void Notify() { try { Changed?.Invoke(); } catch { } }
    private static ToolResult Stop(string code, string message) =>
        ToolResult.Fail(code, message + " Do not retry automatically. Ask the owner to add the workspace manually or explicitly rearm requests in RAMCA.");
}
