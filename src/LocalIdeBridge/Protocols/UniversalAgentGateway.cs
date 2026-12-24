using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Protocols;

public sealed record UniversalConnection(string Instructions, UniversalAgentAccess Access);
public sealed record PublicInvitationInfo(string Id, string Workspace, bool Collaborative, string RoomName,
    string? Username, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, DateTimeOffset? LastRequestUtc, IReadOnlyList<string> AuthorizedWorkspaces, int EnrollmentCapacity, int EnrolledCount, string? EnrollmentParentId);

/// <summary>On-demand HTTP-only listener. The public tunnel never forwards to
/// the normal MCP/HTTP listener, and never accepts the permanent RAMCA key.</summary>
public sealed class UniversalAgentGateway : IAsyncDisposable
{
    private readonly AppConfig _config;
    private readonly WorkspaceGuard _guard;
    private readonly StateDatabase _db;
    private readonly ToolRegistry _registry;
    private readonly PortablePaths _paths;
    private readonly UniversalQuickTunnel _tunnel;
    private readonly AgentCandidates _candidates;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _gate = new();
    private readonly List<UniversalAgentAccess> _sessions = [];
    private CancellationTokenSource _sharing = new();
    private WebApplication? _app;
    private string? _localUrl, _publicUrl;
    private bool _closed;
    private bool _publicEnabled;
    private readonly SemaphoreSlim _accessChange = new(1, 1);

    public UniversalAgentGateway(PortablePaths paths, AppConfig config, WorkspaceGuard guard,
        StateDatabase db, ToolRegistry registry, ChildProcessSupervisor supervisor, AgentCandidates candidates)
    {
        _paths = paths;
        _config = config;
        _publicEnabled = config.Integrations.PublicInvitationsEnabled;
        _guard = guard;
        _db = db;
        _registry = registry;
        _candidates = candidates;
        _tunnel = new UniversalQuickTunnel(paths, supervisor);
        _tunnel.UnexpectedExit += RevokeSessions;
    }

    public bool PublicEnabled { get { lock (_gate) return _publicEnabled; } }

    public PublicInvitationInfo[] ListActiveInvitations()
    {
        lock (_gate) return _sessions.Where(s=>s.IsActive).Select(s=>new PublicInvitationInfo(s.Id,s.Workspace,s.Collaborative,s.RoomName,s.Username,s.CreatedUtc,s.ExpiresUtc,s.LastRequestUtc,s.AuthorizedWorkspaces,s.EnrollmentCapacity,s.EnrolledCount,s.EnrollmentParentId)).ToArray();
    }

    public bool RevokeInvitation(string id)
    {
        UniversalAgentAccess? session;
        lock (_gate)
        {
            session=_sessions.FirstOrDefault(s=>s.Id==id);
            if(session is null)return false;
            _sessions.Remove(session);
        }
        session.Revoke();
        return true;
    }

    // This is an owner-local control; it is never advertised as an agent tool.
    public async Task SetPublicEnabledAsync(bool enabled)
    {
        await _accessChange.WaitAsync();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed,this);
                if(!enabled)_publicEnabled=false;
            }
            if(!enabled)
            {
                // Reject new authentication immediately, even if disk save fails.
                try { await StopSharingAsync(); }
                finally { _config.SaveSupervisorPublicAccess(_paths,false); }
            }
            else
            {
                _config.SaveSupervisorPublicAccess(_paths,true);
                lock(_gate){ObjectDisposedException.ThrowIf(_closed,this);_publicEnabled=true;}
            }
        }
        finally { _accessChange.Release(); }
    }

    private void RequirePublicEnabled()
    {
        if(!_publicEnabled || _sharing.IsCancellationRequested)
            throw new InvalidOperationException("Public invitations are disabled or stopping. Enable public access in RAMCA first.");
    }

    public int ActiveSessionCount
    {
        get { lock (_gate) return _sessions.Count(s => s.IsActive); }
    }

    public async Task<UniversalConnection> ShareAsync(string workspace, CancellationToken ct = default, bool collaborative = false,string roomName="Engineering", Action<string>? progress = null, IReadOnlyCollection<string>? authorizedWorkspaces = null, int teamSeats = 0)
    {
        var root = _guard.ResolveTrustedWorkspace(workspace);
        var authorizedRoots = ResolveScope(root, collaborative, authorizedWorkspaces);
        CancellationToken sharingToken;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            RequirePublicEnabled();
            sharingToken = _sharing.Token;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, sharingToken);
        var token = linked.Token;
        await _lifecycle.WaitAsync(token);
        UniversalAgentAccess? issued = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!_tunnel.IsRunning && _publicUrl is not null)
            {
                RevokeSessions();
                _publicUrl = null;
            }

            var local = await StartLocalAsync(token);
            async Task<UniversalConnection> PublishAsync(string endpoint, TimeSpan verifyTimeout)
            {
                _publicUrl = endpoint;
                var (access, key) = Issue(root, collaborative, roomName, authorizedRoots, teamSeats);
                issued = access;
                try
                {
                    await VerifyPublicEndpointAsync(endpoint, access, key, verifyTimeout, progress, token);
                    token.ThrowIfCancellationRequested();
                    if (!_tunnel.IsRunning || !access.IsActive)
                        throw new IOException("Public tunnel ended during verification.");
                    return new UniversalConnection(ConnectionInstructions.BuildUniversalInstructions(endpoint, root, key, access.ExpiresUtc, collaborative, access.AuthorizedWorkspaces, access.EnrollmentCapacity)+(collaborative?"\nBoard room: "+access.RoomName+" (bound by the server).":""), access);
                }
                catch
                {
                    access.Revoke();
                    issued = null;
                    throw;
                }
            }

            Exception? quickFailure = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var endpoint = await _tunnel.StartAsync(local, token, preferHttp2: attempt > 0);
                    // Cloudflare can take up to about 15 minutes to publish a new
                    // Quick Tunnel hostname in DNS. Keep this tunnel alive and wait
                    // for it. A restart creates a new hostname and the wait starts over.
                    return await PublishAsync(endpoint, TimeSpan.FromMinutes(15));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException && !token.IsCancellationRequested)
                {
                    quickFailure ??= ex;
                    // Never disrupt an existing agent to recover a new copy.
                    if (ActiveSessionCount != 0) throw;
                    _publicUrl = null;
                    // Retry only when the tunnel process itself failed or exited.
                    // A hostname that is still waiting for DNS is not restarted.
                    bool exited = !_tunnel.IsRunning;
                    _tunnel.Stop();
                    if (attempt == 0 && exited)
                    {
                        await Task.Delay(250, token);
                        continue;
                    }
                    throw;
                }
            }
            throw new IOException("Could not publish the public HTTPS endpoint. Cloudflare Quick Tunnel failed: " + quickFailure?.Message);
        }
        catch
        {
            issued?.Revoke();
            // Do not leave a newly started, unusable public endpoint open. Existing
            // successfully shared sessions are unaffected by another copy failure.
            if (ActiveSessionCount == 0)
            {
                _tunnel.Stop();
                _publicUrl = null;
                await StopLocalAsync();
            }
            throw;
        }
        finally { _lifecycle.Release(); }
    }

    // Local code only, not an HTTP endpoint. Also allows deterministic testing
    // without a third-party tunnel or exposing a real workspace to the internet.
    public (UniversalAgentAccess Access, string Key) Issue(string workspace, bool collaborative = false,string roomName="Engineering", IReadOnlyCollection<string>? authorizedWorkspaces = null, int teamSeats = 0)
    {
        var root = _guard.ResolveTrustedWorkspace(workspace);
        var authorizedRoots = ResolveScope(root, collaborative, authorizedWorkspaces);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            RequirePublicEnabled();
            _sessions.RemoveAll(s => !s.IsActive);
            if (_sessions.Count >= 16)
                throw new InvalidOperationException("16 universal sessions are already active; press V to revoke them.");
            var issued = UniversalAgentAccess.Create(root, TimeSpan.FromHours(12),collaborative,roomName,authorizedRoots,teamSeats);
            _sessions.Add(issued.Access);
            return issued;
        }
    }

    private string[] ResolveScope(string primary, bool collaborative, IReadOnlyCollection<string>? selected)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        // Snapshot the owner's selection, never dynamically include later additions.
        var roots = (selected ?? [primary]).Select(_guard.ResolveTrustedWorkspace).Distinct(comparer).ToArray();
        if (!roots.Contains(primary, comparer) || collaborative && roots.Length != 1)
            throw new ArgumentException("The selected scope must include its primary workspace; team invitations authorize exactly one workspace.");
        return roots;
    }

    private UniversalAgentAccess? Authenticate(HttpRequest request)
    {
        var key = request.Headers.Authorization.Count == 1 &&
            AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header) &&
            header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? header.Parameter :
            request.Headers["X-LocalIdeBridge-Key"].Count == 1 ? request.Headers["X-LocalIdeBridge-Key"].ToString() : null;
        if (key is not { Length: 68 }) return null;
        lock (_gate) return _publicEnabled ? _sessions.FirstOrDefault(s => s.Verify(key)) : null;
    }

    public async Task<string> StartLocalAsync(CancellationToken ct)
    {
        if (_app is not null) return _localUrl!;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "LocalIdeBridge",
            ContentRootPath = _paths.RootDir
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = _config.Security.MaxRequestBodyBytes;
            k.Limits.MaxConcurrentConnections = 64;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
            k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
            k.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http1);
        });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            // This is a server-to-server API, not a cross-origin web API.
            if (context.Request.Headers.ContainsKey("Origin"))
            {
                await Error("forbidden_origin", "Browser-origin requests are not supported.", 403).ExecuteAsync(context);
                return;
            }
            if (context.Request.Path == "/health" && HttpMethods.IsGet(context.Request.Method))
            {
                await next(context);
                return;
            }
            var session = Authenticate(context.Request);
            if (session is null)
            {
                await Error("unauthorized", "A valid temporary RAMCA session key is required.", 401).ExecuteAsync(context);
                return;
            }
            if (!session.Admit(_config.Security.RequestsPerMinute))
            {
                context.Response.Headers.RetryAfter = "60";
                await Error("request_rate_limited", "Session request limit exceeded.", 429).ExecuteAsync(context);
                return;
            }
            using var scope = session.Enter();
            await next(context);
        });

        app.MapGet("/health", () => Results.Json(new { ok = true }));
        app.MapGet("/api/v1/info", () =>
        {
            var session = UniversalAgentAccess.Current!;
            return Results.Json(new { ok = true, sessionId = session.Id, workspace = session.Workspace, authorizedWorkspaces = session.AuthorizedWorkspaces,
                requiresExplicitWorkspace = session.IsMultiWorkspace, enrollmentOnly = session.EnrollmentOnly,
                enrollmentCapacity = session.EnrollmentCapacity, enrolledCount = session.EnrolledCount,
                expiresUtc = session.ExpiresUtc, transport = "http-json", collaborative = session.Collaborative, agentId = session.AgentId, username = session.Username, roomId = session.RoomId }, AppConfig.JsonOptions);
        });
        app.MapGet("/api/v1/tools", (HttpContext context) =>
        {
            var session = UniversalAgentAccess.Current!;
            var full = context.Request.Query["profile"] == "full";
            var allowed = _registry.All.Where(session.AllowsForConnection).ToArray();
            var tools = allowed.Where(t => full || DiscoveryTools.IsCompactTool(t.Name) ||
                session.Collaborative && (t.Category == "board" || t.Name.StartsWith("agent_", StringComparison.Ordinal) || t.Name.StartsWith("candidate_", StringComparison.Ordinal)))
                .Select(t => new
            {
                name = t.Name, category = t.Category, description = t.Description,
                readOnly = t.IsReadOnly, idempotent = t.IsIdempotent, sideEffects = t.SideEffects,
                inputSchema = session.SchemaFor(t)
            }).ToArray();
            return Results.Json(new { ok = true, profile = full ? "full" : "compact", count = tools.Length, total = allowed.Length, tools }, AppConfig.JsonOptions);
        });
        // Single-file portable Python client for invitation bootstrap.
        app.MapGet("/api/v1/client/ramca.py", (HttpContext context) =>
        {
            context.Response.Headers["X-RAMCA-Client-Sha256"] = PortableClientScript.Sha256;
            return Results.Text(PortableClientScript.Text, "text/x-python; charset=utf-8");
        });
        app.MapGet("/openapi.json", () =>
        {
            var document = HttpApiEndpoints.BuildOpenApiDocument(_publicUrl ?? _localUrl!, _registry);
            var session = UniversalAgentAccess.Current!;
            var allowed = _registry.All.Where(session.AllowsForConnection)
                .Select(t => "/api/v1/tools/" + t.Name + "/invoke")
                .Append("/health").Append("/api/v1/info").Append("/api/v1/tools")
                .Append("/api/v1/client/ramca.py").ToHashSet(StringComparer.Ordinal);
            var routes = document["paths"]!.AsObject();
            foreach (var name in routes.Select(x => x.Key).Where(x => !allowed.Contains(x)).ToArray())
                routes.Remove(name);
            foreach (var tool in _registry.All.Where(session.AllowsForConnection))
                routes["/api/v1/tools/" + tool.Name + "/invoke"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"] = session.SchemaFor(tool);
            return Results.Text(document.ToJsonString(AppConfig.JsonOptions), "application/json; charset=utf-8");
        });
        app.MapPost("/api/v1/tools/{toolName}/invoke", async (string toolName, HttpContext context) =>
        {
            var session = UniversalAgentAccess.Current!;
            JsonObject args;
            try
            {
                if (ArtifactTransport.IsRawUpload(toolName, context.Request))
                {
                    if (context.Request.Headers.ContainsKey("X-RAMCA-Operation-Id"))
                        return Error("invalid_arguments", "Raw chunks are retry-safe; do not wrap them in operation IDs.", 400);
                    var (body, error) = await ArtifactTransport.ReadChunkAsync(context.Request, context.RequestAborted);
                    if (error is not null) return Error("invalid_arguments", error, 400);
                    args = body;
                }
                else
                {
                    var node = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                    if (node is not JsonObject obj) return Error("malformed_json", "Request body must be a JSON object.", 400);
                    args = obj;
                    if (args.Count == 1 && args["arguments"] is JsonObject inner && toolName != "job_start")
                        args = (JsonObject)inner.DeepClone();
                }
            }
            catch (JsonException) { return Error("malformed_json", "Request body must be valid JSON.", 400); }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) when (ex.StatusCode == 413)
            { return Error("payload_too_large", "Request body exceeds the configured cap.", 413); }

            if (session.EnrollmentOnly)
            {
                if (!toolName.Equals("agent_join", StringComparison.OrdinalIgnoreCase))
                    return Error("enrollment_only", "Join with a private enrollment nonce first, then use the returned accessKey for engineering calls.", 403);
                if (context.Request.Headers.ContainsKey("X-RAMCA-Candidate") || context.Request.Headers.ContainsKey("X-RAMCA-Operation-Id"))
                    return Error("invalid_arguments", "Enroll directly; do not wrap an enrollment request in a candidate or operation ID.", 400);
                if (context.Request.Headers.TryGetValue("X-RAMCA-Workspace", out var enrollmentHeader))
                {
                    if (enrollmentHeader.Count != 1 || !MatchesEnrollmentWorkspace(session, enrollmentHeader.ToString()))
                        return Error("workspace_conflict", "This team enrollment is bound to its project.", 403);
                }
                var enrolled = await EnrollAsync(session, args, context.RequestAborted);
                return Results.Json(enrolled, AppConfig.JsonOptions, statusCode: enrolled.Success ? 200 :
                    enrolled.ErrorCode is "invalid_arguments" or "invalid_username" ? 400 : 403);
            }

            IDisposable? candidateScope=null;
            var candidateHeader=context.Request.Headers["X-RAMCA-Candidate"].FirstOrDefault();
            if(candidateHeader is not null)
            {
                if(!session.Collaborative || session.AgentId is null)
                    return Error("authorization_required","Join a collaborative identity before selecting a candidate.",403);
                try
                {
                    session.VerifyAttachment();
                    candidateScope=_candidates.EnterOwned(candidateHeader,session);
                }
                catch(Exception ex) when(ex is UnauthorizedAccessException or WorkspaceViolationException or KeyNotFoundException or ArgumentException or InvalidOperationException or IOException)
                {return Error("candidate_unavailable","Candidate is not available to this identity. Check candidate_list.",403);}
            }
            using var selectedCandidate=candidateScope;
            var definition = _registry.Find(toolName);
            if (definition is null)
                return Error("unknown_tool", "Unknown tool; use tool_discover.", 404);
            if (!session.AllowsForConnection(definition))
                return Error("authorization_required", "This tool is not available in this connection mode.", 403);

            var header = context.Request.Headers["X-RAMCA-Workspace"];
            if (header.Count > 1)
                return Error("invalid_arguments", "Supply one workspace header.", 400);
            string? requested = null;
            if (args.TryGetPropertyValue("workspace", out var workspaceNode))
            {
                if (workspaceNode is not JsonValue value || !value.TryGetValue<string>(out requested) || string.IsNullOrWhiteSpace(requested))
                    return Error("invalid_arguments", "workspace must be a nonempty trusted alias or path.", 400);
            }
            if (session.IsMultiWorkspace && requested is null && header.Count == 0 &&
                !UniversalAgentAccess.IsWorkspaceIndependent(definition.Name))
                return Error("workspace_required", "Pass an authorized workspace on every project or receipt call. Use workspace_list.", 400);

            string root;
            try
            {
                var bodyRoot = requested is null ? null : _guard.ResolveTrustedWorkspace(requested);
                var headerRoot = header.Count == 0 ? null : _guard.ResolveTrustedWorkspace(header.ToString());
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (bodyRoot is not null && headerRoot is not null && !string.Equals(bodyRoot, headerRoot, comparison))
                    return Error("workspace_conflict", "Workspace argument and transport metadata disagree. Nothing executed.", 403);
                root = bodyRoot ?? headerRoot ?? session.ExecutionWorkspace;
                if (session.Collaborative ? !session.MatchesExecutionWorkspace(root) : !session.AllowsWorkspace(root))
                    return Error("workspace_conflict", "Workspace is not authorized by this invitation.", 403);
                // Recheck the trust list even when the primary was implicit.
                root = _guard.ResolveTrustedWorkspace(root);
            }
            catch (WorkspaceViolationException)
            { return Error("workspace_conflict", "Workspace is not authorized by this invitation.", 403); }

            using var executionScope = session.EnterExecutionWorkspace(root);
            var result = await _registry.InvokeClientAsync(toolName, args, root,
                context.Request.Headers["X-RAMCA-Operation-Id"].FirstOrDefault(), context.RequestAborted);
            if (ArtifactTransport.RawDownload(toolName, context, result) is { } raw) return raw;
            object payload=result;
            if(context.Request.Headers["X-RAMCA-Notifications"]=="1" && session.Collaborative &&
                toolName is not ("agent_join" or "agent_resume" or "board_sync" or "board_ack" or "board_wait"))
            {
                // Notification failures must never obscure an already completed operation.
                try
                {
                    if(session.Notification() is {} notification)
                    {
                        var envelope=System.Text.Json.JsonSerializer.SerializeToNode(result,AppConfig.JsonOptions)!.AsObject();
                        envelope["notification"]=System.Text.Json.JsonSerializer.SerializeToNode(notification,AppConfig.JsonOptions);
                        payload=envelope;
                    }
                }
                catch(Exception) { }
            }
            return Results.Json(payload, AppConfig.JsonOptions, statusCode: result.Success ? 200 :
                result.ErrorCode is "authorization_required" or "workspace_conflict" or "workspace_violation" or "policy_denied" ? 403 :
                result.ErrorCode is "unknown_tool" or "not_found" ? 404 : 422);
        });
        try
        {
            await app.StartAsync(ct);
            _localUrl = app.Urls.Single();
            _app = app;
            return _localUrl;
        }
        catch { await app.DisposeAsync(); throw; }
    }

    private bool MatchesEnrollmentWorkspace(UniversalAgentAccess parent, string requested)
    {
        try { return parent.SameWorkspace(_guard.ResolveTrustedWorkspace(requested)); }
        catch (WorkspaceViolationException) { return false; }
    }

    // Public team key is enrollment-only. Each distinct identity receives an
    // independent bearer key; a secret nonce makes lost-response retries safe.
    private async Task<ToolResult> EnrollAsync(UniversalAgentAccess parent, JsonObject request, CancellationToken ct)
    {
        string username, nonce, fingerprint, nonceHash;
        JsonObject args;
        try
        {
            args = (JsonObject)request.DeepClone();
            if (args.TryGetPropertyValue("workspace", out var ws))
            {
                if (ws is not JsonValue w || !w.TryGetValue<string>(out var value) || !MatchesEnrollmentWorkspace(parent, value))
                    return ToolResult.Fail("workspace_conflict", "This team enrollment is bound to its project.");
                args.Remove("workspace");
            }
            username = args.RequireRawString("username").Trim();
            nonce = args.RequireRawString("enrollmentNonce").ToLowerInvariant();
            if (nonce.Length != 64 || !nonce.All(char.IsAsciiHexDigit))
                return ToolResult.Fail("invalid_arguments", "Generate and save a private 32-byte random enrollment nonce (64 hex characters).");
            args.Remove("enrollmentNonce");
            if (args.Any(p => p.Key is not ("username" or "agentId" or "resumeCredential" or "inviteCode")))
                return ToolResult.Fail("invalid_arguments", "Unexpected enrollment argument; use the live agent_join schema.");
            args["username"] = username;
            // Keep only hashes, never the source enrollment nonce or resume credential.
            static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
            fingerprint = Hash(JsonSerializer.Serialize(new[]{username,args.OptionalString("agentId"),args.OptionalString("resumeCredential"),args.OptionalString("inviteCode")}));
            nonceHash = Hash(nonce);
        }
        catch (ArgumentException ex) { return ToolResult.Fail("invalid_arguments", ex.Message); }

        await parent.EnrollmentGate.WaitAsync(ct);
        UniversalAgentAccess? child = null;
        bool recorded = false;
        try
        {
            if (!parent.IsActive || !MatchesEnrollmentWorkspace(parent,parent.Workspace))
                return ToolResult.Fail("authorization_required", "Team invitation expired, revoked or its workspace is no longer trusted.");
            string key = parent.EnrollmentKey(nonce);
            if (parent.FindEnrollment(nonceHash) is { } existing)
            {
                if (existing.Fingerprint != fingerprint)
                    return ToolResult.Fail("enrollment_conflict", "This nonce is bound to a different enrollment request.");
                if (!existing.Child.IsActive)
                    return ToolResult.Fail("enrollment_revoked", "This agent connection was revoked. Resume with its private credential and a new nonce, or ask the owner.");
                // Re-read the same attached identity without replaying a board resume.
                using var replayScope = existing.Child.Enter();
                var replay = await _registry.InvokeClientAsync("agent_join", new JsonObject { ["username"] = existing.Child.Username },
                    parent.Workspace, null, ct);
                return WithAgentKey(replay, key);
            }

            var resumeId = args.OptionalString("agentId");
            if (parent.EnrolledCount >= parent.EnrollmentCapacity && (resumeId is null || !parent.HasEnrolled(resumeId)))
                return ToolResult.Fail("team_full", "All team seats are claimed. Ask the owner for a new invitation; existing members may resume using their private resume credential.");
            lock (_gate)
            {
                RequirePublicEnabled();
                _sessions.RemoveAll(s => !s.IsActive);
                // A credential rotation may temporarily use an extra slot: it
                // replaces an active identity rather than consuming another seat.
                bool replacing = resumeId is not null && _sessions.Any(s => s.AgentId == resumeId && s.SameWorkspace(parent.Workspace) && s.IsActive);
                if (_sessions.Count >= 16 && !replacing) return ToolResult.Fail("invitation_capacity", "Too many active public credentials. Ask the owner to revoke unused invitations.");
                child = parent.CreateEnrolledAccess(key);
                _sessions.Add(child);
            }
            using var childScope = child.Enter();
            var joined = await _registry.InvokeClientAsync("agent_join", args, parent.Workspace, null, ct);
            if (!joined.Success) return joined;
            parent.RecordEnrollment(nonceHash, fingerprint, child);
            // Authenticated identity rotation supersedes prior HTTP attachments,
            // including ones issued by a different team invitation.
            lock (_gate)
            {
                foreach (var old in _sessions.Where(s => s != child && s.AgentId == child.AgentId))
                    old.Revoke();
                _sessions.RemoveAll(s => !s.IsActive);
            }
            recorded = true;
            return WithAgentKey(joined, key);
        }
        catch (UnauthorizedAccessException ex) { return ToolResult.Fail("authorization_required", ex.Message); }
        catch (InvalidOperationException ex) { return ToolResult.Fail("enrollment_unavailable", ex.Message); }
        finally
        {
            if (child is not null && !recorded)
            {
                child.Revoke();
                lock (_gate) _sessions.Remove(child);
            }
            parent.EnrollmentGate.Release();
        }
    }

    private static ToolResult WithAgentKey(ToolResult joined, string key)
    {
        if (!joined.Success) return joined;
        var data = JsonSerializer.SerializeToNode(joined.Data, AppConfig.JsonOptions)!.AsObject();
        data["accessKey"] = key;
        data["next"] = "Use accessKey as Authorization: Bearer for every subsequent request. Save agent.id, resumeCredential and your enrollmentNonce privately. The team key is enrollment-only. Call agent_resume.";
        return joined with { Data = data };
    }

    private static IResult Error(string code, string message, int status) =>
        Results.Json(new { success = false, errorCode = code, errorMessage = message }, statusCode: status);

    private static async Task VerifyPublicEndpointAsync(string endpoint, UniversalAgentAccess access, string key, TimeSpan verifyTimeout, Action<string>? progress, CancellationToken ct)
    {
        // ParseEndpoint only returns a validated provider HTTPS hostname.
        // Never follow redirects with a credential, even if a tunnel is misconfigured.
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(verifyTimeout);
        var host = new Uri(endpoint).Host;
        string lastStatus = "hostname not yet in DNS";
        bool? lastDnsReady = null;
        while (!deadline.IsCancellationRequested)
        {
            if (!access.IsActive) throw new IOException("Public tunnel connection ended before verification.");
            bool dnsReady;
            try
            {
                await System.Net.Dns.GetHostAddressesAsync(host, deadline.Token);
                dnsReady = true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                // A new Quick Tunnel hostname can stay NXDOMAIN for several minutes
                // while Cloudflare publishes it. Wait for the record instead of failing.
                dnsReady = false;
                lastStatus = "Cloudflare has not published the public hostname in DNS yet";
    
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            if (lastDnsReady != dnsReady)
            {
                lastDnsReady = dnsReady;
                try
                {
                    progress?.Invoke(dnsReady
                        ? "Public address is in DNS. Checking the secure connection…"
                        : "Cloudflare is publishing the public address. This can take about 10 minutes. Keep RAMCA open.");
                }
                catch (Exception) { }
            }
            if (!dnsReady)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(2), deadline.Token); } catch (OperationCanceledException) { break; }
                continue;
            }
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                attempt.CancelAfter(TimeSpan.FromSeconds(5));
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/api/v1/info");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await client.SendAsync(request, attempt.Token);
                lastStatus = "HTTP " + (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(attempt.Token));
                    if (json.RootElement.TryGetProperty("sessionId", out var id) && id.GetString() == access.Id)
                        return;
                }
            }
            catch (HttpRequestException) { }
            catch (JsonException) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { }
            try { await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token); } catch (OperationCanceledException) { break; }
        }
        ct.ThrowIfCancellationRequested();
        throw new IOException($"Cloudflare did not publish a working public link in time ({lastStatus}). Check network access and try again.");
    }

    public void RevokeAgentSessions(string agentId)
    {
        UniversalAgentAccess[] revoked;
        lock(_gate)
        {
            revoked=_sessions.Where(s=>s.AgentId==agentId).ToArray();
            _sessions.RemoveAll(s=>s.AgentId==agentId);
        }
        foreach(var session in revoked)session.Revoke();
    }

    private void RevokeSessions()
    {
        UniversalAgentAccess[] sessions;
        lock (_gate) { sessions = _sessions.ToArray(); _sessions.Clear(); }
        foreach (var session in sessions) session.Revoke();
    }

    private async Task StopLocalAsync()
    {
        var app = _app;
        _app = null;
        _localUrl = null;
        if (app is null) return;
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(stop.Token);
        }
        catch (OperationCanceledException) { }
        finally { await app.DisposeAsync(); }
    }

    public async Task StopSharingAsync()
    {
        CancellationTokenSource current;
        lock (_gate) current = _sharing;
        current.Cancel();
        RevokeSessions();
        await _lifecycle.WaitAsync();
        try
        {
            RevokeSessions();
            _tunnel.Stop();
            _publicUrl = null;
            await StopLocalAsync();
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_sharing, current) && !_closed) _sharing = new();
            }
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) { if (_closed) return; _closed = true; }
        await StopSharingAsync();
        _tunnel.Dispose();
    }
}
