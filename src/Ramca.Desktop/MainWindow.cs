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
    private readonly ComboBox workspacePicker=Theme.Combo();
    private readonly Pill serverPill=new("Starting…",Tone.Muted,true),gitPill=new("Git · not checked",Tone.Muted);
    private readonly Label status=Theme.Label("Starting RAMCA…",true,Theme.Small),statusRight=Theme.Label("",true,Theme.Small),endpointLabel=Theme.Label("",true,Theme.Small);
    private readonly IconView statusIcon=new("info",Tone.Muted,16){Soft=false};
    private readonly Panel approval=Theme.Surface(Theme.ApprovalSurface);
    private readonly Label approvalText=Theme.Label("",false,Theme.Body);
    private readonly IconView approvalIcon=new("shield",Tone.Warning,30);
    private readonly RamcaButton approveButton,declineButton,pauseButton,inviteButton,publicSwitch;
    private Task? publicAccessTask;
    private readonly Dictionary<string,Control> pages=new();
    private readonly TableLayoutPanel shell;
    private readonly SplitContainer workspaceSplit=Theme.Split(first:480);
    private readonly Label inspectorTitle=Theme.Label("",false,Theme.Title);
    private readonly Panel inspectorBody=Theme.Surface(Theme.Base);
    private SplitContainer? chatSplit;
    private ChatPane? firstChat,secondChat;
    private ChatPane primaryChat { get { EnsureChat(); return firstChat!; } }
    private ChatPane secondaryChat { get { EnsureChat(); return secondChat!; } }
    private bool narrowInspector;
    private readonly Toast toast=new();
    private Snapshot snapshot=Snapshot.Empty;
    private string page="Home";
    private string? selectedRoomId;
    private bool selecting,closing,closeReady,loading,actionRunning;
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

    private static string PageLabel(string name) => name switch
    {
        "Home" => "Activity", "Activity" => "History", "Chat" => "Messages", "Team" => "Agents", "Candidates" => "Review proposals", "ReadBatch" => "Source inspection",
        "Workspaces" => "Projects", _ => name
    };
    internal MainWindow(PortablePaths paths,bool smoke=false)
    {
        this.paths=paths;this.smoke=smoke;
        Text="RAMCA";BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;
        AutoScaleMode=AutoScaleMode.Dpi;MinimumSize=new Size(650,440);Size=new Size(940,720);
        StartPosition=FormStartPosition.CenterScreen;KeyPreview=true;
        Theme.BlockedNotice=reason=>SetStatus(reason,Tone.Warning);
        shell=Theme.Rows(48,0,-1,36);Controls.Add(shell);Controls.Add(toast);

        // A single workspace toolbar; administration is an explicit overflow.
        var header=Theme.Surface(Theme.Bar);header.Padding=new Padding(8,6,8,4);
        var top=Theme.Cols(258,-1,Theme.Auto);
        var left=Theme.Cols(30,-1,36);
        var logo=new IconView("logo",Tone.Accent,22){Soft=false,Margin=new Padding(0,4,4,0)};
        left.Controls.Add(logo,0,0);
        workspacePicker.Dock=DockStyle.Fill;workspacePicker.Margin=new Padding(0,2,4,0);
        Theme.Tip(workspacePicker,"Workspace being viewed. Agents remain pinned to their own project.");
        left.Controls.Add(workspacePicker,1,0);
        left.Controls.Add(Theme.IconButton("folder",()=>Navigate("Workspaces"),"Manage trusted projects"),2,0);
        top.Controls.Add(left,0,0);
        var right=Theme.Flow();
        Theme.Tip(serverPill,"Listener state, not proof an external chat is attached.");
        right.Controls.Add(serverPill);
        publicSwitch=Theme.Button("Public off",TogglePublicAccess,"lock",ButtonKind.Ghost,"Turn public access on or off. Off revokes all public keys; private ChatGPT is unaffected.");
        right.Controls.Add(publicSwitch);
        pauseButton=Theme.IconButton("pause",TogglePause,"Pause new write operations (Ctrl+Shift+P)",ButtonKind.Ghost);
        inviteButton=Theme.Button("Connect",OpenConnections,"invite",ButtonKind.Primary,"Connect an assistant or manage connections");
        right.Controls.Add(pauseButton);right.Controls.Add(inviteButton);
        RamcaButton? overflow=null;
        overflow=Theme.IconButton("more",()=>ShowWorkspaceMenu(overflow!),"Workspace tools and settings");
        right.Controls.Add(overflow);
        top.Controls.Add(right,2,0);header.Controls.Add(top);shell.Controls.Add(header,0,0);
        void FitWorkspace(){int width=Math.Clamp(top.ClientSize.Width-right.PreferredSize.Width-8,135,258);if(Math.Abs(top.ColumnStyles[0].Width-width)>1)top.ColumnStyles[0].Width=width;}
        top.SizeChanged+=(_,_)=>FitWorkspace();right.SizeChanged+=(_,_)=>FitWorkspace();
        // Approval banner (hidden unless something needs an owner decision).
        var ap=Theme.Cols(Theme.Auto,-1,Theme.Auto,Theme.Auto);ap.Padding=new Padding(14,8,10,8);
        approvalIcon.Margin=new Padding(0,2,12,0);
        approvalText.AutoSize=false;approvalText.Dock=DockStyle.Fill;approvalText.ForeColor=Theme.WarningText;approvalText.TextAlign=ContentAlignment.MiddleLeft;
        approveButton=Theme.Button("Review & approve…",ReviewApproval,"check",ButtonKind.Success,"Inspect the exact request, then approve it");
        declineButton=Theme.Button("Decline",()=>DecideApproval(false),"close",ButtonKind.Danger,"Reject this request. Nothing is authorized.");
        ap.Controls.Add(approvalIcon,0,0);ap.Controls.Add(approvalText,1,0);ap.Controls.Add(approveButton,2,0);ap.Controls.Add(declineButton,3,0);
        approval.Controls.Add(ap);shell.Controls.Add(approval,0,1);approval.Visible=false;

        // Timeline stays mounted; contextual inspection opens beside it at wide sizes
        // and occupies the work area on narrow windows. No permanent navigation rail.
        workspaceSplit.Margin=Padding.Empty;workspaceSplit.Panel1MinSize=180;workspaceSplit.Panel2MinSize=260;
        workspaceSplit.Panel2Collapsed=true;
        var home=CreateHome();pages["Home"]=home;home.Dock=DockStyle.Fill;
        workspaceSplit.Panel1.Controls.Add(home);
        var inspector=Theme.Rows(36,-1);inspector.BackColor=Theme.Base;
        var inspectorHeader=Theme.Cols(-1,36);
        inspectorTitle.Margin=new Padding(10,6,0,0);inspectorTitle.AutoEllipsis=true;
        inspectorHeader.Controls.Add(inspectorTitle,0,0);
        inspectorHeader.Controls.Add(Theme.IconButton("close",()=>Navigate("Home"),"Close inspector and return to activity (Esc)"),1,0);
        inspector.Controls.Add(inspectorHeader,0,0);
        inspectorBody.Padding=new Padding(8,2,8,8);
        inspector.Controls.Add(inspectorBody,0,1);
        workspaceSplit.Panel2.Controls.Add(inspector);
        shell.Controls.Add(workspaceSplit,0,2);

        // Status bar: transient message with tone icon; persistent listener and counters.
        var bottom=Theme.Surface(Theme.Bar);bottom.Margin=Padding.Empty;bottom.Padding=new Padding(10,0,10,0);
        var bar=Theme.Cols(Theme.Auto,-1,Theme.Auto);
        statusIcon.Margin=new Padding(0,0,6,0);statusIcon.Anchor=AnchorStyles.None;bar.Controls.Add(statusIcon,0,0);
        status.AutoSize=false;status.Margin=Padding.Empty;status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.AutoEllipsis=true;bar.Controls.Add(status,1,0);
        endpointLabel.Cursor=Cursors.Hand;endpointLabel.Click+=(_,_)=>CopyEndpoint();
        Theme.Tip(endpointLabel,"Local listener. Click to copy the MCP endpoint.");
        statusRight.Margin=new Padding(6,0,0,0);statusRight.Anchor=AnchorStyles.Right;bar.Controls.Add(statusRight,2,0);
        bottom.Controls.Add(bar);shell.Controls.Add(bottom,0,3);

        workspacePicker.DisplayMember="Name";
        workspacePicker.SelectedIndexChanged+=(_,_)=>{if(!selecting&&workspacePicker.SelectedItem is WorkspaceEntry w)SelectWorkspace(w.Path);};
        timer.Tick+=(_,_)=>Tick();
        Shown+=(_,_)=>{NativeAppearance.Apply(this);startTask=Start();};
        Resize+=(_,_)=>{toast.Reposition();LayoutInspector();};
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
            case Keys.B when e.Control:Navigate("Home");break;
            case Keys.Escape when page!="Home" && page!="Console":Navigate("Home");break;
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
        foreach(var b in new[]{pauseButton,inviteButton,publicSwitch})b.BlockedReason=ready?null:"RAMCA is still starting.";
        workspacePicker.Enabled=ready;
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
        var wanted=selectedRoomId;var ws=Host.Guard.ActiveWorkspace;var requestedPage=page;var requestedHistory=historyPages;
        try
        {
            var next=await Task.Run(()=>ReadSnapshot(ws,wanted,requestedPage,requestedHistory),lifetime.Token);
            if(closing||Host.Guard.ActiveWorkspace!=ws||selectedRoomId!=wanted||requestedPage!=page||requestedHistory!=historyPages){InvalidateSnapshot();return;}
            snapshot=next;selectedRoomId=next.Room?.Id;
            ApplySnapshot(next);
        }
        catch(OperationCanceledException) when(closing){}
        catch(Exception ex){SetStatus("Refresh failed: "+Host.Credentials.Redact(ex.Message),true);}
        finally{loading=false;}
    }
    private Snapshot ReadSnapshot(string? ws,string? roomId,string requestedPage,int historyPageCount)
    {
        var workspaces=Host.Config.TrustedWorkspaces.ToArray();
        if(ws is null||!Directory.Exists(ws))return Snapshot.Empty with{Workspace=ws,Workspaces=workspaces};
        var rooms=Host.Board.ListRooms(ws,100).ToArray();
        var room=rooms.FirstOrDefault(r=>r.Id==roomId)??rooms.FirstOrDefault(r=>r.Name=="Engineering")??rooms.FirstOrDefault();
        var candidates=Host.Candidates.ListForSupervisor(ws).ToArray();
        var roots=new[]{ws}.Concat(candidates.OrderByDescending(c=>c.State!="archived").ThenByDescending(c=>c.UpdatedUtc)
            .Take(255).Select(c=>AgentCandidates.WorktreePath(paths,c))).ToArray();
        T[] History<T>(Func<int,IReadOnlyList<T>> read) => Enumerable.Range(0,historyPageCount)
            .SelectMany(i=>read(i*100)).ToArray();
        var activeJobs=Host.Database.ListJobs(status:"running",limit:100,includeResult:false,workspaces:roots)
            .Concat(Host.Database.ListJobs(status:"queued",limit:100,includeResult:false,workspaces:roots));
        var recentJobs=History(offset=>Host.Database.ListJobs(limit:100,includeResult:false,workspaces:roots,offset:offset));
        return new Snapshot(ws,workspaces,rooms,room,
            room is null?[]:Host.Board.ListAgents(room,100).ToArray(),
            room is null?[]:History(offset=>Host.Board.ReadLatestEvents(room,100,offset)),
            room is null||requestedPage!="Chat"?new Dictionary<string,long>():Host.Board.ListAcknowledgments(room),
            room is null?[]:Host.Board.ListTasks(room,100).ToArray(),
            [],
            History(offset=>Host.Database.ListRecentEdits(limit:100,workspaces:roots,offset:offset)),candidates,
            activeJobs.Concat(recentJobs).DistinctBy(j=>j.Id).ToArray(),
            History(offset=>Host.Database.ListToolCalls(limit:100,workspaces:roots,offset:offset)),
            requestedPage=="Activity"?Host.Database.ListSessions(limit:100,workspaces:roots).ToArray():[],
            Host.Database.ListWorkspaceGitCheckpoints(ws,50).ToArray());
    }
    private static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private string AgentName(string id)=>id=="owner"?"You":snapshot.Agents.FirstOrDefault(a=>a.Id==id)?.Name??(id.StartsWith("agent_")?Fmt.Short(id):"Direct / local");
    private string? AgentIdOrNull(string id)=>snapshot.Agents.Any(a=>a.Id==id)||id=="owner"?id:null;
    private string RelativeCandidate(string ws)=>snapshot.Candidates.FirstOrDefault(c=>Same(AgentCandidates.WorktreePath(paths,c),ws))?.Title??"Shared checkout";
    private string WorkspaceName(string? path)=>path is null?"No workspace":snapshot.Workspaces.FirstOrDefault(w=>Same(w.Path,path))?.Name??Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
    private void ApplySnapshot(Snapshot s)
    {
        selecting=true;
        try
        {
            if(!workspacePicker.Items.Cast<WorkspaceEntry>().Select(w=>(w.Name,w.Path)).SequenceEqual(s.Workspaces.Select(w=>(w.Name,w.Path))))
            {workspacePicker.Items.Clear();workspacePicker.Items.AddRange(s.Workspaces);}
            workspacePicker.SelectedIndex=Array.FindIndex(s.Workspaces,w=>Same(w.Path,s.Workspace));
        }finally{selecting=false;}
        if(page=="Chat")UpdateChat();
        UpdateHome();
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
        statusRight.Text=activeJobs>0?Fmt.Plural(activeJobs,"active job"):"";
        if(DateTimeOffset.UtcNow>=statusUntil){status.ForeColor=Theme.Muted;statusIcon.Set("info",Tone.Muted);status.Text=s.Workspace is null?"Add or select a trusted workspace to begin.":"Listening · "+WorkspaceName(s.Workspace);}
    }
    private void EnsureChat()
    {
        if(chatSplit is not null)return;
        chatSplit=Theme.Split(first:560);
        firstChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(true),false,ShowPins);
        secondChat=new ChatPane(PostMessage,LoadOlder,()=>ToggleSplit(false),true,ShowPins);
        chatSplit.Panel1.Controls.Add(firstChat);chatSplit.Panel2.Controls.Add(secondChat);
        chatSplit.Panel2Collapsed=true;
        pages["Chat"]=chatSplit;
    }
    private void UpdateChat()
    {
        EnsureChat();
        primaryChat.UpdateState(snapshot.Room,snapshot.Agents,snapshot.Events,snapshot.Acks);
        if(!chatSplit!.Panel2Collapsed)secondaryChat.UpdateState(snapshot.Room,snapshot.Agents,snapshot.Events,snapshot.Acks);
    }
    private void LayoutInspector()
    {
        if(page=="Home")
        {
            workspaceSplit.Panel1Collapsed=false;workspaceSplit.Panel2Collapsed=true;return;
        }
        bool narrow=ClientSize.Width<1200 || page is "Settings" or "Workspaces" or "Chat" or "Tasks" or "Team";
        workspaceSplit.Panel2Collapsed=false;
        if(narrow){workspaceSplit.Panel1Collapsed=true;narrowInspector=true;return;}
        bool reset=narrowInspector||workspaceSplit.Panel1Collapsed;
        workspaceSplit.Panel1Collapsed=false;
        if(reset && workspaceSplit.Width>700)workspaceSplit.SplitterDistance=Math.Clamp(workspaceSplit.Width/3,180,workspaceSplit.Width-270);
        narrowInspector=false;
    }
    private Control CreatePage(string name)=>name switch
    {
        "Workspaces"=>CreateWorkspaces(),"Changes"=>CreateChanges(),"Tasks"=>CreateTasks(),"Candidates"=>CreateCandidates(),
        "Activity"=>CreateActivity(),"Team"=>CreateTeam(),"Settings"=>CreateSettings(),"Console"=>CreateConsole(),"ReadBatch"=>CreateReadBatch(),
        _=>throw new ArgumentException("Unknown page.")
    };
    private void Navigate(string name)
    {
        if(name=="Chat")EnsureChat();
        if(!pages.TryGetValue(name,out var view)){view=CreatePage(name);pages.Add(name,view);}
        page=name;
        if(editInspectorSplit is not null)editInspectorSplit.Panel1Collapsed=false;
        if(candidateInspectorSplit is not null)candidateInspectorSplit.Panel1Collapsed=false;
        if(activityInspectorSplit is not null)activityInspectorSplit.Panel1Collapsed=false;
        if(name!="Home")
        {
            inspectorBody.SuspendLayout();
            foreach(Control c in inspectorBody.Controls)c.Visible=false;
            if(!inspectorBody.Controls.Contains(view)){view.Dock=DockStyle.Fill;inspectorBody.Controls.Add(view);}
            view.Visible=true;view.BringToFront();inspectorBody.ResumeLayout();
            inspectorTitle.Text=PageLabel(name);
        }
        LayoutInspector();
        Text="RAMCA";
        if(name=="Home")UpdateHome();else UpdatePages();
        if(name=="Chat"&&host is not null){UpdateChat();primaryChat.MarkRead();}
        InvalidateSnapshot();
    }
    private void UpdatePages()
    {
        if(host is null)return;
        switch(page)
        {
            case "Home":break;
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
        EnsureChat();chatSplit!.Panel2Collapsed=!value;
        if(value)secondaryChat.UpdateState(snapshot.Room,snapshot.Agents,snapshot.Events,snapshot.Acks);
    }
    private void SelectWorkspace(string path)
    {
        if(host is null||closing)return;
        try
        {
            Host.Guard.SelectWorkspace(path);selectedRoomId=null;historyPages=1;ResetActivityFilter();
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
            new MenuEntry("Team invitation","team",()=>_=QuickShare(true),"Ctrl+I",Tip:"One enrollment invitation for independent agents on the shared board: chat, tasks, journaled edits, builds and private candidates. Shell needs the Director's approval."),
            new MenuEntry("Solo invitation","user",()=>_=QuickShare(false),"Ctrl+Shift+I",Tip:"Direct workspace tools without the board. Best for a single helper."),
            new MenuEntry("Multi-workspace solo…","team",()=>_=QuickShareScoped(),Tip:"Explicitly authorize selected trusted workspaces, including all currently trusted projects if needed."),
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
    private async Task QuickShareScoped()
    {
        if (host is null || snapshot.Workspace is not { } workspace) { SetStatus("Select a trusted workspace first.", Tone.Warning); return; }
        if (Dialogs.ChoosePublicWorkspaceScope(this, Host, workspace) is { Length: > 0 } selected)
            await QuickShare(false, selected);
    }
    private async Task QuickShare(bool collaborative, string[]? selected = null)
    {
        await RunAction(async()=>{
            var ws=RequireWorkspace();
            int seats=collaborative ? Dialogs.ChooseTeamSeats(this) ?? 0 : 0;
            if(collaborative && seats==0)return;
            SetStatus("Preparing an authenticated HTTPS invitation…",Tone.Accent);
            void ShowProgress(string message){if(IsDisposed)return;try{BeginInvoke(()=>{if(!IsDisposed)SetStatus(message,Tone.Accent);});}catch(InvalidOperationException){}}
            var invitation=await Host.Universal.ShareAsync(selected?.First()??ws,lifetime.Token,collaborative,snapshot.Room?.Name??"Engineering",ShowProgress,selected,teamSeats:seats);
            try{Clipboard.SetText(invitation.Instructions);}
            catch{invitation.Access.Revoke();throw;}
            Notify((collaborative?"Team":"Solo")+" invitation copied. Paste it privately into the intended HTTP-capable AI chat(s).",Tone.Success);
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
    private async Task<IReadOnlyList<BoardEvent>> LoadOlder(BoardRoom room,string? directAgentId,bool peers,long before)
    {
        if(host is null||closing)return [];
        try{return await Task.Run(()=>Host.Board.ReadOwnerConversationBefore(room,before,directAgentId,peers),lifetime.Token);}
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
        var label=busy?"Switching…":!enabled?"Public off":count==0?"Public ready":$"Public keys · {count}";
        var kind=enabled&&count>0?ButtonKind.Warning:enabled?ButtonKind.Secondary:ButtonKind.Ghost;
        if(publicSwitch.Text!=label||publicSwitch.Kind!=kind){publicSwitch.Text=label;publicSwitch.Kind=kind;publicSwitch.IconKey=enabled?"link":"lock";publicSwitch.Invalidate();}
        publicSwitch.BlockedReason=busy?"Updating public access…":null;
        publicSwitch.Tip=enabled?"Turn off public access now. All public keys are revoked. Private ChatGPT stays connected.":"Enable new public invitations. Old keys remain revoked.";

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
            new("Return to activity","View","activity","Ctrl+B",()=>Navigate("Home")),
            new("Steer direct session…","Agents","send",null,()=>_=SteeringNote()),
            new("Manage public keys…","Safety","key",null,OpenPublicKeys),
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
        closing=true;timer.Stop();SetReady(false);workspaceSplit.Enabled=false;lifetime.Cancel();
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
    internal void SmokeResize(int width,int height){Size=new Size(width,height);PerformLayout();LayoutInspector();shell.PerformLayout();}
    internal async Task SmokeRefreshSnapshot()
    {
        // A timer refresh can already be in flight. Wait for it, then read the
        // latest fixture state rather than treating a coalesced request as done.
        while(loading&&!closing)await Task.Delay(25,lifetime.Token);
        await RefreshSnapshot();
    }
    internal void SmokeSplit(){Navigate("Chat");ToggleSplit(true);}
    internal async Task SmokeSend(string id,string message)=>await primaryChat.SmokeSend(id,message);
    internal string SmokeHistory=>primaryChat.SmokeHistory;
    internal void SmokeSelectPeerDiscussions(){Navigate("Chat");ToggleSplit(false);primaryChat.SelectPeerDiscussions();}
    internal void SmokeSelectPublicMessages(){Navigate("Chat");ToggleSplit(false);primaryChat.SelectEveryone();}
    internal bool SmokeReadOnlyPeerView=>primaryChat.SmokeReadOnlyPeerView;
    internal bool SmokeChatAtTail=>primaryChat.SmokeAtTail;
    internal void SmokeApprove(bool allow){RenderApproval();DecideApproval(allow);}
    internal void SmokeStatusBounds()
    {
        var bounds=RectangleToClient(status.RectangleToScreen(status.ClientRectangle));
        if(!ClientRectangle.Contains(bounds)||bounds.Height<TextRenderer.MeasureText(status.Text,status.Font).Height)
            throw new InvalidOperationException($"Status text clipped: {bounds}, client {ClientRectangle}.");
    }
}
