using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

internal sealed partial class MainWindow
{
    private DataList<WorkspaceEntry>? workspaceList;
    private DataList<BoardAgent>? teamList;
    private DataList<EditJournalRecord>? editList;
    private DataList<AgentCandidate>? candidateList;
    private RichTextBox? workspaceDetails,teamDetails,taskDetails;
    private DiffPane? editDiff,candidateDiff;
    private SplitContainer? editInspectorSplit,candidateInspectorSplit;
    private TextBox? editFilter;
    private RamcaButton? undoButton,reviewEditButton,candidateReviewButton,candidateIntegrateButton,candidateAskButton;
    private RamcaButton? resumeButton,teamMessageButton,teamPermissionsButton;
    private RamcaButton? wsOpenButton,wsGitButton,wsRenameButton,wsDefaultButton;
    private RamcaButton? taskAssignButton,taskCompleteButton,taskBlockButton;
    private readonly Dictionary<string,TaskColumn> taskColumns=new();
    private readonly Dictionary<string,RamcaButton> changeChips=new();
    private readonly Dictionary<string,AgentPolicy> policyCache=new();
    private readonly HashSet<string> policyLoading=new();
    private Dictionary<string,(string Label,Tone Tone)> workspaceStates=new(StringComparer.OrdinalIgnoreCase);
    private string changesMode="all";
    private bool updatingEditRows;
    private Task? editPreviewTask, candidatePreviewTask;
    private int candidatePreviewVersion;
    private bool updatingCandidateRows;
    private int editPreviewVersion;
    private readonly Dictionary<string,(int Added,int Removed)> verifiedEditCounts = new();
    private string? selectedTaskId,selectedEditId,selectedCandidateId,gitReport,gitReportPath;
    private static readonly (string Status,string Title,Tone Tone,string Empty)[] TaskLanes=
    [
        ("open","Open",Tone.Info,"No open tasks"),
        ("in_progress","In progress",Tone.Accent,"Nothing in progress"),
        ("blocked","Blocked",Tone.Danger,"Nothing blocked"),
        ("done","Done",Tone.Success,"Nothing finished yet"),
    ];

    /// <summary>Page frame: title and one-line purpose on the left, the page's few actions on the right.</summary>
    private static TableLayoutPanel Page(string title,string subtitle,Control body,params Control[] actions)
    {
        var p=Theme.Rows(actions.Length>0?Theme.Auto:0,-1);
        p.AccessibleName=title;p.AccessibleDescription=subtitle;
        var bar=Theme.Flow();bar.WrapContents=true;bar.Dock=DockStyle.Top;
        bar.Margin=new Padding(0,0,0,4);foreach(var a in actions)bar.Controls.Add(a);
        p.Controls.Add(bar,0,0);p.Controls.Add(body,0,1);return p;
    }
    /// <summary>Detail pane with a contextual action bar for the current selection.</summary>
    private static Control DetailPanel(Control content,params Control[] actions)
    {
        var rows=Theme.Rows(Theme.Auto,-1);rows.BackColor=Theme.Panel;
        var bar=Theme.Flow();bar.WrapContents=true;bar.Dock=DockStyle.Top;bar.Padding=new Padding(4,4,0,2);
        foreach(var a in actions)bar.Controls.Add(a);
        rows.Controls.Add(bar,0,0);rows.Controls.Add(content,0,1);
        return rows;
    }
    private static SplitContainer SplitView(Control list,Control detail,int width=440)
    {
        var s=Theme.Split(first:width);s.Panel1.Controls.Add(Theme.Wrap(list,6));s.Panel2.Controls.Add(detail);detail.Dock=DockStyle.Fill;return s;
    }

    // ───────────── Workspaces ─────────────
    private (string Label,Tone Tone) WorkspaceState(WorkspaceEntry w)=>workspaceStates.TryGetValue(w.Path,out var s)?s:("Checking…",Tone.Muted);
    private Control CreateWorkspaces()
    {
        var list=new DataList<WorkspaceEntry>(w=>[w.Name,w.Path,WorkspaceState(w).Label],("Workspace",180),("Path",320),("State",130));
        workspaceList=list;
        list.Style=(w,col)=>col switch
        {
            0=>new CellStyle(Icon:"folder",IconTone:Same(w.Path,snapshot.Workspace)?Tone.Accent:Tone.Muted,Bold:Same(w.Path,snapshot.Workspace)),
            1=>new CellStyle(Tone:Tone.Muted),
            _=>new CellStyle(Tone:WorkspaceState(w).Tone,Pill:true,Dot:true)
        };
        list.EmptyText="No trusted workspaces";list.EmptyHint="Add a project folder so agents can work in it.";
        workspaceDetails=Theme.Reader();
        list.SelectedIndexChanged+=(_,_)=>ShowWorkspace();
        list.ItemActivate+=(_,_)=>{if(list.Current is {} w)SelectWorkspace(w.Path);};
        wsOpenButton=Theme.Button("Open",()=>{if(list.Current is {} w)SelectWorkspace(w.Path);},"folder",ButtonKind.Primary,"View this workspace. Connected agents stay pinned to their own workspace.");
        wsGitButton=Theme.Button("Git status",()=>_=RefreshGit(),"branch",ButtonKind.Secondary,"Inspect the branch, recent commits and changed files");
        wsRenameButton=Theme.Button("Rename",()=>_=RenameWorkspace(),"rename",ButtonKind.Secondary,"Change the workspace alias");
        wsDefaultButton=Theme.Button("Set default",()=>_=SetDefaultWorkspace(),"check",ButtonKind.Secondary,"Open this workspace by default on the next launch");
        var more=MoreButton(
            new MenuEntry("Re-enable workspace requests","refresh",()=>{Host.WorkspaceApprovals.Rearm();RenderApproval();Notify("Workspace requests re-enabled.",Tone.Success);},
                Tip:"Let agents ask for workspaces again (each request still needs your approval)"),
            MenuEntry.Separator,
            new MenuEntry("Remove trust…","trash",()=>_=RemoveTrust(),Kind:ButtonKind.Danger,Blocked:()=>list.Current is null?"Select a workspace first.":null,
                Tip:"Schedule removal of this trust entry on the next launch. Files are never deleted."));
        var detail=DetailPanel(Theme.Wrap(workspaceDetails),wsOpenButton,wsGitButton,wsRenameButton,wsDefaultButton,more);
        return Page("Projects","Choose a trusted folder. Agents stay in their assigned projects.",SplitView(list,detail,460),
            Theme.Button("Add workspace",AddWorkspace,"plus",ButtonKind.Primary,"Trust a new project folder"));
    }
    private void UpdateWorkspaces()
    {
        if(workspaceList is null)return;
        var pending=WorkspaceRemoval.Pending(paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var states=new Dictionary<string,(string Label,Tone Tone)>(StringComparer.OrdinalIgnoreCase);
        foreach(var w in snapshot.Workspaces)
            states[w.Path]=pending.Contains(w.Path)?("Removal pending",Tone.Warning):!Directory.Exists(w.Path)?("Missing",Tone.Danger):
                Same(w.Path,Host.Config.DefaultWorkspace)?("Default",Tone.Accent):("Available",Tone.Success);
        workspaceStates=states;
        workspaceList.SetRows(snapshot.Workspaces,w=>w.Path);
        ShowWorkspace();
    }
    private void ShowWorkspace()
    {
        if(workspaceDetails is null||workspaceList is null)return;
        var w=workspaceList.Current;
        var none=w is null?"Select a workspace first.":null;
        foreach(var b in new[]{wsOpenButton,wsGitButton,wsRenameButton,wsDefaultButton})if(b is not null)b.BlockedReason=none;
        if(w is not null&&wsOpenButton is not null)wsOpenButton.BlockedReason=!Directory.Exists(w.Path)?"This folder no longer exists. Remove its trust or locate the project.":Same(w.Path,snapshot.Workspace)?"You are already viewing this workspace.":null;
        if(w is not null&&wsGitButton is not null&&!Same(w.Path,snapshot.Workspace))wsGitButton.BlockedReason="Open this workspace first; Git status runs in the viewed workspace.";
        if(w is null)
        {
            RichWriter.Show(workspaceDetails,"none",x=>x.Title("No workspace selected").Note("Choose a trusted workspace on the left, or add a new project folder."));
            return;
        }
        var (state,tone)=WorkspaceState(w);
        var git=Same(gitReportPath,w.Path)?gitReport:null;
        RichWriter.Show(workspaceDetails,w.Path+w.Name+state+git+snapshot.Workspace,x=>{
            x.Title(w.Name).Subtitle(w.Path);
            x.Section("Status").Field("State",state,Theme.ToneText(tone))
                .Field("Viewing",Same(w.Path,snapshot.Workspace)?"Yes — this is the current workspace":"No")
                .Field("Default",Same(w.Path,Host.Config.DefaultWorkspace)?"Yes":"No");
            x.Section("Git");
            if(git is not null)x.Code(git);else x.Note("Choose Git status to inspect the branch, recent commits and changed files.");
            x.Section("Good to know").Note("Switching your view never moves connected agents; each agent stays pinned to the workspace it was invited to. Removing trust is deferred to the next launch and never deletes files or history.");
        });
    }
    private async Task RemoveTrust()
    {
        if(workspaceList?.Current is not {} w)return;
        bool already=WorkspaceRemoval.Pending(paths).Contains(w.Path,StringComparer.OrdinalIgnoreCase);
        var text=already?"Cancel the scheduled trust removal for this workspace?":
            w.Path+"\n\nRemove this trust entry on the next desktop launch, after connections have closed. Files and history remain. Active candidate worktrees defer removal. Other trusted parent folders may still cover this path.";
        if(!Dialogs.Confirm(this,already?"Keep workspace":"Remove workspace trust",text,already?"Keep workspace":"Schedule removal",already?Tone.Accent:Tone.Danger))return;
        await RunAction(async()=>{
            await Task.Run(()=>WorkspaceRemoval.Toggle(paths,w.Path));
            Notify(already?"Scheduled removal cancelled.":"Trust removal scheduled for next launch. Access stays active until then.",already?Tone.Success:Tone.Warning);
        });
    }
    private async Task RenameWorkspace()
    {
        if(workspaceList?.Current is not {} w)return;
        var name=Dialogs.Ask(this,"Rename workspace","New alias (clients using the old alias must update)",w.Name,80);
        if(name is null)return;
        await RunAction(async()=>{await Task.Run(()=>Host.Config.SaveSupervisorWorkspaceName(paths,w.Path,name));Notify("Workspace renamed to "+name+". Folder and agent bindings unchanged.",Tone.Success);});
    }
    private async Task SetDefaultWorkspace()
    {
        if(workspaceList?.Current is not {} w)return;
        await RunAction(async()=>{await Task.Run(()=>Host.Config.SaveSupervisorDefaultWorkspace(paths,w.Path));Notify("Default workspace: "+w.Name,Tone.Success);});
    }
    private async void AddWorkspace()
    {
        if(host is null)return;
        using var folder=new FolderBrowserDialog{Description="Choose the exact project folder to trust",UseDescriptionForTitle=true,ShowNewFolderButton=true};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        var path=folder.SelectedPath;
        var alias=Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        if(snapshot.Workspaces.Any(w=>string.Equals(w.Name,alias,StringComparison.OrdinalIgnoreCase)))
            alias=Dialogs.Ask(this,"Name project","Choose a unique project name",alias,100);
        if(string.IsNullOrWhiteSpace(alias)||!Dialogs.Confirm(this,"Trust this folder?",path+"\n\nAuthorized agents may read and edit this project, and run approved build commands and (when the Director approves it) shell commands in it, according to host policy.","Trust folder",Tone.Warning))return;
        await RunAction(async()=>{
            await Task.Run(()=>Host.Guard.RegisterLiveWorkspace(path,alias));
            SelectWorkspace(path);Notify("Trusted "+alias,Tone.Success);
        });
    }
    private Task<bool> RefreshGit()=>RunAction(async()=>{
        var ws=RequireWorkspace();
        var r=await Invoke(ws,"git_status",new JsonObject{["recentCommits"]=5,["maxFiles"]=100});
        var d=Data(r);
        var branch=d?["branch"]?.ToString()??d?["branchLine"]?.ToString()??"inspected";
        gitPill.Set("Git · "+branch,Tone.Info,"Branch of the viewed workspace. Refresh from Workspaces › Git status.");
        try{gitReport=d?.ToJsonString(new JsonSerializerOptions{WriteIndented=true})??r.Summary;}catch{gitReport=r.Summary;}
        gitReportPath=ws;ShowWorkspace();SetStatus(r.Summary,Tone.Success);
    });

    // ───────────── Team ─────────────
    private Control CreateTeam()
    {
        var list=new DataList<BoardAgent>(a=>[a.Name,Fmt.Role(a.Role),Fmt.Presence(a.LastSeenAt).Label,Fmt.Ago(a.LastSeenAt)],("Agent",200),("Role",110),("Presence",110),("Last seen",110));
        teamList=list;
        list.Style=(a,col)=>col switch
        {
            0=>new CellStyle(Avatar:true,AvatarId:a.Id,Bold:true),
            1=>new CellStyle(Tone:Fmt.RoleTone(a.Role),Pill:true),
            2=>new CellStyle(Tone:Fmt.Presence(a.LastSeenAt).Tone,Dot:true),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        list.EmptyText="No agents yet";list.EmptyHint="Use Invite agent to copy a team invitation into an AI chat. The first agent to join becomes Director.";
        teamDetails=Theme.Reader();
        list.SelectedIndexChanged+=(_,_)=>ShowAgent();
        list.ItemActivate+=(_,_)=>{if(list.Current is {} a)MessageAgent(a);};
        teamMessageButton=Theme.Button("Message",()=>{if(list.Current is {} a)MessageAgent(a);},"chat",ButtonKind.Secondary,"Open a private conversation (double-click a row)");
        teamPermissionsButton=Theme.Button("Permissions",()=>_=EditAgentPolicy(),"shield",ButtonKind.Secondary,"Owner restrictions for this agent: shell, edits, Git, tasks and more");
        resumeButton=Theme.Button("Resume",()=>_=ResumeAgent(),"link",ButtonKind.Secondary,"Copy an invitation that reattaches this identity in a new chat");
        var more=MoreButton(
            new MenuEntry("Change role…","team",()=>_=ChangeRole(),Blocked:TeamBlocked,Tip:"Worker, reviewer or QA"),
            new MenuEntry("Make Director","crown",()=>_=AppointDirector(),Blocked:()=>TeamBlocked()??(list.Current?.Role=="coordinator"?"This agent is already the Director.":null),
                Tip:"Make this agent the room's sole coordinator"),
            MenuEntry.Separator,
            new MenuEntry("Revoke access…","close",()=>_=RevokeAgent(),Kind:ButtonKind.Danger,Blocked:TeamBlocked,Tip:"Invalidate the current attachment; work and history remain"));
        var detail=DetailPanel(Theme.Wrap(teamDetails),teamMessageButton,teamPermissionsButton,resumeButton,more);
        return Page("Agents","Manage team members, current work and permissions. Direct connections do not require a named identity.",SplitView(list,detail,460),Theme.Button("Connect",OpenConnections,"invite",ButtonKind.Primary));
    }
    private string? TeamBlocked()=>teamList?.Current is null?"Select an agent first.":snapshot.Room is null?"Select a room first.":null;
    private void UpdateTeam(){if(teamList is null)return;teamList.SetRows(snapshot.Agents,a=>a.Id);if(teamList.Current is null&&teamList.Rows.Count>0)teamList.SelectedIndices.Add(0);ShowAgent();}
    private void ShowAgent()
    {
        if(teamDetails is null)return;
        var a=teamList?.Current;var reason=TeamBlocked();
        foreach(var b in new[]{teamMessageButton,teamPermissionsButton,resumeButton})if(b is not null)b.BlockedReason=reason;
        if(a is null)
        {
            RichWriter.Show(teamDetails,"none",x=>x.Title("No agent selected").Note("Select an agent to see its identity, current work, activity and permissions."));
            return;
        }
        var (presence,tone)=Fmt.Presence(a.LastSeenAt);
        var tasks=snapshot.Tasks.Where(t=>t.OwnerId==a.Id).ToArray();
        var edits=snapshot.Edits.Where(e=>e.SessionId==a.Id).ToArray();
        var jobs=snapshot.Jobs.Count(j=>j.SessionId==a.Id&&j.Status is "running" or "queued");
        var errors=snapshot.Calls.Count(c=>c.SessionId==a.Id&&!c.Success);
        policyCache.TryGetValue(a.Id,out var policy);
        if(policy is null)LoadPolicy(a.Id);
        var sig=string.Join("|",a.Id,a.Name,a.Role,a.Generation,presence,string.Join(",",tasks.Select(t=>t.Id+t.Status)),edits.Length,jobs,errors,policy?.Revision);
        RichWriter.Show(teamDetails,sig,x=>{
            x.Title(a.Name,AgentColors.For(a.Id)).Subtitle(Fmt.Role(a.Role)+"  ·  "+presence+"  ·  last seen "+Fmt.Ago(a.LastSeenAt),Theme.ToneText(tone));
            x.Section("Current work");
            if(tasks.Length==0)x.Note("No tasks assigned.");
            foreach(var t in tasks){var (label,taskTone)=Fmt.TaskStatus(t.Status);x.Bullet(t.Title+"  —  "+label,Theme.ToneText(taskTone));}
            x.Section("Activity").Field("Edits",edits.Length.ToString())
                .Field("Active jobs",jobs.ToString()).Field("Errors",errors.ToString(),errors>0?Theme.ErrorText:null);
            x.Section("Authority").Line(Fmt.RoleDescription(a.Role));
            x.Section("Permissions");
            if(policy is null)x.Note("Loading…");
            else if(policy.Denied.Length==0)x.Line("No restrictions. Host autonomy ceilings still apply.",Theme.SuccessText);
            else foreach(var g in policy.Denied)
                x.Bullet("Restricted: "+PolicyDialog.Label(g)+(policy.DirectorDenied.Contains(g)&&!policy.OwnerDenied.Contains(g)?"  (by Director)":""),Theme.ErrorText);
            x.Section("Identity").Field("Agent ID",a.Id).Field("Generation",a.Generation.ToString())
                .Gap().Note("A registered identity is not proof that its AI chat is currently active. Owner and Director restrictions are enforced on every named call.");
        });
    }
    private async void LoadPolicy(string id)
    {
        if(host is null||policyCache.ContainsKey(id)||!policyLoading.Add(id))return;
        try{var p=await Task.Run(()=>Host.Board.GetPolicy(id));policyCache[id]=p;if(teamList?.Current?.Id==id)ShowAgent();}
        catch{}
        finally{policyLoading.Remove(id);}
    }
    private async Task ChangeRole()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(a.Role=="coordinator"){SetStatus("Appoint a replacement Director first.",Tone.Warning);return;}
        var role=Dialogs.Choose(this,"Change role · "+a.Name,"Roles are presets. Owner and Director restrictions still apply on top.",
            [("worker","Worker","Claims tasks, edits, builds and runs commands"),("reviewer","Reviewer","Read-only; records exact-commit reviews"),("qa","QA","Builds, tests and runs commands; no source edits")],a.Role);
        if(role is null)return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.ChangeMemberRole(room,a.Id,role));
            Notify(a.Name+" is now "+Fmt.Role(role)+". Previous review decisions were withdrawn.",Tone.Success);
        });
    }
    private async Task EditAgentPolicy(BoardAgent? agent=null)
    {
        var a=agent??teamList?.Current;
        if(a is null||snapshot.Room is not {} room){SetStatus("Select an agent first.",Tone.Warning);return;}
        await RunAction(async()=>{
            var current=await Task.Run(()=>Host.Board.GetPolicy(a.Id));
            using var dlg=new PolicyDialog(a,current);
            if(dlg.ShowDialog(this)!=DialogResult.OK)return;
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            var saved=await Task.Run(()=>Host.Board.SetPolicy(room,a.Id,current.Revision,dlg.Denied));
            policyCache[a.Id]=saved;
            Notify("Permissions saved for "+a.Name+". In-flight operations may finish.",Tone.Success);
        });
    }
    private async Task RevokeAgent()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(!Dialogs.Confirm(this,"Revoke "+a.Name+"?","Invalidates the current named attachment and resume credential. Public calls receive cancellation; existing work and assignments remain. Privileged owner keys are unaffected. Use a fresh resume invitation to reattach.","Revoke access",Tone.Danger))return;
        await RunAction(async()=>{
            await Task.Run(()=>{Host.Board.RevokeAgent(room,a.Id);Host.Universal.RevokeAgentSessions(a.Id);});
            Notify(a.Name+" revoked. Unique work was kept.",Tone.Warning);
        });
    }
    private async Task AppointDirector()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(!Dialogs.Confirm(this,"Make "+a.Name+" Director?",a.Name+" becomes the room's sole coordinator. Existing identities and work are preserved; outstanding resume invitations are invalidated.","Make Director",Tone.Warning))return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.TransferDirector(room,a.Id));
            Notify(a.Name+" is now Director.",Tone.Success);
        });
    }
    private async Task ResumeAgent(BoardAgent? agent=null)
    {
        var a=agent??teamList?.Current;
        if(a is null||snapshot.Room is not {} room){SetStatus("Select an agent first.",Tone.Warning);return;}
        if(!Dialogs.Confirm(this,"Resume "+a.Name,"A fresh invitation reattaches this durable identity in a new chat. Redeeming it rotates the old board credential.","Copy resume invitation"))return;
        await RunAction(async()=>{
            var conn=await Host.Universal.ShareAsync(room.Workspace,lifetime.Token,collaborative:true,roomName:room.Name);
            try
            {
                var invite=await Task.Run(()=>Host.Board.CreateOwnerInvitation(room,a.Id,a.Role,1));
                Clipboard.SetText(conn.Instructions+"\nIMPORTANT: Resume existing username "+a.Name+" using agent_join with inviteCode="+invite.Code+". Do not register a new identity.");
            }catch{conn.Access.Revoke();throw;}
            Notify("Resume invitation for "+a.Name+" copied. The previous attachment stays valid until it is redeemed.",Tone.Success);
        });
    }

    // ───────────── Tasks (board) ─────────────
    private TableLayoutPanel? taskLayout;
    private Control? taskDetailHost;
    private Control CreateTasks()
    {
        var board=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=TaskLanes.Length,RowCount=1,Margin=Padding.Empty,Padding=Padding.Empty,BackColor=Theme.Base};
        board.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        for(int i=0;i<TaskLanes.Length;i++)
        {
            var lane=TaskLanes[i];board.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/TaskLanes.Length));
            var column=new TaskColumn(lane.Title,lane.Tone,lane.Empty,AgentName);
            column.Picked+=t=>{foreach(var c in taskColumns.Values)if(c!=column)c.ClearSelection();selectedTaskId=t.Id;ShowTask();};
            column.Activated+=t=>_=ManageTask(t,DefaultTaskAction(t));
            taskColumns[lane.Status]=column;board.Controls.Add(column,i,0);
        }
        taskDetails=Theme.Reader();
        taskAssignButton=Theme.Button("Assign…",()=>_=ManageTask(SelectedTask,"assign"),"user",ButtonKind.Secondary,"Assign or reassign the task with a lease");
        taskCompleteButton=Theme.Button("Complete…",()=>_=ManageTask(SelectedTask,"complete"),"check",ButtonKind.Success,"Mark done with evidence");
        taskBlockButton=Theme.Button("Block…",()=>_=ManageTask(SelectedTask,"block"),"warning",ButtonKind.Danger,"Mark blocked with the reason");
        var more=MoreButton(
            new MenuEntry("Reopen…","refresh",()=>_=ManageTask(SelectedTask,"reopen"),Blocked:()=>SelectedTask is null?"Select a task first.":SelectedTask.Status=="open"?"The task is already open.":null,Tip:"Return the task to Open"),
            new MenuEntry("Edit title and details…","file-edit",()=>_=ManageTask(SelectedTask,"revise"),Blocked:()=>SelectedTask is null?"Select a task first.":null,Tip:"Revise the task text"));
        var detail=DetailPanel(Theme.Wrap(taskDetails),taskAssignButton,taskCompleteButton,taskBlockButton,more);
        var layout=Theme.Cols(-1,0);layout.BackColor=Theme.Base;
        taskLayout=layout;
        var detailHost=Theme.Surface(Theme.Panel);taskDetailHost=detailHost;detailHost.Margin=new Padding(10,0,0,0);detailHost.Controls.Add(detail);detail.Dock=DockStyle.Fill;
        layout.Controls.Add(board,0,0);layout.Controls.Add(detailHost,1,0);
        return Page("Tasks","Plan and track work on the shared board. Agents claim, update and complete tasks with evidence.",layout,
            Theme.Button("Pins",ShowPins,"pin",ButtonKind.Secondary,"Pinned decisions and rules for this room"),
            Theme.Button("New task",NewTask,"plus",ButtonKind.Primary,"Create a task (Ctrl+N)"));
    }
    private BoardTask? SelectedTask=>selectedTaskId is null?null:snapshot.Tasks.FirstOrDefault(t=>t.Id==selectedTaskId);
    private static string DefaultTaskAction(BoardTask t)=>t.Status switch{"done"=>"reopen","blocked"=>"assign",_=>t.OwnerId is null?"assign":"complete"};
    private void UpdateTasks()
    {
        if(taskColumns.Count==0)return;
        foreach(var lane in TaskLanes)
        {
            var tasks=snapshot.Tasks.Where(t=>lane.Status=="open"?t.Status is not ("in_progress" or "blocked" or "done"):t.Status==lane.Status)
                .OrderByDescending(t=>t.UpdatedAt).ToArray();
            taskColumns[lane.Status].SetTasks(tasks);
        }
        ShowTask();
    }
    private void SelectTask(string id)
    {
        selectedTaskId=id;UpdateTasks();
        foreach(var c in taskColumns.Values)if(!c.SelectTask(id))c.ClearSelection();
        ShowTask();
    }
    private void ShowTask()
    {
        if(taskDetails is null)return;
        var t=SelectedTask;
        if(taskLayout is not null)
        {
            var width=t is null?0:Math.Min(Theme.Dpi(360),Math.Max(Theme.Dpi(260),taskLayout.Width/3));
            if(taskLayout.ColumnStyles[1].Width!=width)taskLayout.ColumnStyles[1].Width=width;
        }
        if(taskDetailHost is not null)taskDetailHost.Visible=t is not null;
        string? none=snapshot.Room is null?"Select a room first.":t is null?"Select a task first.":null;
        if(taskAssignButton is not null)taskAssignButton.BlockedReason=none??(t!.Status=="done"?"Reopen the task before assigning it.":null);
        if(taskCompleteButton is not null)taskCompleteButton.BlockedReason=none??(t!.Status=="done"?"This task is already done.":null);
        if(taskBlockButton is not null)taskBlockButton.BlockedReason=none??(t!.Status is "done" or "blocked"?"Only open or in-progress tasks can be blocked.":null);
        if(t is null)
        {
            var empty=snapshot.Tasks.Length==0;
            RichWriter.Show(taskDetails,"none:"+empty,x=>x.Title(empty?"No tasks yet":"No task selected")
                .Note(empty?"Create a task, or ask the Director to plan the work. Agents discover, claim and update tasks on the board.":"Select a card to see details, evidence and actions. Double-click a card to manage it."));
            return;
        }
        var (label,tone)=Fmt.TaskStatus(t.Status);
        RichWriter.Show(taskDetails,t.Id+t.Revision+t.Status+t.UpdatedAt.ToUnixTimeSeconds(),x=>{
            x.Title(t.Title).Subtitle(label+"  ·  revision "+t.Revision+"  ·  updated "+Fmt.Ago(t.UpdatedAt),Theme.ToneText(tone));
            x.Section("Details").Line(string.IsNullOrWhiteSpace(t.Details)?"No details.":t.Details);
            x.Section("Assignment").Field("Owner",t.OwnerId is null?"Unassigned":AgentName(t.OwnerId),t.OwnerId is null?null:AgentColors.For(t.OwnerId))
                .Field("Lease",t.LeaseUntil is {} lease?lease.ToLocalTime().ToString("g")+(lease<DateTimeOffset.UtcNow?"  (expired)":""):"None")
                .Field("Scope",t.WorkArea??"Whole project");
            x.Section("Evidence").Line(t.Evidence??"No evidence recorded yet.",t.Evidence is null?Theme.Muted:null);
        });
    }
    private async Task ManageTask(BoardTask? task,string action)
    {
        if(task is null||snapshot.Room is not {} room){SetStatus("Select a task first.",Tone.Warning);return;}
        using var dlg=new TaskManageDialog(task,snapshot.Agents,action);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.ChangeSupervisorTask(room,task.Id,dlg.Action,task.Revision,
                dlg.Evidence,dlg.Assignee,dlg.Lease,dlg.Action=="revise"?dlg.TaskTitle:null,dlg.Action=="revise"?dlg.TaskDetails:null));
            Notify("Task updated. Participants receive the board event.",Tone.Success);
        });
    }
    private async void NewTask()
    {
        if(host is null)return;
        if(snapshot.Room is null){SetStatus("Create or select a room first.",Tone.Warning);return;}
        var values=Dialogs.Fields(this,"Create task",("What needs doing?","",180,false),("Details and success criteria","",4000,true),("Limit to a folder (optional)","",240,false));
        if(values is null)return;
        await RunAction(async()=>{
            var room=RequireRoom();
            await Task.Run(()=>Host.Board.CreateSupervisorTask(room,values[0],values[1],values[2]));
            Notify("Task created. Agents can discover and claim it.",Tone.Success);
        });
    }
    private async void ShowPins()
    {
        if(host is null)return;
        if(snapshot.Room is not {} room){SetStatus("Create or select a room first.",Tone.Warning);return;}
        using var dlg=new PinsDialog(Host,room);
        dlg.ShowDialog(this);InvalidateSnapshot();
        await Task.CompletedTask;
    }

    // ───────────── Changes ─────────────
    private Control CreateChanges()
    {
        var list=new DataList<EditJournalRecord>(e=>[e.RelativePath,AgentName(e.SessionId),EditChangeLabel(e),Fmt.Ago(e.CreatedAtUtc)],
            ("File",220),("Agent",82),("Change",94),("When",72));
        editList=list;
        list.Style=(e,col)=>{
            var op=Fmt.EditOperation(e.Operation);
            return col switch
            {
                0=>new CellStyle(Icon:op.Icon,IconTone:e.Reverted?Tone.Muted:op.Tone,Tone:e.Reverted?Tone.Muted:null),
                1=>new CellStyle(Avatar:true,AvatarId:e.SessionId),
                2=>e.Reverted?new CellStyle(Tone:Tone.Muted,Pill:true):Fmt.IsArtifactEdit(e.Operation)?new CellStyle(Tone:Tone.Info):new CellStyle(Diff:true),
                _=>new CellStyle(Tone:Tone.Muted)
            };
        };
        list.EmptyText="No edits yet";list.EmptyHint="Every file change made through RAMCA is journaled here with its author, so you can inspect and undo it safely.";
        var filter=Theme.Input(false,"Filter by file, agent or operation");editFilter=filter;filter.Dock=DockStyle.Fill;filter.Margin=new Padding(0,6,10,0);
        filter.TextChanged+=(_,_)=>UpdateEdits();
        var chips=Theme.Flow();
        foreach(var (key,label,tip) in new[]{("all","All","Every journaled edit"),("live","Live","Edits that are still in effect"),("reverted","Reverted","Edits that were undone")})
        {
            var k=key;
            var chip=Theme.Button(label,()=>{changesMode=k;foreach(var (n,b) in changeChips){b.Selected=n==k;b.Invalidate();}UpdateEdits();},"",ButtonKind.Ghost,tip);
            changeChips[k]=chip;chips.Controls.Add(chip);
        }
        changeChips["all"].Selected=true;
        var filterRow=Theme.Cols(-1,Theme.Auto);filterRow.BackColor=Theme.Panel;filterRow.Controls.Add(filter,0,0);filterRow.Controls.Add(chips,1,0);
        var left=Theme.Rows(44,-1);left.BackColor=Theme.Panel;left.Controls.Add(filterRow,0,0);left.Controls.Add(list,0,1);
        var diff=new DiffPane("Choose an edit to see its changes.");
        editDiff=diff;
        list.SelectedIndexChanged+=(_,_)=>{if(!updatingEditRows)QueueEditPreview();UpdateEditActions();};
        reviewEditButton=Theme.Button("Refresh",()=>QueueEditPreview(true),"refresh",ButtonKind.Ghost,"Reload the selected edit");
        undoButton=Theme.Button("Undo edit…",()=>_=UndoEdit(),"undo",ButtonKind.Danger,"Restore the recorded snapshot after hash verification and an exact preview");
        return Page("Changes","Review applied edits or proposals before integration.",
            editInspectorSplit=SplitView(left,DetailPanel(diff,undoButton,reviewEditButton),440),
            Theme.Button("Proposed changes",()=>Navigate("Candidates"),"branch",ButtonKind.Secondary,"Review isolated work submitted by agents"));
    }
    private string EditChangeLabel(EditJournalRecord edit)
    {
        if(edit.Reverted)return "Reverted";
        if(Fmt.IsArtifactEdit(edit.Operation))return edit.ExistedBefore?"Replaced":"Imported";
        return verifiedEditCounts.TryGetValue(edit.EditId,out var count)
            ? $"+{count.Added}  −{count.Removed}"
            : edit.Operation switch { "create_file" or "patch_create" => "Created",
                "delete_file" or "patch_delete" => "Deleted", "rename_source" or "rename_destination" => "Renamed", _ => "Edited" };
    }
    private void UpdateEdits()
    {
        if(editList is null)return;
        var f=editFilter?.Text??"";
        updatingEditRows=true;
        try
        {
            editList.SetRows(snapshot.Edits
                .Where(e=>changesMode switch{"live"=>!e.Reverted,"reverted"=>e.Reverted,_=>true})
                .Where(e=>f.Length==0||($"{e.RelativePath} {AgentName(e.SessionId)} {e.Operation}").Contains(f,StringComparison.OrdinalIgnoreCase)).ToArray(),e=>e.EditId);
            if(editList.Current is null&&editList.Rows.Count>0)editList.SelectedIndices.Add(0);
        }
        finally{updatingEditRows=false;}
        QueueEditPreview();UpdateEditActions();
    }

    private void QueueEditPreview(bool force=false)
    {
        if(closing||host is null||editDiff is null)return;
        var edit=editList?.Current;
        var key=edit is null?null:edit.EditId+":"+edit.Reverted;
        if(!force&&selectedEditId==key)return;
        selectedEditId=key;
        editPreviewVersion++;
        if(edit is null)editDiff.Clear("No edits match this view.");
        else if(!Same(edit.Workspace,snapshot.Workspace))
            editDiff.Clear("This edit is in an isolated proposal. Open Proposed changes to review it.");
        else editDiff.Clear("Loading changes for "+edit.RelativePath+"…");
        if(editPreviewTask is not {IsCompleted:false})
            editPreviewTask=LoadSelectedEditAsync();
    }

    // One coalescing reader, not a modal action per click. A stale response
    // cannot replace a more recently selected row.
    private async Task LoadSelectedEditAsync()
    {
        while(!closing)
        {
            int version=editPreviewVersion;
            try
            {
                await Task.Delay(85,lifetime.Token);
                if(version!=editPreviewVersion)continue;
                var edit=editList?.Current;
                if(edit is null||!Same(edit.Workspace,snapshot.Workspace))return;
                if(Fmt.IsArtifactEdit(edit.Operation))
                {
                    ShowEditFileDetails(edit, "File transfer. Original bytes recorded without a text comparison.");
                    return;
                }
                var result=await Invoke(edit.Workspace,"inspect_diff",new JsonObject{["editId"]=edit.EditId,["maxChars"]=24000});
                if(version!=editPreviewVersion)continue;
                if(closing)return;
                var d=Data(result);
                if(d?["diffAvailable"]?.GetValue<bool>()!=true)
                {
                    ShowEditFileDetails(edit,d?["note"]?.ToString()??"Text comparison not available.");
                    return;
                }
                bool exact=d?["exact"]?.GetValue<bool>()==true;
                int? added=d?["linesAdded"]?.GetValue<int>();
                int? removed=d?["linesRemoved"]?.GetValue<int>();
                if(exact&&added.HasValue&&removed.HasValue)
                {
                    if(verifiedEditCounts.Count>=256)verifiedEditCounts.Clear();
                    verifiedEditCounts[edit.EditId]=(added.Value,removed.Value);
                    editList!.Invalidate();
                }
                var label=edit.RelativePath+"  ·  "+(exact?"Recorded edit":"Before vs current");
                if(added.HasValue&&removed.HasValue)label+=$"  ·  +{added} −{removed}";
                editDiff!.ShowDiff(d?["diff"]?.ToString()??"",label,d?["note"]?.ToString());
                return;
            }
            catch(OperationCanceledException) when(closing){return;}
            catch(Exception ex)
            {
                if(version!=editPreviewVersion)continue;
                if(!closing)editDiff!.Clear("Could not load changes: "+Host.Credentials.Redact(ex.Message));
                return;
            }
        }
    }
    private void ShowEditFileDetails(EditJournalRecord edit,string note)
    {
        var operation=Fmt.IsArtifactEdit(edit.Operation)?(edit.ExistedBefore?"Replaced":"Imported"):Fmt.EditOperation(edit.Operation).Verb;
        var message=$"{edit.RelativePath}\n\n{operation}  ·  {(edit.Reverted?"Reverted":"Recorded edit")}\n\n{note}\n\nBefore (recorded SHA-256):\n{edit.BeforeSha256}\n\nAfter (recorded SHA-256):\n{edit.AfterSha256}";
        editDiff!.Clear(message,"File details");
    }

    private void UpdateEditActions()
    {
        if(undoButton is null||reviewEditButton is null)return;
        var e=editList?.Current;
        string? reason=e is null?"Select an edit first.":!Same(e.Workspace,snapshot.Workspace)?"This edit lives in a private candidate; its owner inspects and undoes it.":null;
        reviewEditButton.BlockedReason=reason;
        undoButton.BlockedReason=reason??(e!.Reverted?"This edit was already reverted.":
            e.Operation.StartsWith("rename_")&&RenamePair(e) is null?"A rename can only be undone together with its verified pair.":null);
    }
    private (EditJournalRecord Source,EditJournalRecord Destination)? RenamePair(EditJournalRecord e)
    {
        if(!e.Operation.StartsWith("rename_"))return null;
        var other=snapshot.Edits.Where(x=>x.EditId!=e.EditId&&x.SessionId==e.SessionId&&Same(x.Workspace,e.Workspace)&&x.CreatedAtUtc==e.CreatedAtUtc&&!x.Reverted&&
            ((e.Operation=="rename_source"&&x.Operation=="rename_destination"&&e.BeforeSha256==x.AfterSha256)||(e.Operation=="rename_destination"&&x.Operation=="rename_source"&&x.BeforeSha256==e.AfterSha256))).Take(2).ToArray();
        if(other.Length!=1)return null;return e.Operation=="rename_source"?(e,other[0]):(other[0],e);
    }
    private async Task UndoEdit()
    {
        var e=editList?.Current;if(e is null||e.Reverted||!Same(e.Workspace,snapshot.Workspace))return;
        var pair=RenamePair(e);
        if(e.Operation.StartsWith("rename_")&&pair is null)return;
        await RunAction(async()=>{
            string? expected=null;
            if(pair is null)
            {
                var preview=await Invoke(e.Workspace,"revert_edit",new JsonObject{["editId"]=e.EditId,["previewOnly"]=true});
                var data=Data(preview);
                expected=data?["currentSha256"]?.ToString()??throw new InvalidOperationException("No verified preview hash.");
                var diff=data?["diff"]?.ToString()??"Binary or oversized content; exact checksums verified.";
                if(!smoke&&!ConfirmUndoPreview(e.RelativePath,diff,data?["selective"]?.GetValue<bool>()==true,expected,data?["restoredSha256"]?.ToString()))return;
            }
            else if(!smoke&&!Dialogs.Confirm(this,"Reverse complete rename?",pair.Value.Destination.RelativePath+" → "+pair.Value.Source.RelativePath+"\n\nBoth recorded paths and hashes must still match.","Undo rename",Tone.Danger))return;
            var result=pair is {} p?await Invoke(e.Workspace,"revert_rename",new JsonObject{["sourceEditId"]=p.Source.EditId,["destinationEditId"]=p.Destination.EditId},true):
                await Invoke(e.Workspace,"revert_edit",new JsonObject{["editId"]=e.EditId,["expectedCurrentSha256"]=expected},true);
            editDiff!.Clear(result.Summary);Notify(result.Summary,Tone.Success);
        });
    }
    private bool ConfirmUndoPreview(string path,string patch,bool selective,string currentHash,string? restoredHash)
    {
        using var form=Dialogs.Window("Review undo",new Size(900,650));
        var rows=Theme.Rows(60,-1,54);rows.Padding=new Padding(14);
        var intro=Theme.Label(selective?"Only this edit will be reversed; later independent changes are retained.":"The recorded prior file state will be restored.",true);
        intro.AutoSize=false;intro.Dock=DockStyle.Fill;
        rows.Controls.Add(intro,0,0);
        var preview=new DiffPane("");
        if(string.IsNullOrWhiteSpace(patch))preview.Clear("Current SHA-256:\n"+currentHash+"\n\nRestore SHA-256:\n"+restoredHash+"\n\nThe file is checked again before applying.","File undo preview");
        else preview.ShowDiff(patch,path+"  ·  Undo preview","Verified current and restored hashes. The file is checked again before applying.");
        Theme.Tip(intro,"Current: "+currentHash+"\nRestore: "+restoredHash);
        rows.Controls.Add(preview,0,1);
        var actions=Theme.Flow();actions.FlowDirection=FlowDirection.RightToLeft;actions.Dock=DockStyle.Fill;
        var yes=Theme.Button("Undo verified edit",()=>form.DialogResult=DialogResult.OK,"undo",ButtonKind.Danger);
        var no=Theme.Button("Cancel",()=>form.DialogResult=DialogResult.Cancel,"",ButtonKind.Ghost);
        actions.Controls.Add(yes);actions.Controls.Add(no);rows.Controls.Add(actions,0,2);
        form.Controls.Add(rows);form.CancelButton=no;form.Shown+=(_,_)=>no.Focus();
        return form.ShowDialog(this)==DialogResult.OK;
    }

    internal async Task SmokeInspectArtifact(string id)
    {
        Navigate("Changes");
        var index=editList!.Rows.ToList().FindIndex(e=>e.EditId==id);
        if(index<0)throw new InvalidOperationException("Artifact journal edit missing.");
        editList.SelectedIndices.Clear();editList.SelectedIndices.Add(index);
        if(editPreviewTask is not null)await editPreviewTask;
        if(editDiff?.ShowsFileDetails!=true||undoButton!.Blocked)
            throw new InvalidOperationException("Artifact details or undo action unavailable.");
    }

    internal async Task SmokeInspectAndUndo(string id)
    {
        Navigate("Changes");
        var index=editList!.Rows.ToList().FindIndex(e=>e.EditId==id);
        if(index<0)throw new InvalidOperationException("Journal edit missing from UI.");
        editList.SelectedIndices.Clear();editList.SelectedIndices.Add(index);
        if(reviewEditButton!.Blocked||undoButton!.Blocked)throw new InvalidOperationException("Edit actions unavailable.");
        if(editPreviewTask is not null)await editPreviewTask;
        if(editDiff?.HasDiff!=true)throw new InvalidOperationException("Selection did not automatically load the diff.");
        await UndoEdit();
    }

    // ───────────── Candidates ─────────────
    private Control CreateCandidates()
    {
        var list=new DataList<AgentCandidate>(c=>[c.Title,c.Username,Fmt.CandidateState(c.State).Label,Fmt.Short(c.SubmittedCommit),Fmt.Ago(c.UpdatedUtc)],
            ("Candidate",210),("Agent",130),("State",130),("Commit",80),("Updated",90));
        candidateList=list;
        list.Style=(c,col)=>col switch
        {
            0=>new CellStyle(Icon:"branch",IconTone:Fmt.CandidateState(c.State).Tone),
            1=>new CellStyle(Avatar:true,AvatarId:c.AgentId),
            2=>new CellStyle(Tone:Fmt.CandidateState(c.State).Tone,Pill:true),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        list.EmptyText="No candidates yet";list.EmptyHint="Agents create private candidate worktrees for isolated work, then submit an exact commit for review and your approval.";
        var diff=new DiffPane("Select a candidate. Submitted candidates can be reviewed here before integration.");candidateDiff=diff;
        list.SelectedIndexChanged+=(_,_)=>{if(!updatingCandidateRows)QueueCandidatePreview();UpdateCandidateActions();};
        candidateReviewButton=Theme.Button("Refresh",()=>QueueCandidatePreview(true),"refresh",ButtonKind.Ghost,"Reload the exact submitted diff");
        candidateIntegrateButton=Theme.Button("Integrate…",()=>_=IntegrateCandidate(),"merge",ButtonKind.Success,"Fast-forward main to the submitted commit after your local approval");
        candidateAskButton=Theme.Button("Ask Director",()=>_=AskCoordinator(),"chat",ButtonKind.Ghost,"Send the Director a private review or integration instruction");
        var more=MoreButton(new MenuEntry("Proposal details","info",ShowCandidateDetails),MenuEntry.Separator,new MenuEntry("Archive checkout…","archive",()=>_=ArchiveCandidate(),Kind:ButtonKind.Danger,
            Blocked:()=>list.Current is null?"Select a candidate first.":null,Tip:"Remove a clean integrated checkout or archive an empty failed creation; proposal history stays"));
        return Page("Proposed changes","Review submitted changes before adding them to your project.",
            candidateInspectorSplit=SplitView(list,DetailPanel(diff,candidateReviewButton,candidateIntegrateButton,candidateAskButton,more),480),
            Theme.Button("Applied edits",()=>Navigate("Changes"),"diff",ButtonKind.Secondary,"Return to the edit journal"),
            Theme.Button("Review gate…",()=>_=ShowReviews(),"shield",ButtonKind.Secondary,"How many independent approvals, QA and Director reviews are required"));
    }
    private void UpdateCandidates()
    {
        if(candidateList is null)return;
        updatingCandidateRows=true;
        try
        {
            candidateList.SetRows(snapshot.Candidates,c=>c.Id);
            if(candidateList.Current is null&&candidateList.Rows.Count>0)candidateList.SelectedIndices.Add(0);
        }
        finally{updatingCandidateRows=false;}
        QueueCandidatePreview();UpdateCandidateActions();
    }
    private void QueueCandidatePreview(bool force=false)
    {
        if(closing||host is null||candidateDiff is null)return;
        var c=candidateList?.Current;
        var key=c is null?null:c.Id+":"+c.SubmittedCommit+":"+c.State;
        if(!force&&key==selectedCandidateId)return;
        selectedCandidateId=key;candidatePreviewVersion++;
        if(c is null)candidateDiff.Clear("No proposed changes selected.");
        else if(c.SubmittedCommit is null)
            candidateDiff.Clear(c.Title+"\n"+c.Username+" · "+Fmt.CandidateState(c.State).Label+"\n\nNo submitted commit to review yet.\n"+(c.FailureExecutionId is null?"":"Failure execution: "+c.FailureExecutionId+"\n")+"\nReported evidence (unverified):\n"+(c.Evidence??"None"));
        else candidateDiff.Clear("Loading proposed changes…");
        if(candidatePreviewTask is not {IsCompleted:false})candidatePreviewTask=LoadCandidatePreviewAsync();
    }
    private async Task LoadCandidatePreviewAsync()
    {
        while(!closing)
        {
            int version=candidatePreviewVersion;
            try
            {
                await Task.Delay(85,lifetime.Token);
                if(version!=candidatePreviewVersion)continue;
                var c=candidateList?.Current;
                if(c?.SubmittedCommit is null)return;
                var patch=await Task.Run(()=>Host.Candidates.ReviewForSupervisorAsync(c.Workspace,c.Id,lifetime.Token,c.SubmittedCommit));
                if(version!=candidatePreviewVersion)continue;
                if(!closing)candidateDiff!.ShowDiff(patch,c.Title+"  ·  "+Fmt.Short(c.SubmittedCommit),"Submitted commit. Integration still requires review and local approval.");
                return;
            }
            catch(OperationCanceledException) when(closing){return;}
            catch(Exception ex)
            {
                if(version!=candidatePreviewVersion)continue;
                if(!closing)candidateDiff!.Clear("Could not load proposed changes: "+Host.Credentials.Redact(ex.Message));
                return;
            }
        }
    }
    private void UpdateCandidateActions()
    {
        var c=candidateList?.Current;
        string? none=c is null?"Select a candidate first.":null;
        if(candidateReviewButton is not null)candidateReviewButton.BlockedReason=none??(c!.SubmittedCommit is null?"This candidate has not been submitted yet.":null);
        if(candidateIntegrateButton is not null)candidateIntegrateButton.BlockedReason=none??(c!.State!="submitted"||c.SubmittedCommit is null?"Only submitted candidates can be integrated.":
            host is not null&&Host.Registry.IsPaused?"Resume writes before integrating.":null);
        if(candidateAskButton is not null)candidateAskButton.BlockedReason=none??(snapshot.Agents.All(a=>a.Role!="coordinator")?"No Director is registered in this room.":null);
    }
    private void ShowCandidateDetails()
    {
        if(candidateList?.Current is not {} c)return;
        using var dialog=Dialogs.Window("Proposal details",new Size(720,550));
        var details=Theme.Reader();details.Text=$"{c.Title}\n{c.Username} · {Fmt.CandidateState(c.State).Label}\n\nBase: {c.BaseCommit}\nSubmitted: {c.SubmittedCommit??"Not submitted"}\n\nReported evidence (not independently verified):\n{c.Evidence??"None"}";
        dialog.Controls.Add(Theme.Wrap(details,16));dialog.ShowDialog(this);
    }
    private async Task IntegrateCandidate()
    {
        var c=candidateList?.Current;
        if(c is null||c.State!="submitted"||c.SubmittedCommit is null){SetStatus("Select a submitted candidate.",Tone.Warning);return;}
        if(Host.Registry.IsPaused){SetStatus("Resume writes before requesting integration.",Tone.Warning);return;}
        await RunAction(async()=>{
            var result=await Host.Candidates.IntegrateForSupervisorAsync(c.Workspace,c.Id,lifetime.Token);
            if(!result.Success)throw new InvalidOperationException(result.ErrorCode+": "+result.Summary);
            Notify(result.Summary,Tone.Success);
        });
    }
    private async Task ShowReviews()
    {
        var c=candidateList?.Current;
        if(snapshot.Room is not {} room){SetStatus("Select a room first.",Tone.Warning);return;}
        await RunAction(async()=>{
            var policy=await Task.Run(()=>Host.Board.GetReviewPolicy(room.Workspace));
            using var dialog=Dialogs.Window("Review gate",new Size(690,590));
            var rows=Theme.Rows(52,40,38,38,-1,52);rows.Padding=new Padding(18,14,18,12);dialog.Controls.Add(rows);
            var head=Theme.Flow();head.Controls.Add(new IconView("shield",Tone.Accent,30));
            var title=Theme.Label("Review gate · your approval is always required",false,Theme.Title);title.Margin=new Padding(0,7,0,0);head.Controls.Add(title);
            rows.Controls.Add(head,0,0);
            var number=new NumericUpDown{Minimum=0,Maximum=2,Value=policy.IndependentApprovals,BackColor=Theme.Raised,ForeColor=Theme.Text,Width=60};
            var line=Theme.Flow();line.Controls.Add(Theme.Label("Independent approvals required",true));line.Controls.Add(number);rows.Controls.Add(line,0,1);
            var qa=new CheckBox{Text="Require an independent QA approval",Checked=policy.RequireQa,AutoSize=true,ForeColor=Theme.Text};
            var lead=new CheckBox{Text="Require an independent Director approval",Checked=policy.RequireDirector,AutoSize=true,ForeColor=Theme.Text};
            rows.Controls.Add(qa,0,2);rows.Controls.Add(lead,0,3);
            var info=Theme.Reader();
            if(c?.SubmittedCommit is {} commit)
            {
                var decisions=await Task.Run(()=>Host.Board.ListCandidateReviews(c.Workspace,c.Id,commit));
                var blocker=await Task.Run(()=>Host.Board.ReviewBlocker(c.Workspace,c.Id,commit,c.AgentId));
                RichWriter.Show(info,"r",x=>{
                    x.Title(c.Title).Subtitle(commit);
                    x.Line(blocker??"Review gate satisfied; your local approval is still required.",blocker is null?Theme.SuccessText:Theme.WarningText);
                    x.Section("Decisions");
                    if(!decisions.Any())x.Note("No review decisions yet.");
                    foreach(var d in decisions)x.Bullet(d.ReviewerName+" · "+Fmt.Role(d.Role)+" · "+d.Decision+"\n"+d.Evidence,d.Decision=="approve"?Theme.SuccessText:Theme.WarningText);
                });
            }
            else RichWriter.Show(info,"n",x=>x.Note("Select a submitted candidate to see its exact-commit decisions. The settings above apply to this whole project."));
            rows.Controls.Add(Theme.Wrap(info,10),0,4);
            var buttons=Theme.Flow();buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Dock=DockStyle.Fill;
            buttons.Controls.Add(Theme.Button("Save gate",()=>dialog.DialogResult=DialogResult.OK,"check",ButtonKind.Primary,"Save the review requirements"));
            buttons.Controls.Add(Theme.Button("Close",()=>dialog.DialogResult=DialogResult.Cancel,"",ButtonKind.Ghost));
            rows.Controls.Add(buttons,0,5);
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.SetReviewPolicy(room,policy.Revision,(int)number.Value,qa.Checked,lead.Checked));
            Notify("Review gate saved. Exact-commit approval is still mandatory.",Tone.Success);
        });
    }
    private async Task ArchiveCandidate()
    {
        var c=candidateList?.Current;if(c is null)return;
        if(!Dialogs.Confirm(this,"Archive candidate checkout?",c.Title+"\n\nRemoves a checkout only if it is clean and the exact submitted commit is preserved in main, or archives a failed creation only if no checkout exists. Proposal history stays available. Nothing is force-deleted.","Archive verified checkout",Tone.Danger))return;
        await RunAction(async()=>{
            var result=await Host.Candidates.ArchiveForSupervisorAsync(c.Workspace,c.Id,lifetime.Token);
            if(!result.Success)throw new InvalidOperationException(result.Summary);
            Notify(result.Summary,Tone.Success);
        });
    }
    private async Task AskCoordinator()
    {
        var c=candidateList?.Current;var a=snapshot.Agents.FirstOrDefault(a=>a.Role=="coordinator");
        if(c is null||a is null||snapshot.Room is null){SetStatus("Select a candidate and make sure a Director is registered.",Tone.Warning);return;}
        var msg=Dialogs.Ask(this,"Message "+a.Name,"Review or integration instruction (private to the Director)","Review candidate "+c.Id+" and report evidence before proposing integration.",4000,true);
        if(msg is not null)await PostMessage(snapshot.Room,msg,a.Id);
    }
}

/// <summary>Scrollable, numbered review with bounded pages for very large diffs.</summary>
internal sealed class DiffPane : UserControl
{
    private readonly RichTextBox unified = Theme.Reader(true), before = Theme.Reader(true), after = Theme.Reader(true);
    private readonly Label title = Theme.Label("", false, Theme.Bold), notice = Theme.Label("", true, Theme.Small),
        position = Theme.Label("", true, Theme.Small);
    private readonly SplitContainer split = Theme.Split(first: 300);
    private readonly Panel canvas = Theme.Surface();
    private readonly TableLayoutPanel layout;
    private readonly RamcaButton previous, next, more, back, unifiedButton, splitButton, copy;
    private readonly List<string> unifiedLines = [];
    private readonly List<(string Before, string After)> splitLines = [];
    private readonly List<(int Unified, int Split)> hunkStarts = [];
    private int RowCount => sideBySide ? splitLines.Count : unifiedLines.Count;
    private int HunkRow(int index) => sideBySide ? hunkStarts[index].Split : hunkStarts[index].Unified;
    private string diff = "";
    private int page, selectedHunk;
    private const int PageLines = 400;
    private bool sideBySide, syncingScroll;
    internal bool HasDiff => diff.Length > 0;
    internal bool ShowsFileDetails => !HasDiff && title.Text == "File details" &&
        layout.RowStyles[2].Height == 0 && unified.Text.Contains("After (recorded SHA-256):");

    internal DiffPane(string initial)
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Panel;
        Padding = new Padding(10, 6, 10, 8);
        layout = Theme.Rows(30, 0, 42, 0, -1);
        layout.BackColor = Theme.Panel;
        foreach (var label in new[] { title, notice })
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
        }
        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(notice, 0, 1);

        var toolbar = Theme.Flow();
        unifiedButton = Theme.Button("Unified", () => Mode(false), "changes", ButtonKind.Ghost, "One numbered, scrollable diff");
        splitButton = Theme.Button("Split", () => Mode(true), "split", ButtonKind.Ghost, "Aligned before and after");
        previous = Theme.IconButton("chevron-up", () => MoveHunk(-1), "Previous change");
        next = Theme.IconButton("chevron-down", () => MoveHunk(1), "Next change");
        copy = Theme.IconButton("copy", () => { if (HasDiff) Clipboard.SetText(diff); }, "Copy raw diff");
        foreach (var button in new[] { unifiedButton, splitButton, previous, next, copy }) toolbar.Controls.Add(button);
        var toolbarHost = Theme.Surface();
        toolbarHost.AutoScroll = true;
        toolbar.Dock = DockStyle.Top;
        toolbarHost.Controls.Add(toolbar);
        layout.Controls.Add(toolbarHost, 0, 2);

        var paging = Theme.Flow();
        back = Theme.Button("Previous page", () => ChangePage(-1), "", ButtonKind.Ghost);
        more = Theme.Button("Next page", () => ChangePage(1), "", ButtonKind.Ghost);
        paging.Controls.Add(back);
        paging.Controls.Add(position);
        paging.Controls.Add(more);
        layout.Controls.Add(paging, 0, 3);

        static Control Column(string name, RichTextBox reader)
        {
            var column = Theme.Rows(26, -1);
            column.BackColor = Theme.Panel;
            column.Controls.Add(Theme.Label(name, true, Theme.SmallBold), 0, 0);
            column.Controls.Add(reader, 0, 1);
            return column;
        }
        unified.WordWrap = false;
        foreach (var reader in new[] { unified, before, after })
            reader.ScrollBars = RichTextBoxScrollBars.Both;
        split.Panel1.Controls.Add(Column("Before", before));
        split.Panel2.Controls.Add(Column("After", after));
        before.VScroll += (_, _) => SyncScroll(before, after);
        after.VScroll += (_, _) => SyncScroll(after, before);
        canvas.Controls.Add(split);
        canvas.Controls.Add(unified);
        layout.Controls.Add(canvas, 0, 4);
        Controls.Add(layout);
        Mode(false);
        Clear(initial);
    }

    private void SyncScroll(RichTextBox source, RichTextBox destination)
    {
        if (syncingScroll || !sideBySide || !destination.IsHandleCreated) return;
        syncingScroll = true;
        try
        {
            var target = NativeAppearance.ReadScroll(destination);
            target.Y = NativeAppearance.ReadScroll(source).Y;
            NativeAppearance.RestoreScroll(destination, target);
        }
        finally { syncingScroll = false; }
    }

    private void SetNotice(string? message)
    {
        notice.Text = message ?? "";
        Theme.Tip(notice, message);
        layout.RowStyles[1].Height = string.IsNullOrWhiteSpace(message) ? 0 : Theme.Dpi(34);
    }

    internal void Clear(string message, string label = "Details")
    {
        diff = "";
        unifiedLines.Clear();
        splitLines.Clear();
        hunkStarts.Clear();
        page = selectedHunk = 0;
        title.Text = label;
        Theme.Tip(title, label);
        SetNotice(null);
        layout.RowStyles[2].Height = 0;
        split.Visible = false;
        unified.Visible = true;
        unified.BringToFront();
        unified.WordWrap = true;
        unified.Text = message;
        before.Text = message;
        after.Clear();
        UpdateButtons();
    }

    internal void ShowDiff(string text, string label, string? note = null)
    {
        diff = text.Length > 524288 ? text[..524288] + "\n[display limit reached]" : text;
        title.Text = label;
        Theme.Tip(title, label);
        layout.RowStyles[2].Height = Theme.Dpi(42);
        unified.WordWrap = false;
        split.Visible = sideBySide;
        unified.Visible = !sideBySide;
        if (sideBySide) split.BringToFront(); else unified.BringToFront();
        bool truncated = diff.Contains("[diff preview truncated]", StringComparison.Ordinal) ||
            diff.Contains("[display limit reached]", StringComparison.Ordinal);
        SetNotice(truncated ? (string.IsNullOrEmpty(note) ? "" : note + "  ") + "Preview truncated; the raw diff is also limited." : note);
        unifiedLines.Clear();
        splitLines.Clear();
        hunkStarts.Clear();
        page = selectedHunk = 0;
        var raw = diff.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        int oldLine = 0, newLine = 0, oldRemaining = 0, newRemaining = 0;
        var removed = new List<(int Number, string Text)>();
        var added = new List<(int Number, string Text)>();
        void Plain(string value)
        {
            unifiedLines.Add(value);
            splitLines.Add((value, value));
        }
        void Flush()
        {
            foreach (var item in removed) unifiedLines.Add($"- {item.Number,5}        {item.Text}");
            foreach (var item in added) unifiedLines.Add($"+       {item.Number,5}  {item.Text}");
            for (int i = 0; i < Math.Max(removed.Count, added.Count); i++)
            {
                var l = i < removed.Count ? $"- {removed[i].Number,5}  {removed[i].Text}" : "";
                var r = i < added.Count ? $"+ {added[i].Number,5}  {added[i].Text}" : "";
                splitLines.Add((l, r));
            }
            removed.Clear();
            added.Clear();
        }
        foreach (var line in raw)
        {
            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                Flush();
                var match = System.Text.RegularExpressions.Regex.Match(line, @"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(.*)");
                if (match.Success && int.TryParse(match.Groups[1].Value, out oldLine) &&
                    int.TryParse(match.Groups[3].Value, out newLine))
                {
                    oldRemaining = match.Groups[2].Success && int.TryParse(match.Groups[2].Value, out var oldCount) ? oldCount : 1;
                    newRemaining = match.Groups[4].Success && int.TryParse(match.Groups[4].Value, out var newCount) ? newCount : 1;
                    hunkStarts.Add((unifiedLines.Count, splitLines.Count));
                    Plain($"@@  Lines {oldLine} → {newLine}{match.Groups[5].Value}");
                }
                else Plain(line);
            }
            else if (oldRemaining > 0 && line.StartsWith("-", StringComparison.Ordinal))
            {
                removed.Add((oldLine++, line[1..]));
                oldRemaining--;
            }
            else if (newRemaining > 0 && line.StartsWith("+", StringComparison.Ordinal))
            {
                added.Add((newLine++, line[1..]));
                newRemaining--;
            }
            else if (oldRemaining > 0 && newRemaining > 0 && line.StartsWith(" ", StringComparison.Ordinal))
            {
                Flush();
                var textLine = line[1..];
                unifiedLines.Add($"  {oldLine,5} {newLine,5}  {textLine}");
                splitLines.Add(($"  {oldLine++,5}  {textLine}", $"  {newLine++,5}  {textLine}"));
                oldRemaining--; newRemaining--;
            }
            else
            {
                Flush();
                if (line.StartsWith("diff --git ", StringComparison.Ordinal))
                    Plain("File: " + line["diff --git ".Length..]);
                else if (!line.StartsWith("--- ", StringComparison.Ordinal) &&
                         !line.StartsWith("+++ ", StringComparison.Ordinal) &&
                         !line.StartsWith("index ", StringComparison.Ordinal) && line.Length > 0)
                    Plain(line == "(no changes)" ? "No text-line changes." : line);
            }
        }
        Flush();
        if (RowCount == 0) Plain("No text changes to display.");
        Render();
    }

    private void MoveHunk(int direction)
    {
        if (hunkStarts.Count == 0) return;
        selectedHunk = Math.Clamp(selectedHunk + direction, 0, hunkStarts.Count - 1);
        var row = HunkRow(selectedHunk);
        page = row / PageLines;
        Render(row - page * PageLines);
    }
    private void ChangePage(int direction)
    {
        page = Math.Clamp(page + direction, 0, Math.Max(0, (RowCount - 1) / PageLines));
        selectedHunk = Math.Max(0, hunkStarts.FindLastIndex(x => (sideBySide ? x.Split : x.Unified) <= page * PageLines));
        Render();
    }
    private void UpdateButtons()
    {
        previous.BlockedReason = hunkStarts.Count > 0 && selectedHunk > 0 ? null : "No previous change.";
        next.BlockedReason = selectedHunk + 1 < hunkStarts.Count ? null : "No next change.";
        copy.BlockedReason = HasDiff ? null : "No diff loaded.";
        back.BlockedReason = page > 0 ? null : "First page.";
        more.BlockedReason = (page + 1) * PageLines < RowCount ? null : "Last page.";
        layout.RowStyles[3].Height = RowCount > PageLines ? Theme.Dpi(36) : 0;
        position.Text = $"Page {page + 1} / {Math.Max(1, (RowCount + PageLines - 1) / PageLines)}";
    }
    private void Render(int focusRow = 0)
    {
        if (RowCount == 0) { UpdateButtons(); return; }

        // Preserve empty alignment rows in both panes. Only format the active
        // representation rather than writing all three rich-text controls.
        syncingScroll = true;
        try
        {
            if (sideBySide)
            {
                var slice = splitLines.Skip(page * PageLines).Take(PageLines).ToArray();
                Theme.WriteDiff(before, string.Join("\n", slice.Select(row => row.Before)));
                Theme.WriteDiff(after, string.Join("\n", slice.Select(row => row.After)));
                ScrollTo(before, focusRow); ScrollTo(after, focusRow);
            }
            else
            {
                Theme.WriteDiff(unified, string.Join("\n", unifiedLines.Skip(page * PageLines).Take(PageLines)));
                ScrollTo(unified, focusRow);
            }
        }
        finally { syncingScroll = false; }
        UpdateButtons();
    }
    private static void ScrollTo(RichTextBox reader, int row)
    {
        var index = reader.GetFirstCharIndexFromLine(row);
        if (index < 0) return;
        reader.Select(index, 0);
        reader.ScrollToCaret();
    }
    private void Mode(bool side)
    {
        sideBySide = side;
        split.Visible = side;
        unified.Visible = !side;
        if (side) split.BringToFront(); else unified.BringToFront();
        unifiedButton.Selected = !side;
        splitButton.Selected = side;
        unifiedButton.Invalidate();
        splitButton.Invalidate();
        page = hunkStarts.Count > 0 ? HunkRow(selectedHunk) / PageLines : 0;
        Render();
    }
}
