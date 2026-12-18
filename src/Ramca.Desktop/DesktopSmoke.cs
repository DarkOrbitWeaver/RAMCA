using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

// Explicit opt-in, isolated home, loopback only. Never uses the live portable state.
internal static class DesktopSmoke
{
    internal static int Run(string directory,string preset="graphite")
    {
        var root=Path.GetFullPath(directory);
        if(Directory.Exists(root)||File.Exists(root))return 2;
        Directory.CreateDirectory(root);
        var output=Path.Combine(root,"smoke-result.txt");
        var paths=new PortablePaths(root);
        paths.EnsureDirectories();
        var ws=Path.Combine(paths.SandboxDir,"fixture");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws,"sample.txt"),"Original\n");
        var cfg=new AppConfig{DesktopTheme=preset};Theme.ApplyPreset(preset);
        cfg.Connection.Port=0;cfg.Connection.ListenHost="127.0.0.1";
        var passed=new List<string>();
        try
        {
            using(WorkbenchHost.AcquirePortableLease(paths))
            {
                using var setup=new SetupDialog(paths,cfg){ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-16000,-16000)};
                setup.Shown+=(_,_)=>setup.BeginInvoke(new Action(()=>setup.SmokeFinish(ws,"Fixture",preset)));
                using var wizardTimeout=new System.Windows.Forms.Timer{Interval=10000};
                wizardTimeout.Tick+=(_,_)=>{wizardTimeout.Stop();setup.Close();};
                wizardTimeout.Start();
                Require(setup.ShowDialog()==DialogResult.OK,"First-run wizard accepted the explicitly trusted fixture");
                wizardTimeout.Stop();
                var saved=AppConfig.Load(paths);
                Require(saved.SetupCompleted&&saved.TrustedWorkspaces.Single().Path==ws&&saved.DesktopTheme==preset,"First-run settings persisted");
                var extra=Path.Combine(paths.SandboxDir,"second-project");
                Directory.CreateDirectory(extra);
                saved.AddTrustedWorkspace(extra,"Second");saved.Save(paths);
                WorkspaceRemoval.Toggle(paths,extra);
                Require(WorkspaceRemoval.Apply(paths,saved) is null&&!saved.TrustedWorkspaces.Any(w=>w.Path==extra)&&Directory.Exists(extra),"Offline trust removal preserves files");
                var staged=RestartPreferences.From(saved) with{Port=43170,Jobs=3};
                staged.Save(paths);RestartPreferences.Apply(paths,saved);
                Require(saved.Resources.MaxConcurrentJobs==3&&RestartPreferences.Load(paths) is null,"Next-launch settings applied and consumed");
                saved.Connection.Port=0;saved.Save(paths);
                passed.Add("First-run wizard, deferred trust removal and restart preferences verified.");
            }
        }
        catch(Exception ex){File.WriteAllText(output,"FAIL setup: "+ex);return 1;}
        int code=1;
        using var form=new MainWindow(paths,true){ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-16000,-16000)};
        using var timeout=new System.Windows.Forms.Timer{Interval=90000};
        timeout.Tick+=(_,_)=>{timeout.Stop();File.WriteAllText(output,"TIMEOUT\n"+string.Join("\n",passed));form.Close();};
        form.Shown+=async(_,_)=>{
            try
            {
                var start=Stopwatch.StartNew();
                while(!form.ReadyForSmoke&&start.Elapsed<TimeSpan.FromSeconds(15))await Task.Delay(100);
                Require(form.ReadyForSmoke,"Host online");
                var h=form.SmokeHost;passed.Add("Host started in isolated portable home.");
                await form.SmokeRefreshSnapshot();
                var localAsset=Path.Combine(root,"downloaded-fixture.bin");
                var localBytes=new byte[]{0,255,42,128,0,13,10};
                File.WriteAllBytes(localAsset,localBytes);
                await form.SmokeImportArtifact(localAsset,"Imports/fixture.bin");
                Require(File.ReadAllBytes(Path.Combine(ws,"Imports/fixture.bin")).SequenceEqual(localBytes),"Owner-selected binary import");
                Require(h.Database.ListRecentEdits(limit:10).Any(e=>e.Operation=="artifact_upload"),"Import is journaled");
                await form.SmokeRefreshSnapshot();
                await form.SmokeInspectArtifact(h.Database.ListRecentEdits(limit:10).First(e=>e.Operation=="artifact_upload").EditId);
                passed.Add("Owner-selected binary import and file details (without text diff controls) verified.");
                var url=await h.Universal.StartLocalAsync(default);
                var (_,key)=h.Universal.Issue("Fixture",collaborative:true);
                var (_,key2)=h.Universal.Issue("Fixture",collaborative:true);
                using var client=Client(url,key);
                using var second=Client(url,key2);
                var a=await Call(client,"agent_join",new{username="FIXTURE-LEAD"});
                var b=await Call(second,"agent_join",new{username="FIXTURE-WORKER"});
                var room=h.Board.ListRooms(ws).Single();
                var id=a["agent"]!["id"]!.GetValue<string>();
                var workerId=b["agent"]!["id"]!.GetValue<string>();
                var (_,observerKey)=h.Universal.Issue("Fixture",collaborative:true);
                using var observer=Client(url,observerKey);
                await Call(observer,"agent_join",new{username="FIXTURE-OBSERVER"});
                await Call(client,"board_post",new{kind="status",body="I will test the candidate's behavior and timing.\n\n- Review the existing baseline.\n- Keep work isolated until the results agree.",requestId="public-intro"});
                await Call(second,"board_post",new{kind="blocker",body="The existing test does not cover the edge case. I will add a reproducible fixture before changing the implementation.",requestId="public-blocker"});
                const string escaped="Exact literal: {json} \\path π — no formatting injection.";
                await Call(client,"board_post",new{kind="decision",body="Compare both candidates with the same input.\n\n"+escaped+"\n\n"+string.Join(" ",Enumerable.Repeat("Preserve all message text during wrapping and resizing.",18)),requestId="public-long"});
                await Call(client,"board_post",new{body="Peer-only proposal: use the smaller isolated candidate.",targetAgentId=workerId,requestId="peer-proposal"});
                await Call(second,"board_post",new{kind="review_request",body="Peer-only objection: verify the performance evidence first.",targetAgentId=id,requestId="peer-reply"});
                Require((await Call(second,"board_sync",new{})).ToJsonString().Contains("Peer-only proposal"),"Direct peer message delivered");
                Require(!(await Call(observer,"board_sync",new{})).ToJsonString().Contains("Peer-only proposal"),"Unrelated agent cannot read peer message");
                var message=h.Board.PostSupervisor(room,"Verify the shared file.",id);
                var reply=await Call(client,"board_post",new{body="Private reply",targetAgentId="owner",requestId="reply"});
                var inbox=await Call(client,"board_sync",new{includeSnapshot=true});
                Require(inbox.ToJsonString().Contains("Verify the shared file."),"Owner message received");
                var other=await Call(second,"board_sync",new{includeSnapshot=true});
                Require(!other.ToJsonString().Contains("Private reply")&&!other.ToJsonString().Contains("Verify the shared file."),"Private messages isolated");
                await Call(client,"board_ack",new{sequence=message.Sequence});
                h.Board.CreateSupervisorTask(room,"Fixture task","Verify real application behavior",null);
                h.Board.SaveSupervisorPin(room,"rule","Fixture pin","Do not touch real projects.");
                var read=await Call(client,"read_file",new{path="sample.txt"});
                var edit=await Call(client,"replace_range",new{path="sample.txt",startLine=1,endLine=1,newText="Changed",expectedSha256=read["sha256"]!.GetValue<string>()});
                Require(File.ReadAllText(Path.Combine(ws,"sample.txt")).StartsWith("Changed"),"Agent edit");
                await form.SmokeRefreshSnapshot();
                form.SmokeResize(940,720);
                form.SmokeSelectPublicMessages();
                await form.SmokeRefreshSnapshot();
                Require(form.SmokeHistory.Contains(escaped)&&form.SmokeHistory.Contains("Preserve all message text")&&!form.SmokeHistory.Contains("Peer-only proposal"),"Readable public transcript preserves literal and long text without leaking peer messages");
                using(var screenshot=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
                {
                    form.DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                    screenshot.Save(Path.Combine(root,"Chat-public.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                form.SmokeSelectPeerDiscussions();
                Require(form.SmokeReadOnlyPeerView&&form.SmokeHistory.Contains("FIXTURE-LEAD")&&form.SmokeHistory.Contains("FIXTURE-WORKER")&&form.SmokeHistory.Contains("Peer-only proposal")&&form.SmokeHistory.Contains("Peer-only objection")&&!form.SmokeHistory.Contains("Private reply"),"Owner peer transcript is separate, correctly attributed and read-only");
                using(var screenshot=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
                {
                    form.DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                    screenshot.Save(Path.Combine(root,"Chat-peer.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                form.SmokeResize(650,480);
                form.SmokeSelectPublicMessages();
                await Task.Delay(100);
                Require(form.SmokeHistory.Contains(escaped)&&form.SmokeChatAtTail,"Compact chat retains wrapped literal text and follows the newest message");
                using(var screenshot=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
                {
                    form.DrawToBitmap(screenshot,new Rectangle(Point.Empty,screenshot.Size));
                    screenshot.Save(Path.Combine(root,"Chat-compact.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                form.SmokeResize(940,720);
                passed.Add("Public and peer-only transcripts, literal RTF escaping, responsive chat layout and observer privacy verified.");
                form.SmokeSplit();
                await form.SmokeRefreshSnapshot();
                await form.SmokeSend(id,"Sent through actual desktop composer");
                await form.SmokeRefreshSnapshot();
                Require(form.SmokeHistory.Contains("Private reply")&&form.SmokeHistory.Contains("Sent through actual desktop composer"),"Private chat pane uses real messages");
                Require((await Call(client,"board_sync",new{})).ToJsonString().Contains("Sent through actual desktop composer"),"UI message delivered via board");
                var request=h.WorkspaceApprovals.RequestIntegrationAsync(ws,"fixture-candidate","Disposable approval test",default);
                Require(h.WorkspaceApprovals.Pending is not null,"Approval pending");
                form.SmokeApprove(false);
                Require(!(await request).Success,"UI decline resolves request without permission");
                var secondRequest=h.WorkspaceApprovals.RequestIntegrationAsync(ws,"fixture-candidate-2","Disposable approval test",default);
                form.SmokeApprove(true);
                Require((await secondRequest).Success,"UI approval resolves exact request");
                passed.Add("Desktop composer, private history and approve/decline handlers verified.");
                // Exercise the new activity-first entry points against actual receipts.
                await Call(client,"read_file",new{path="sample.txt"});
                await Call(client,"read_file",new{path="sample.txt"});
                await form.SmokeTimeline(edit["editId"]!.GetValue<string>());
                passed.Add("Timeline opens an exact edit directly and expands grouped inspection receipts.");
                form.SmokeTransientMenu();
                form.SmokeStatusBounds();
                passed.Add("Context menu lifetime and status bar bounds verified.");
                form.SmokeResize(650,480);
                await Task.Delay(100);
                form.SmokeStatusBounds();
                using(var narrow=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
                {
                    form.DrawToBitmap(narrow,new Rectangle(Point.Empty,narrow.Size));
                    narrow.Save(Path.Combine(root,"Home-narrow.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                passed.Add("Rendered compact timeline at 650 x 480.");
                form.SmokeResize(940,720);
                string[] pages = ["Home", "Workspaces", "Chat", "Team", "Tasks", "Changes", "Candidates", "Console", "Activity", "Settings"];
                foreach (var page in pages)
                {
                    form.SmokeNavigate(page);
                    await Task.Delay(100);
                    using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(root, page + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    passed.Add("Rendered " + page + " from live fixture state.");
                }
                await form.SmokeInspectAndUndo(edit["editId"]!.GetValue<string>());
                Require(File.ReadAllText(Path.Combine(ws,"sample.txt"))=="Original\n","Owner undo restored verified snapshot");
                passed.Add("Authenticated named edits, private reply, task, pin, and owner undo verified.");
                var otherRoom=h.Board.GetOrCreateRoom("Research",ws);
                var (_,researchKey)=h.Universal.Issue("Fixture",collaborative:true,roomName:otherRoom.Name);
                using var research=Client(url,researchKey);
                var joined=await Call(research,"agent_join",new{username="FIXTURE-LEAD"});
                Require(h.Board.ListAgents(otherRoom,100).Any(x=>x.Name=="FIXTURE-LEAD"),"Room-pinned invitation");
                var researchHistory=await Call(research,"board_sync",new{includeSnapshot=true});
                Require(!researchHistory.ToJsonString().Contains("Verify the shared file."),"Room-specific messages isolated");
                var invitation=h.Board.CreateOwnerInvitation(otherRoom,joined["agent"]!["id"]!.GetValue<string>(),"coordinator",1);
                var (_,replacementKey)=h.Universal.Issue("Fixture",collaborative:true,roomName:otherRoom.Name);
                using var replacement=Client(url,replacementKey);
                var rejoined=await Call(replacement,"agent_join",new{username="FIXTURE-LEAD",inviteCode=invitation.Code});
                Require(rejoined["agent"]!["id"]!.GetValue<string>()==joined["agent"]!["id"]!.GetValue<string>(),"Resume exact identity in selected room");
                passed.Add("Room-bound invitations and non-default room resume verified.");
                var command=await h.Registry.InvokeAsync("run_command",new JsonObject{["command"]="dotnet",["arguments"]=new JsonArray("--version")});
                Require(command.Success&&command.ExecutionId is not null,"Fixture command completed");
                await form.SmokeAutomaticActivityOutput(command.ExecutionId!);
                passed.Add("Activity selection loads output automatically and retains it through refresh.");
                form.SmokeNavigate("Settings");
                await Task.Delay(2000); // Separate rendering/startup activity from the idle sample.
                using(var process=Process.GetCurrentProcess())
                {
                    process.Refresh();var cpu=process.TotalProcessorTime;var elapsed=Stopwatch.StartNew();
                    await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("RAMCA_QA_IDLE_SECONDS"),out var idle)?Math.Clamp(idle,5,45)*1000:5000);process.Refresh();
                    var cpuSeconds=(process.TotalProcessorTime-cpu).TotalSeconds;
                    passed.Add($"Measured idle desktop: working set {process.WorkingSet64/1048576.0:F1} MiB, private bytes {process.PrivateMemorySize64/1048576.0:F1} MiB, CPU {100*cpuSeconds/elapsed.Elapsed.TotalSeconds:F2}% of one logical core over {elapsed.Elapsed.TotalSeconds:F2}s.");
                }
                code=0;
            }
            catch(Exception ex){passed.Add("FAIL: "+ex.GetType().Name+": "+ex.Message+"\n"+ex.StackTrace);}
            finally{File.WriteAllText(output,string.Join("\n",passed));timeout.Stop();form.Close();}
        };
        timeout.Start();Application.Run(form);
        return code==0?form.ExitCode:code;
    }
    private static void Require(bool condition,string label){if(!condition)throw new InvalidOperationException(label);}
    private static HttpClient Client(string url,string key)
    {
        var c=new HttpClient{BaseAddress=new Uri(url.TrimEnd('/')+"/"),Timeout=TimeSpan.FromSeconds(10)};
        c.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);return c;
    }
    private static async Task<JsonNode> Call(HttpClient c,string tool,object args)
    {
        using var response=await c.PostAsJsonAsync("api/v1/tools/"+tool+"/invoke",args);
        var json=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Require(json["success"]?.GetValue<bool>()==true,tool+": "+json["summary"]?.ToString());
        return json["data"]??new JsonObject();
    }
}
