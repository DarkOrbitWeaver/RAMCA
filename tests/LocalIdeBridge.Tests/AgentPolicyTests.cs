using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class AgentPolicyTests
{
    private static HttpClient Client(string url,string key)
    {
        var c=new HttpClient{BaseAddress=new Uri(url.TrimEnd('/')+"/"),Timeout=TimeSpan.FromSeconds(20)};
        c.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);return c;
    }
    private static async Task<JsonNode> Call(HttpClient c,string tool,object args)
    {
        using var r=await c.PostAsJsonAsync("api/v1/tools/"+tool+"/invoke",args);
        return JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
    }
    private static JsonNode Ok(JsonNode r){Assert.True(r["success"]!.GetValue<bool>(),r.ToJsonString());return r["data"]??new JsonObject();}
    private static string Error(JsonNode r){Assert.False(r["success"]!.GetValue<bool>());return r["errorCode"]!.GetValue<string>();}
    private static string Id(JsonNode r)=>r["agent"]!["id"]!.GetValue<string>();
    [Fact]
    public async Task DirectorRestrictionsOwnerCeilingAndRoleTransferSurviveReattachment()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,ka)=sb.Host.Universal.Issue("disposable",collaborative:true);
        var (_,kb)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,ka);using var b=Client(url,kb);
        var aa=Ok(await Call(a,"agent_join",new{username="DIRECTOR"}));
        var bb=Ok(await Call(b,"agent_join",new{username="WORKER"}));
        var aid=Id(aa);var bid=Id(bb);
        var room=sb.Host.Board.ListRooms(sb.WorkspaceDir).Single();
        Ok(await Call(a,"agent_policy",new{targetAgentId=bid,expectedRevision=0,denied=new[]{"source_edit","git_read"}}));
        Assert.Equal("policy_denied",Error(await Call(b,"create_file",new{path="denied.txt",content="no"})));
        Assert.Equal("policy_denied",Error(await Call(b,"execute_once",new{operationId="noedit",tool="create_file",arguments=new{path="nested.txt",content="no"}})));
        Assert.Equal("authorization_required",Error(await Call(b,"agent_policy",new{targetAgentId=aid,expectedRevision=0,denied=new[]{"source_edit"}})));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"nested.txt")));
        sb.Host.Board.SetPolicy(room,bid,1,new[]{"source_edit"});
        Ok(await Call(a,"agent_policy",new{targetAgentId=bid,expectedRevision=2,denied=Array.Empty<string>()}));
        Assert.Equal("policy_denied",Error(await Call(b,"create_file",new{path="denied.txt",content="no"})));
        Assert.Contains("source_edit",Ok(await Call(b,"agent_resume",new{})).ToJsonString());
        sb.Host.Board.TransferDirector(room,bid);
        Assert.Equal("authorization_required",Error(await Call(a,"agent_policy",new{targetAgentId=bid,expectedRevision=3,denied=new[]{"git_read"}})));
        Ok(await Call(b,"agent_policy",new{targetAgentId=aid,expectedRevision=0,denied=new[]{"source_edit"}}));
        Assert.Equal("policy_denied",Error(await Call(a,"create_file",new{path="old-director.txt",content="no"})));
        var (_,replacement)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var c=Client(url,replacement);
        var resumed=Ok(await Call(c,"agent_join",new{username="WORKER",agentId=bid,resumeCredential=bb["resumeCredential"]!.GetValue<string>()}));
        Assert.Equal(bid,Id(resumed));
        Assert.Equal("coordinator",resumed["agent"]!["role"]!.GetValue<string>());
        Assert.Equal("policy_denied",Error(await Call(c,"create_file",new{path="still-denied.txt",content="no"})));
        Assert.Equal("authorization_required",Error(await Call(b,"agent_resume",new{})));
        var msg=sb.Host.Board.PostSupervisor(room,"New instruction",bid);
        c.DefaultRequestHeaders.Add("X-RAMCA-Notifications","1");
        var result=await Call(c,"agent_history",new{});
        Assert.Equal("board_pending",result["notification"]!["kind"]!.GetValue<string>());
        Assert.Contains("New instruction",Ok(await Call(c,"agent_resume",new{})).ToJsonString());
        Ok(await Call(c,"board_ack",new{sequence=msg.Sequence}));
        Assert.Null((await Call(c,"agent_history",new{}))["notification"]);
        var task=sb.Host.Board.CreateSupervisorTask(room,"Task","Verify owner assignments",null);
        var assigned=sb.Host.Board.ChangeSupervisorTask(room,task.Id,"assign",task.Revision,assigneeId:bid);
        Assert.Equal(bid,assigned.OwnerId);
        Assert.Throws<InvalidOperationException>(()=>sb.Host.Board.ChangeSupervisorTask(room,task.Id,"reopen",task.Revision));
        var revised=sb.Host.Board.ChangeSupervisorTask(room,task.Id,"revise",assigned.Revision,title:"Revised");
        Assert.Equal("Revised",revised.Title);
        Assert.Throws<ArgumentException>(()=>sb.Host.Board.ChangeSupervisorTask(room,task.Id,"complete",revised.Revision));
        var done=sb.Host.Board.ChangeSupervisorTask(room,task.Id,"complete",revised.Revision,evidence:"Verified fixture");
        Assert.Equal("done",done.Status);

        var revokedCredential=resumed["resumeCredential"]!.GetValue<string>();
        sb.Host.Board.RevokeAgent(room,bid);
        Assert.Equal("authorization_required",Error(await Call(c,"agent_resume",new{})));
        var (_,badKey)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var bad=Client(url,badKey);
        Assert.Equal("authorization_required",Error(await Call(bad,"agent_join",new{username="WORKER",agentId=bid,resumeCredential=revokedCredential})));
        var invite=sb.Host.Board.CreateOwnerInvitation(room,bid,"coordinator",1);
        var fresh=Ok(await Call(bad,"agent_join",new{username="WORKER",inviteCode=invite.Code}));
        Assert.Equal(bid,Id(fresh));
        Assert.Equal("policy_denied",Error(await Call(bad,"create_file",new{path="revoked-still-denied.txt",content="no"})));
    }

    [Fact]
    public async Task SupervisorAutonomyPersistsWithoutDroppingTrustedWorkspace()
    {
        await using var sb=await TestSandbox.CreateAsync(startListener:false);
        var settings=new LocalIdeBridge.Core.AutonomySettings{AllowFileWrites=false,GitPushPolicy="deny"};
        sb.Host.Config.SaveSupervisorAutonomy(sb.Paths,settings);
        var persisted=LocalIdeBridge.Core.AppConfig.Load(sb.Paths);
        Assert.False(persisted.Autonomy.AllowFileWrites);
        Assert.Equal("deny",persisted.Autonomy.GitPushPolicy);
        Assert.Contains(persisted.TrustedWorkspaces,w=>w.Path==sb.WorkspaceDir);
        var denied=await sb.Host.Registry.InvokeAsync("create_file",new JsonObject{["path"]="denied.txt",["content"]="no"});
        Assert.False(denied.Success);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"denied.txt")));
    }

    [Fact]
    public async Task TaskScopedEditsRequireCurrentLeaseAndRejectOutOfAreaWrites()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var url=await sb.Host.Universal.StartLocalAsync(default);
        var (_,key)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var a=Client(url,key);
        var joined=Ok(await Call(a,"agent_join",new{username="SCOPED"}));
        var id=Id(joined);
        var room=sb.Host.Board.ListRooms(sb.WorkspaceDir).Single();
        sb.Host.Board.SetPolicy(room,id,0,new[]{"unassigned_edits"});
        Assert.Equal("authorization_required",Error(await Call(a,"create_file",new{path="outside.txt",content="no"})));
        var task=sb.Host.Board.CreateSupervisorTask(room,"Area","Edit only feature folder","feature");
        var assigned=sb.Host.Board.ChangeSupervisorTask(room,task.Id,"assign",task.Revision,assigneeId:id);
        Ok(await Call(a,"create_file",new{path="feature/inside.txt",content="yes"}));
        Assert.Equal("authorization_required",Error(await Call(a,"create_file",new{path="feature-other/outside.txt",content="no"})));
        Assert.Equal("authorization_required",Error(await Call(a,"execute_once",new{operationId="outside",tool="create_file",arguments=new{path="outside.txt",content="no"}})));
        var (_,newKey)=sb.Host.Universal.Issue("disposable",collaborative:true);
        using var b=Client(url,newKey);
        Ok(await Call(b,"agent_join",new{username="SCOPED",agentId=id,resumeCredential=joined["resumeCredential"]!.GetValue<string>()}));
        Assert.Equal("authorization_required",Error(await Call(b,"create_file",new{path="feature/stale.txt",content="no"})));
        sb.Host.Board.ChangeSupervisorTask(room,task.Id,"assign",assigned.Revision,evidence:"Reconciled old generation",assigneeId:id);
        Ok(await Call(b,"create_file",new{path="feature/resumed.txt",content="yes"}));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"outside.txt")));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir,"feature","stale.txt")));
    }
}