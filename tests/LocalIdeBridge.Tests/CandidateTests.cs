using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class CandidateTests
{
    private static async Task<string> Git(string root,params string[] args)
    {
        var psi=new ProcessStartInfo("git"){WorkingDirectory=root,UseShellExecute=false,
            RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        if(OperatingSystem.IsWindows()){psi.ArgumentList.Add("-c");psi.ArgumentList.Add("core.longpaths=true");}
        foreach(var arg in args)psi.ArgumentList.Add(arg);
        using var proc=Process.Start(psi)!;
        var output=proc.StandardOutput.ReadToEndAsync();
        var errors=proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.True(proc.ExitCode==0,await errors);
        return (await output).Trim();
    }

    private static HttpClient Client(string url,string key)
    {
        var c=new HttpClient{BaseAddress=new Uri(url.TrimEnd('/')+"/"),Timeout=TimeSpan.FromSeconds(120)};
        c.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        return c;
    }

    private static async Task<JsonNode> Call(HttpClient c,string tool,object args,string? candidate=null)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"api/v1/tools/"+tool+"/invoke")
        {Content=TestSandbox.JsonBody(args)};
        if(candidate is not null)request.Headers.Add("X-RAMCA-Candidate",candidate);
        using var response=await c.SendAsync(request);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }
    private static JsonNode Ok(JsonNode r){Assert.True(r["success"]!.GetValue<bool>(),r.ToJsonString());return r["data"]??new JsonObject();}
    private static string Error(JsonNode r){Assert.False(r["success"]!.GetValue<bool>());return r["errorCode"]!.GetValue<string>();}
    private static string Text(JsonNode n,string f)=>n[f]!.GetValue<string>();

    private static async Task Seed(string root)
    {
        await Git(root,"init","-b","main");
        await Git(root,"config","core.autocrlf","false");
        await Git(root,"config","user.name","Fixture");
        await Git(root,"config","user.email","fixture@local.invalid");
        await Git(root,"config","commit.gpgsign","false");
        File.WriteAllText(Path.Combine(root,"seed.txt"),"original\n");
        await Git(root,"add","--","seed.txt");
        await Git(root,"-c","commit.gpgsign=false","commit","-m","Seed");
    }

    [Fact]
    public async Task PrivateCandidatesStayIndependentAndOnlyApprovedExactCombinationReachesMain()
    {
        await using var sb=await TestSandbox.CreateAsync();
        await Seed(sb.WorkspaceDir);
        // Recreate a checkout whose fully qualified path exceeds Windows MAX_PATH.
        var longRelative=Path.Combine(Enumerable.Repeat(new string('p',45),4).Append("long-file.txt").ToArray());
        var longSource=Path.Combine(sb.WorkspaceDir,longRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(longSource)!);
        File.WriteAllText(longSource,"long-path fixture");
        await Git(sb.WorkspaceDir,"add","--",longRelative);
        await Git(sb.WorkspaceDir,"commit","-m","Long path fixture");
        var main=await Git(sb.WorkspaceDir,"rev-parse","HEAD");
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,inviteKey)=sb.Host.Universal.Issue("disposable",collaborative:true,teamSeats:2);
        using var invitation=Client(url,inviteKey);
        static string Nonce()=>Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var enrolledA=Ok(await Call(invitation,"agent_join",new{username="IDENTICAL_PROMPT",enrollmentNonce=Nonce()}));
        var enrolledB=Ok(await Call(invitation,"agent_join",new{username="IDENTICAL_PROMPT",enrollmentNonce=Nonce()}));
        using var a=Client(url,Text(enrolledA,"accessKey"));
        using var b=Client(url,Text(enrolledB,"accessKey"));

        var ca=Ok(await Call(a,"candidate_create",new{title="Approach A"}));
        var cb=Ok(await Call(b,"candidate_create",new{title="Approach B"}));
        var ida=Text(ca,"candidateId");var idb=Text(cb,"candidateId");
        var pa=Text(ca,"path");var pb=Text(cb,"path");
        Assert.Equal(main,Text(ca,"baseCommit"));Assert.Equal(main,Text(cb,"baseCommit"));
        Assert.NotEqual(pa,pb);
        Assert.Equal("long-path fixture",File.ReadAllText(Path.Combine(pa,longRelative)));
        Assert.Equal("long-path fixture",File.ReadAllText(Path.Combine(pb,longRelative)));
        Assert.Equal("candidate_unavailable",Error(await Call(b,"read_file",new{path="seed.txt"},ida)));
        Assert.Equal("workspace_conflict",Error(await Call(b,"read_file",new{path="seed.txt",workspace=pa})));
        var read=Ok(await Call(a,"read_file",new{path="seed.txt"},ida));
        var sha=Text(read,"sha256");
        Ok(await Call(a,"replace_range",new{path="seed.txt",startLine=1,endLine=1,newText="first",expectedSha256=sha},ida));
        Ok(await Call(b,"create_file",new{path="second.txt",content="second"},idb));
        Assert.Equal("original\n",File.ReadAllText(Path.Combine(sb.WorkspaceDir,"seed.txt")));
        Assert.Equal("original\n",File.ReadAllText(Path.Combine(pb,"seed.txt")));
        Assert.False(File.Exists(Path.Combine(pa,"second.txt")));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"second.txt")));
        Assert.Equal("candidate_dirty",Error(await Call(a,"candidate_submit",new{evidence="not committed"},ida)));
        Ok(await Call(a,"git_commit",new{message="Candidate A",stageAll=true},ida));
        Ok(await Call(b,"git_commit",new{message="Candidate B",stageAll=true},idb));
        var sa=Ok(await Call(a,"candidate_submit",new{evidence="fixture verification"},ida));
        var sbProposal=Ok(await Call(b,"candidate_submit",new{evidence="fixture verification"},idb));
        Assert.Equal("candidate_frozen",Error(await Call(a,"create_file",new{path="late.txt",content="no"},ida)));
        Assert.Contains("second.txt",Ok(await Call(a,"candidate_review",new{candidateId=idb})).ToJsonString());
        Assert.Equal("authorization_required",Error(await Call(b,"candidate_integrate",new{candidateId=idb})));
        Assert.Equal("approval_unavailable",Error(await Call(a,"candidate_integrate",new{candidateId=ida})));
        Assert.Equal(main,await Git(sb.WorkspaceDir,"rev-parse","HEAD"));

        var combined=Ok(await Call(a,"candidate_create",new{title="Combine",sources=new[]{ida,idb}}));
        Assert.Null(combined["mergeFailure"]);
        var combo=Text(combined,"candidateId");
        Assert.Equal("first\n",File.ReadAllText(Path.Combine(Text(combined,"path"),"seed.txt")));
        Assert.Equal("second",File.ReadAllText(Path.Combine(Text(combined,"path"),"second.txt")));
        var proposed=Ok(await Call(a,"candidate_submit",new{evidence="combined content verified"},combo));
        var target=Text(proposed,"submittedCommit");
        sb.Host.WorkspaceApprovals.SetInteractive(true);
        var denied=Call(a,"candidate_integrate",new{candidateId=combo});
        var deadline=DateTime.UtcNow.AddSeconds(10);
        while(sb.Host.WorkspaceApprovals.Pending is null&&DateTime.UtcNow<deadline&&!denied.IsCompleted)await Task.Delay(20);
        var pending=sb.Host.WorkspaceApprovals.Pending;
        Assert.NotNull(pending);
        Assert.Equal("integration",pending.Kind);
        Assert.Contains(target,pending.Details);
        Assert.True(sb.Host.WorkspaceApprovals.Decide(pending.Id,false));
        Assert.False((await denied)["success"]!.GetValue<bool>());
        Assert.Equal(main,await Git(sb.WorkspaceDir,"rev-parse","HEAD"));

        var approved=sb.Host.Candidates.IntegrateForSupervisorAsync(sb.WorkspaceDir,combo);
        deadline=DateTime.UtcNow.AddSeconds(10);
        while(sb.Host.WorkspaceApprovals.Pending is null&&DateTime.UtcNow<deadline&&!approved.IsCompleted)await Task.Delay(20);
        pending=sb.Host.WorkspaceApprovals.Pending;
        Assert.NotNull(pending);
        Assert.True(sb.Host.WorkspaceApprovals.Decide(pending.Id,true));
        Assert.True((await approved).Success);
        Assert.Equal(target,await Git(sb.WorkspaceDir,"rev-parse","HEAD"));
        Assert.Equal("main",await Git(sb.WorkspaceDir,"branch","--show-current"));
        Assert.Equal("first\n",File.ReadAllText(Path.Combine(sb.WorkspaceDir,"seed.txt")));
        Assert.Equal("second",File.ReadAllText(Path.Combine(sb.WorkspaceDir,"second.txt")));
        Assert.Equal("integration_diverged",Error(await Call(a,"candidate_integrate",new{candidateId=ida})));
        Assert.True(Directory.Exists(pa));Assert.True(Directory.Exists(pb));
        Assert.Equal("submitted",Text(sa,"state"));Assert.Equal("submitted",Text(sbProposal,"state"));
        // Archive may never delete a unique proposal or untracked/ignored work.
        File.WriteAllText(Path.Combine(pa,"local-only.txt"),"keep");
        Assert.Equal("candidate_dirty",(await sb.Host.Candidates.ArchiveForSupervisorAsync(sb.WorkspaceDir,ida)).ErrorCode);
        Assert.True(File.Exists(Path.Combine(pa,"local-only.txt")));
        File.Delete(Path.Combine(pa,"local-only.txt"));
        Assert.True((await sb.Host.Candidates.ArchiveForSupervisorAsync(sb.WorkspaceDir,ida)).Success);
        Assert.False(Directory.Exists(pa));
        Assert.Equal("archived",sb.Host.Candidates.ListForSupervisor(sb.WorkspaceDir).Single(c=>c.Id==ida).State);
        Assert.Equal("candidate_unavailable",Error(await Call(a,"read_file",new{path="seed.txt"},ida)));
        Assert.Contains("seed.txt",Ok(await Call(a,"candidate_review",new{candidateId=ida})).ToJsonString());
        var inverse=Ok(await Call(a,"candidate_create",new{title="Undo A only",undoCandidateId=ida}));
        Assert.Null(inverse["mergeFailure"]);
        Assert.Equal("original\n",File.ReadAllText(Path.Combine(Text(inverse,"path"),"seed.txt")));
        Assert.Equal("second",File.ReadAllText(Path.Combine(Text(inverse,"path"),"second.txt")));
        Assert.Equal(target,await Git(sb.WorkspaceDir,"rev-parse","HEAD"));
    }

    [Fact]
    public async Task ExactCommitReviewGateRequiresIndependentQaAndLocalApproval()
    {
        await using var sb=await TestSandbox.CreateAsync();
        await Seed(sb.WorkspaceDir);
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,ak)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,bk)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,ck)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,ak);using var b=Client(url,bk);using var c=Client(url,ck);
        var lead=Ok(await Call(a,"agent_join",new{username="LEAD"}));
        var worker=Ok(await Call(b,"agent_join",new{username="WORKER"}));
        var qa=Ok(await Call(c,"agent_join",new{username="QUALITY"}));
        var room=sb.Host.Board.ListRooms(sb.WorkspaceDir).Single();
        var qaid=Text(qa["agent"]!,"id");
        Ok(await Call(a,"agent_role",new{targetAgentId=qaid,role="qa"}));
        Assert.Equal("authorization_required",Error(await Call(c,"create_file",new{path="bad.txt",content="no"})));
        var policy=sb.Host.Board.SetReviewPolicy(room,0,2,true,true);
        var proposal=Ok(await Call(b,"candidate_create",new{title="Review me"}));
        var id=Text(proposal,"candidateId");
        Ok(await Call(b,"create_file",new{path="reviewed.txt",content="verified"},id));
        Ok(await Call(b,"git_commit",new{message="Reviewable change",stageAll=true},id));
        var submitted=Ok(await Call(b,"candidate_submit",new{evidence="fixture"},id));
        var commit=Text(submitted,"submittedCommit");
        Assert.Equal("review_required",Error(await Call(a,"candidate_integrate",new{candidateId=id})));
        Assert.Equal("authorization_required",Error(await Call(b,"candidate_decide",new{candidateId=id,commit,decision="approve",evidence="own review"})));
        Assert.Equal("stale_review",Error(await Call(c,"candidate_decide",new{candidateId=id,commit=new string('0',40),decision="approve",evidence="wrong"})));
        Ok(await Call(a,"candidate_decide",new{candidateId=id,commit,decision="approve",evidence="checked diff"}));
        Assert.Equal("review_required",Error(await Call(a,"candidate_integrate",new{candidateId=id})));
        Ok(await Call(c,"candidate_decide",new{candidateId=id,commit,decision="request_changes",evidence="needs tests"}));
        Assert.Equal("review_required",Error(await Call(a,"candidate_integrate",new{candidateId=id})));
        Ok(await Call(c,"candidate_decide",new{candidateId=id,commit,decision="approve",evidence="verified tests"}));
        Assert.Null(Ok(await Call(a,"candidate_reviews",new{candidateId=id}))["blocker"]);
        // Even two approvals never replace local owner approval.
        Assert.Equal("approval_unavailable",Error(await Call(a,"candidate_integrate",new{candidateId=id})));
        sb.Host.Board.RevokeAgent(room,qaid);
        Assert.Equal("review_required",Error(await Call(a,"candidate_integrate",new{candidateId=id})));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"reviewed.txt")));
        Assert.Equal(policy.Revision,sb.Host.Board.GetReviewPolicy(sb.WorkspaceDir).Revision);
    }

    [Fact]
    public async Task OwnerCanArchiveOnlyEmptyFailedCreations()
    {
        await using var sb=await TestSandbox.CreateAsync();
        await Seed(sb.WorkspaceDir);
        var head=await Git(sb.WorkspaceDir,"rev-parse","HEAD");
        var id="candidate_"+Guid.NewGuid().ToString("N");
        var rec=new LocalIdeBridge.Protocols.AgentCandidate(id,"agent_fixture","FIXTURE",sb.WorkspaceDir,"Interrupted",head,"creation_failed",null,null,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,StorageVersion:2);
        var metadata=Path.Combine(sb.Paths.DataDir,"collaboration","candidates");
        Directory.CreateDirectory(metadata);
        File.WriteAllText(Path.Combine(metadata,id+".json"),System.Text.Json.JsonSerializer.Serialize(rec,AppConfig.JsonOptions));
        var root=LocalIdeBridge.Protocols.AgentCandidates.WorktreePath(sb.Paths,rec);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root,"keep.txt"),"unique work");
        Assert.Equal("recovery_required",(await sb.Host.Candidates.ArchiveForSupervisorAsync(sb.WorkspaceDir,id)).ErrorCode);
        Assert.True(File.Exists(Path.Combine(root,"keep.txt")));
        Directory.Delete(root,true);
        Assert.True((await sb.Host.Candidates.ArchiveForSupervisorAsync(sb.WorkspaceDir,id)).Success);
        Assert.Equal("archived",sb.Host.Candidates.ListForSupervisor(sb.WorkspaceDir).Single().State);
    }
}
