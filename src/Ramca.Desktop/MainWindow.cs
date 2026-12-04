using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Tools;

namespace Ramca.Desktop;

internal sealed partial class MainWindow:Form
{
    private readonly PortablePaths paths;
    private WorkbenchHost? host;
    private WorkbenchHost Host=>host??throw new InvalidOperationException("RAMCA is starting.");
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private readonly ComboBox workspacePicker=Theme.Combo(),roomPicker=Theme.Combo();
    private readonly Label gitBadge=Theme.Label("Git · not inspected",true), serverBadge=Theme.Label("Starting…",true),
        status=Theme.Label("Starting RAMCA…",true,Theme.Small), inspectorText=Theme.Label("No agent selected",true);
    private readonly Panel content=Theme.Surface(Theme.Base), approval=Theme.Surface(Theme.ApprovalSurface);
    private readonly Label approvalText=Theme.Label("",false,Theme.Body);
    private readonly Button approveButton,declineButton,pauseButton,connectButton;
    private readonly Panel sidebar=Theme.Surface(Theme.Bar);
    private readonly FlowLayoutPanel sidebarAgents=Theme.Flow(true);
    private readonly Dictionary<string,Control> pages=new();
    private readonly Dictionary<string,RamcaButton> nav=new();
    private readonly TableLayoutPanel shell;
    private readonly SplitContainer chatSplit=Theme.Split(first:520);
    private readonly ChatPane primaryChat,secondaryChat;
    private readonly RichTextBox inspector=Theme.Reader();
    private Snapshot snapshot=Snapshot.Empty;
    private string page="Chat";
    private string? selectedRoomId;
    private bool selecting,closing,closeReady,loading,actionRunning;
    private int dirty=1,ticks;
    private Task? refreshTask,startTask,actionTask;
    private string? approvalId;
    private string? lastGitWorkspace; private DateTimeOffset statusUntil;
    private readonly bool smoke;
    internal int ExitCode{get;private set;}

    private sealed record Snapshot(string? Workspace,WorkspaceEntry[] Workspaces,BoardRoom[] Rooms,BoardRoom? Room,
        BoardAgent[] Agents,BoardEvent[] Events,IReadOnlyDictionary<string,long> Acks,BoardTask[] Tasks,BoardPin[] Pins,
        EditJournalRecord[] Edits,AgentCandidate[] Candidates,JobRecord[] Jobs,ToolCallRecord[] Calls,SessionRecord[] Sessions,
        GitCheckpointRecord[] Checkpoints)
    {
        internal static Snapshot Empty=new(null,[],[],null,[],[],new Dictionary<string,long>(),[],[],[],[],[],[],[],[]);
    }

    internal MainWindow(PortablePaths paths,bool smoke=false)
    {
        this.paths=paths;this.smoke=smoke;
        Text="RAMCA — Agent workspace";BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;
        AutoScaleMode=AutoScaleMode.Dpi;MinimumSize=new Size(1100,640);Size=new Size(1440,900);
        StartPosition=FormStartPosition.CenterScreen;KeyPreview=true;
        shell=Theme.Rows(49,0,-1,26);Controls.Add(shell);
        var header=Theme.Surface(Theme.Bar);header.Padding=new Padding(14,8,8,6);
        var top=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left=Theme.Flow();left.Controls.Add(Theme.Label("RAMCA",false,Theme.Bold));workspacePicker.Width=240;
        left.Controls.Add(workspacePicker);left.Controls.Add(gitBadge);left.Controls.Add(serverBadge);
        top.Controls.Add(left,0,0);
        var right=Theme.Flow();connectButton=Theme.Button("Connect",()=>OpenConnections(),"connect",true);
        pauseButton=Theme.Button("Pause writes",TogglePause,"pause");
        right.Controls.Add(Theme.Button("Copy invite",async()=>await QuickShare(true),"copy",true));right.Controls.Add(connectButton);right.Controls.Add(pauseButton);
        top.Controls.Add(right,1,0);header.Controls.Add(top);shell.Controls.Add(header,0,0);

        var ap=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Padding=new Padding(12,5,8,4)};
        ap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));ap.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));ap.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        approvalText.AutoSize=false;approvalText.Dock=DockStyle.Fill;approvalText.ForeColor=Theme.WarningText;
        approveButton=Theme.Button("Review approval",ReviewApproval,"check",true);declineButton=Theme.Button("Decline",()=>DecideApproval(false),"close");
        ap.Controls.Add(approvalText,0,0);ap.Controls.Add(approveButton,1,0);ap.Controls.Add(declineButton,2,0);
        approval.Controls.Add(ap);shell.Controls.Add(approval,0,1);approval.Visible=false;

        var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,205));body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        sidebar.Padding=new Padding(9);var sidebarLayout=Theme.Rows(322,-1);
        var navPanel=Theme.Flow(true);navPanel.Dock=DockStyle.Fill;
        foreach(var (name,icon) in new[]{("Workspaces","folder"),("Chat","chat"),("Changes","changes"),("Tasks","tasks"),("Candidates","branch"),("Activity","activity"),("Team","team"),("Settings","settings")})
        {
            var b=(RamcaButton)Theme.Button(name,()=>Navigate(name),icon);
            b.Ghost=true;b.AutoSize=false;b.Size=new Size(185,35);b.Margin=new Padding(0,0,0,4);
            nav[name]=b;navPanel.Controls.Add(b);
        }
        sidebarLayout.Controls.Add(navPanel,0,0);
        var agentScroll=Theme.Surface(Theme.Bar);agentScroll.AutoScroll=true;sidebarAgents.Dock=DockStyle.Top;
        agentScroll.Controls.Add(sidebarAgents);sidebarLayout.Controls.Add(agentScroll,0,1);sidebar.Controls.Add(sidebarLayout);
        body.Controls.Add(sidebar,0,0);content.Padding=new Padding(10);body.Controls.Add(content,1,0);shell.Controls.Add(body,0,2);
        var bottom=Theme.Surface(Theme.Bar);bottom.Padding=new Padding(12,1,8,0);bottom.Controls.Add(status);shell.Controls.Add(bottom,0,3);

        primaryChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(true));
        secondaryChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(false),true);
        chatSplit.Panel1.Controls.Add(primaryChat);chatSplit.Panel2.Controls.Add(secondaryChat);chatSplit.Panel2Collapsed=true;
        var chatPage=Theme.Rows(42,-1);
        var chatHeader=Theme.Flow();chatHeader.Dock=DockStyle.Fill;chatHeader.Controls.Add(Theme.Label("Chatboard",false,Theme.Bold));
        roomPicker.Width=220;chatHeader.Controls.Add(roomPicker);
        chatHeader.Controls.Add(Theme.Button("New room",CreateRoom,"plus"));
        chatHeader.Controls.Add(Theme.Button("Pins",ShowPins,"tasks"));
        chatPage.Controls.Add(chatHeader,0,0);chatPage.Controls.Add(chatSplit,0,1);pages["Chat"]=chatPage;
        workspacePicker.SelectedIndexChanged+=(_,_)=>{if(!selecting&&workspacePicker.SelectedItem is WorkspaceEntry w)SelectWorkspace(w.Path);};
        workspacePicker.DisplayMember="Name";roomPicker.DisplayMember="Name";
        roomPicker.SelectedIndexChanged+=(_,_)=>{if(!selecting&&roomPicker.SelectedItem is BoardRoom r){selectedRoomId=r.Id;InvalidateSnapshot();}};
        timer.Tick+=(_,_)=>Tick();
        Shown+=(_,_)=>{NativeAppearance.Apply(this);startTask=Start();};
        FormClosing+=OnClosing;
                KeyDown+=async(_,e)=>{
            if(!e.Control||host is null||closing)return;
            if(e.KeyCode==Keys.I){e.SuppressKeyPress=true;await QuickShare(!e.Alt);}
            else if(e.KeyCode==Keys.K){e.SuppressKeyPress=true;OpenConnections();}
            else if(e.KeyCode==Keys.R){e.SuppressKeyPress=true;InvalidateSnapshot();}
            else if(e.KeyCode==Keys.D1){e.SuppressKeyPress=true;Navigate("Workspaces");}
            else if(e.KeyCode==Keys.D2){e.SuppressKeyPress=true;Navigate("Chat");}
            else if(e.KeyCode==Keys.D3){e.SuppressKeyPress=true;Navigate("Changes");}
        };
        Navigate("Chat");SetReady(false);
    }

    private async Task Start()
    {
        try
        {
            host=await Task.Run(async()=>{
                var h=new WorkbenchHost(paths);
                try {await h.StartNetworkListenerAsync(lifetime.Token);return h;}
                catch {await h.DisposeAsync();throw;}
            });
            Host.WorkspaceApprovals.SetInteractive(true);
            Host.WorkspaceApprovals.Changed+=InvalidateSnapshot;
            Host.Logger.OnEvent+=OnLogEvent;
            Host.Registry.OnToolCompletedExact+=OnToolCompleted;
            if(closing)return;
            serverBadge.Text="● Online";serverBadge.ForeColor=Theme.SuccessText;
            SetReady(true);SetStatus("Listener "+Host.BoundLocalUrl+" · "+Host.Registry.All.Count+" tools");
            timer.Start();await RefreshSnapshot();
            if(snapshot.Workspace is null)Navigate("Workspaces");
            else if(snapshot.Room is null)
            {
                var ws=snapshot.Workspace;
                await Task.Run(()=>Host.Board.GetOrCreateRoom("Engineering",ws));
                await RefreshSnapshot();
            }
        }
        catch(OperationCanceledException) when(closing){}
        catch(Exception ex)
        {
            ExitCode=1;SetStatus("Startup failed: "+ex.Message,true);serverBadge.Text="Offline";serverBadge.ForeColor=Theme.ErrorText;
                        if(!smoke&&!closing)
            {
                if(MessageBox.Show(this,ex.Message+"\n\nEdit listener and resource settings for the next launch?","RAMCA startup",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes)
                {
                    try
                    {
                        using var lease=WorkbenchHost.AcquirePortableLease(paths);
                        var config=AppConfig.Load(paths);
                        using var dlg=new RestartSettingsDialog(RestartPreferences.Load(paths)??RestartPreferences.From(config),RestartPreferences.Load(paths) is not null);
                        if(dlg.ShowDialog(this)==DialogResult.OK)
                        {
                            if(dlg.Discard)RestartPreferences.Clear(paths);else dlg.Result.Save(paths);
                            MessageBox.Show(this,"Settings saved. Close and reopen RAMCA to try again.","RAMCA");
                        }
                    }
                    catch(Exception recovery){MessageBox.Show(this,recovery.Message,"Startup settings unavailable");}
                }
            }
        }
    }
    private void OnLogEvent(ActivityEvent _)=>InvalidateSnapshot();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long,string> recentExecutionIds=new();
    private void OnToolCompleted(ToolCompletionReceipt receipt)
    {
        if(receipt.Result.ExecutionId is {} id)
        {
            recentExecutionIds[receipt.CallId]=id;
            if(recentExecutionIds.Count>256)
                foreach(var key in recentExecutionIds.Keys.Order().Take(64))recentExecutionIds.TryRemove(key,out _);
        }
        InvalidateSnapshot();
    }
    private void SetReady(bool ready){connectButton.Enabled=ready;pauseButton.Enabled=ready;workspacePicker.Enabled=ready;sidebar.Enabled=ready;}
    private void InvalidateSnapshot()=>Interlocked.Exchange(ref dirty,1);
    private void Tick()
    {
        if(closing||host is null)return;
        RenderApproval();
        ticks++;
        // One bounded snapshot poll for the whole desktop, not per pane or AI.
        // Tool completion, log and local owner actions invalidate immediately. A slow 30s fallback detects external state changes without idle churn.
        if(!loading&&!actionRunning&&(Interlocked.Exchange(ref dirty,0)!=0||ticks%60==0))
            refreshTask=RefreshSnapshot();
    }
    private async Task RefreshSnapshot()
    {
        if(loading||host is null||closing)return;
        loading=true;
        var wanted=selectedRoomId;var ws=Host.Guard.ActiveWorkspace;
        try
        {
            var next=await Task.Run(()=>ReadSnapshot(ws,wanted),lifetime.Token);
            if(closing||Host.Guard.ActiveWorkspace!=ws||selectedRoomId!=wanted){InvalidateSnapshot();return;}
            snapshot=next;selectedRoomId=next.Room?.Id;
            ApplySnapshot(next);
        }
        catch(OperationCanceledException) when(closing){}
        catch(Exception ex){SetStatus("Refresh failed: "+Host.Credentials.Redact(ex.Message),true);}
        finally{loading=false;}
    }
    private Snapshot ReadSnapshot(string? ws,string? roomId)
    {
        var workspaces=Host.Config.TrustedWorkspaces.ToArray();
        if(ws is null||!Directory.Exists(ws))return Snapshot.Empty with{Workspace=ws,Workspaces=workspaces};
        var rooms=Host.Board.ListRooms(ws,100).ToArray();
        var room=rooms.FirstOrDefault(r=>r.Id==roomId)??rooms.FirstOrDefault(r=>r.Name=="Engineering")??rooms.FirstOrDefault();
        var candidates=Host.Candidates.ListForSupervisor(ws).ToArray();
        var roots=new[]{ws}.Concat(candidates.OrderByDescending(c=>c.State!="archived").ThenByDescending(c=>c.UpdatedUtc)
            .Take(255).Select(c=>Path.Combine(paths.SandboxDir,"ramca-candidates",c.Id))).ToArray();
        return new Snapshot(ws,workspaces,rooms,room,
            room is null?[]:Host.Board.ListAgents(room,100).ToArray(),
            room is null?[]:Host.Board.ReadLatestEvents(room,100).ToArray(),
            room is null?new Dictionary<string,long>():Host.Board.ListAcknowledgments(room),
            room is null?[]:Host.Board.ListTasks(room,100).ToArray(),
            room is null?[]:Host.Board.ListPins(room,100).ToArray(),
            Host.Database.ListRecentEdits(limit:100,workspaces:roots).ToArray(),candidates,
            Host.Database.ListJobs(limit:100,includeResult:false,workspaces:roots).ToArray(),
            Host.Database.ListToolCalls(limit:100,workspaces:roots).ToArray(),Host.Database.ListSessions(limit:100,workspaces:roots).ToArray(),
            Host.Database.ListWorkspaceGitCheckpoints(ws,50).ToArray());
    }
    private static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private string AgentName(string id)=>snapshot.Agents.FirstOrDefault(a=>a.Id==id)?.Name??(id.StartsWith("agent_")?id:"Local / unattributed");
    private string RelativeCandidate(string ws)=>snapshot.Candidates.FirstOrDefault(c=>Same(Path.Combine(paths.SandboxDir,"ramca-candidates",c.Id),ws))?.Title??"Shared";
    private void ApplySnapshot(Snapshot s)
    {
        selecting=true;
        try
        {
            if(!workspacePicker.Items.Cast<WorkspaceEntry>().Select(w=>(w.Name,w.Path)).SequenceEqual(s.Workspaces.Select(w=>(w.Name,w.Path))))
            {workspacePicker.Items.Clear();workspacePicker.Items.AddRange(s.Workspaces);}
            workspacePicker.SelectedIndex=Array.FindIndex(s.Workspaces,w=>Same(w.Path,s.Workspace));
            if(!roomPicker.Items.Cast<BoardRoom>().SequenceEqual(s.Rooms)){roomPicker.Items.Clear();roomPicker.Items.AddRange(s.Rooms);}
            roomPicker.SelectedIndex=Array.FindIndex(s.Rooms,r=>r.Id==s.Room?.Id);
        }finally{selecting=false;}
        primaryChat.UpdateState(s.Room,s.Agents,s.Events,s.Acks);
        if(!chatSplit.Panel2Collapsed)secondaryChat.UpdateState(s.Room,s.Agents,s.Events,s.Acks);
        UpdateSidebar(s.Agents);
        UpdatePages();
        pauseButton.Text=Host.Registry.IsPaused?"Resume writes":"Pause writes";
        serverBadge.Text=Host.Registry.IsPaused?"● Paused":"● Online";
        serverBadge.ForeColor=Host.Registry.IsPaused?Theme.WarningText:Theme.SuccessText;
        if(!Same(lastGitWorkspace,s.Workspace)){lastGitWorkspace=s.Workspace;gitBadge.Text="Git · refresh in Workspaces";}
        if(DateTimeOffset.UtcNow>=statusUntil){status.ForeColor=Theme.Muted;status.Text=$"{s.Agents.Length} registered agents  ·  {s.Jobs.Count(j=>j.Status is "running" or "queued")} active jobs  ·  {Host.Universal.ActiveSessionCount} public keys  ·  {Host.Registry.TotalInvocations} calls";}
    }
    private string sidebarSignature="";
    private void UpdateSidebar(BoardAgent[] agents)
    {
        var sig=string.Join("|",agents.Select(a=>a.Id+a.Name+a.Role+a.Generation));
        if(sig==sidebarSignature)return;sidebarSignature=sig;
        foreach(Control c in sidebarAgents.Controls.Cast<Control>().ToArray())c.Dispose();
        sidebarAgents.Controls.Clear();sidebarAgents.Controls.Add(Theme.Label("TEAM",true,Theme.Small));
        foreach(var a in agents)
        {
            var b=Theme.Button(a.Name,()=>{Navigate("Chat");primaryChat.SelectAgent(a.Id);},"team");
            ((RamcaButton)b).Ghost=true;b.AutoSize=false;b.Size=new Size(178,32);sidebarAgents.Controls.Add(b);
            sidebarAgents.Controls.Add(Theme.Label(a.Role+" · registered",true,Theme.Small));
        }
        if(agents.Length==0)sidebarAgents.Controls.Add(Theme.Label("No agents registered",true,Theme.Small));
    }
    private void Navigate(string name)
    {
        if(!pages.TryGetValue(name,out var view))
        {
            view=CreatePage(name);pages.Add(name,view);
        }
        page=name;content.SuspendLayout();
        foreach(Control c in content.Controls)c.Visible=false;
        if(!content.Controls.Contains(view)){view.Dock=DockStyle.Fill;content.Controls.Add(view);}
        view.Visible=true;view.BringToFront();content.ResumeLayout();
        foreach(var (n,b) in nav){b.Selected=n==name;b.Invalidate();}
        UpdatePages();
    }
    private void ToggleSplit(bool value)
    {
        chatSplit.Panel2Collapsed=!value;
        if(value)secondaryChat.UpdateState(snapshot.Room,snapshot.Agents,snapshot.Events,snapshot.Acks);
    }
    private void SelectWorkspace(string path)
    {
        if(host is null||closing)return;
        try{Host.Guard.SelectWorkspace(path);selectedRoomId=null;snapshot=Snapshot.Empty with{Workspace=path,Workspaces=Host.Config.TrustedWorkspaces.ToArray()};ApplySnapshot(snapshot);InvalidateSnapshot();SetStatus("Viewing "+path);}
        catch(Exception ex){SetStatus(ex.Message,true);}
    }
    private async Task QuickShare(bool collaborative)
    {
        await RunAction(async()=>{
            var ws=RequireWorkspace();
            SetStatus("Preparing authenticated HTTPS invitation…");
            var invitation=await Host.Universal.ShareAsync(ws,lifetime.Token,collaborative,snapshot.Room?.Name??"Engineering");
            try{Clipboard.SetText(invitation.Instructions);}
            catch{invitation.Access.Revoke();throw;}
            SetStatus("Invitation copied. Paste privately into an HTTP-capable AI chat.");
        });
    }
    private void TogglePause()
    {
        if(host is null)return;Host.Registry.IsPaused=!Host.Registry.IsPaused;
        pauseButton.Text=Host.Registry.IsPaused?"Resume writes":"Pause writes";
        SetStatus(Host.Registry.IsPaused?"New mutation calls paused; existing jobs may continue.":"New mutation calls resumed.");InvalidateSnapshot();
    }
    private void SetStatus(string text,bool error=false)
    {
        if(IsDisposed)return;statusUntil=DateTimeOffset.UtcNow.AddSeconds(error?20:8);status.Text=text;status.ForeColor=error?Theme.ErrorText:Theme.Muted;
    }
    private async Task<bool> RunAction(Func<Task> action)
    {
        if(closing||host is null||actionRunning)return false;
        actionRunning=true;UseWaitCursor=true;
        try
        {
            actionTask=action();await actionTask;return true;
        }
        catch(OperationCanceledException) when(closing){return false;}
        catch(Exception ex){SetStatus(Host.Credentials.Redact(ex.Message),true);if(!closing&&!smoke)MessageBox.Show(this,Host.Credentials.Redact(ex.Message),"RAMCA",MessageBoxButtons.OK,MessageBoxIcon.Warning);return false;}
        finally{actionTask=null;actionRunning=false;UseWaitCursor=false;InvalidateSnapshot();}
    }
    private async Task<ToolResult> Invoke(string workspace,string tool,JsonObject args,bool mutate=false)
    {
        var result=await Task.Run(()=>Host.Registry.InvokeClientAsync(tool,args,workspace,mutate?"desktop_"+Guid.NewGuid().ToString("N"):null,lifetime.Token));
        if(!result.Success)throw new InvalidOperationException(result.ErrorCode+": "+result.Summary);
        return result;
    }
    private static JsonNode? Data(ToolResult result)=>JsonSerializer.SerializeToNode(result.Data,AppConfig.JsonOptions);
    private string RequireWorkspace()=>snapshot.Workspace??throw new InvalidOperationException("Select a trusted workspace.");
    private BoardRoom RequireRoom()=>snapshot.Room??throw new InvalidOperationException("Create or select a board room.");
    private Task<bool> PostMessage(BoardRoom room,string message,string? target)=>RunAction(async()=>{
        await Task.Run(()=>Host.Board.PostSupervisor(room,message,target),lifetime.Token);
        SetStatus("Message saved. Agent receives it on a supported board read.");
    });
    private async Task<IReadOnlyList<BoardEvent>> LoadOlder(BoardRoom room,int offset)
    {
        if(host is null||closing)return [];
        try{return await Task.Run(()=>Host.Board.ReadLatestEvents(room,100,offset),lifetime.Token);}
        catch(Exception ex){SetStatus(Host.Credentials.Redact(ex.Message),true);return [];}
    }
    private async void CreateRoom()
    {
        if(host is null)return;
        var name=Dialogs.Ask(this,"New room","Room name", "Engineering",80);if(name is null)return;
        await RunAction(async()=>{var ws=RequireWorkspace();var room=await Task.Run(()=>Host.Board.GetOrCreateRoom(name,ws));selectedRoomId=room.Id;});
    }
    private void RenderApproval()
    {
        var pending=Host.WorkspaceApprovals.Pending;
        if(pending is null&&Host.WorkspaceApprovals.Blocked)
        {
            approvalId=null;approval.Visible=true;shell.RowStyles[1].Height=48;
            approvalText.Text="Workspace requests paused after a declined or expired request.";
            approveButton.Text="Re-enable requests";approveButton.Enabled=true;declineButton.Visible=false;return;
        }
        approveButton.Text="Review approval";declineButton.Visible=true;
        if(pending is null)
        {approvalId=null;approval.Visible=false;shell.RowStyles[1].Height=0;return;}
        approvalId=pending.Id;approval.Visible=true;shell.RowStyles[1].Height=48;
        var remaining=Math.Max(0,Host.WorkspaceApprovals.Remaining(pending).TotalSeconds);
        approvalText.Text=$"{(pending.Kind=="integration"?"Candidate integration":"Workspace trust")}  ·  {pending.Alias}  ·  {Math.Ceiling(remaining)}s remaining";
        approveButton.Enabled=remaining>0;declineButton.Enabled=remaining>0;
    }
    private void ReviewApproval()
    {
        if(host is null)return;
        if(Host.WorkspaceApprovals.Pending is not {} p)
        {
            Host.WorkspaceApprovals.Rearm();RenderApproval();SetStatus("Workspace requests re-enabled; every addition still requires approval.");return;
        }
        var text=p.Path+"\n\n"+p.Alias+"\n"+(p.Details??"Grant access only to this exact trusted folder.");
        if(Dialogs.Confirm(this,"Review "+p.Kind,text,"Approve exact request"))
        {
            if(!Host.WorkspaceApprovals.Decide(p.Id,true))SetStatus("Approval expired or changed. Nothing authorized.",true);
            InvalidateSnapshot();
        }
    }
    private void DecideApproval(bool allow)
    {
        if(host is null||approvalId is not {} id)return;
        if(!Host.WorkspaceApprovals.Decide(id,allow))SetStatus("Request no longer pending.",true);
        RenderApproval();InvalidateSnapshot();
    }
    private async void OnClosing(object? sender,FormClosingEventArgs e)
    {
        if(closeReady)return;
        e.Cancel=true;if(closing)return;
        if(!smoke&&host is not null&&!Dialogs.Confirm(this,"Close RAMCA","Closing revokes public access and stops owned jobs and processes. Saved edits and board history remain.","Close RAMCA"))return;
        closing=true;timer.Stop();SetReady(false);content.Enabled=false;lifetime.Cancel();
        try
        {
            if(startTask is not null)await startTask;
            if(refreshTask is not null)await refreshTask;
            if(actionTask is not null){try{await actionTask;}catch{}}
            if(host is not null)
            {
                host.WorkspaceApprovals.Changed-=InvalidateSnapshot;host.Logger.OnEvent-=OnLogEvent;host.Registry.OnToolCompletedExact-=OnToolCompleted;
                await host.DisposeAsync();host=null;
            }
        }
        catch(Exception ex){ExitCode=1;if(!smoke)MessageBox.Show(this,ex.Message,"Shutdown error");}
        finally{closeReady=true;timer.Dispose();lifetime.Dispose();Close();}
    }

    // Internal smoke harness: exercises the actual UI against a disposable host.
    internal bool ReadyForSmoke=>host is not null&&!loading&&serverBadge.Text.StartsWith("●");
    internal WorkbenchHost SmokeHost=>Host;
    internal void SmokeNavigate(string name)=>Navigate(name);
    internal async Task SmokeRefreshSnapshot()=>await RefreshSnapshot();
    internal void SmokeSplit()=>ToggleSplit(true);
    internal async Task SmokeSend(string id,string message)=>await primaryChat.SmokeSend(id,message);
    internal string SmokeHistory=>primaryChat.SmokeHistory;
    internal void SmokeApprove(bool allow){RenderApproval();DecideApproval(allow);}
}
