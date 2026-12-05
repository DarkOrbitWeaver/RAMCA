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
    private readonly Pill serverPill=new("Starting…",Tone.Muted,true),gitPill=new("Git · not checked",Tone.Muted);
    private readonly Label status=Theme.Label("Starting RAMCA…",true,Theme.Small),statusRight=Theme.Label("",true,Theme.Small),endpointLabel=Theme.Label("",true,Theme.Small);
    private readonly IconView statusIcon=new("info",Tone.Muted,16){Soft=false};
    private readonly Panel content=Theme.Surface(Theme.Base),approval=Theme.Surface(Theme.ApprovalSurface);
    private readonly Label approvalText=Theme.Label("",false,Theme.Body);
    private readonly IconView approvalIcon=new("shield",Tone.Warning,30);
    private readonly RamcaButton approveButton,declineButton,pauseButton,inviteButton,paletteButton,newRoomButton,sidebarToggle,publicSwitch,publicKeysButton;
    private Task? publicAccessTask;
    private readonly Panel sidebar=Theme.Surface(Theme.Bar);
    private readonly FlowLayoutPanel navPanel=Theme.Flow(true),sidebarAgents=Theme.Flow(true);
    private readonly Dictionary<string,Control> pages=new();
    private readonly Dictionary<string,RamcaButton> nav=new();
    private readonly List<Label> navHeaders=[];
    private readonly TableLayoutPanel shell,body;
    private readonly SplitContainer chatSplit=Theme.Split(first:560);
    private readonly ChatPane primaryChat,secondaryChat;
    private readonly Toast toast=new();
    private Snapshot snapshot=Snapshot.Empty;
    private string page="Home";
    private string? selectedRoomId;
    private bool selecting,closing,closeReady,loading,actionRunning,sidebarCompact;
    private int dirty=1,ticks;
    private Task? refreshTask,startTask,actionTask;
    private string? approvalId;
    private string? approvalSignature;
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

    // Navigation is grouped by intent (work / run / manage) and every entry has a shortcut.
    private static readonly (string Name,string Icon,string Group,string Key,string Tip)[] NavItems=
    [
        ("Home","home","WORK","Ctrl+1","Everything at a glance: live feed, agents and what needs you"),
        ("Chat","chat","WORK","Ctrl+2","Board conversations with everyone or one agent"),
        ("Tasks","board","WORK","Ctrl+3","Task board: open, in progress, blocked and done"),
        ("Changes","diff","WORK","Ctrl+4","Every journaled edit with diffs and safe undo"),
        ("Candidates","branch","WORK","Ctrl+5","Private worktrees submitted for review and integration"),
        ("Console","terminal","RUN","Ctrl+6","Run shell commands in the selected workspace"),
        ("Activity","activity","RUN","Ctrl+7","All jobs, tool calls, errors, sessions and Git checkpoints"),
        ("Team","team","MANAGE","Ctrl+8","Agents, roles, permissions and invitations"),
        ("Workspaces","folder","MANAGE","Ctrl+9","Trusted project folders"),
        ("Settings","settings","MANAGE","Ctrl+,","Connection, autonomy, appearance and resources"),
    ];

    private static bool SecondaryPage(string name) => name is "Candidates" or "Console" or "Workspaces";
    private static string PageLabel(string name) => name switch
    {
        "Home" => "Overview", "Team" => "Agents", "Candidates" => "Proposed changes",
        "Workspaces" => "Projects", _ => name
    };
    private static string ParentPage(string name) => name switch
    {
        "Candidates" => "Changes", "Console" => "Activity", "Workspaces" => "Home", _ => name
    };

    internal MainWindow(PortablePaths paths,bool smoke=false)
    {
        this.paths=paths;this.smoke=smoke;
        Text="RAMCA";BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;
        AutoScaleMode=AutoScaleMode.Dpi;MinimumSize=new Size(1060,680);Size=new Size(1280,840);
        StartPosition=FormStartPosition.CenterScreen;KeyPreview=true;
        Theme.BlockedNotice=reason=>SetStatus(reason,Tone.Warning);
        shell=Theme.Rows(56,0,-1,28);Controls.Add(shell);Controls.Add(toast);

        // Header: context (workspace › room) on the left, state + the few global actions on the right.
        var header=Theme.Surface(Theme.Bar);header.Padding=new Padding(12,10,10,8);
        var top=Theme.Cols(-1,Theme.Auto);
        var left=Theme.Flow();
        var logo=new IconView("logo",Tone.Accent,24){Soft=false,Margin=new Padding(0,5,8,0)};left.Controls.Add(logo);
        var brand=Theme.Label("RAMCA",false,Theme.Title);brand.Margin=new Padding(0,6,18,0);left.Controls.Add(brand);
        workspacePicker.Width=190;workspacePicker.Margin=new Padding(0,4,0,0);
        Theme.Tip(workspacePicker,"Workspace you are viewing. Connected agents stay pinned to their own workspace.");left.Controls.Add(workspacePicker);
        left.Controls.Add(Theme.IconButton("folder",()=>{if(host is not null)Navigate("Workspaces");},"Manage trusted projects"));
        var chevron=Theme.Label("›",true,Theme.Title);chevron.Margin=new Padding(8,4,8,0);left.Controls.Add(chevron);
        roomPicker.Width=132;roomPicker.Margin=new Padding(0,4,4,0);
        Theme.Tip(roomPicker,"Board room. Chat, tasks, team and pins belong to the selected room.");left.Controls.Add(roomPicker);
        newRoomButton=Theme.IconButton("plus",CreateRoom,"New room…");left.Controls.Add(newRoomButton);
        top.Controls.Add(left,0,0);
        var right=Theme.Flow();
        Theme.Tip(serverPill,"Listener state. Paused means new write operations are refused until you resume.");
        right.Controls.Add(serverPill);
        publicSwitch=Theme.Button("Public off",TogglePublicAccess,"lock",ButtonKind.Secondary,"Disable or enable public invitations. Private ChatGPT and local owner clients are unaffected.");
        publicKeysButton=Theme.IconButton("key",OpenPublicKeys,"Manage public invitation keys");
        right.Controls.Add(publicSwitch);right.Controls.Add(publicKeysButton);
        paletteButton=Theme.IconButton("search",OpenPalette,"Find anything (Ctrl+K)",ButtonKind.Secondary);
        pauseButton=Theme.IconButton("pause",TogglePause,"Pause new write operations for every agent (Ctrl+Shift+P)",ButtonKind.Secondary);
        inviteButton=Theme.Button("Connect",OpenConnections,"invite",ButtonKind.Primary,"Connect an assistant or manage existing connections");
        right.Controls.Add(paletteButton);right.Controls.Add(pauseButton);right.Controls.Add(inviteButton);
        top.Controls.Add(right,1,0);header.Controls.Add(top);shell.Controls.Add(header,0,0);

        // Approval banner (hidden unless something needs an owner decision).
        var ap=Theme.Cols(Theme.Auto,-1,Theme.Auto,Theme.Auto);ap.Padding=new Padding(14,8,10,8);
        approvalIcon.Margin=new Padding(0,2,12,0);
        approvalText.AutoSize=false;approvalText.Dock=DockStyle.Fill;approvalText.ForeColor=Theme.WarningText;approvalText.TextAlign=ContentAlignment.MiddleLeft;
        approveButton=Theme.Button("Review & approve…",ReviewApproval,"check",ButtonKind.Success,"Inspect the exact request, then approve it");
        declineButton=Theme.Button("Decline",()=>DecideApproval(false),"close",ButtonKind.Danger,"Reject this request. Nothing is authorized.");
        ap.Controls.Add(approvalIcon,0,0);ap.Controls.Add(approvalText,1,0);ap.Controls.Add(approveButton,2,0);ap.Controls.Add(declineButton,3,0);
        approval.Controls.Add(ap);shell.Controls.Add(approval,0,1);approval.Visible=false;

        // Sidebar: grouped navigation with live badges, then people with presence.
        body=Theme.Cols(212,-1);
        sidebar.Padding=new Padding(10,10,10,8);
        var sidebarLayout=Theme.Rows(Theme.Auto,-1,40);
        string? group=null;
        foreach(var item in NavItems.Where(item=>!SecondaryPage(item.Name)))
        {
            if(item.Group!=group)
            {
                group=item.Group;var h=Theme.Label(group,true,Theme.Caption);
                h.Margin=new Padding(8,navHeaders.Count==0?2:12,0,4);navHeaders.Add(h);navPanel.Controls.Add(h);
            }
            var name=item.Name;
            var b=Theme.Button(PageLabel(name),()=>Navigate(name),item.Icon,ButtonKind.Ghost,item.Tip+"  ("+item.Key+")");
            b.NavStyle=true;b.AutoSize=false;b.Size=new Size(190,34);b.Margin=new Padding(0,0,0,2);
            nav[name]=b;navPanel.Controls.Add(b);
        }
        sidebarLayout.Controls.Add(navPanel,0,0);
        var people=Theme.Surface(Theme.Bar);people.AutoScroll=true;sidebarAgents.Dock=DockStyle.Top;people.Controls.Add(sidebarAgents);
        sidebarLayout.Controls.Add(people,0,1);
        sidebarToggle=Theme.Button("Collapse",ToggleSidebar,"sidebar",ButtonKind.Ghost,"Collapse the sidebar to icons (Ctrl+B)");
        sidebarToggle.AutoSize=false;sidebarToggle.Size=new Size(190,32);
        sidebarLayout.Controls.Add(sidebarToggle,0,2);
        sidebar.Controls.Add(sidebarLayout);
        body.Controls.Add(sidebar,0,0);content.Padding=new Padding(18,12,18,12);body.Controls.Add(content,1,0);shell.Controls.Add(body,0,2);

        // Status bar: transient message with tone icon; persistent listener and counters.
        var bottom=Theme.Surface(Theme.Bar);bottom.Padding=new Padding(10,2,10,0);
        var bar=Theme.Cols(Theme.Auto,-1,Theme.Auto,Theme.Auto);
        statusIcon.Margin=new Padding(0,5,6,0);bar.Controls.Add(statusIcon,0,0);
        status.AutoSize=false;status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.AutoEllipsis=true;bar.Controls.Add(status,1,0);
        endpointLabel.Cursor=Cursors.Hand;endpointLabel.Click+=(_,_)=>CopyEndpoint();
        Theme.Tip(endpointLabel,"Local listener. Click to copy the MCP endpoint.");bar.Controls.Add(endpointLabel,2,0);
        bar.Controls.Add(statusRight,3,0);
        bottom.Controls.Add(bar);shell.Controls.Add(bottom,0,3);

        primaryChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(true),false,ShowPins);
        secondaryChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(false),true,ShowPins);
        chatSplit.Panel1.Controls.Add(primaryChat);chatSplit.Panel2.Controls.Add(secondaryChat);chatSplit.Panel2Collapsed=true;
        pages["Chat"]=chatSplit;
        pages["Home"]=CreateHome();

        workspacePicker.DisplayMember="Name";roomPicker.DisplayMember="Name";
        workspacePicker.SelectedIndexChanged+=(_,_)=>{if(!selecting&&workspacePicker.SelectedItem is WorkspaceEntry w)SelectWorkspace(w.Path);};
        roomPicker.SelectedIndexChanged+=(_,_)=>{if(!selecting&&roomPicker.SelectedItem is BoardRoom r){selectedRoomId=r.Id;InvalidateSnapshot();SetStatus("Viewing room "+r.Name);}};
        timer.Tick+=(_,_)=>Tick();
        Shown+=(_,_)=>{NativeAppearance.Apply(this);startTask=Start();};
        Resize+=(_,_)=>toast.Reposition();
        FormClosing+=OnClosing;
        KeyDown+=OnShortcut;
        Navigate("Home");SetReady(false);
    }

    private void OnShortcut(object? sender,KeyEventArgs e)
    {
        if(host is null||closing)return;
        bool handled=true;
        switch(e.KeyCode)
        {
            case Keys.F1:ShowShortcuts();break;
            case Keys.F5:InvalidateSnapshot();SetStatus("Refreshing…");break;
            case Keys.K when e.Control&&e.Shift:OpenConnections();break;
            case Keys.K when e.Control:OpenPalette();break;
            case Keys.I when e.Control:_=QuickShare(!(e.Alt||e.Shift));break;
            case Keys.R when e.Control:InvalidateSnapshot();SetStatus("Refreshing…");break;
            case Keys.N when e.Control:NewTask();break;
            case Keys.B when e.Control:ToggleSidebar();break;
            case Keys.P when e.Control&&e.Shift:TogglePause();break;
            case Keys.Oemtilde when e.Control:Navigate("Console");consoleInput?.Focus();break;
            case Keys.Oemcomma when e.Control:Navigate("Settings");break;
            case >=Keys.D1 and <=Keys.D9 when e.Control&&!e.Shift&&!e.Alt:Navigate(NavItems[e.KeyCode-Keys.D1].Name);break;
            default:handled=false;break;
        }
        if(handled){e.Handled=true;e.SuppressKeyPress=true;}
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
            serverPill.Set("Online",Tone.Success,"Listener online at "+Host.BoundLocalUrl);
            endpointLabel.Text=Host.BoundLocalUrl.TrimEnd('/')+"   ·   ";
            SetReady(true);SetStatus("Ready · "+Host.Registry.All.Count+" tools available",Tone.Success);
            timer.Start();await RefreshSnapshot();
            if(snapshot.Workspace is null||!Directory.Exists(snapshot.Workspace))Navigate("Workspaces");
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
            ExitCode=1;SetStatus("Startup failed: "+ex.Message,true);serverPill.Set("Offline",Tone.Danger,"Listener failed to start");
            if(!smoke&&!closing)
            {
                if(Dialogs.Confirm(this,"RAMCA could not start",ex.Message+"\n\nEdit listener and resource settings for the next launch?","Edit settings",Tone.Danger))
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
    private void SetReady(bool ready)
    {
        foreach(var b in new[]{pauseButton,inviteButton,paletteButton,newRoomButton,publicSwitch,publicKeysButton})b.BlockedReason=ready?null:"RAMCA is still starting.";
        workspacePicker.Enabled=ready;roomPicker.Enabled=ready;sidebar.Enabled=ready;
    }
    private void InvalidateSnapshot()=>Interlocked.Exchange(ref dirty,1);
    private void Tick()
    {
        if(closing||host is null)return;
        RenderApproval();UpdatePublicControls();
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
    private string AgentName(string id)=>id=="owner"?"You":snapshot.Agents.FirstOrDefault(a=>a.Id==id)?.Name??(id.StartsWith("agent_")?id:"Local");
    private string? AgentIdOrNull(string id)=>snapshot.Agents.Any(a=>a.Id==id)||id=="owner"?id:null;
    private string RelativeCandidate(string ws)=>snapshot.Candidates.FirstOrDefault(c=>Same(Path.Combine(paths.SandboxDir,"ramca-candidates",c.Id),ws))?.Title??"Shared checkout";
    private string WorkspaceName(string? path)=>path is null?"No workspace":snapshot.Workspaces.FirstOrDefault(w=>Same(w.Path,path))?.Name??Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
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
        bool paused=Host.Registry.IsPaused;
        serverPill.Set(paused?"Writes paused":"Online",paused?Tone.Warning:Tone.Success,
            paused?"New write operations are refused until you resume. Running jobs may finish.":"Listener online at "+Host.BoundLocalUrl);
        var pauseIcon=paused?"play":"pause";
        if(pauseButton.IconKey!=pauseIcon)
        {
            pauseButton.IconKey=pauseIcon;pauseButton.Kind=paused?ButtonKind.Warning:ButtonKind.Secondary;
            pauseButton.Tip=paused?"Resume write operations (Ctrl+Shift+P)":"Pause new write operations for every agent (Ctrl+Shift+P)";pauseButton.Invalidate();
        }
        UpdatePublicControls();
        if(!Same(lastGitWorkspace,s.Workspace)){lastGitWorkspace=s.Workspace;gitPill.Set("Git · not checked",Tone.Muted,"Use Workspaces › Git status to inspect the branch.");}
        var activeJobs=s.Jobs.Count(j=>j.Status is "running" or "queued");
        statusRight.Text=$"{Fmt.Plural(s.Agents.Length,"agent")}  ·  {Fmt.Plural(activeJobs,"active job")}  ·  {Host.Registry.TotalInvocations} calls";
        UpdateNavBadges(s);
        if(DateTimeOffset.UtcNow>=statusUntil){status.ForeColor=Theme.Muted;statusIcon.Set("info",Tone.Muted);status.Text=s.Workspace is null?"Add or select a trusted workspace to begin.":WorkspaceName(s.Workspace)+" · "+(s.Room?.Name??"no room");}
    }
    private int RecentErrors(Snapshot s)
    {
        var since=DateTimeOffset.UtcNow.AddHours(-24);
        return s.Calls.Count(c=>!c.Success&&c.CreatedAtUtc>=since)+s.Jobs.Count(j=>Fmt.JobStatus(j.Status).Tone==Tone.Danger&&j.CreatedAtUtc>=since);
    }
    private void UpdateNavBadges(Snapshot s)
    {
        void Badge(string name,int count,Tone tone)
        {
            if(!nav.TryGetValue(name,out var b))return;
            var text=count>0?(count>99?"99+":count.ToString()):null;
            if(b.Badge!=text||b.BadgeTone!=tone){b.Badge=text;b.BadgeTone=tone;b.Dot=sidebarCompact&&text is not null?tone:null;b.Invalidate();}
        }
        Badge("Chat",primaryChat.UnreadTotal,Tone.Accent);
        int blocked=s.Tasks.Count(t=>t.Status=="blocked");
        Badge("Tasks",blocked>0?blocked:s.Tasks.Count(t=>t.Status is "open" or "in_progress"),blocked>0?Tone.Danger:Tone.Neutral);
        Badge("Changes",s.Candidates.Count(c=>c.State=="submitted"),Tone.Warning);
        var errors=RecentErrors(s);
        Badge("Activity",errors>0?errors:s.Jobs.Count(j=>j.Status is "running" or "queued")+(consoleTask is {IsCompleted:false}?1:0),errors>0?Tone.Danger:Tone.Accent);
        Badge("Team",s.Agents.Count(a=>Fmt.Presence(a.LastSeenAt).Tone==Tone.Success),Tone.Success);
        Badge("Console",consoleTask is {IsCompleted:false}?1:0,Tone.Accent);
    }
    private string sidebarSignature="";
    private void UpdateSidebar(BoardAgent[] agents)
    {
        var sig=string.Join("|",agents.Select(a=>a.Id+a.Name+a.Role+Fmt.Presence(a.LastSeenAt).Tone))+sidebarCompact;
        if(sig==sidebarSignature)return;sidebarSignature=sig;
        foreach(Control c in sidebarAgents.Controls.Cast<Control>().ToArray())c.Dispose();
        sidebarAgents.Controls.Clear();
        if(sidebarCompact||agents.Length==0)return;
        var header=Theme.Section("People");header.Margin=new Padding(8,10,0,4);sidebarAgents.Controls.Add(header);
        foreach(var a in agents.OrderByDescending(a=>a.Role=="coordinator").ThenBy(a=>a.Name,StringComparer.OrdinalIgnoreCase))
        {
            var (presence,tone)=Fmt.Presence(a.LastSeenAt);var id=a.Id;
            var b=Theme.Button(a.Name,()=>{Navigate("Chat");primaryChat.SelectAgent(id);},"",ButtonKind.Ghost,
                $"{Fmt.Role(a.Role)} · {presence} · last seen {Fmt.Ago(a.LastSeenAt)}\nClick to message privately.");
            b.AvatarId=a.Id;b.Dot=tone;b.AutoSize=false;b.Size=new Size(190,32);b.Margin=new Padding(0,0,0,2);
            sidebarAgents.Controls.Add(b);
        }

    }
    private void ToggleSidebar()
    {
        sidebarCompact=!sidebarCompact;
        body.ColumnStyles[0].Width=sidebarCompact?62:212;
        foreach(var b in nav.Values){b.IconOnly=sidebarCompact;b.Size=sidebarCompact?new Size(42,36):new Size(190,34);b.Dot=sidebarCompact&&b.Badge is not null?b.BadgeTone:null;b.Invalidate();}
        foreach(var h in navHeaders)h.Visible=!sidebarCompact;
        sidebarToggle.IconOnly=sidebarCompact;sidebarToggle.Size=sidebarCompact?new Size(42,32):new Size(190,32);
        sidebarToggle.Tip=sidebarCompact?"Expand the sidebar (Ctrl+B)":"Collapse the sidebar to icons (Ctrl+B)";
        sidebar.Padding=sidebarCompact?new Padding(10,10,6,8):new Padding(10,10,10,8);
        sidebarSignature="";UpdateSidebar(snapshot.Agents);
    }
    private Control CreatePage(string name)=>name switch
    {
        "Workspaces"=>CreateWorkspaces(),"Changes"=>CreateChanges(),"Tasks"=>CreateTasks(),"Candidates"=>CreateCandidates(),
        "Activity"=>CreateActivity(),"Team"=>CreateTeam(),"Settings"=>CreateSettings(),"Console"=>CreateConsole(),
        _=>throw new ArgumentException("Unknown page.")
    };
    private void Navigate(string name)
    {
        if(!pages.TryGetValue(name,out var view)){view=CreatePage(name);pages.Add(name,view);}
        page=name;content.SuspendLayout();
        foreach(Control c in content.Controls)c.Visible=false;
        if(!content.Controls.Contains(view)){view.Dock=DockStyle.Fill;content.Controls.Add(view);}
        view.Visible=true;view.BringToFront();content.ResumeLayout();
        foreach(var (n,b) in nav){b.Selected=n==ParentPage(name);b.Invalidate();}
        Text=name=="Home"?"RAMCA":"RAMCA — "+PageLabel(name);
        UpdatePages();
        if(name=="Chat"&&host is not null){primaryChat.MarkRead();UpdateNavBadges(snapshot);}
    }
    private void UpdatePages()
    {
        if(host is null)return;
        switch(page)
        {
            case "Home":UpdateHome();break;
            case "Workspaces":UpdateWorkspaces();break;
            case "Team":UpdateTeam();break;
            case "Tasks":UpdateTasks();break;
            case "Changes":UpdateEdits();break;
            case "Candidates":UpdateCandidates();break;
            case "Activity":UpdateActivity();break;
            case "Settings":UpdateSettings();break;
            case "Console":UpdateConsole();break;
        }
    }
    private void ToggleSplit(bool value)
    {
        chatSplit.Panel2Collapsed=!value;
        if(value)secondaryChat.UpdateState(snapshot.Room,snapshot.Agents,snapshot.Events,snapshot.Acks);
    }
    private void SelectWorkspace(string path)
    {
        if(host is null||closing)return;
        try
        {
            Host.Guard.SelectWorkspace(path);selectedRoomId=null;
            snapshot=Snapshot.Empty with{Workspace=path,Workspaces=Host.Config.TrustedWorkspaces.ToArray()};
            ApplySnapshot(snapshot);InvalidateSnapshot();SetStatus("Viewing "+WorkspaceName(path),Tone.Accent);
        }
        catch(Exception ex){SetStatus(ex.Message,true);}
    }

    /// <summary>Primary "Invite" split action: team (named board identity), solo, or all options.</summary>
    private RamcaButton InviteButton(string text="Invite agent")
    {
        RamcaButton? button=null;
        var menu=Theme.Menu(
            new MenuEntry("Team invitation","team",()=>_=QuickShare(true),"Ctrl+I",Tip:"Named identity on the shared board: chat, tasks, journaled edits, builds and private candidates. Shell needs the Director's approval."),
            new MenuEntry("Solo invitation","user",()=>_=QuickShare(false),"Ctrl+Shift+I",Tip:"Direct workspace tools without the board. Best for a single helper."),
            MenuEntry.Separator,
            new MenuEntry("All connection options…","connect",OpenConnections,"Ctrl+Shift+K",Tip:"Local MCP, private tunnel, owner key and revocation."));
        button=Theme.Button(text,()=>menu.Show(button!,new Point(0,button!.Height+2)),"invite",ButtonKind.Primary,
            "Copy a verified HTTPS invitation to paste into an AI chat.\nTeam = named board identity with journaled edit, build and candidate tools; shell needs the Director's approval. Solo = direct workspace tools.");
        button.Dropdown=true;button.Disposed+=(_,_)=>menu.Dispose();
        return button;
    }
    /// <summary>"More ▾" overflow for secondary and destructive actions, keeping toolbars calm.</summary>
    private static RamcaButton MoreButton(params MenuEntry[] entries)
    {
        RamcaButton? button=null;var menu=Theme.Menu(entries);
        button=Theme.Button("More",()=>menu.Show(button!,new Point(0,button!.Height+2)),"more",ButtonKind.Ghost,"More actions");
        button.Dropdown=true;button.Disposed+=(_,_)=>menu.Dispose();
        return button;
    }
    private async Task QuickShare(bool collaborative)
    {
        await RunAction(async()=>{
            var ws=RequireWorkspace();
            SetStatus("Preparing and verifying an authenticated HTTPS invitation…",Tone.Accent);
            var invitation=await Host.Universal.ShareAsync(ws,lifetime.Token,collaborative,snapshot.Room?.Name??"Engineering");
            try{Clipboard.SetText(invitation.Instructions);}
            catch{invitation.Access.Revoke();throw;}
            Notify((collaborative?"Team":"Solo")+" invitation copied. Paste it privately into an HTTP-capable AI chat.",Tone.Success);
        });
    }
    private void TogglePause()
    {
        if(host is null)return;Host.Registry.IsPaused=!Host.Registry.IsPaused;
        Notify(Host.Registry.IsPaused?"Writes paused. New mutation calls are refused; running jobs may finish.":"Writes resumed.",Host.Registry.IsPaused?Tone.Warning:Tone.Success);
        InvalidateSnapshot();
    }
    private void SetStatus(string text,bool error=false)=>SetStatus(text,error?Tone.Danger:Tone.Muted);
    private void SetStatus(string text,Tone tone)
    {
        if(IsDisposed)return;
        statusUntil=DateTimeOffset.UtcNow.AddSeconds(tone is Tone.Danger or Tone.Warning?20:8);
        status.Text=text;status.ForeColor=tone is Tone.Muted or Tone.Neutral?Theme.Muted:Theme.ToneText(tone);
        statusIcon.Set(Theme.ToneIcon(tone),tone);
    }
    /// <summary>Status bar + toast for results the owner should notice.</summary>
    private void Notify(string text,Tone tone=Tone.Success){SetStatus(text,tone);if(!smoke&&!IsDisposed)toast.Show(text,tone);}
    private async Task<bool> RunAction(Func<Task> action)
    {
        if(closing||host is null)return false;
        if(actionRunning){SetStatus("Another action is still running. Try again in a moment.",Tone.Warning);return false;}
        actionRunning=true;UseWaitCursor=true;
        try
        {
            actionTask=action();await actionTask;return true;
        }
        catch(OperationCanceledException) when(closing){return false;}
        catch(Exception ex)
        {
            SetStatus(Host.Credentials.Redact(ex.Message),true);
            if(!closing&&!smoke)MessageBox.Show(this,Host.Credentials.Redact(ex.Message),"RAMCA",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return false;
        }
        finally{actionTask=null;actionRunning=false;UseWaitCursor=false;InvalidateSnapshot();}
    }
    private async Task<ToolResult> Invoke(string workspace,string tool,JsonObject args,bool mutate=false)
    {
        var result=await Task.Run(()=>Host.Registry.InvokeClientAsync(tool,args,workspace,mutate?"desktop_"+Guid.NewGuid().ToString("N"):null,lifetime.Token));
        if(!result.Success)throw new InvalidOperationException(result.ErrorCode+": "+result.Summary);
        return result;
    }
    private static JsonNode? Data(ToolResult result)=>JsonSerializer.SerializeToNode(result.Data,AppConfig.JsonOptions);
    private string RequireWorkspace()=>snapshot.Workspace??throw new InvalidOperationException("Select a trusted workspace first.");
    private BoardRoom RequireRoom()=>snapshot.Room??throw new InvalidOperationException("Create or select a board room first.");
    private Task<bool> PostMessage(BoardRoom room,string message,string? target)=>RunAction(async()=>{
        await Task.Run(()=>Host.Board.PostSupervisor(room,message,target),lifetime.Token);
        SetStatus(target is null?"Message saved to the room. Agents receive it on their next board read.":"Private message saved. "+AgentName(target)+" receives it on the next board read.",Tone.Success);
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
        var name=Dialogs.Ask(this,"New room","Room name — rooms keep separate chat, tasks, team and pins","Research",80);if(name is null)return;
        await RunAction(async()=>{
            var ws=RequireWorkspace();var room=await Task.Run(()=>Host.Board.GetOrCreateRoom(name,ws));selectedRoomId=room.Id;
            Notify("Room ready: "+room.Name,Tone.Success);
        });
    }
    private void CopyEndpoint()
    {
        if(host is null)return;
        try{Clipboard.SetText(Host.BoundLocalUrl.TrimEnd('/')+"/mcp");Notify("Local MCP endpoint copied.",Tone.Success);}
        catch(Exception ex){SetStatus(Host.Credentials.Redact(ex.Message),true);}
    }
    private void UpdatePublicControls()
    {
        if(host is null||closing)return;
        var enabled=Host.Universal.PublicEnabled;
        var count=Host.Universal.ActiveSessionCount;
        bool busy=publicAccessTask is {IsCompleted:false};
        var label=busy?"Switching…":!enabled?"Public off":count==0?"Public ready":$"Public · {count}";
        var kind=enabled&&count>0?ButtonKind.Warning:enabled?ButtonKind.Secondary:ButtonKind.Ghost;
        if(publicSwitch.Text!=label||publicSwitch.Kind!=kind){publicSwitch.Text=label;publicSwitch.Kind=kind;publicSwitch.IconKey=enabled?"link":"lock";publicSwitch.Invalidate();}
        publicSwitch.BlockedReason=busy?"Updating public access…":null;
        publicSwitch.Tip=enabled?"Turn off public access now. All public keys are revoked. Private ChatGPT stays connected.":"Enable new public invitations. Old keys remain revoked.";
        publicKeysButton.Tip=$"Manage {count} active public invitation key(s)";
    }
    private void OpenPublicKeys()
    {
        if(host is null||closing)return;
        using var dlg=new PublicKeysDialog(Host);dlg.ShowDialog(this);UpdatePublicControls();InvalidateSnapshot();
    }
    private void TogglePublicAccess()
    {
        if(host is null||closing||publicAccessTask is {IsCompleted:false})return;
        var enable=!Host.Universal.PublicEnabled;
        publicAccessTask=ChangePublicAccessAsync(enable);
        UpdatePublicControls();
    }
    private async Task ChangePublicAccessAsync(bool enable)
    {
        try
        {
            await Host.Universal.SetPublicEnabledAsync(enable);
            Notify(enable?"Public invitations enabled. No old keys restored.":"Public access off. All public keys revoked. Private ChatGPT unaffected.",Tone.Success);
        }
        catch(Exception ex){SetStatus(Host.Credentials.Redact(ex.Message),true);}
        finally{InvalidateSnapshot();}
    }
    private async void RevokePublic()
    {
        if(host is null||!Dialogs.Confirm(this,"Revoke public invitations?","Every public invitation key stops working immediately. Saved work and board history remain. The private ChatGPT tunnel is not affected.","Revoke all",Tone.Danger))return;
        await RunAction(async()=>{await Host.Universal.StopSharingAsync();Notify("All public invitations revoked.",Tone.Success);});
    }
    private void ShowDiagnostics()
    {
        if(host is null)return;
        using var dlg=new DiagnosticsDialog(paths,Host.Config,false);dlg.ShowDialog(this);
    }
    private void ShowShortcuts()=>ShortcutsDialog.Show(this);
    private void OpenConnections()
    {
        if(host is null||closing)return;
        using var dlg=new ConnectionDialog(this,Host,snapshot.Workspace,snapshot.Room?.Name??"Engineering");
        dlg.ShowDialog(this);InvalidateSnapshot();
    }
    private void OpenPalette()
    {
        if(host is null||closing)return;
        var command=CommandPalette.Pick(this,BuildCommands());
        if(command is null)return;
        if(command.Blocked?.Invoke() is {} reason){SetStatus(reason,Tone.Warning);return;}
        command.Run();
    }
    private List<PaletteCommand> BuildCommands()
    {
        string? NeedWorkspace()=>snapshot.Workspace is null?"Select a trusted workspace first.":null;
        string? NeedRoom()=>snapshot.Room is null?"Create or select a board room first.":null;
        var list=new List<PaletteCommand>();
        foreach(var item in NavItems){var name=item.Name;list.Add(new("Go to "+PageLabel(name),"Navigate",item.Icon,item.Key,()=>Navigate(name)));}
        list.AddRange(new PaletteCommand[]
        {
            new("Copy team invitation","Agents","team","Ctrl+I",()=>_=QuickShare(true),NeedWorkspace),
            new("Copy solo invitation","Agents","user","Ctrl+Shift+I",()=>_=QuickShare(false),NeedWorkspace),
            new("All connection options…","Agents","connect","Ctrl+Shift+K",OpenConnections),
            new("New task…","Board","plus","Ctrl+N",NewTask,NeedRoom),
            new("New room…","Board","plus",null,CreateRoom,NeedWorkspace),
            new("Pinned decisions…","Board","pin",null,ShowPins,NeedRoom),
            new("Run a shell command","Console","terminal","Ctrl+`",()=>{Navigate("Console");consoleInput?.Focus();},NeedWorkspace),
            new(Host.Registry.IsPaused?"Resume writes":"Pause writes","Safety",Host.Registry.IsPaused?"play":"pause","Ctrl+Shift+P",TogglePause),
            new("Revoke all public invitations…","Safety","close",null,RevokePublic),
            new("Refresh now","View","refresh","F5",InvalidateSnapshot),
            new("Toggle sidebar","View","sidebar","Ctrl+B",ToggleSidebar),
            new("Edit host autonomy…","Settings","shield",null,()=>_=EditAutonomy()),
            new("Listener and resources…","Settings","activity",null,()=>_=EditRestartSettings()),
            new("Run diagnostics","Settings","activity",null,ShowDiagnostics),
            new("Copy MCP endpoint","Settings","copy",null,CopyEndpoint),
            new("Copy tool catalog","Settings","copy",null,CopyCatalog),
            new("Keyboard shortcuts","Help","help","F1",ShowShortcuts),
        });
        foreach(var a in snapshot.Agents){var id=a.Id;list.Add(new("Message "+a.Name,"Agents","chat",null,()=>{Navigate("Chat");primaryChat.SelectAgent(id);}));}
        foreach(var w in snapshot.Workspaces){var path=w.Path;list.Add(new("Switch to "+w.Name,"Workspaces","folder",null,()=>SelectWorkspace(path)));}
        return list;
    }
    private void RenderApproval()
    {
        var pending=Host.WorkspaceApprovals.Pending;
        var blocked=Host.WorkspaceApprovals.Blocked;
        var seconds=pending is null?0:Math.Max(0,Math.Ceiling(Host.WorkspaceApprovals.Remaining(pending).TotalSeconds));
        var signature=pending is null?(blocked?"blocked":"none"):pending.Id+":"+seconds;
        if(signature==approvalSignature)return;
        approvalSignature=signature;
        if(pending is null&&blocked)
        {
            approvalId=null;ShowApproval(true,Tone.Info);
            approvalText.Text="Workspace requests are paused after a declined or expired request. Re-enable to let agents ask again — each request still needs your approval.";
            approveButton.Text="Re-enable requests";approveButton.IconKey="refresh";approveButton.Kind=ButtonKind.Secondary;approveButton.BlockedReason=null;
            approveButton.Invalidate();declineButton.Visible=false;return;
        }
        approveButton.Text="Review & approve…";approveButton.IconKey="check";approveButton.Kind=ButtonKind.Success;approveButton.Invalidate();declineButton.Visible=true;
        if(pending is null){approvalId=null;ShowApproval(false,Tone.Warning);return;}
        approvalId=pending.Id;ShowApproval(true,Tone.Warning);
        var remaining=seconds;
        var kind=pending.Kind=="integration"?"Candidate integration":"Workspace access";
        approvalText.Text=$"Approval needed  ·  {kind}  ·  {pending.Alias}  ·  {Math.Ceiling(remaining)}s left";
        var expired=remaining>0?null:"This request has expired.";
        approveButton.BlockedReason=expired;declineButton.BlockedReason=expired;
    }
    private void ShowApproval(bool visible,Tone tone)
    {
        if(approval.Visible!=visible)approval.Visible=visible;
        var height=visible?52f:0f;
        if(Math.Abs(shell.RowStyles[1].Height-height)>0.5f)shell.RowStyles[1].Height=height;
        approvalIcon.Set(tone==Tone.Info?"info":"shield",tone);
        approvalText.ForeColor=Theme.ToneText(tone);
        approval.BackColor=tone==Tone.Info?Theme.ToneSurface(Tone.Info,Theme.Base):Theme.ApprovalSurface;
    }
    private void ReviewApproval()
    {
        if(host is null)return;
        if(Host.WorkspaceApprovals.Pending is not {} p)
        {
            Host.WorkspaceApprovals.Rearm();RenderApproval();Notify("Workspace requests re-enabled. Every addition still requires approval.",Tone.Success);return;
        }
        var text=p.Path+"\n\n"+p.Alias+"\n"+(p.Details??"Grant access only to this exact trusted folder.");
        if(Dialogs.Confirm(this,"Review "+(p.Kind=="integration"?"integration":"workspace request"),text,"Approve exact request",Tone.Warning))
        {
            if(!Host.WorkspaceApprovals.Decide(p.Id,true))SetStatus("Approval expired or changed. Nothing was authorized.",true);
            else Notify("Approved.",Tone.Success);
            InvalidateSnapshot();
        }
    }
    private void DecideApproval(bool allow)
    {
        if(host is null||approvalId is not {} id)return;
        if(!Host.WorkspaceApprovals.Decide(id,allow))SetStatus("Request is no longer pending.",true);
        else if(!allow)SetStatus("Request declined. Nothing was authorized.",Tone.Warning);
        RenderApproval();InvalidateSnapshot();
    }
    private async void OnClosing(object? sender,FormClosingEventArgs e)
    {
        if(closeReady)return;
        e.Cancel=true;if(closing)return;
        if(!smoke&&host is not null&&!Dialogs.Confirm(this,"Close RAMCA?","Closing revokes public access and stops owned jobs, commands and processes. Saved edits, tasks and board history remain.","Close RAMCA",Tone.Warning))return;
        closing=true;timer.Stop();SetReady(false);content.Enabled=false;lifetime.Cancel();
        try
        {
            if(startTask is not null)await startTask;
            if(refreshTask is not null)await refreshTask;
            if(editPreviewTask is not null)await editPreviewTask;
            if(candidatePreviewTask is not null)await candidatePreviewTask;
            if(activityPreviewTask is not null)await activityPreviewTask;
            if(publicAccessTask is not null)await publicAccessTask;
            if(actionTask is not null){try{await actionTask;}catch{}}
            if(consoleTask is not null){try{await consoleTask;}catch{}}
            if(host is not null)
            {
                host.WorkspaceApprovals.Changed-=InvalidateSnapshot;host.Logger.OnEvent-=OnLogEvent;host.Registry.OnToolCompletedExact-=OnToolCompleted;
                await host.DisposeAsync();host=null;
            }
        }
        catch(Exception ex){ExitCode=1;if(!smoke)MessageBox.Show(this,ex.Message,"Shutdown error");}
        finally{closeReady=true;timer.Dispose();consoleCancel?.Dispose();lifetime.Dispose();Close();}
    }

    // Internal smoke harness: exercises the actual UI against a disposable host.
    internal bool ReadyForSmoke=>host is not null&&!loading&&serverPill.Text is "Online" or "Writes paused";
    internal WorkbenchHost SmokeHost=>Host;
    internal void SmokeNavigate(string name)=>Navigate(name);
    internal async Task SmokeRefreshSnapshot()=>await RefreshSnapshot();
    internal void SmokeSplit()=>ToggleSplit(true);
    internal async Task SmokeSend(string id,string message)=>await primaryChat.SmokeSend(id,message);
    internal string SmokeHistory=>primaryChat.SmokeHistory;
    internal void SmokeApprove(bool allow){RenderApproval();DecideApproval(allow);}
}
