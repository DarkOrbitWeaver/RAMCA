using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Protocols;

public sealed record AgentCandidate(string Id,string AgentId,string Username,string Workspace,string Title,
    string BaseCommit,string State,string? SubmittedCommit,string? Evidence,DateTimeOffset CreatedUtc,DateTimeOffset UpdatedUtc,string? IntegrationBaseCommit=null,int StorageVersion=1,string? FailureExecutionId=null);

/// <summary>Server-owned detached worktrees. Their roots are never added to the
/// ordinary trusted-workspace list. Metadata and work survive disconnects;
/// there is no automatic deletion of unique work.</summary>
public sealed class AgentCandidates(PortablePaths paths,AppConfig config,WorkspaceGuard guard,
    ProcessRunner runner,WorkspaceApprovals approvals,CredentialStore credentials,AgentBoardStore board,Func<bool>? isPaused=null)
{
    private sealed record Route(AgentCandidates? Store,AgentCandidate Record,string Root,bool Recovery);
    private static readonly AsyncLocal<Route?> Ambient=new();
    private readonly object _gate=new();
    private const int MaxCandidates=16;
    private string MetadataDir=>Path.Combine(paths.DataDir,"collaboration","candidates");
    private string WorktreeDir=>Path.Combine(paths.SandboxDir,"c");
    private static bool ValidId(string id)=>id.Length==42 && id.StartsWith("candidate_",StringComparison.Ordinal) &&
        id.AsSpan(10).ToString().All(char.IsAsciiHexDigit);
    public static string[] ManagedStorageRoots(PortablePaths paths) => [Path.Combine(paths.SandboxDir,"ramca-candidates"),Path.Combine(paths.SandboxDir,"c")];
    public static string WorktreePath(PortablePaths paths, AgentCandidate candidate) =>
        candidate.StorageVersion == 2 ? Path.Combine(paths.SandboxDir,"c",candidate.Id[10..]) : Path.Combine(paths.SandboxDir,"ramca-candidates",candidate.Id);
    public static bool OverlapsManagedStorage(PortablePaths paths,string root) =>
        ManagedStorageRoots(paths).Any(parent=>WorkspaceGuard.IsEqualOrInside(root,parent)||WorkspaceGuard.IsEqualOrInside(parent,root));
    internal static string? CandidateIdForRoot(PortablePaths paths,string root)
    {
        var full=WorkspaceGuard.NormalizeRoot(root);
        var parent=Path.GetDirectoryName(full);
        if(parent is null)return null;
        var name=Path.GetFileName(full);
        var id=Same(parent,Path.Combine(paths.SandboxDir,"c"))?"candidate_"+name:
            Same(parent,Path.Combine(paths.SandboxDir,"ramca-candidates"))?name:"";
        return ValidId(id)?id:null;
    }
    private string Metadata(string id)=>Path.Combine(MetadataDir,id+".json");

    public static string? CurrentRoot=>Ambient.Value?.Root;
    internal static string? CurrentProject=>Ambient.Value?.Record.Workspace;
    public static string? CurrentId=>Ambient.Value?.Record.Id;
    internal static bool IsRecoveryRoot(string root)=>Ambient.Value is {Recovery:true} r && Same(r.Root,root);
    private static bool Same(string a,string b)=>string.Equals(WorkspaceGuard.NormalizeRoot(a),WorkspaceGuard.NormalizeRoot(b),
        OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);

    private static AgentCandidate ReadFile(string file)
    {
        var record=JsonSerializer.Deserialize<AgentCandidate>(File.ReadAllText(file),AppConfig.JsonOptions)
            ?? throw new IOException("Invalid candidate metadata.");
        if(!ValidId(record.Id) || Path.GetFileNameWithoutExtension(file)!=record.Id)
            throw new IOException("Candidate metadata identity mismatch.");
        return record;
    }
    private AgentCandidate Require(string id)
    {
        if(!ValidId(id)) throw new ArgumentException("Invalid candidate ID.");
        var file=Metadata(id);
        lock(_gate)
        {
            if(!File.Exists(file)) throw new KeyNotFoundException("Candidate not found.");
            return ReadFile(file);
        }
    }
    private void Save(AgentCandidate record)
    {
        lock(_gate)
        {
            Directory.CreateDirectory(MetadataDir);
            var target=Metadata(record.Id);
            var json=JsonSerializer.Serialize(record,AppConfig.JsonOptions);
            // Metadata is server-owned and guarded by _gate. A short retry handles
            // transient Windows sharing violations without replaying Git operations.
            for(int attempt=0;;attempt++)
            {
                try { PortablePaths.AtomicWriteAllText(target,json);break; }
                catch(IOException) when(attempt<3 && OperatingSystem.IsWindows() && File.Exists(target))
                { Thread.Sleep(30*(attempt+1)); }
            }
        }
    }
    // Local supervisor only: no remote tool is registered for this method.
    public IReadOnlyList<AgentCandidate> ListForSupervisor(string workspace)
    {
        var root=guard.ResolveTrustedWorkspace(workspace);
        return All().Where(c=>Same(c.Workspace,root)).ToArray();
    }

    public async Task<string> ReviewForSupervisorAsync(string workspace,string candidateId,CancellationToken ct=default,string? expectedCommit=null)
    {
        var root=guard.ResolveTrustedWorkspace(workspace);

        var record=Require(candidateId);
        if(!Same(record.Workspace,root)||record.SubmittedCommit is null)
            throw new InvalidOperationException("No submitted proposal in this workspace.");
        if(expectedCommit is not null&&!string.Equals(record.SubmittedCommit,expectedCommit,StringComparison.Ordinal))
            throw new InvalidOperationException("The proposal changed. Refresh before reviewing.");
        var diff=await Git(root,["diff","--no-color","--no-ext-diff","--no-textconv",record.BaseCommit,record.SubmittedCommit],ct,512000);
        if(diff.ExitCode!=0||diff.StdoutCaptureTruncated||diff.StdoutCapture is null)
            throw new IOException("Candidate diff unavailable or exceeds the bounded review limit. Request a file-scoped review from the coordinator.");
        return diff.StdoutCapture;
    }

    private AgentCandidate[] All()
    {
        lock(_gate)
        {
            if(!Directory.Exists(MetadataDir)) return [];
            // Never silently omit an existing candidate or overwrite unique work.
            return Directory.EnumerateFiles(MetadataDir,"candidate_*.json").Select(ReadFile).ToArray();
        }
    }
    private void ValidatePrivateRoot(string root)
    {
        // Existing broad workspace configurations may not expose this storage.
        foreach(var trusted in config.TrustedWorkspaces)
            if(WorkspaceGuard.IsEqualOrInside(root,trusted.Path)||WorkspaceGuard.IsEqualOrInside(trusted.Path,root))
                throw new WorkspaceViolationException("Managed candidate overlaps an ordinary trusted workspace.");
        if(ManagedStorageRoots(paths).Any(dir=>Directory.Exists(dir) && (new DirectoryInfo(dir).Attributes&FileAttributes.ReparsePoint)!=0))
            throw new WorkspaceViolationException("Candidate storage cannot be a reparse point.");
        guard.ValidateTrustableDirectory(root);
    }
    private static IDisposable Enter(Route route)
    {
        var previous=Ambient.Value;
        Ambient.Value=route;
        return new Scope(previous);
    }
    private sealed class Scope(Route? previous):IDisposable {public void Dispose()=>Ambient.Value=previous;}

    public IDisposable EnterOwned(string id,UniversalAgentAccess access)
    {
        var candidate=Require(id);
        if(candidate.AgentId!=access.AgentId || !access.SameWorkspace(candidate.Workspace))
            throw new UnauthorizedAccessException("Candidate is owned by another identity or workspace.");
        if(candidate.State is not ("open" or "submitted" or "integrated"))
            throw new InvalidOperationException("Candidate needs owner reconciliation before use.");
        var root=WorktreePath(paths,candidate);
        ValidatePrivateRoot(root);
        if(!Directory.Exists(root)) throw new DirectoryNotFoundException("Candidate worktree is missing.");
        return Enter(new Route(this,candidate,root,false));
    }

    public static bool CanUse(string root,UniversalAgentAccess access)=>
        Ambient.Value is {Recovery:false} route && route.Record.AgentId==access.AgentId &&
        access.SameWorkspace(route.Record.Workspace) && Same(route.Root,root);

    public static ToolResult? CheckCurrent(ToolDefinition tool)
    {
        if(Ambient.Value is not {Recovery:false,Store:{ } store} route) return null;
        var current=store.Require(route.Record.Id);
        if(current.State is not ("open" or "submitted" or "integrated"))
            return ToolResult.Fail("candidate_unavailable","Candidate is awaiting reconciliation.");
        if(current.State!="open" && !tool.IsReadOnly && tool.Name is not ("job_status" or "job_events" or
            "job_result_slice" or "operation_status" or "read_log" or "job_cancel" or "execute_once"))
            return ToolResult.Fail("candidate_frozen","Submitted candidates are immutable. Make a new candidate for further changes.");
        if(tool.Category=="board" || tool.Name is "agent_join" or "candidate_create" or "candidate_list" or "candidate_review" or "candidate_integrate" or "candidate_reconcile" or "agent_policy" or "agent_resume" or "agent_role" or "candidate_decide" or "candidate_reviews")
            return ToolResult.Fail("project_scope_required","Omit X-RAMCA-Candidate for project board and integration calls.");
        if(tool.Name=="candidate_submit" && current.State!="open")
            return ToolResult.Fail("candidate_frozen","This proposal has already been submitted.");
        return null;
    }

    // Startup recovery only: existing durable patch manifest must match an
    // independently stored owner/candidate record and its generated root.
    internal static IDisposable? EnterRecovery(PortablePaths paths,string workspace,string sessionId)
    {
        if(!ManagedStorageRoots(paths).Any(root=>WorkspaceGuard.IsEqualOrInside(workspace,root))) return null;
        var id=CandidateIdForRoot(paths,workspace);
        if(id is null)
            throw new IOException("Invalid candidate recovery path.");
        var record=ReadFile(Path.Combine(paths.DataDir,"collaboration","candidates",id+".json"));
        if(record.AgentId!=sessionId || !Same(workspace,WorktreePath(paths,record))) throw new IOException("Candidate recovery identity mismatch.");
        return Enter(new Route(null,record,workspace,true));
    }

    private async Task<CommandExecutionResult> Git(string root,IReadOnlyList<string> args,CancellationToken ct,int cap=4096,bool managed=false)
        => await runner.RunAsync("git","git",args,root,timeoutSeconds:120,ct:ct,stdoutCaptureLimit:cap,managedWorktree:managed);
    private static string Exact(CommandExecutionResult result)
    {
        if(result.ExitCode!=0||result.StdoutCaptureTruncated||result.StdoutCapture is null)
            throw new IOException("Git operation failed or returned incomplete output. Inspect the execution log.");
        return result.StdoutCapture.Trim();
    }
    private async Task<string> Head(string root,CancellationToken ct)
    {
        var sha=Exact(await Git(root,["rev-parse","--verify","HEAD"],ct));
        if(sha.Length is not (40 or 64)||!sha.All(char.IsAsciiHexDigit)) throw new IOException("Invalid Git HEAD.");
        return sha;
    }
    private async Task Main(string root,CancellationToken ct)
    {
        if(Exact(await Git(root,["symbolic-ref","--quiet","--short","HEAD"],ct))!="main")
            throw new InvalidOperationException("The shared project must be on main.");
    }
    private async Task<bool> Clean(string root,CancellationToken ct)
    {
        var result=await Git(root,["status","--porcelain=v1","-z","--untracked-files=all"],ct,512000);
        return result.ExitCode==0&&!result.StdoutCaptureTruncated&&result.StdoutCapture is "";
    }
    private static UniversalAgentAccess Agent()=>UniversalAgentAccess.Current is {Collaborative:true,AgentId:not null} a
        ?a:throw new UnauthorizedAccessException("Register a collaborative agent first.");
    private static void RequireProjectScope()
    {
        if(CurrentRoot is not null) throw new UnauthorizedAccessException("Use the shared project scope for this call.");
    }
    private AgentCandidate ForProject(string id,UniversalAgentAccess access)
    {
        var candidate=Require(id);
        if(!access.SameWorkspace(candidate.Workspace)) throw new UnauthorizedAccessException("Candidate belongs to another project.");
        return candidate;
    }

    public IEnumerable<ToolDefinition> Tools()
    {
        yield return new("candidate_create","collaboration",
            "Create a private detached worktree at committed main. Coordinator may combine submitted proposals in it. Send X-RAMCA-Candidate with the returned ID on engineering calls.",
            false,false,"Allocates a managed working copy and optional integration merge. Never changes main.",
            [new("title","string","Short purpose.",Required:true),new("sources","array","Optional submitted candidate IDs to combine (coordinator only).",ItemsSchema:new JsonObject{["type"]="string"}),
                new("undoCandidateId","string","Optional integrated ancestor proposal to reverse in a new private candidate (coordinator only).")],
            async(args,_,ct)=>
            {
                RequireProjectScope();
                var agent=Agent();
                if(!config.Autonomy.AllowGitCommits||!config.Autonomy.AllowFileWrites) throw new UnauthorizedAccessException("Owner Git/file mutation policy denies candidate creation.");
                var title=credentials.Redact(args.RequireString("title"));
                if(title.Length>160||title.Any(char.IsControl)) throw new ArgumentException("Title must be 1..160 printable characters.");
                var sources=args.OptionalStringList("sources");
                if(sources.Count>8||sources.Distinct().Count()!=sources.Count) throw new ArgumentException("Supply up to 8 distinct candidate IDs.");
                var undoId=args.OptionalString("undoCandidateId");
                if((sources.Count>0||undoId is not null)&&!agent.IsCoordinator)
                    throw new UnauthorizedAccessException("Only the coordinator combines or reverses integrated candidates.");
                if(undoId is not null&&sources.Count>0) throw new ArgumentException("Combine or reverse, not both.");
                var selected=sources.Select(id=>ForProject(id,agent)).ToArray();
                if(selected.Any(c=>c.State!="submitted"||c.SubmittedCommit is null))
                    return ToolResult.Fail("candidate_not_submitted","All source candidates must be submitted first.");
                var project=agent.Workspace;
                await Main(project,ct);
                var head=await Head(project,ct);
                string? inversePatch=null;
                if(undoId is not null)
                {
                    var undo=ForProject(undoId,agent);
                    if(undo.SubmittedCommit is null ||
                        (await Git(project,["merge-base","--is-ancestor",undo.SubmittedCommit,head],ct)).ExitCode!=0)
                        return ToolResult.Fail("not_integrated","Only a submitted commit already in main ancestry can be reversed.");
                    var reverse=await Git(project,["diff","--no-ext-diff","--no-textconv","--binary","--full-index",undo.SubmittedCommit,undo.BaseCommit],ct,2000000);
                    if(reverse.ExitCode!=0||reverse.StdoutCaptureTruncated||string.IsNullOrEmpty(reverse.StdoutCapture))
                        return ToolResult.Fail("inverse_unavailable","Inverse patch is unavailable or exceeds the bounded capture. Prepare a reviewed inverse manually.");
                    inversePatch=reverse.StdoutCapture;
                }
                var id="candidate_"+Guid.NewGuid().ToString("N");
                var root=Path.Combine(WorktreeDir,id[10..]);
                ValidatePrivateRoot(root);
                Directory.CreateDirectory(WorktreeDir);
                var drive=new DriveInfo(Path.GetPathRoot(root)!);
                if(drive.AvailableFreeSpace<512L*1024*1024) return ToolResult.Fail("disk_budget","Less than 512 MiB free on the candidate drive.");
                var record=new AgentCandidate(id,agent.AgentId!,agent.Username!,project,title,head,"creating",null,null,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,StorageVersion:2);
                lock(_gate)
                {
                    if(All().Count(c=>c.State!="archived")>=MaxCandidates)
                        return ToolResult.Fail("candidate_capacity","16 active managed candidates already exist. The owner may archive clean integrated proposals.");
                    Save(record); // reserve capacity durably before invoking Git
                }
                var created=await Git(project,["worktree","add","--detach",root,head],ct,4096,true);
                if(created.ExitCode!=0||!Directory.Exists(root))
                {
                    Save(record with{State="creation_failed",FailureExecutionId=created.ExecutionId,UpdatedUtc=DateTimeOffset.UtcNow});
                    return ToolResult.Fail("candidate_creation_incomplete","Worktree creation failed; preserved for owner reconciliation. Inspect the execution log. Do not silently substitute the shared checkout for independent work.",new{candidateId=id,executionId=created.ExecutionId,diagnostic=credentials.Redact(created.OutputExcerpt)},created.ExecutionId);
                }
                string? mergeFailure=null;
                using(Enter(new Route(this,record,root,false)))
                using(guard.UseInvocationWorkspace(root))
                {
                    if(await Head(root,ct)!=head) throw new IOException("Managed worktree has unexpected HEAD.");
                    if(inversePatch is not null)
                    {
                        var patch=Path.Combine(paths.TempDir,"inverse-"+id+".patch");
                        try
                        {
                            PortablePaths.AtomicWriteAllText(patch,inversePatch);
                            var inverse=await Git(root,["apply","--3way","--index",patch],ct,16384);
                            if(inverse.ExitCode!=0) mergeFailure=undoId;
                        }
                        finally {if(File.Exists(patch)) File.Delete(patch);}
                    }
                    foreach(var source in selected)
                    {
                        var merge=await Git(root,["-c","user.useConfigOnly=true","merge","--no-ff","--no-edit",source.SubmittedCommit!],ct,16384);
                        if(merge.ExitCode!=0) {mergeFailure=source.Id;break;}
                    }
                }
                record=record with{State="open",UpdatedUtc=DateTimeOffset.UtcNow};
                Save(record);
                return ToolResult.Ok(mergeFailure is null?"Private candidate ready.":"Candidate preserved with a merge problem; reconcile before submission.",
                    new{candidateId=id,baseCommit=head,path=root,mergeFailure,next="Send X-RAMCA-Candidate: "+id+" on engineering calls; omit workspace or use this exact private path. Main excludes uncommitted changes. Board calls omit the candidate header."});
            });

        yield return new("candidate_list","collaboration","List durable project candidates and their proposal status.",true,true,"None.",[],
            (args,_,_)=>{RequireProjectScope();var a=Agent();return Task.FromResult(ToolResult.Ok("Project candidates.",
                new{candidates=All().Where(c=>a.SameWorkspace(c.Workspace)).ToArray()}));});

        yield return new("candidate_submit","collaboration",
            "Freeze your candidate at its clean committed HEAD. Include concise test evidence; main is not changed.",
            false,false,"Persists exact proposal commit and freezes further edits.",[new("evidence","string","Test results or known limitations (not independently verified).",Required:true)],
            async(args,_,ct)=>
            {
                var a=Agent();
                if(CurrentId is not { } id) return ToolResult.Fail("candidate_required","Send X-RAMCA-Candidate for your private worktree.");
                var record=ForProject(id,a);
                if(record.AgentId!=a.AgentId||record.State!="open") return ToolResult.Fail("authorization_required","Only the open candidate owner can submit.");
                var root=WorktreePath(paths,record);
                if(!await Clean(root,ct)) return ToolResult.Fail("candidate_dirty","Commit the candidate's intended files and reconcile all non-ignored changes before submitting.");
                var head=await Head(root,ct);
                if(head==record.BaseCommit) return ToolResult.Fail("candidate_empty","No committed candidate changes.");
                if((await Git(root,["merge-base","--is-ancestor",record.BaseCommit,head],ct)).ExitCode!=0)
                    return ToolResult.Fail("candidate_history_changed","Candidate no longer descends from its original base.");
                var evidence=credentials.Redact(args.RequireString("evidence"));
                if(evidence.Length>2000) throw new ArgumentException("Evidence must be at most 2000 characters.");
                record=record with{State="submitted",SubmittedCommit=head,Evidence=evidence,UpdatedUtc=DateTimeOffset.UtcNow};
                Save(record);
                return ToolResult.Ok("Candidate submitted; immutable commit awaits review.",record);
            });

        yield return new("candidate_reviews","collaboration","Read exact-commit review decisions and the effective project review gate.",true,true,"None.",
            [new("candidateId","string","Candidate ID.",Required:true)],
            (args,_,_)=>{
                RequireProjectScope();var a=Agent();var c=ForProject(args.RequireString("candidateId"),a);
                return Task.FromResult(ToolResult.Ok("Candidate review status.",new{
                    policy=board.GetReviewPolicy(c.Workspace),commit=c.SubmittedCommit,
                    reviews=c.SubmittedCommit is null?Array.Empty<CandidateReviewDecision>():board.ListCandidateReviews(c.Workspace,c.Id,c.SubmittedCommit),
                    blocker=c.SubmittedCommit is null?"Not submitted":board.ReviewBlocker(c.Workspace,c.Id,c.SubmittedCommit,c.AgentId)}));
            });
        yield return new("candidate_decide","collaboration","Record an independent Director, Reviewer or QA decision on an exact submitted commit. Cannot review your own proposal.",false,true,"Records a durable review decision.",
            [new("candidateId","string","Candidate ID.",Required:true),new("commit","string","Exact submitted commit SHA.",Required:true),
                new("decision","string","approve, request_changes or withdrawn.",Required:true),new("evidence","string","Specific review/test evidence.",Required:true)],
            (args,_,_)=>{
                RequireProjectScope();var a=Agent();var c=ForProject(args.RequireString("candidateId"),a);
                return Task.FromResult(a.DecideCandidate(c,args.RequireString("commit"),args.RequireString("decision"),args.RequireString("evidence")));
            });

        yield return new("candidate_review","collaboration",
            "Read the exact submitted candidate diff, optionally narrow to a path. No integration occurs.",
            true,true,"None.",[new("candidateId","string","Submitted candidate ID.",Required:true),new("path","string","Optional file."),new("offset","integer","Character offset.",Default:0)],
            async(args,_,ct)=>
            {
                RequireProjectScope();var a=Agent();var record=ForProject(args.RequireString("candidateId"),a);
                if(record.SubmittedCommit is null) return ToolResult.Fail("candidate_not_submitted","Candidate has no immutable proposal.");
                var gitArgs=new List<string>{"diff","--no-color","--no-ext-diff","--no-textconv",record.BaseCommit,record.SubmittedCommit};
                if(args.OptionalString("path") is { } path)
                {gitArgs.Add("--");gitArgs.Add(guard.GetRelativePathUnix(a.Workspace,guard.ResolvePath(path)));}
                var diff=await Git(a.Workspace,gitArgs,ct,512000);
                if(diff.ExitCode!=0||diff.StdoutCaptureTruncated||diff.StdoutCapture is null)
                    return ToolResult.Fail("diff_incomplete","Narrow the diff to one path.",new{executionId=diff.ExecutionId},diff.ExecutionId);
                var text=diff.StdoutCapture;int offset=Math.Clamp(args.OptionalInt("offset",0),0,text.Length);
                var slice=text.Substring(offset,Math.Min(24000,text.Length-offset));
                return ToolResult.Ok("Submitted candidate diff.",new{record,diff=slice,offset,nextOffset=offset+slice.Length<text.Length?(int?)(offset+slice.Length):null});
            });

        yield return new("candidate_reconcile","collaboration","Reconcile interrupted integration from exact Git HEAD and clean state; never retries Git mutations.",false,true,"Updates durable candidate state only after verified reconciliation.",
            [new("candidateId","string","Candidate whose integration was interrupted.",Required:true)],
            async(args,_,ct)=>
            {
                RequireProjectScope();var a=Agent();
                if(!a.IsCoordinator) throw new UnauthorizedAccessException("Coordinator required.");
                var record=ForProject(args.RequireString("candidateId"),a);
                if(record.State!="integrating")return ToolResult.Fail("not_interrupted","Candidate is not in interrupted integration state.");
                await Main(a.Workspace,ct);
                if(!await Clean(a.Workspace,ct))return ToolResult.Fail("reconciliation_required","Main is dirty; preserve and inspect it.");
                var head=await Head(a.Workspace,ct);
                var state=head==record.SubmittedCommit?"integrated":head==record.IntegrationBaseCommit?"submitted":null;
                if(state is null)return ToolResult.Fail("reconciliation_required","Main has an unexpected HEAD. Nothing changed.");
                record=record with{State=state,UpdatedUtc=DateTimeOffset.UtcNow};
                Save(record);
                return ToolResult.Ok("Verified integration state: "+state,record);
            });

        yield return new("candidate_integrate","collaboration",
            "Coordinator requests local owner approval to fast-forward clean main to an exact submitted candidate. Combine divergent proposals in a fresh private integration candidate first.",
            false,false,"Requests expiring local approval, verifies main and candidate SHA, and only then fast-forwards main. Does not push.",
            [new("candidateId","string","Submitted candidate ID.",Required:true)],
            async(args,_,ct)=>
            {
                RequireProjectScope();var a=Agent();
                if(!a.IsCoordinator) throw new UnauthorizedAccessException("Only the coordinator proposes integration.");
                return await IntegrateCore(a.Workspace,args.RequireString("candidateId"),a,ct);
            });
    }

    // Local owner entry point, not a remote tool. It uses the same immutable
    // commit and expiring approval boundary as Director-initiated integration.
    public async Task<ToolResult> IntegrateForSupervisorAsync(string workspace,string candidateId,CancellationToken ct=default)
    {
        var project=guard.ResolveTrustedWorkspace(workspace);
        using var gate=await guard.AcquireWriteLockAsync(project,ct);
        using var scope=guard.UseInvocationWorkspace(project);
        return await IntegrateCore(project,candidateId,null,ct);
    }

    private async Task VerifyIntegrationPaths(string project,string from,string to,CancellationToken ct)
    {
        var changed=await Git(project,["diff","--name-status","-z","--no-renames",from,to],ct,512000);
        if(changed.ExitCode!=0||changed.StdoutCaptureTruncated||changed.StdoutCapture is null)
            throw new IOException("Cannot verify every integration path.");
        var fields=changed.StdoutCapture.Split('\0',StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length%2!=0)throw new IOException("Malformed Git path list.");
        for(int i=0;i<fields.Length;i+=2)
        {
            if(fields[i].Length!=1||fields[i][0] is not ('A' or 'M' or 'D' or 'T'))
                throw new IOException("Unexpected integration change type.");
            guard.ResolvePath(fields[i+1],forWrite:true,forDelete:fields[i]=="D",explicitWorkspace:project);
        }
    }

    // Only the local owner may reclaim a worktree, and only if its exact
    // submitted commit remains reachable from main. No forced removal.
    public async Task<ToolResult> ArchiveForSupervisorAsync(string workspace,string candidateId,CancellationToken ct=default)
    {
        var project=guard.ResolveTrustedWorkspace(workspace);
        using var projectGate=await guard.AcquireWriteLockAsync(project,ct);
        using var scope=guard.UseInvocationWorkspace(project);
        var record=Require(candidateId);
        if(!Same(record.Workspace,project))throw new UnauthorizedAccessException("Candidate belongs to another project.");
        if(record.State=="archived")return ToolResult.Ok("Already archived.",record);
        bool failedCreation=record.State is "creation_failed" or "creating";
        if(!failedCreation && (record.State is not ("submitted" or "integrated" or "archiving")||record.SubmittedCommit is null))
            return ToolResult.Fail("unique_work_preserved","Only submitted proposals proven reachable from main or empty interrupted creations can be archived.");
        if(isPaused?.Invoke()==true||!config.Autonomy.AllowFileDeletes)
            return ToolResult.Fail("authorization_required","Host policy does not permit worktree removal.");
        var root=WorktreePath(paths,record);
        ValidatePrivateRoot(root);
        using var candidateGate=await guard.AcquireWriteLockAsync(root,ct);
        if(failedCreation)
        {
            // Recover a capacity slot only when Git and the filesystem independently
            // prove no checkout remains. Never delete partial or unique work.
            var entries=await Git(project,["worktree","list","--porcelain","-z"],ct,512000);
            if(Directory.Exists(root)||File.Exists(root)||entries.ExitCode!=0||entries.StdoutCaptureTruncated||entries.StdoutCapture is null||
                entries.StdoutCapture.Split('\0').Any(line=>line.StartsWith("worktree ",StringComparison.Ordinal)&&Same(line[9..],root)))
                return ToolResult.Fail("recovery_required","A failed or interrupted checkout still exists or Git could not be verified. Preserve it for owner inspection.");
            var recovered=record with{State="archived",UpdatedUtc=DateTimeOffset.UtcNow};
            Save(recovered);
            return ToolResult.Ok("Empty failed creation archived; history and failure evidence retained.",recovered);
        }
        await Main(project,ct);
        var head=await Head(project,ct);
        if((await Git(project,["merge-base","--is-ancestor",record.SubmittedCommit!,head],ct)).ExitCode!=0)
            return ToolResult.Fail("unique_work_preserved","Submitted commit is not reachable from main. Nothing was deleted.");
        // An unfinished edit recovery must be reconciled before deleting any checkout.
        var pending=Path.Combine(paths.DataDir,"pending-patches");
        if(Directory.Exists(pending)&&Directory.EnumerateFiles(pending,"*.json").Any())
            return ToolResult.Fail("recovery_required","Pending edit recovery exists. Resolve before archiving.");
        if(Directory.Exists(root))
        {
            using(Enter(new Route(this,record,root,true)))
            using(guard.UseInvocationWorkspace(root))
            {
                if(await Head(root,ct)!=record.SubmittedCommit)
                    return ToolResult.Fail("unique_work_preserved","Candidate HEAD differs from submitted commit.");
                var status=await Git(root,["status","--porcelain=v1","-z","--untracked-files=all","--ignored=matching"],ct,512000);
                if(status.ExitCode!=0||status.StdoutCaptureTruncated||status.StdoutCapture!="")
                    return ToolResult.Fail("candidate_dirty","Tracked, untracked or ignored files remain. Preserve or explicitly clean them before archiving.");
            }
            Save(record with{State="archiving",UpdatedUtc=DateTimeOffset.UtcNow});
            var removed=await Git(project,["worktree","remove",root],ct,4096,true);
            if(removed.ExitCode!=0||Directory.Exists(root))
                return ToolResult.Fail("archive_uncertain","Worktree removal did not verify. Retained metadata; inspect before retrying.",new{candidateId,executionId=removed.ExecutionId},removed.ExecutionId);
        }
        else if(record.State!="archiving")
            return ToolResult.Fail("archive_uncertain","Worktree missing unexpectedly. Preserve metadata for reconciliation.");
        var listing=await Git(project,["worktree","list","--porcelain","-z"],ct,512000);
        if(listing.ExitCode!=0||listing.StdoutCaptureTruncated||listing.StdoutCapture is null||
            listing.StdoutCapture.Split('\0').Any(line=>line.StartsWith("worktree ",StringComparison.Ordinal)&&Same(line[9..],root)))
            return ToolResult.Fail("archive_uncertain","Git still registers the worktree. No metadata was discarded.");
        var archived=record with{State="archived",UpdatedUtc=DateTimeOffset.UtcNow};
        Save(archived);
        return ToolResult.Ok("Integrated checkout archived. Commit and proposal history retained.",archived);
    }

    private async Task<ToolResult> IntegrateCore(string project,string candidateId,UniversalAgentAccess? access,CancellationToken ct)
    {
        if(!config.Autonomy.AllowGitCommits||!config.Autonomy.AllowFileWrites)
            throw new UnauthorizedAccessException("Owner Git/file mutation policy denies integration.");
        if(isPaused?.Invoke()==true)return ToolResult.Fail("paused","Writes are paused by the owner.");
        var record=Require(candidateId);
        if(!Same(record.Workspace,project))throw new UnauthorizedAccessException("Candidate belongs to another project.");
        if(record.State!="submitted"||record.SubmittedCommit is null)
            return ToolResult.Fail("candidate_not_submitted","Only a submitted immutable candidate can be integrated.");
        await Main(project,ct);
        if(!await Clean(project,ct)) return ToolResult.Fail("main_dirty","Preserve and reconcile the shared working tree before integrating.");
        var before=await Head(project,ct);
        var commit=record.SubmittedCommit;
        if(before==commit) return ToolResult.Fail("already_integrated","Main already contains this exact commit; inspect before reconciling the record.");
        if((await Git(project,["merge-base","--is-ancestor",before,commit],ct)).ExitCode!=0)
            return ToolResult.Fail("integration_diverged","Main advanced. Create a fresh integration candidate with this proposal as a source, resolve conflicts and verify it.");
        await VerifyIntegrationPaths(project,before,commit,ct);
        if(board.ReviewBlocker(project,record.Id,commit,record.AgentId) is {} blocker)
            return ToolResult.Fail("review_required",blocker);
        var stat=Exact(await Git(project,["diff","--shortstat",before,commit],ct));
        var approval=await approvals.RequestIntegrationAsync(project,record.Id,
            $"Agent: {record.Username}\nFrom: {before}\nTo: {commit}\n{stat}",ct);
        if(!approval.Success) return approval;
        ct.ThrowIfCancellationRequested();
        if(access is not null)
        {
            access.VerifyAttachment();
            if(!access.IsCoordinator||!access.AllowsCapability("integration"))
                return ToolResult.Fail("approval_stale","Director authority changed before publication.");
        }
        if(!config.Autonomy.AllowGitCommits||!config.Autonomy.AllowFileWrites)
            return ToolResult.Fail("approval_stale","Owner policy changed before publication.");
        await Main(project,ct);
        if(await Head(project,ct)!=before||!await Clean(project,ct)||Require(record.Id)!=record)
            return ToolResult.Fail("approval_stale","Main or candidate changed after review. No integration performed.");
        if(isPaused?.Invoke()==true)return ToolResult.Fail("approval_stale","Writes paused before publication.");
        await VerifyIntegrationPaths(project,before,commit,ct);
        if(board.ReviewBlocker(project,record.Id,commit,record.AgentId) is {} changedReview)
            return ToolResult.Fail("approval_stale",changedReview);
        Save(record with{State="integrating",IntegrationBaseCommit=before,UpdatedUtc=DateTimeOffset.UtcNow});
        var merged=await Git(project,["merge","--ff-only","--no-edit",commit],ct,16384);
        if(merged.ExitCode!=0||await Head(project,ct)!=commit)
            return ToolResult.Fail("integration_uncertain","Integration did not verify; preserve state and inspect main before retrying.",new{candidateId=record.Id,executionId=merged.ExecutionId},merged.ExecutionId);
        Save(record with{State="integrated",UpdatedUtc=DateTimeOffset.UtcNow});
        return ToolResult.Ok("Owner-approved exact candidate integrated into main.",new{candidateId=record.Id,commit,previous=before,pushed=false},merged.ExecutionId);
    }
}