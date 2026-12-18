using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Protocols;

/// <summary>A temporary, memory-only capability for explicitly authorized trusted workspaces. The ambient
/// scope flows into nested registry calls, execute-once operations and Task.Run jobs.
/// This is a tool-level boundary, not an OS sandbox for approved executables.</summary>
public sealed class UniversalAgentAccess
{
    private static readonly AsyncLocal<UniversalAgentAccess?> Ambient = new();
    private readonly byte[] _hash;
    private readonly AsyncLocal<string?> _requestWorkspace = new();
    private static readonly StringComparer WorkspaceComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly CancellationTokenSource _revoked;
    private readonly byte[]? _enrollmentSecret;
    private readonly Dictionary<string, (string Fingerprint, UniversalAgentAccess Child)> _enrollments = new(StringComparer.Ordinal);
    private readonly HashSet<string> _enrolledIdentities = new(StringComparer.Ordinal);
    internal SemaphoreSlim EnrollmentGate { get; } = new(1, 1);
    public int EnrollmentCapacity { get; }
    public bool EnrollmentOnly => EnrollmentCapacity > 0;
    public string? EnrollmentParentId { get; }
    public int EnrolledCount { get { lock (_gate) return _enrolledIdentities.Count; } }

    internal bool HasEnrolled(string agentId) { lock (_gate) return _enrolledIdentities.Contains(agentId); }
    internal (string Fingerprint, UniversalAgentAccess Child)? FindEnrollment(string nonceHash)
    {
        lock (_gate) return _enrollments.TryGetValue(nonceHash, out var entry) ? entry : null;
    }
    internal string EnrollmentKey(string nonce)
    {
        if (_enrollmentSecret is null) throw new InvalidOperationException("Not a team enrollment invitation.");
        return "lib_" + Convert.ToHexStringLower(HMACSHA256.HashData(_enrollmentSecret, Encoding.UTF8.GetBytes(nonce)));
    }
    internal UniversalAgentAccess CreateEnrolledAccess(string key)
    {
        if (!EnrollmentOnly || !IsActive) throw new UnauthorizedAccessException("Team invitation expired or revoked.");
        return new UniversalAgentAccess(Workspace, key, TimeSpan.FromTicks(Math.Max(0,(ExpiresUtc - DateTimeOffset.UtcNow).Ticks)), true, RoomName,
            authorizedWorkspaces: AuthorizedWorkspaces, enrollmentParent: this);
    }
    internal void RecordEnrollment(string nonceHash, string fingerprint, UniversalAgentAccess child)
    {
        lock (_gate)
        {
            if (child.AgentId is not { } id) throw new InvalidOperationException("Enrollment did not join an identity.");
            // A successful authenticated resume invalidates the prior child access.
            foreach (var old in _enrollments.Values.Where(e => e.Child.AgentId == id))
                old.Child.Revoke();
            _enrolledIdentities.Add(id);
            _enrollments.Add(nonceHash, (fingerprint, child));
        }
    }
    private readonly object _gate = new();
    private readonly HashSet<string> _logs = new(StringComparer.Ordinal);
    private readonly Queue<string> _logOrder = new();
    private sealed record Attachment(AgentBoardStore Store, BoardRoom Room, BoardAgent Agent, string Credential);
    private Attachment? _attachment;
    public bool Collaborative { get; }
    public string RoomName {get;}
    public string? AgentId => Volatile.Read(ref _attachment)?.Agent.Id;
    public string? Username => Volatile.Read(ref _attachment)?.Agent.Name;
    public string? RoomId => Volatile.Read(ref _attachment)?.Room.Id;
    public bool IsCoordinator
    {
        get
        {
            var a=Volatile.Read(ref _attachment);
            return a is not null && a.Store.Authenticate(a.Room,a.Agent.Id,a.Credential).Role=="coordinator";
        }
    }
    internal ToolResult Policy(string? target,long revision,string[]? denied,bool? allowShell=null)
    {
        var attachment = Volatile.Read(ref _attachment) ?? throw new UnauthorizedAccessException("Join first.");
        var actor = attachment.Store.Authenticate(attachment.Room, attachment.Agent.Id, attachment.Credential);
        target ??= actor.Id;

        if (target != actor.Id && actor.Role != "coordinator")
            throw new UnauthorizedAccessException("Director required to inspect another identity.");
        if (!attachment.Store.ListAgents(attachment.Room, 100).Any(m => m.Id == target))
            throw new KeyNotFoundException("Agent not found.");

        // A Director may change shell approval without resending the deny list;
        // in that case keep the existing Director layer instead of clearing it.
        AgentPolicy policy;
        if (denied is null && allowShell is null)
        {
            policy = attachment.Store.GetPolicy(target);
        }
        else
        {
            var directorDenied = denied ?? attachment.Store.GetPolicy(target).DirectorDenied;
            policy = attachment.Store.SetPolicy(attachment.Room, target, revision, directorDenied, actor.Id, attachment.Credential, allowShell);
        }

        return ToolResult.Ok("Effective restrictions and Director shell approval (host ceilings also apply).",
            new { policy, groups = AgentBoardStore.CapabilityGroups });
    }
    internal ToolResult ChangeRole(string target,string role)
    {
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join first.");
        a.Store.ChangeMemberRole(a.Room,target,role,a.Agent.Id,a.Credential);
        return ToolResult.Ok("Member role changed; previous review decisions withdrawn.",new{agentId=target,role});
    }
    internal ToolResult DecideCandidate(AgentCandidate candidate,string commit,string decision,string evidence)
    {
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join first.");
        if(candidate.State!="submitted"||candidate.SubmittedCommit!=commit)
            return ToolResult.Fail("stale_review","Review must identify the exact submitted commit.");
        var result=a.Store.RecordCandidateReview(a.Room,a.Agent.Id,a.Credential,candidate.Id,commit,candidate.AgentId,decision,evidence);
        return ToolResult.Ok("Recorded exact-commit review decision.",result);
    }
    internal ToolResult Resume(StateDatabase db,AgentCandidates candidates)
    {
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join first.");
        var (agent,policy)=a.Store.AuthenticateWithPolicy(a.Room,a.Agent.Id,a.Credential);
        var cursor=a.Store.GetAcknowledged(a.Room,agent.Id);
        var (events,more)=a.Store.ReadEvents(a.Room,cursor,8,agent.Id);
        static string Preview(string s,int max)=>s.Length>max?s[..max]:s;
        return ToolResult.Ok("Durable continuation. Verify interrupted outcomes before retrying.",new{
            agent,room=a.Room,policy,acknowledgedCursor=cursor,
            events=events.Select(e=>new{e.Sequence,e.Author,e.Target,e.Kind,body=Preview(e.Body,600),truncated=e.Body.Length>600}),
            hasMore=more,nextCursor=events.LastOrDefault()?.Sequence??cursor,
            tasks=a.Store.ListTasks(a.Room,100).Where(t=>t.OwnerId==agent.Id).Take(8).Select(t=>new{t.Id,t.Title,t.Status,t.Revision,t.OwnerGeneration,t.LeaseUntil,t.WorkArea,details=Preview(t.Details,600),truncated=t.Details.Length>600}),
            candidates=candidates.ListForSupervisor(a.Room.Workspace).Where(c=>c.AgentId==agent.Id).Select(c=>new{c.Id,c.Title,c.State,c.BaseCommit,c.SubmittedCommit}),
            edits=db.ListRecentEdits(agent.Id,12).Select(e=>new{e.EditId,e.RelativePath,e.Operation,e.AfterSha256,e.Reverted}),
            jobs=db.ListJobs(agent.Id,limit:10,includeResult:false).Select(j=>new{j.Id,j.ToolName,j.Status,j.Workspace}),
            pins=a.Store.ListPins(a.Room,8).Select(p=>new{p.Key,p.Title,p.Revision,body=Preview(p.Body,400),truncated=p.Body.Length>400}),note="Previews may be truncated. Read exact events and tasks before acknowledging or changing work."});
    }
    internal object? Notification()
    {
        var a=Volatile.Read(ref _attachment);
        if(a is null||!IsActive)return null;
        return a.Store.PendingNotice(a.Room,a.Agent.Id,a.Credential);
    }
    public string ExecutionWorkspace => AgentCandidates.CurrentRoot ?? _requestWorkspace.Value ?? Workspace;
    public IReadOnlyList<string> AuthorizedWorkspaces { get; }
    public bool IsMultiWorkspace => AuthorizedWorkspaces.Count > 1;
    public bool AllowsWorkspace(string root) => AuthorizedWorkspaces.Contains(WorkspaceGuard.NormalizeRoot(root), WorkspaceComparer);

    // Only the authenticated gateway may choose a root. Nested tool calls and
    // background jobs inherit this async execution scope; they cannot redirect it.
    internal IDisposable EnterExecutionWorkspace(string root)
    {
        if (!AllowsWorkspace(root) && !CanUseCandidate(root))
            throw new UnauthorizedAccessException("Workspace is not authorized by this invitation.");
        var previous = _requestWorkspace.Value;
        _requestWorkspace.Value = WorkspaceGuard.NormalizeRoot(root);
        return new WorkspaceScope(_requestWorkspace, previous);
    }

    private sealed class WorkspaceScope(AsyncLocal<string?> current, string? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }

    internal static bool IsWorkspaceIndependent(string toolName) => toolName is "workspace_list" or "tool_discover";
    public bool CanUseCandidate(string root)=>Collaborative && AgentCandidates.CanUse(root,this);
    public bool MatchesExecutionWorkspace(string? root)=>root is not null &&
        string.Equals(WorkspaceGuard.NormalizeRoot(root),ExecutionWorkspace,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    public void VerifyAttachment()
    {
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join an agent identity first.");
        if(!IsActive) throw new UnauthorizedAccessException("Invitation revoked.");
        a.Store.Authenticate(a.Room,a.Agent.Id,a.Credential);
    }
    internal void RequireEditArea(string relativePath)
    {
        if(!Collaborative)return;
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join first.");
        if(!IsActive)throw new UnauthorizedAccessException("Invitation revoked.");
        a.Store.RequireEditArea(a.Room,a.Agent.Id,a.Credential,relativePath);
    }
    public bool AllowsCapability(string group)
    {
        var a=Volatile.Read(ref _attachment)??throw new UnauthorizedAccessException("Join first.");
        VerifyAttachment();
        return !a.Store.GetPolicy(a.Agent.Id).Denied.Contains(group);
    }
    private long _minute;
    private int _requests;

    public static UniversalAgentAccess? Current => Ambient.Value;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Workspace { get; }
    public DateTimeOffset CreatedUtc { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresUtc { get; }
    private long _lastRequestTicks;
    public DateTimeOffset? LastRequestUtc => Interlocked.Read(ref _lastRequestTicks) is var ticks && ticks != 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    public CancellationToken Cancellation => _revoked.Token;
    public bool IsActive => !_revoked.IsCancellationRequested && DateTimeOffset.UtcNow < ExpiresUtc;

    private UniversalAgentAccess(string workspace, string key, TimeSpan? lifetime, bool collaborative,string roomName="Engineering", IReadOnlyCollection<string>? authorizedWorkspaces = null, int enrollmentCapacity = 0, UniversalAgentAccess? enrollmentParent = null)
    {
        if (enrollmentCapacity != 0 && (!collaborative || enrollmentCapacity is < 2 or > 15))
            throw new ArgumentException("Team enrollment requires 2–15 seats and a collaborative room.");
        EnrollmentCapacity = enrollmentCapacity;
        EnrollmentParentId = enrollmentParent?.Id;
        _enrollmentSecret = enrollmentCapacity > 0 ? RandomNumberGenerator.GetBytes(32) : null;
        _revoked = enrollmentParent is null ? new CancellationTokenSource() : CancellationTokenSource.CreateLinkedTokenSource(enrollmentParent.Cancellation);
        Workspace = WorkspaceGuard.NormalizeRoot(workspace);
        var roots = (authorizedWorkspaces ?? [Workspace]).Select(WorkspaceGuard.NormalizeRoot)
            .Distinct(WorkspaceComparer).ToArray();
        if (!roots.Contains(Workspace, WorkspaceComparer) || collaborative && roots.Length != 1)
            throw new ArgumentException("A collaborative invitation must remain bound to one workspace; the primary must be authorized.");
        AuthorizedWorkspaces = Array.AsReadOnly(roots);
        Collaborative = collaborative;
        RoomName=roomName;
        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        ExpiresUtc = lifetime is { } duration ? DateTimeOffset.UtcNow.Add(duration) : DateTimeOffset.MaxValue;
        if(lifetime is { } expiry) _revoked.CancelAfter(expiry);
    }

    public static (UniversalAgentAccess Access, string Key) Create(string workspace, TimeSpan lifetime, bool collaborative = false,string roomName="Engineering", IReadOnlyCollection<string>? authorizedWorkspaces = null, int enrollmentCapacity = 0)
    {
        // Use the existing redaction prefix. Never persist or log the plaintext.
        string key = "lib_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        return (new UniversalAgentAccess(workspace, key, lifetime, collaborative,roomName,authorizedWorkspaces,enrollmentCapacity), key);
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
            if (!IsActive || _requests >= requestsPerMinute) return false;
            _requests++;
            Interlocked.Exchange(ref _lastRequestTicks,DateTimeOffset.UtcNow.Ticks);
            return true;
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
        "workspace_list" or "workspace_status" or "project_context" or "tool_discover" or "tool_read" or
        "job_start" or "job_status" or "job_events" or "job_result_slice" or "job_cancel" or
        "execute_once" or "operation_status" or "workflow_run" or "workflow_status" or
        "workflow_cancel" or "read_log" => true,
        _ => tool.RequiresWorkspace && tool.Category is "editing" or "code_intel" or
            "git" or "build" or "execution" or "test"
    };

    // The key binds exactly one durable identity, never an arbitrary username in
    // a tool argument. This method runs under the workspace mutation gate.
    public ToolResult Join(AgentBoardStore board, StateDatabase db, string username,
        string? resumeId, string? resumeCredential, string? inviteCode)
    {
        if (!Collaborative || EnrollmentOnly || !IsActive)
            return ToolResult.Fail("authorization_required", "Use an individual collaborative credential from the owner or team enrollment.");
        username = username.Trim();
        if (username.Length is < 1 or > 64 || !username.All(c =>
            char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            return ToolResult.Fail("invalid_username", "Use 1..64 ASCII letters, digits, underscores, hyphens or dots.");
        lock (_gate)
        {
            if (!IsActive) return ToolResult.Fail("authorization_required", "Invitation revoked.");
            if (_attachment is { } current)
            {
                if (!string.Equals(current.Agent.Name, username, StringComparison.OrdinalIgnoreCase) ||
                    resumeId is not null && resumeId != current.Agent.Id)
                    return ToolResult.Fail("identity_bound", "This individual invitation is already bound. Ask the owner for a team enrollment invitation or a separate personal key; do not continue as the other agent.");
                current.Store.Authenticate(current.Room, current.Agent.Id, current.Credential);
                return Joined(current with {Agent=current.Store.Authenticate(current.Room,current.Agent.Id,current.Credential)});
            }
            var room = board.GetOrCreateRoom(RoomName, Workspace);
            if (inviteCode is not null && (resumeId is not null || resumeCredential is not null))
                return ToolResult.Fail("invalid_arguments", "Use either inviteCode or resume identity and credential.");
            if ((resumeId is null) != (resumeCredential is null))
                return ToolResult.Fail("invalid_arguments", "Resume requires both agentId and resumeCredential.");
            var (agent, secret) = inviteCode is null
                ? board.Join(room, username, "auto", resumeId, resumeCredential, teamEnrollment: EnrollmentParentId is not null)
                : board.RedeemInvitation(room, username, inviteCode);
            db.EnsureAgentSession(agent.Id, Workspace);
            var attached = new Attachment(board, room, agent, secret);
            Volatile.Write(ref _attachment, attached);
            return Joined(attached);
        }
    }

    // Existing authenticated MCP clients can opt into the identical named
    // execution boundary without a public tunnel or an extra HTTP token.
    internal static UniversalAgentAccess AttachBoard(AgentBoardStore board,StateDatabase db,
        BoardRoom room,string agentId,string credential)
    {
        var agent=board.Authenticate(room,agentId,credential);
        db.EnsureAgentSession(agent.Id,room.Workspace);
        var scope=new UniversalAgentAccess(room.Workspace,"",null,true);
        scope._attachment=new Attachment(board,room,agent,credential);
        return scope;
    }

    private static ToolResult Joined(Attachment a) => ToolResult.Ok(
        $"Joined {a.Room.Name} as {a.Agent.Name} ({a.Agent.Role}).",
        new { room = a.Room, agent = a.Agent, resumeCredential = a.Credential,
            next = "Keep the resume credential private. Call board_sync with includeSnapshot=true. The HTTP key supplies board identity automatically." });

    public bool AllowsForConnection(ToolDefinition tool)
    {
        if (EnrollmentOnly) return tool.Name == "agent_join";
        if (!Collaborative)
            return Allows(tool);

        if (tool.Name is "agent_join" or "agent_history" or "agent_resume" or "agent_policy" or "agent_role" or "candidate_decide" or "candidate_reviews" or "candidate_create" or "candidate_list" or
            "candidate_review" or "candidate_submit" or "candidate_integrate" or "candidate_reconcile" or "git_commit" or "git_checkpoint")
            return true;

        if (tool.Category == "board")
            return tool.Name is "board_sync" or "board_wait" or "board_post" or "board_ack" or
                "board_task" or "board_pin" or "board_invite";

        // Shared checkout: direct Git mutations stay owner-only (named agents commit
        // inside private candidates). run_command is listed so the Director can use
        // it; Check requires the Director's explicit approval for every subagent.
        // create_directory is not journaled, so it stays blocked here - create_file
        // already creates any missing parent folders.
        if (tool.Name == "create_directory" || tool.Category == "git" && !tool.IsReadOnly)
            return false;

        return Allows(tool);
    }

    public JsonObject SchemaFor(ToolDefinition tool)
    {
        var schema = tool.BuildJsonSchema();
        if (EnrollmentOnly && tool.Name == "agent_join")
        {
            schema["properties"]!.AsObject()["enrollmentNonce"] = new JsonObject
            {
                ["type"] = "string", ["description"] = "Generate a private random 32-byte value as 64 hex characters. Save it before joining; retry with the same nonce if the response is lost."
            };
            if (schema["required"] is not JsonArray required) schema["required"] = required = new JsonArray();
            required.Add("enrollmentNonce");
        }
        if (IsMultiWorkspace && !IsWorkspaceIndependent(tool.Name))
            schema["properties"]!.AsObject()["workspace"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Explicit authorized workspace alias or full path; required unless X-RAMCA-Workspace is supplied."
            };
        if (Collaborative && tool.Category == "board")
        {
            foreach (var field in new[] { "roomId", "agentId", "credential" })
            {
                schema["properties"]?.AsObject().Remove(field);
                if (schema["required"] is JsonArray required)
                    for (int i = required.Count - 1; i >= 0; i--)
                        if (required[i]?.GetValue<string>() == field) required.RemoveAt(i);
            }
        }
        return schema;
    }

    public JsonObject BindBoardArguments(ToolDefinition tool, JsonObject args)
    {
        if (!Collaborative || tool.Category != "board") return args;
        var a = Volatile.Read(ref _attachment) ?? throw new UnauthorizedAccessException("Register your username with agent_join first.");
        var bound = (JsonObject)args.DeepClone();
        void Bind(string field, string value)
        {
            if (bound[field] is { } supplied && (supplied is not JsonValue v ||
                !v.TryGetValue<string>(out var text) || text != value))
                throw new UnauthorizedAccessException("Board identity is bound to your authenticated invitation.");
            bound[field] = value;
        }
        Bind("roomId", a.Room.Id);
        Bind("agentId", a.Agent.Id);
        Bind("credential", a.Credential);
        return bound;
    }

    public string OperationKey(string operationId)
    {
        if (!Collaborative) return operationId;
        var agentId = AgentId ?? throw new UnauthorizedAccessException("Register your username first.");
        return "agentop_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(agentId + "\n" + (AgentCandidates.CurrentId??"shared") + "\n" + operationId)));
    }

    public bool SameWorkspace(string? root) => root is not null && string.Equals(
        WorkspaceGuard.NormalizeRoot(root), Workspace,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public ToolResult? Check(ToolDefinition tool, JsonObject args, StateDatabase db, ToolRegistry registry)
    {
        if (!IsActive) return ToolResult.Fail("authorization_required", "Universal connection expired or was revoked.");
        if (EnrollmentOnly) return ToolResult.Fail("authorization_required", "Enrollment keys can only enroll through the public HTTP gateway; use your private agent access key.");
        if (!AllowsForConnection(tool)) return ToolResult.Fail("authorization_required", "This tool is not available in this connection mode.");
        if (Collaborative)
        {
            if (tool.Name == "agent_join") return null;
            var a = Volatile.Read(ref _attachment);
            if (a is null) return ToolResult.Fail("identity_required", "Call agent_join with a unique username before working.");
            // Reattachment rotates the board credential. Every operation, including
            // queued writes, revalidates it before it can touch a file.
            var (actor, policy) = a.Store.AuthenticateWithPolicy(a.Room, a.Agent.Id, a.Credential);
            var group = AgentBoardStore.Capability(tool, args);
            if (group is not null && policy.Denied.Contains(group))
                return ToolResult.Fail("policy_denied", "Owner or Director restricted capability: " + group);

            // Reviewers are read-only even if the Director approved shell.
            if (actor.Role == "reviewer" && tool.Name == "run_command")
                return ToolResult.Fail("authorization_required", "Reviewer role is read-only; ask QA or a worker to run commands.");

            // Shell is Director-only by default. A worker or QA agent must be
            // approved for this capability by the Director before it can run.
            if (group == "shell" && actor.Role != "coordinator" && !policy.ShellGranted)
                return ToolResult.Fail("director_approval_required", "Only the Director can approve shell commands for this agent.");

            if (AgentCandidates.CheckCurrent(tool) is { } candidateDenied) return candidateDenied;
            if (tool.Name is "git_commit" or "git_checkpoint" && !CanUseCandidate(ExecutionWorkspace))
                return ToolResult.Fail("candidate_required","Direct shared Git mutations are owner-only. Commit in a private candidate.");
            if (actor.Role is "reviewer" or "qa" && !tool.IsReadOnly && (tool.Category is "editing" or "git" || tool.Name.StartsWith("candidate_",StringComparison.Ordinal)&&tool.Name!="candidate_decide"))
                return ToolResult.Fail("authorization_required","Reviewer role cannot edit source.");
            if (tool.Name is "replace_range" or "delete_file" or "rename_file" ||
                tool.Name == "create_file" && args.OptionalBool("overwrite", false))
            {
                if (string.IsNullOrWhiteSpace(args.OptionalString("expectedSha256")))
                    return ToolResult.Fail("expected_version_required", "Read the file and supply its exact expectedSha256.");
            }
            if (tool.Name is "revert_edit" or "revert_rename")
            {
                foreach (var field in tool.Name == "revert_edit" ? new[] { "editId" } : new[] { "sourceEditId", "destinationEditId" })
                    if (db.GetEdit(args.RequireString(field)) is not { } edit ||
                        edit.SessionId != a.Agent.Id || !MatchesExecutionWorkspace(edit.Workspace))
                        return ToolResult.Fail("not_found", "Only your own recorded edits may be undone.");
            }
            if (tool.Name == "compiler_diagnostics" && !string.Equals(args.OptionalString("mode","build"),"roslyn",StringComparison.OrdinalIgnoreCase))
                return ToolResult.Fail("authorization_required", "Use Roslyn mode or a dedicated build/test tool.");
        }

        // Every nested invocation is checked again, including dynamically bound workflow arguments.
        if (tool.Name is "job_start" or "execute_once" or "tool_read")
        {
            if (args["tool"] is not JsonValue value || !value.TryGetValue<string>(out var name) ||
                registry.Find(name) is not { } target || !AllowsForConnection(target) || target.Name is "agent_join" or "board_invite")
                return ToolResult.Fail("authorization_required", "The requested nested tool is not available through this connection.");
        }
        if (tool.Name is "job_status" or "job_events" or "job_result_slice" or "job_cancel")
        {
            if (db.GetJob(args.RequireString("jobId"), includeResult: false) is not { } job ||
                !MatchesExecutionWorkspace(job.Workspace) || Collaborative && job.SessionId != AgentId)
                return ToolResult.Fail("not_found", "No job in the authorized workspace matches this ID.");
        }
        if (tool.Name is "workflow_status" or "workflow_cancel")
        {
            if (db.GetWorkflow(args.RequireString("workflowId")) is not { } workflow ||
                !MatchesExecutionWorkspace(workflow.Workspace) || Collaborative && workflow.SessionId != AgentId)
                return ToolResult.Fail("not_found", "No workflow in the authorized workspace matches this ID.");
        }
        if (tool.Name == "operation_status")
        {
            if (db.GetOperation(OperationKey(args.RequireString("operationId"))) is not { } operation ||
                !MatchesExecutionWorkspace(operation.Workspace) || Collaborative && operation.SessionId != AgentId)
                return ToolResult.Fail("not_found", "No operation in the authorized workspace matches this ID.");
        }
        if (tool.Name == "read_log")
        {
            var id = args.RequireString("execId");
            if (Collaborative)
            {
                if (db.GetLogMeta(id)?.SessionId != AgentId)
                    return ToolResult.Fail("not_found", "Only your own execution logs are available.");
            }
            else
                lock (_gate)
                    if (!_logs.Contains(id))
                        return ToolResult.Fail("not_found", "Only execution logs produced by this connection are available.");
        }
        // The legacy unqualified edit list is shared across workspaces. Exact edit
        // inspection is already validated against the selected root by EditingTools.
        if (!Collaborative && tool.Name == "inspect_diff" && string.IsNullOrWhiteSpace(args.OptionalString("editId")))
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
