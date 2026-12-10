using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Tools;
using LocalIdeBridge.Workflows;

namespace LocalIdeBridge.Core;

/// <summary>
/// Owns the host, tool registry, network listener, and process supervisor.
/// Shutdown stops remote access first, then cancels jobs and releases local resources.
/// </summary>
public sealed class WorkbenchHost : IAsyncDisposable
{
    public PortablePaths Paths { get; }
    public AppConfig Config { get; }
    public CredentialStore Credentials { get; }
    public RedactingLogger Logger { get; }
    public StateDatabase Database { get; }
    public AgentBoardStore Board { get; }
    public LogStore Logs { get; }
    public WorkspaceGuard Guard { get; }
    public WorkspaceApprovals WorkspaceApprovals { get; }
    public ChildProcessSupervisor ProcessSupervisor { get; }
    public ProcessRunner Runner { get; }
    public TunnelManager Tunnel { get; }
    public UniversalAgentGateway Universal { get; }
    public AgentCandidates Candidates { get; }
    public SearchAndIntelTools CodeIntel { get; }
    public ToolRegistry Registry { get; }
    public JobManager Jobs { get; }
    public WorkflowEngine Workflows { get; }
    public ConnectionInstructions Instructions { get; }
    public McpServer Mcp { get; }
    public int RecoveredInterruptedItems { get; }
    public bool CreatedNewCredential { get; }
    public string BoundLocalUrl { get; private set; } = "";

    private WebApplication? _webApp;
    private X509Certificate2? _tlsCert;
    private int _disposed;
    // An OS-managed exclusive file lease prevents concurrent hosts from modifying one portable state DB.
    private readonly FileStream _instanceLock;

    public static FileStream AcquirePortableLease(PortablePaths paths)
    {
        paths.EnsureDirectories();
        try{return new FileStream(Path.Combine(paths.DataDir,"host.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException ex){throw new InvalidOperationException("RAMCA is already running against this portable folder. Close that instance before changing offline settings.",ex);}
    }

    public WorkbenchHost(PortablePaths paths, AppConfig? explicitConfig = null)
    {
        Paths=paths;
        _instanceLock=AcquirePortableLease(paths);

        try
        {
            Paths.CleanTempDirectory();

            Config = explicitConfig ?? AppConfig.Load(Paths);
            Config.Normalize();

            Credentials = new CredentialStore(Paths);
            CreatedNewCredential = Credentials.EnsureInitialized();

            Logger = new RedactingLogger(Paths, Credentials, Config.Retention, Config.Resources.TuiEventBufferSize);
            Logger.PruneExpiredLogs();

            Guard = new WorkspaceGuard(Paths, Config);
            WorkspaceApprovals = new WorkspaceApprovals(Guard);
            Database = new StateDatabase(Paths, Credentials, Config.Retention);
            RecoveredInterruptedItems = Database.Initialize(Guard.ActiveWorkspace ?? "", deferPruning: true);
            Board = new AgentBoardStore(Paths, Credentials);
            Board.Initialize();
            // Crash recovery is resolved before any command or network tool is exposed.
            // Unknown third-party changes intentionally block startup instead of being overwritten.
            EditingTools.RecoverPendingPatchTransactions(Paths, Guard, Database);
            // Only prune obsolete session snapshots after every incomplete edit has recovered.
            Database.PruneOldSessions();
            if (RecoveredInterruptedItems > 0)
            {
                Logger.Warn("recovery", $"Recovered {RecoveredInterruptedItems} interrupted item(s) from prior run without replaying non-idempotent commands.");
            }

            Logs = new LogStore(Paths, Database, Credentials, Config.Retention);
            ProcessSupervisor = new ChildProcessSupervisor(Config.Resources.ChildProcessMemoryLimitMb);
            Runner = new ProcessRunner(Paths, Config, Guard, Database, Logs, ProcessSupervisor, Logger);
            Tunnel = new TunnelManager(Paths, Config, ProcessSupervisor, Logger);
            CodeIntel = new SearchAndIntelTools(Config, Guard, Runner);

            Registry = new ToolRegistry(Guard, Database, Logger, Credentials);
            Jobs = new JobManager(Config, Guard, Database, Registry, Logger);
            Workflows = new WorkflowEngine(Config, Guard, Database, Registry, Logger);

            // Register all authoritative tools once for MCP, HTTPS API, CLI, and Workflows.
            Registry.RegisterRange(WorkspaceTools.Create(Paths, Config, Guard, Database, Runner, Registry));
            Registry.RegisterRange(CodeIntel.CreateTools());
            Registry.RegisterRange(EditingTools.Create(Paths, Config, Guard, Database, CodeIntel.InvalidateFile));
            Registry.RegisterRange(EditingTools.ArtifactTools(Paths, Guard, Database, CodeIntel.InvalidateFile));
            Registry.RegisterRange(EditingTools.TransferTools(Paths, Guard, Database, CodeIntel.InvalidateFile));
            Registry.RegisterRange(EditingTools.CloudArtifactTools(Paths, Guard, Database, CodeIntel.InvalidateFile));
            Registry.RegisterRange(ContextReadTools.Create(Guard, Config));
            Registry.RegisterRange(ProjectContextTools.Create(Guard, Registry, Database));
            Registry.RegisterRange(BuildGitCommandTools.Create(Paths, Config, Guard, Database, Logs, Runner, ProcessSupervisor));
            Registry.RegisterRange(UnityPipelineTools.Create(Guard, Runner, Credentials));
            Task<CommandExecutionResult> RunUnity(string workspace, IReadOnlyList<string> args, int timeout, CancellationToken ct) =>
                UnityPipelineTools.RunCommandAsync(Runner, workspace, args, timeout, ct);
            Registry.RegisterRange(UnityEditorOperationsTools.Create(Guard, RunUnity, Credentials.Redact));
            Registry.RegisterRange(UnityBuildAndTestTools.Create(Guard, RunUnity, Credentials.Redact));
            Registry.RegisterRange(JobAndWorkflowTools.Create(Guard, Database, Jobs, Workflows));
            Registry.RegisterRange(OperationLedgerTools.Create(Guard, Database, Registry));
            Registry.RegisterRange(AgentBoardTools.Create(Guard, Board, Database, Registry));
            Registry.RegisterRange(DiscoveryTools.Create(Registry));
            Registry.Register(new ToolDefinition(
                Name: "agent_join", Category: "collaboration",
                Description: "Bind this collaborative invitation to a unique username. First member is coordinator; subsequent members are workers. Resume with the prior agent ID and credential, or a coordinator invitation.",
                IsReadOnly: false, IsIdempotent: true,
                SideEffects: "Creates or reattaches a durable identity and pins its history. Reattachment invalidates the old credential.",
                Parameters: [new("username","string","Unique username (letters, digits, underscore, dash, dot).",Required:true),
                    new("agentId","string","Existing agent ID for resume."),
                    new("resumeCredential","string","Private resume credential from the previous attachment."),
                    new("inviteCode","string","Optional one-use board invitation.")],
                Handler: (args,_,_) => Task.FromResult(UniversalAgentAccess.Current is { } access
                    ? access.Join(Board, Database, args.RequireString("username"), args.OptionalString("agentId"),
                        args.OptionalString("resumeCredential"), args.OptionalString("inviteCode"))
                    : ToolResult.Fail("authorization_required","Use a collaborative HTTP invitation from the supervisor."))
            ));
            Registry.Register(new ToolDefinition(
                Name: "agent_history", Category: "collaboration",
                Description: "List your own durable edit journal with exact IDs and hashes. Use revert_edit for conflict-checked individual undo.",
                IsReadOnly: true, IsIdempotent: true, SideEffects: "None.",
                Parameters: [new("limit","integer","Most recent edits, 1..100.",Default:25)],
                Handler: (args,ctx,_) => Task.FromResult(UniversalAgentAccess.Current?.AgentId is { } id && id == ctx.SessionId
                    ? ToolResult.Ok("Your durable edit history.",new { edits=Database.ListRecentEdits(id,Math.Clamp(args.OptionalInt("limit",25),1,100)) })
                    : ToolResult.Fail("authorization_required","Join an agent identity first."))
            ));
            Registry.Register(new ToolDefinition(
                Name: global::LocalIdeBridge.Core.WorkspaceApprovals.ToolName,
                Category: "workspace",
                Description: "Request owner approval to trust an existing folder. Only when explicitly asked by the user, via execute_once. Never retry a refusal or timeout.",
                IsReadOnly: false, IsIdempotent: false,
                SideEffects: "Displays an expiring approval in the local supervisor; only the owner can register the folder.",
                Parameters: [new("path", "string", "Full existing folder path.", Required: true),
                             new("alias", "string", "Optional unique workspace alias.")],
                Handler: (args, _, ct) => WorkspaceApprovals.RequestAsync(args.RequireString("path"), args.OptionalString("alias"), ct)
            ), advertise: false);

            Candidates = new AgentCandidates(Paths,Config,Guard,Runner,WorkspaceApprovals,Credentials,Board,()=>Registry.IsPaused);
            Registry.Register(new ToolDefinition("agent_role","collaboration",
                "Director assigns worker, reviewer or QA role to another member. Local owner appoints Directors.",false,true,"Changes durable role, withdraws prior review decisions.",
                [new("targetAgentId","string","Member ID.",Required:true),new("role","string","worker, reviewer or qa.",Required:true)],
                (args,ctx,ct)=>Task.FromResult(UniversalAgentAccess.Current?.ChangeRole(args.RequireString("targetAgentId"),args.RequireString("role"))??ToolResult.Fail("authorization_required","Named agent required."))));
            Registry.Register(new ToolDefinition("agent_resume","collaboration",
                "Retrieve a compact durable continuation snapshot: unread events, owned tasks, recent edits and jobs.",true,true,"None.",[],
                (args,ctx,ct)=>Task.FromResult(UniversalAgentAccess.Current?.Resume(Database,Candidates)??ToolResult.Fail("authorization_required","Named agent required."))));
            Registry.Register(new ToolDefinition("agent_policy","collaboration",
                "Inspect effective capability restrictions; Director may set their own restriction layer for another agent using current revision and approve or revoke shell commands with allowShell. Owner restrictions cannot be removed.",false,true,"Versioned durable policy update.",
                [
                    new("targetAgentId","string","Agent to inspect or restrict."),
                    new("expectedRevision","integer","Required for updates."),
                    new("denied","array","Replacement Director deny groups; omit for read.",ItemsSchema:new System.Text.Json.Nodes.JsonObject{["type"]="string"}),
                    new("allowShell","boolean","Director only: true approves run_command for this agent, false revokes it. Subagents are denied until approved.")
                ],
                (args,ctx,ct)=>Task.FromResult(UniversalAgentAccess.Current?.Policy(
                    args.OptionalString("targetAgentId"),
                    args.OptionalLong("expectedRevision",-1),
                    args["denied"] is null?null:args.OptionalStringList("denied").ToArray(),
                    args["allowShell"] is null?null:args.OptionalBool("allowShell",false))??ToolResult.Fail("authorization_required","Named agent required."))));

            Registry.RegisterRange(Candidates.Tools());
            Registry.Register(new ToolDefinition(
                Name:"agent_call",Category:"collaboration",
                Description:"Named MCP/owner HTTP execution: authenticate a board identity and invoke one scoped engineering or board tool. Use board_join in Engineering with role=auto first. Public invitations already bind identity and do not need this wrapper.",
                IsReadOnly:false,IsIdempotent:false,SideEffects:"Runs the selected tool under durable agent identity and workspace/candidate restrictions.",
                Parameters:[new("roomId","string","Board room ID.",Required:true),new("agentId","string","Your durable agent ID.",Required:true),
                    new("credential","string","Private board credential.",Required:true),new("tool","string","Tool name.",Required:true),
                    new("arguments","object","Tool arguments."),new("candidateId","string","Optional owned candidate."),
                    new("operationId","string","Optional stable logical operation ID for replay-safe execution."),new("notify","boolean","Include compact pending board notice.",Default:true)],
                Handler:async(args,ctx,ct)=>
                {
                    if(UniversalAgentAccess.Current is not null)
                        return ToolResult.Fail("authorization_required","Already scoped; invoke tools directly.");
                    var room=Board.RequireRoom(args.RequireString("roomId"),Guard.RequireActiveWorkspace());
                    var access=UniversalAgentAccess.AttachBoard(Board,Database,room,args.RequireString("agentId"),args.RequireString("credential"));
                    var tool=Registry.Find(args.RequireString("tool"));
                    if(tool is null||!access.AllowsForConnection(tool)||tool.Name is "agent_join" or "board_invite")
                        return ToolResult.Fail("authorization_required","Tool is not available through named execution.");
                    if(args["arguments"] is not null and not System.Text.Json.Nodes.JsonObject)
                        return ToolResult.Fail("invalid_arguments","arguments must be a JSON object.");
                    using var identity=access.Enter();
                    using var candidate=args.OptionalString("candidateId") is { } id?Candidates.EnterOwned(id,access):null;
                    var result=await Registry.InvokeClientAsync(tool.Name,args["arguments"] as System.Text.Json.Nodes.JsonObject,
                        access.ExecutionWorkspace,args.OptionalString("operationId"),ct);
                    if(args.OptionalBool("notify",true)&&tool.Name is not ("agent_resume" or "board_sync" or "board_ack" or "board_wait"))
                    {
                        try{if(access.Notification() is {} notice)result=result with{Notification=notice};}
                        catch(Exception){/* Never hide a completed operation. */}
                    }
                    return result;
                }
            ));
            Universal = new UniversalAgentGateway(Paths, Config, Guard, Database, Registry, ProcessSupervisor, Candidates);
            Instructions = new ConnectionInstructions(Paths, Config, Guard, Registry, Tunnel);
            Mcp = new McpServer(Config, Guard, Database, Registry, Instructions, Logger);
        }
        catch
        {
            _instanceLock.Dispose();
            throw;
        }
    }

    public async Task StartNetworkListenerAsync(CancellationToken ct = default)
    {
        if (_webApp is not null)
            throw new InvalidOperationException("Network listener is already running.");

        var conn = Config.Connection;
        var isRemoteBind = conn.ListenHost is not ("127.0.0.1" or "::1" or "localhost");
        if (isRemoteBind && Config.Security.RequireHttpsForRemote && !conn.UseHttps)
        {
            throw new InvalidOperationException(
                $"Refusing to bind non-loopback address '{conn.ListenHost}' without HTTPS. " +
                "Enable connection.useHttps (with tlsCertPath or autoGenerateSelfSignedTls=true) or use 127.0.0.1 with an HTTPS tunnel.");
        }

        if (conn.UseHttps)
        {
            if (!string.IsNullOrWhiteSpace(conn.TlsCertPath))
            {
                if (!File.Exists(conn.TlsCertPath))
                    throw new FileNotFoundException($"Configured TLS certificate not found: {conn.TlsCertPath}");
                var pwd = string.IsNullOrWhiteSpace(conn.TlsCertPasswordEnvVar)
                    ? null
                    : Environment.GetEnvironmentVariable(conn.TlsCertPasswordEnvVar);
                _tlsCert = X509CertificateLoader.LoadPkcs12FromFile(conn.TlsCertPath, pwd);
            }
            else if (conn.AutoGenerateSelfSignedTls || conn.Mode.Equals("direct_https", StringComparison.OrdinalIgnoreCase))
            {
                _tlsCert = TunnelManager.GetOrCreateSelfSignedTlsCert(Paths, conn.ListenHost);
            }
        }

        if (conn.UseHttps && _tlsCert is null)
            throw new InvalidOperationException("connection.useHttps=true requires a configured TLS certificate or autoGenerateSelfSignedTls=true. Refusing silent HTTP downgrade.");

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "LocalIdeBridge",
            ContentRootPath = Paths.RootDir
        });

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = Config.Security.MaxRequestBodyBytes;
            kestrel.Limits.MaxConcurrentConnections = 64;
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);

            void ConfigureListen(ListenOptions lo)
            {
                lo.Protocols = HttpProtocols.Http1AndHttp2;
                if (conn.UseHttps && _tlsCert is not null)
                    lo.UseHttps(_tlsCert);
            }

            if (conn.ListenHost is "0.0.0.0" or "*")
                kestrel.ListenAnyIP(conn.Port, ConfigureListen);
            else if (conn.ListenHost == "::")
                kestrel.Listen(IPAddress.IPv6Any, conn.Port, ConfigureListen);
            else if (conn.ListenHost.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                kestrel.ListenLocalhost(conn.Port, ConfigureListen);
            else if (IPAddress.TryParse(conn.ListenHost, out var ip))
                kestrel.Listen(ip, conn.Port, ConfigureListen);
            else
                kestrel.ListenLocalhost(conn.Port, ConfigureListen);
        });

        var app = builder.Build();
        app.UseMiddleware<SecurityMiddleware>(Config, Credentials, Logger);
        Mcp.MapEndpoints(app);
        HttpApiEndpoints.MapEndpoints(app, Config, Guard, Database, Registry, Jobs, Tunnel, Instructions);

        await app.StartAsync(ct).ConfigureAwait(false);
        _webApp = app;

        // Discover actual bound port (critical when Port=0 is used for ephemeral test servers).
        var boundAddress = app.Urls.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(boundAddress) && Uri.TryCreate(boundAddress, UriKind.Absolute, out var boundUri))
        {
            Config.Connection.Port = boundUri.Port;
            var host = boundUri.Host is "0.0.0.0" or "[::]" or "::" ? "127.0.0.1" : boundUri.Host;
            BoundLocalUrl = $"{boundUri.Scheme}://{host}:{boundUri.Port}";
        }
        else
        {
            BoundLocalUrl = Config.GetEffectiveBaseUrl();
        }

        PortablePaths.AtomicWriteAllText(Paths.HostLockFile,
            $"{Environment.ProcessId}|{BoundLocalUrl}|{DateTimeOffset.UtcNow:O}{Environment.NewLine}");

        Logger.Info("host", $"Listener online at {BoundLocalUrl} (mode={conn.Mode}, tools={Registry.All.Count}).");

        if (ChatGptTunnelSetup.IsConfigured(Paths))
        {
            try { await Tunnel.StartChatGptIfConfiguredAsync(BoundLocalUrl, ct).ConfigureAwait(false); }
            catch (Exception ex) { Logger.Warn("tunnel", $"Private ChatGPT tunnel could not start: {ex.Message}"); }
        }

        if (conn.Mode.Equals("tunnel", StringComparison.OrdinalIgnoreCase))
        {
            var tunnelUrl = await Tunnel.StartIfConfiguredAsync(BoundLocalUrl, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tunnelUrl))
                Logger.Info("host", $"Tunnel endpoint ready: {tunnelUrl}/mcp");
            else
                Logger.Warn("host", "Tunnel started; waiting for public URL announcement in logs.");
        }
    }

    public async Task StopAsync()
    {
        var sw = Stopwatch.StartNew();

        WorkspaceApprovals.SetInteractive(false);
        // 1. Stop external access immediately.
        await Universal.DisposeAsync().ConfigureAwait(false);
        Tunnel.Stop();

        // 2. Stop accepting new HTTP/MCP connections and release socket port.
        if (_webApp is not null)
        {
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _webApp.StopAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch { }
            try { await _webApp.DisposeAsync().ConfigureAwait(false); } catch { }
            _webApp = null;
        }

        // 3. Cancel active jobs and terminate all owned child process trees.
        await Jobs.ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        ProcessSupervisor.TerminateAll();

        _tlsCert?.Dispose();
        _tlsCert = null;

        if (File.Exists(Paths.HostLockFile))
        {
            try { File.Delete(Paths.HostLockFile); } catch { }
        }

        Paths.CleanTempDirectory();
        sw.Stop();
        Logger.Info("host", "Listener and all owned child processes stopped.", null, sw.ElapsedMilliseconds);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await StopAsync().ConfigureAwait(false);
        Tunnel.Dispose();
        Jobs.Dispose();
        ProcessSupervisor.Dispose();
        Guard.Dispose();
        Database.Dispose();
        Logger.Dispose();
        // Hold the exclusive state lease until *all* state handles have closed.
        _instanceLock.Dispose();
    }
}
