using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class CollaborationTests
{
    private static HttpClient Client(string url, string key)
    {
        var client = new HttpClient { BaseAddress=new Uri(url.TrimEnd('/')+"/"),Timeout=TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        return client;
    }

    private static async Task<JsonNode> Call(HttpClient client,string name,object args)
    {
        using var response=await client.PostAsync("api/v1/tools/"+name+"/invoke",TestSandbox.JsonBody(args));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static JsonNode Success(JsonNode result)
    {
        Assert.True(result["success"]!.GetValue<bool>(),result.ToJsonString());
        return result["data"]!;
    }
    private static string Error(JsonNode result)
    {
        Assert.False(result["success"]!.GetValue<bool>());
        return result["errorCode"]!.GetValue<string>();
    }
    private static string Text(JsonNode node,string field)=>node[field]!.GetValue<string>();

    [Fact]
    public async Task NamedAgentsShareFileSafelyAndUndoOnlyTheirOwnContribution()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var path=Path.Combine(sb.WorkspaceDir,"code.txt");
        File.WriteAllText(path,"alpha\nanchor unique\nomega\n");
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,keyA)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,keyB)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,keyC)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,keyA);
        using var b=Client(url,keyB);
        using var c=Client(url,keyC);
        Assert.Equal("identity_required",Error(await Call(a,"read_file",new{path="code.txt"})));
        var lead=Success(await Call(a,"agent_join",new{username="CLAUDE"}));
        var worker=Success(await Call(b,"agent_join",new{username="QWEN"}));
        var aid=Text(lead["agent"]!,"id");
        var bid=Text(worker["agent"]!,"id");
        Assert.Equal("coordinator",Text(lead["agent"]!,"role"));
        Assert.Equal("worker",Text(worker["agent"]!,"role"));
        Assert.Equal("invalid_arguments",Error(await Call(c,"agent_join",new{username="claude"})));
        var third=Success(await Call(c,"agent_join",new{username="GLM"}));
        var cid=Text(third["agent"]!,"id");
        Assert.Equal(aid,Text(Success(await Call(a,"agent_join",new{username="CLAUDE"}))["agent"]!,"id"));
        Assert.Equal("identity_bound",Error(await Call(a,"agent_join",new{username="QWEN"})));

        var catalog = JsonNode.Parse(await a.GetStringAsync("api/v1/tools"))!;
        var tools = catalog["tools"]!.AsArray();
        var boardSync = tools.Single(t => Text(t!, "name") == "board_sync")!;
        Assert.Null(boardSync["inputSchema"]!["properties"]!["credential"]);
        Assert.Contains(tools, t => Text(t!, "name") == "run_command");
        Assert.Equal("candidate_required", Error(await Call(a, "git_commit", new { message = "unsafe", stageAll = true })));
        Assert.Equal("authorization_required", Error(await Call(b, "board_sync", new { agentId = aid })));
        var initial=Success(await Call(a,"read_file",new{path="code.txt"}));
        var hash=Text(initial,"sha256");
        Assert.Equal("expected_version_required",Error(await Call(a,"replace_range",new{path="code.txt",startLine=1,endLine=1,newText="A"})));
        var first=Success(await Call(a,"replace_range",new{path="code.txt",startLine=1,endLine=1,newText="A",expectedSha256=hash}));
        var second=Success(await Call(b,"replace_range",new{path="code.txt",startLine=3,endLine=3,newText="B",expectedSha256=hash}));
        Assert.Equal("A\nanchor unique\nB\n",File.ReadAllText(path));
        var firstEdit=Text(first,"editId");
        var secondEdit=Text(second,"editId");
        Assert.Equal("not_found",Error(await Call(b,"revert_edit",new{editId=firstEdit})));
        Assert.Equal("merge_conflict",Error(await Call(c,"replace_range",new{path="code.txt",startLine=1,endLine=1,newText="C",expectedSha256=hash})));
        Assert.Equal("A\nanchor unique\nB\n",File.ReadAllText(path));
        Success(await Call(a,"revert_edit",new{editId=firstEdit}));
        Assert.Equal("alpha\nanchor unique\nB\n",File.ReadAllText(path));
        Success(await Call(b,"revert_edit",new{editId=secondEdit}));
        Assert.Equal("alpha\nanchor unique\nomega\n",File.ReadAllText(path));
        var history=Success(await Call(a,"agent_history",new{}))["edits"]!.AsArray();
        Assert.All(history,e=>Assert.Equal(aid,Text(e!,"sessionId")));
        Assert.DoesNotContain(history,e=>Text(e!,"editId")==secondEdit);

        // Same logical operation ID in two agents is not an accidental replay.
        foreach (var (client,file) in new[]{(a,"a.txt"),(b,"b.txt")})
        {
            var operation=new{operationId="write-1",tool="create_file",arguments=new{path=file,content=file}};
            Success(await Call(client,"execute_once",operation));
            Success(await Call(client,"execute_once",operation));
            Assert.Equal(file,File.ReadAllText(Path.Combine(sb.WorkspaceDir,file)));
            Success(await Call(client,"operation_status",new{operationId="write-1"}));
        }
        Assert.Equal("not_found",Error(await Call(c,"operation_status",new{operationId="write-1"})));

        var job=Success(await Call(b,"job_start",new{tool="read_file",arguments=new{path="b.txt"}}));
        var jobId=Text(job,"jobId");
        Assert.Equal("not_found",Error(await Call(a,"job_cancel",new{jobId})));
        var terminal=Success(await Call(b,"job_events",new{jobId,waitMs=25000,waitForTerminal=true,includeResult=true}));
        Assert.Contains("b.txt",terminal.ToJsonString());
        Assert.Equal(bid,sb.Host.Database.GetJob(jobId)!.SessionId);

        Success(await Call(b,"board_post",new{body="private QWEN to GLM",requestId="dm-1",targetAgentId=cid}));
        var leadInbox=Success(await Call(a,"board_sync",new{includeSnapshot=true}));
        Assert.DoesNotContain("private QWEN to GLM",leadInbox.ToJsonString());
        Assert.Contains("private QWEN to GLM",Success(await Call(c,"board_sync",new{})).ToJsonString());
        sb.Host.Board.PostSupervisor(sb.Host.Board.RequireRoom(Text(lead["room"]!,"id"),sb.WorkspaceDir),"owner message",bid);
        Assert.Contains("owner message",Success(await Call(b,"board_sync",new{})).ToJsonString());
        Assert.DoesNotContain("owner message",Success(await Call(c,"board_sync",new{})).ToJsonString());

        var (_,replacementKey)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var replacement=Client(url,replacementKey);
        var resumed=Success(await Call(replacement,"agent_join",new{username="QWEN",agentId=bid,resumeCredential=Text(worker,"resumeCredential")}));
        Assert.Equal(bid,Text(resumed["agent"]!,"id"));
        Assert.Equal("authorization_required",Error(await Call(b,"create_file",new{path="stale.txt",content="bad"})));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"stale.txt")));
        Assert.Contains(secondEdit,Success(await Call(replacement,"agent_history",new{})).ToJsonString());
        Success(await Call(replacement,"job_status",new{jobId}));
    }

    [Fact]
    public async Task ConcurrentUsernameClaimsAndSharedWritesCannotRace()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,keyA)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,keyB)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,keyA);
        using var b=Client(url,keyB);
        var join=await Task.WhenAll(Call(a,"agent_join",new{username="SAME"}),Call(b,"agent_join",new{username="same"}));
        Assert.Single(join,x=>x["success"]!.GetValue<bool>());
        var loser=join[0]["success"]!.GetValue<bool>()?b:a;
        Success(await Call(loser,"agent_join",new{username="OTHER"}));
        var write=await Task.WhenAll(Call(a,"create_file",new{path="race.txt",content="A"}),Call(b,"create_file",new{path="race.txt",content="B"}));
        Assert.Single(write,x=>x["success"]!.GetValue<bool>());
        Assert.Equal(write[0]["success"]!.GetValue<bool>()?"A":"B",File.ReadAllText(Path.Combine(sb.WorkspaceDir,"race.txt")));
    }
    [Fact]
    public async Task NamedOwnerHttpWrapperPreservesIdentityAcrossCalls()
    {
        await using var sb=await TestSandbox.CreateAsync();
        using var c=sb.CreateClient();
        var a=Success(await Call(c,"board_join",new{room="Engineering",name="MCP-ONE",role="auto"}));
        var b=Success(await Call(c,"board_join",new{room="Engineering",name="MCP-TWO",role="auto"}));
        var room=Text(a["room"]!,"id");
        var aid=Text(a["agent"]!,"id");
        var bid=Text(b["agent"]!,"id");
        var edit=Success(await Call(c,"agent_call",new{roomId=room,agentId=aid,credential=Text(a,"credential"),tool="create_file",arguments=new{path="wrapper.txt",content="owned"}}));
        Assert.Equal("owned",File.ReadAllText(Path.Combine(sb.WorkspaceDir,"wrapper.txt")));
        Assert.Equal("not_found",Error(await Call(c,"agent_call",new{roomId=room,agentId=bid,credential=Text(b,"credential"),tool="revert_edit",arguments=new{editId=Text(edit,"editId")}})));
        Assert.Contains(Text(edit,"editId"),Success(await Call(c,"agent_call",new{roomId=room,agentId=aid,credential=Text(a,"credential"),tool="agent_history",arguments=new{}})).ToJsonString());
    }

    [Fact]
    public async Task MultiHunkUndoPreservesIndependentLaterChangesAndRefusesOverlap()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var path=Path.Combine(sb.WorkspaceDir,"multi.txt");
        var original="a\nanchor-one\nb\nanchor-two\nc\nanchor-three\nd\n";
        File.WriteAllText(path,original);
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,ak)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,bk)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,ak);using var b=Client(url,bk);
        Success(await Call(a,"agent_join",new{username="A"}));
        Success(await Call(b,"agent_join",new{username="B"}));
        var hash=Text(Success(await Call(a,"read_file",new{path="multi.txt"})),"sha256");
        var first=Success(await Call(a,"replace_range",new{path="multi.txt",startLine=1,endLine=5,newText="A\nanchor-one\nb\nanchor-two\nC",expectedSha256=hash}));
        var second=Success(await Call(b,"replace_range",new{path="multi.txt",startLine=3,endLine=7,newText="B\nanchor-two\nc\nanchor-three\nD",expectedSha256=hash}));
        Assert.Equal("A\nanchor-one\nB\nanchor-two\nC\nanchor-three\nD\n",File.ReadAllText(path));
        var preview=Success(await Call(a,"revert_edit",new{editId=Text(first,"editId"),previewOnly=true}));
        Assert.True(preview["selective"]!.GetValue<bool>());
        Success(await Call(a,"revert_edit",new{editId=Text(first,"editId"),expectedCurrentSha256=Text(preview,"currentSha256")}));
        Assert.Equal("a\nanchor-one\nB\nanchor-two\nc\nanchor-three\nD\n",File.ReadAllText(path));
        Success(await Call(b,"revert_edit",new{editId=Text(second,"editId")}));
        Assert.Equal(original,File.ReadAllText(path));
        var h=Text(Success(await Call(a,"read_file",new{path="multi.txt"})),"sha256");
        var overlapping=Success(await Call(a,"replace_range",new{path="multi.txt",startLine=1,endLine=1,newText="first",expectedSha256=h}));
        var h2=Text(Success(await Call(b,"read_file",new{path="multi.txt"})),"sha256");
        Success(await Call(b,"replace_range",new{path="multi.txt",startLine=1,endLine=1,newText="dependent",expectedSha256=h2}));
        Assert.Equal("undo_conflict",Error(await Call(a,"revert_edit",new{editId=Text(overlapping,"editId")})));
        Assert.StartsWith("dependent\n",File.ReadAllText(path));
    }

    [Fact]
    public async Task SixteenNamedClientsRetainOwnershipAcrossConcurrentCalls()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var clients=Enumerable.Range(0,16).Select(_=>Client(url,sb.Host.Universal.Issue("disposable",collaborative:true).Key)).ToArray();
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var agents=await Task.WhenAll(clients.Select(async(c,i)=>{
                var joined=Success(await Call(c,"agent_join",new{username="LOAD-"+i}));
                return Text(joined["agent"]!,"id");
            }));
            Assert.Equal(16,agents.Distinct().Count());
            await Task.WhenAll(clients.Select(async(c,i)=>{
                Success(await Call(c,"execute_once",new{operationId="same-id",tool="create_file",arguments=new{path=$"agent-{i}.txt",content=$"value-{i}"}}));
                for(int j=0;j<4;j++)
                {
                    var read=Success(await Call(c,"read_file",new{path=$"agent-{i}.txt"}));
                    Assert.Contains($"value-{i}",read.ToJsonString());
                }
                var history=Success(await Call(c,"agent_history",new{}))["edits"]!.AsArray();
                Assert.Single(history);
                Assert.Equal(agents[i],Text(history[0]!,"sessionId"));
            }));
            for(int i=0;i<16;i++)Assert.Equal($"value-{i}",File.ReadAllText(Path.Combine(sb.WorkspaceDir,$"agent-{i}.txt")));
            var metrics=new{clients=16,requests=112,elapsedMs=elapsed.ElapsedMilliseconds,fixture="named HTTP loopback join, replay-safe create, 4 reads and history per identity"};
            var path=Environment.GetEnvironmentVariable("RAMCA_QA_METRICS");
            if(!string.IsNullOrWhiteSpace(path))File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(metrics));
        }
        finally{foreach(var c in clients)c.Dispose();}
    }

    [Fact]
    public async Task ShellRequiresDirectorApprovalForSubagents()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        var url = await sandbox.Host.Universal.StartLocalAsync(default);
        var (_, leadKey) = sandbox.Host.Universal.Issue("disposable", collaborative: true);
        var (_, workerKey) = sandbox.Host.Universal.Issue("disposable", collaborative: true);
        using var lead = Client(url, leadKey);
        using var worker = Client(url, workerKey);

        var director = Success(await Call(lead, "agent_join", new { username = "LEAD" }));
        var joined = Success(await Call(worker, "agent_join", new { username = "BUILDER" }));
        Assert.Equal("coordinator", Text(director["agent"]!, "role"));
        var workerId = Text(joined["agent"]!, "id");

        var catalog = JsonNode.Parse(await worker.GetStringAsync("api/v1/tools"))!["tools"]!.AsArray();
        Assert.Contains(catalog, t => Text(t!, "name") == "run_command");
        Assert.DoesNotContain(catalog, t => Text(t!, "name") == "create_directory");
        Assert.Contains("shell", LocalIdeBridge.Storage.AgentBoardStore.CapabilityGroups);

        // The Director can use shell by default.
        Success(await Call(lead, "run_command", new { command = "git", arguments = new[] { "--version" } }));

        // Subagents are denied until the Director approves the shell capability.
        Assert.Equal("director_approval_required", Error(await Call(worker, "run_command", new { command = "git", arguments = new[] { "--version" } })));
        Success(await Call(lead, "agent_policy", new { targetAgentId = workerId, expectedRevision = 0, denied = Array.Empty<string>(), allowShell = true }));
        Success(await Call(worker, "run_command", new { command = "git", arguments = new[] { "--version" } }));

        // The owner can still block shell for that agent.
        var room = sandbox.Host.Board.ListRooms(sandbox.WorkspaceDir).Single();
        sandbox.Host.Board.SetPolicy(room, workerId, sandbox.Host.Board.GetPolicy(workerId).Revision, new[] { "shell" });
        Assert.Equal("policy_denied", Error(await Call(worker, "run_command", new { command = "git", arguments = new[] { "--version" } })));
        sandbox.Host.Board.SetPolicy(room, workerId, sandbox.Host.Board.GetPolicy(workerId).Revision, Array.Empty<string>());

        // Reviewers stay read-only even with the shell approval.
        sandbox.Host.Board.ChangeMemberRole(room, workerId, "reviewer");
        Assert.Equal("authorization_required", Error(await Call(worker, "run_command", new { command = "git", arguments = new[] { "--version" } })));

        // The Director can revoke the approval again.
        sandbox.Host.Board.ChangeMemberRole(room, workerId, "worker");
        var revision = sandbox.Host.Board.GetPolicy(workerId).Revision;
        Success(await Call(lead, "agent_policy", new { targetAgentId = workerId, expectedRevision = revision, denied = Array.Empty<string>(), allowShell = false }));
        Assert.Equal("director_approval_required", Error(await Call(worker, "run_command", new { command = "git", arguments = new[] { "--version" } })));
    }
}
