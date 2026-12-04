using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

internal sealed partial class MainWindow
{
    private DataList<WorkspaceEntry>? workspaceList;
    private DataList<BoardAgent>? teamList;
    private DataList<BoardTask>? tasksList;
    private DataList<EditJournalRecord>? editList;
    private DataList<AgentCandidate>? candidateList;
    private DataList<JobRecord>? jobList;
    private DataList<ToolCallRecord>? callList,errorList;
    private DataList<SessionRecord>? sessionList;
    private DataList<GitCheckpointRecord>? checkpointList;
    private RichTextBox? workspaceDetails,teamDetails,taskDetails,activityDetails,settingsDetails;
    private DiffPane? editDiff,candidateDiff;
    private TextBox? editFilter;
    private Button? undoButton,reviewEditButton,candidateReviewButton,resumeButton,cancelJobButton,logMoreButton;
    private string? selectedLog; private ActivityTabs? activityTabs; private bool refreshingActivity;
    private int logNextLine=1;
    private bool logHasMore;
    private string? selectedEditId;
    private string? selectedCandidateId;

    private Control CreatePage(string name)=>name switch
    {
        "Workspaces"=>CreateWorkspaces(),
        "Changes"=>CreateChanges(),
        "Tasks"=>CreateTasks(),
        "Candidates"=>CreateCandidates(),
        "Activity"=>CreateActivity(),
        "Team"=>CreateTeam(),
        "Settings"=>CreateSettings(),
        _=>throw new ArgumentException("Unknown page.")
    };
    private static TableLayoutPanel Page(string title,string subtitle,Control body,params Control[] actions)
    {
        var p=Theme.Rows(54,39,-1);
        var labels=Theme.Flow(true);labels.Controls.Add(Theme.Label(title,false,Theme.Heading));labels.Controls.Add(Theme.Label(subtitle,true,Theme.Small));
        labels.Dock=DockStyle.Fill;p.Controls.Add(labels,0,0);
        var bar=Theme.Surface(Theme.Base);bar.AutoScroll=true;
        var buttons=Theme.Flow();buttons.Dock=DockStyle.Top;foreach(var b in actions)buttons.Controls.Add(b);bar.Controls.Add(buttons);
        p.Controls.Add(bar,0,1);p.Controls.Add(body,0,2);return p;
    }
    private static Control SplitView(Control list,Control detail,int width=440)
    {
        var s=Theme.Split(first:width);s.Panel1.Controls.Add(Theme.Wrap(list,6));s.Panel2.Controls.Add(Theme.Wrap(detail));return s;
    }
    private Control CreateWorkspaces()
    {
        workspaceList=new(w=>[w.Name,w.Path,Directory.Exists(w.Path)?"Available":"Missing"],("Workspace",150),("Path",320),("State",85));
        workspaceDetails=Theme.Reader(true);workspaceDetails.Text="Choose a trusted workspace. Git information loads on request.";
        workspaceList.SelectedIndexChanged+=(_,_)=>{if(workspaceList.Current is {} w)workspaceDetails.Text=w.Name+"\n"+w.Path+"\n\n"+(Same(w.Path,snapshot.Workspace)?"Currently viewed workspace.":"Select to change your view; agents remain pinned.")+(WorkspaceRemoval.Pending(paths).Contains(w.Path,StringComparer.OrdinalIgnoreCase)?"\nTrust removal pending next launch.":"");};
        return Page("Workspaces","Trust and switch projects without moving connected agents.",SplitView(workspaceList,workspaceDetails,510),
            Theme.Button("View workspace",()=>{if(workspaceList.Current is {} w)SelectWorkspace(w.Path);},"folder"),
            Theme.Button("Git status",async()=>await RefreshGit(),"branch"),Theme.Button("Rename",async()=>await RenameWorkspace(),"changes"),Theme.Button("Set default",async()=>await SetDefaultWorkspace(),"check"),Theme.Button("Remove trust",async()=>await RemoveTrust(),"close"),
            Theme.Button("Add workspace",AddWorkspace,"plus",true),Theme.Button("Re-enable requests",()=>{Host.WorkspaceApprovals.Rearm();RenderApproval();SetStatus("Workspace requests re-enabled.");},"check"));
    }
    private async Task RemoveTrust()
    {
        if(workspaceList?.Current is not {} w)return;
        bool already=WorkspaceRemoval.Pending(paths).Contains(w.Path,StringComparer.OrdinalIgnoreCase);
        var text=already?"Cancel the scheduled trust removal?":
            w.Path+"\n\nRemove this trust entry on the next desktop launch, after connections have closed. Files and history remain. Active candidate worktrees defer removal. Other trusted parent folders may still cover this path.";
        if(!Dialogs.Confirm(this,already?"Keep workspace":"Remove workspace trust",text,already?"Keep":"Schedule removal"))return;
        await RunAction(async()=>{await Task.Run(()=>WorkspaceRemoval.Toggle(paths,w.Path));SetStatus(already?"Scheduled removal cancelled.":"Trust removal scheduled for next launch. Current access remains active until shutdown.");});
    }
    private async Task RenameWorkspace()
    {
        if(workspaceList?.Current is not {} w)return;
        var name=Dialogs.Ask(this,"Rename workspace","New alias (existing clients using the old alias must update)",w.Name,80);
        if(name is null)return;
        await RunAction(async()=>{await Task.Run(()=>Host.Config.SaveSupervisorWorkspaceName(paths,w.Path,name));SetStatus("Workspace alias updated. Folder and named-agent bindings unchanged.");});
    }
    private async Task SetDefaultWorkspace()
    {
        if(workspaceList?.Current is not {} w)return;
        await RunAction(async()=>{await Task.Run(()=>Host.Config.SaveSupervisorDefaultWorkspace(paths,w.Path));SetStatus("Default workspace saved: "+w.Name);});
    }
    private async void AddWorkspace()
    {
        if(host is null)return;
        using var folder=new FolderBrowserDialog{Description="Choose the exact project folder to trust",UseDescriptionForTitle=true,ShowNewFolderButton=true};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        var path=folder.SelectedPath;
        var alias=Dialogs.Ask(this,"Trust workspace","Workspace name",Path.GetFileName(path),100);
        if(alias is null||!Dialogs.Confirm(this,"Trust this folder?",path+"\n\nAuthorized agents may read and edit this project according to host policy.","Trust folder"))return;
        await RunAction(async()=>{
            await Task.Run(()=>Host.Guard.RegisterLiveWorkspace(path,alias));
            SelectWorkspace(path);SetStatus("Trusted "+alias);
        });
    }
    private Task<bool> RefreshGit()=>RunAction(async()=>{
        var ws=RequireWorkspace();
        var r=await Invoke(ws,"git_status",new JsonObject{["recentCommits"]=5,["maxFiles"]=100});
        var d=Data(r);workspaceDetails!.Text=d?.ToJsonString(AppConfig.JsonOptions)??r.Summary;
        var branch=d?["branch"]?.ToString()??d?["branchLine"]?.ToString()??"inspected";
        gitBadge.Text="Git · "+branch;SetStatus(r.Summary);
    });
    private Control CreateTeam()
    {
        teamList=new(a=>[a.Name,a.Role,a.LastSeenAt.ToLocalTime().ToString("g")],("Agent",185),("Role",110),("Last seen",145));
        teamDetails=Theme.Reader();
        teamList.SelectedIndexChanged+=(_,_)=>ShowAgent();
        resumeButton=Theme.Button("Resume invitation",async()=>await ResumeAgent(),"connect");
        return Page("Team","Durable identities and actual last activity; model labels are not proof of identity.",
            SplitView(teamList,teamDetails),
            Theme.Button("Message",()=>{if(teamList.Current is {} a){Navigate("Chat");primaryChat.SelectAgent(a.Id);}},"chat"),
            resumeButton,Theme.Button("Permissions",async()=>await EditAgentPolicy(),"settings"),Theme.Button("Role",async()=>await ChangeRole(),"team"),Theme.Button("Appoint Director",async()=>await AppointDirector(),"team"),Theme.Button("Revoke",async()=>await RevokeAgent(),"close"),Theme.Button("Invite agent",OpenConnections,"plus",true));
    }
    private void ShowAgent()
    {
        if(teamDetails is null)return;
        var a=teamList?.Current;
        resumeButton!.Enabled=a is not null&&snapshot.Room is not null;
        if(a is null){teamDetails.Text="Select an agent to inspect its durable identity and assignments.";return;}
        var jobs=snapshot.Jobs.Where(j=>j.SessionId==a.Id).ToArray();
        teamDetails.Text=$"{a.Name}\n{a.Role.ToUpperInvariant()}\n\nAgent ID: {a.Id}\nAttachment generation: {a.Generation}\nLast seen: {a.LastSeenAt.ToLocalTime():g}\n\n"
            +$"{jobs.Count(j=>j.Status is "running" or "queued")} active jobs\n"
            +string.Join("\n",snapshot.Tasks.Where(t=>t.OwnerId==a.Id).Select(t=>t.Status+" · "+t.Title))
            +"\n\nAuthority\n"+(a.Role=="coordinator"?"Coordinates tasks and can propose candidate integrations. Owner approval is required.":"Works within authenticated project capabilities.")
            +"\n\nOwner and Director capability restrictions are enforced on named calls. Inspect Permissions to view and change the owner layer.\nA registered identity is not proof that its AI chat is currently active.";
    }
    private async Task ChangeRole()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(a.Role=="coordinator"){SetStatus("Appoint a replacement Director first.",true);return;}
        var role=Dialogs.Ask(this,"Role preset","worker, reviewer or qa",a.Role,16);
        if(role is null)return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.ChangeMemberRole(room,a.Id,role.Trim().ToLowerInvariant()));
            SetStatus("Role changed. Previous review decisions withdrawn.");
        });
    }
    private async Task EditAgentPolicy()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        await RunAction(async()=>{
            var current=await Task.Run(()=>Host.Board.GetPolicy(a.Id));
            using var dlg=new PolicyDialog(a,current);
            if(dlg.ShowDialog(this)!=DialogResult.OK)return;
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.SetPolicy(room,a.Id,current.Revision,dlg.Denied));
            SetStatus("Owner capability restrictions saved. Existing in-flight operations may finish.");
        });
    }
    private async Task RevokeAgent()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(!Dialogs.Confirm(this,"Revoke "+a.Name,"Invalidates the current named attachment and resume credential. Public calls receive cancellation; existing work and assignments remain. Privileged owner keys are unaffected. Use a fresh resume invitation to reattach.","Revoke"))return;
        await RunAction(async()=>{
            await Task.Run(()=>{Host.Board.RevokeAgent(room,a.Id);Host.Universal.RevokeAgentSessions(a.Id);});
            SetStatus("Named credentials revoked; unique work retained.");
        });
    }
    private async Task AppointDirector()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(!Dialogs.Confirm(this,"Appoint Director",a.Name+" becomes the sole coordinator. Existing identities and work are preserved; outstanding resume invitations are invalidated.","Appoint"))return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.TransferDirector(room,a.Id));
            SetStatus("Director appointed: "+a.Name);
        });
    }
    private Control CreateTasks()
    {
        tasksList=new(t=>[t.Title,t.Status,t.OwnerId is null?"Unassigned":AgentName(t.OwnerId),t.Revision.ToString()],("Task",230),("Status",100),("Owner",130),("Rev",45));
        taskDetails=Theme.Reader();tasksList.SelectedIndexChanged+=(_,_)=>ShowTask();
        return Page("Tasks","Durable assignments, revisions and recorded evidence.",SplitView(tasksList,taskDetails,510),
            Theme.Button("Manage task",async()=>await ManageTask(),"tasks"),Theme.Button("Pins",ShowPins,"tasks"),Theme.Button("Create task",NewTask,"plus",true));
    }
    private void ShowTask()
    {
        if(taskDetails is null)return;
        var t=tasksList?.Current;
        taskDetails.Text=t is null?"No task selected. Create a task or let the coordinator assign work.":$"{t.Title}\n\n{t.Details}\n\nState: {t.Status}\nOwner: {(t.OwnerId is null?"Unassigned":AgentName(t.OwnerId))}\nRevision: {t.Revision}\nLease until: {t.LeaseUntil?.ToLocalTime().ToString("g")??"None"}\nScope: {t.WorkArea??"Project"}\n\nReported evidence\n{t.Evidence??"No evidence recorded"}";
    }
    private async Task ManageTask()
    {
        if(tasksList?.Current is not {} task||snapshot.Room is not {} room)return;
        using var dlg=new TaskManageDialog(task,snapshot.Agents);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.ChangeSupervisorTask(room,task.Id,dlg.Action,task.Revision,
                dlg.Evidence,dlg.Assignee,dlg.Lease,dlg.Action=="revise"?dlg.TaskTitle:null,dlg.Action=="revise"?dlg.TaskDetails:null));
            SetStatus("Task revision saved. Participants receive the board event.");
        });
    }
    private async void NewTask()
    {
        if(host is null)return;
        var values=Dialogs.Fields(this,"Create task",("Title","",180,false),("Details","",4000,true),("Work area (optional)","",240,false));
        if(values is null)return;
        await RunAction(async()=>{
            var room=RequireRoom();
            await Task.Run(()=>Host.Board.CreateSupervisorTask(room,values[0],values[1],values[2]));
            SetStatus("Task saved. Agents can discover and claim it.");
        });
    }
    private async void ShowPins()
    {
        if(host is null)return;
        if(snapshot.Room is not {} room){SetStatus("Create a room first.",true);return;}
        using var dlg=new PinsDialog(Host,room);
        dlg.ShowDialog(this);InvalidateSnapshot();
        await Task.CompletedTask;
    }
    private Control CreateChanges()
    {
        editList=new(e=>[e.RelativePath,AgentName(e.SessionId),e.Operation,e.Reverted?"Reverted":$"+{e.LinesAdded} / -{e.LinesRemoved}"],("File",240),("Agent",120),("Operation",120),("State",100));
        editDiff=new DiffPane("Select a journal entry, then inspect the recorded before-state against the current file.");
        editFilter=Theme.Input();editFilter.Dock=DockStyle.Top;editFilter.PlaceholderText="Filter file, agent or operation";
        editFilter.TextChanged+=(_,_)=>UpdateEdits();
        var left=Theme.Rows(30,-1);left.Controls.Add(editFilter,0,0);left.Controls.Add(editList,0,1);
        editList.SelectedIndexChanged+=(_,_)=>{
            if(editList.Current is {} e&&selectedEditId!=e.EditId){selectedEditId=e.EditId;editDiff.Clear(e.RelativePath+" · "+e.EditId+"\n"+RelativeCandidate(e.Workspace));}
            UpdateEditActions();
        };
        reviewEditButton=Theme.Button("Inspect diff",async()=>await InspectEdit(),"changes");
        undoButton=Theme.Button("Undo recorded edit",async()=>await UndoEdit(),"undo");
        return Page("Changes","Attributed journal · original snapshot versus current file.",SplitView(left,editDiff,540),
            reviewEditButton,undoButton);
    }
    private void UpdateEdits()
    {
        if(editList is null)return;
        var f=editFilter?.Text??"";
        editList.SetRows(snapshot.Edits.Where(e=>f.Length==0||($"{e.RelativePath} {AgentName(e.SessionId)} {e.Operation}").Contains(f,StringComparison.OrdinalIgnoreCase)).ToArray(),e=>e.EditId);
        UpdateEditActions();
    }
    private void UpdateEditActions()
    {
        if(undoButton is null||reviewEditButton is null)return;
        var e=editList?.Current;bool shared=e is not null&&Same(e.Workspace,snapshot.Workspace);
        reviewEditButton.Enabled=shared;
        undoButton.Enabled=shared&&e is {Reverted:false}&&(!e.Operation.StartsWith("rename_")||RenamePair(e) is not null);
        undoButton.AccessibleDescription=undoButton.Enabled?"Uses backend version and backup verification.":"Select a live shared edit or a verified rename pair. Private candidate history is inspected by its owner.";
    }
    private (EditJournalRecord Source,EditJournalRecord Destination)? RenamePair(EditJournalRecord e)
    {
        if(!e.Operation.StartsWith("rename_"))return null;
        var other=snapshot.Edits.Where(x=>x.EditId!=e.EditId&&x.SessionId==e.SessionId&&Same(x.Workspace,e.Workspace)&&x.CreatedAtUtc==e.CreatedAtUtc&&!x.Reverted&&
            ((e.Operation=="rename_source"&&x.Operation=="rename_destination"&&e.BeforeSha256==x.AfterSha256)||(e.Operation=="rename_destination"&&x.Operation=="rename_source"&&x.BeforeSha256==e.AfterSha256))).Take(2).ToArray();
        if(other.Length!=1)return null;return e.Operation=="rename_source"?(e,other[0]):(other[0],e);
    }
    private Task<bool> InspectEdit()=>RunAction(async()=>{
        var e=editList?.Current??throw new InvalidOperationException("Select an edit.");
        if(!Same(e.Workspace,RequireWorkspace()))throw new InvalidOperationException("Use the candidate owner to inspect private work.");
        var result=await Invoke(e.Workspace,"inspect_diff",new JsonObject{["editId"]=e.EditId,["maxChars"]=24000});
        var d=Data(result);if(editList.Current?.EditId==e.EditId)editDiff!.ShowDiff(d?["diff"]?.ToString()??result.Summary,e.RelativePath+" · before vs current (not an exact undo preview)");
    });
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
                if(!smoke&&!Dialogs.Confirm(this,"Verify reversal",e.RelativePath+"\nCurrent: "+expected+"\nRestore: "+data?["restoredSha256"]+"\n\n"+diff,"Undo verified edit"))return;
            }
            else if(!smoke&&!Dialogs.Confirm(this,"Reverse complete rename",pair.Value.Destination.RelativePath+" → "+pair.Value.Source.RelativePath+"\n\nBoth recorded paths and hashes must still match.","Undo rename"))return;
            var result=pair is {} p?await Invoke(e.Workspace,"revert_rename",new JsonObject{["sourceEditId"]=p.Source.EditId,["destinationEditId"]=p.Destination.EditId},true):
                await Invoke(e.Workspace,"revert_edit",new JsonObject{["editId"]=e.EditId,["expectedCurrentSha256"]=expected},true);
            editDiff!.Clear(result.Summary);SetStatus(result.Summary);
        });
    }
    internal async Task SmokeInspectAndUndo(string id)
    {
        Navigate("Changes");
        var index=editList!.Rows.ToList().FindIndex(e=>e.EditId==id);
        if(index<0)throw new InvalidOperationException("Journal edit missing from UI.");
        editList.SelectedIndices.Clear();editList.SelectedIndices.Add(index);
        if(!reviewEditButton!.Enabled||!undoButton!.Enabled)throw new InvalidOperationException("Edit actions unavailable.");
        if(!await InspectEdit())throw new InvalidOperationException("Diff action failed.");
        await UndoEdit();
    }
    private Control CreateCandidates()
    {
        candidateList=new(c=>[c.Title,c.Username,c.State,c.SubmittedCommit is {} sha?sha[..Math.Min(8,sha.Length)]:"—"],("Candidate",200),("Agent",130),("State",100),("Commit",90));
        candidateDiff=new DiffPane("Private worktrees preserve unique work. Submitted candidates can be reviewed here.");
        candidateList.SelectedIndexChanged+=(_,_)=>{
            var c=candidateList.Current;candidateReviewButton!.Enabled=c?.SubmittedCommit is not null;
            if(c is not null&&selectedCandidateId!=c.Id){selectedCandidateId=c.Id;candidateDiff.Clear($"{c.Title}\n{c.Username} · {c.State}\n\nBase: {c.BaseCommit}\nSubmitted: {c.SubmittedCommit??"Not submitted"}\n\nReported evidence (not independently verified):\n{c.Evidence??"None"}");}
        };
        candidateReviewButton=Theme.Button("Review submitted diff",async()=>await ReviewCandidate(),"changes",true);
        return Page("Candidates","Independent worktrees · exact submitted revisions · local approval.",SplitView(candidateList,candidateDiff,470),
            Theme.Button("Ask coordinator",async()=>await AskCoordinator(),"chat"),Theme.Button("Integrate",async()=>await IntegrateCandidate(),"branch"),Theme.Button("Archive",async()=>await ArchiveCandidate(),"folder"),Theme.Button("Reviews",async()=>await ShowReviews(),"tasks"),candidateReviewButton);
    }
    private Task<bool> ReviewCandidate()=>RunAction(async()=>{
        var c=candidateList?.Current??throw new InvalidOperationException("Select a candidate.");
        var diff=await Task.Run(()=>Host.Candidates.ReviewForSupervisorAsync(c.Workspace,c.Id,lifetime.Token));
        if(candidateList.Current?.Id==c.Id)candidateDiff!.ShowDiff(diff,c.Title+" · "+c.SubmittedCommit);
    });
    private async Task IntegrateCandidate()
    {
        var c=candidateList?.Current;
        if(c is null||c.State!="submitted"||c.SubmittedCommit is null){SetStatus("Select a submitted candidate.",true);return;}
        if(Host.Registry.IsPaused){SetStatus("Resume writes before requesting integration.",true);return;}
        await RunAction(async()=>{
            var result=await Host.Candidates.IntegrateForSupervisorAsync(c.Workspace,c.Id,lifetime.Token);
            if(!result.Success)throw new InvalidOperationException(result.ErrorCode+": "+result.Summary);
            SetStatus(result.Summary);
        });
    }
    private async Task ShowReviews()
    {
        var c=candidateList?.Current;
        if(snapshot.Room is not {} room)return;
        await RunAction(async()=>{
            var policy=await Task.Run(()=>Host.Board.GetReviewPolicy(room.Workspace));
            using var dialog=Dialogs.Window("Candidate reviews",new Size(690,590));
            dialog.Shown+=(_,_)=>NativeAppearance.Apply(dialog);
            var rows=Theme.Rows(40,38,38,38,-1,44);rows.Padding=new Padding(16);dialog.Controls.Add(rows);
            rows.Controls.Add(Theme.Label("Review gate · owner approval always required",false,Theme.Bold),0,0);
            var number=new NumericUpDown{Minimum=0,Maximum=2,Value=policy.IndependentApprovals,BackColor=Theme.Raised,ForeColor=Theme.Text,Width=60};
            var line=Theme.Flow();line.Controls.Add(Theme.Label("Independent approvals",true));line.Controls.Add(number);rows.Controls.Add(line,0,1);
            var qa=new CheckBox{Text="Require independent QA",Checked=policy.RequireQa,AutoSize=true,ForeColor=Theme.Text};
            var lead=new CheckBox{Text="Require independent Director",Checked=policy.RequireDirector,AutoSize=true,ForeColor=Theme.Text};
            rows.Controls.Add(qa,0,2);rows.Controls.Add(lead,0,3);
            var info=Theme.Reader(true);
            if(c?.SubmittedCommit is {} commit)
            {
                var decisions=await Task.Run(()=>Host.Board.ListCandidateReviews(c.Workspace,c.Id,commit));
                var blocker=await Task.Run(()=>Host.Board.ReviewBlocker(c.Workspace,c.Id,commit,c.AgentId));
                info.Text=c.Title+"\n"+commit+"\n"+(blocker??"Review gate satisfied; local approval still required.")+"\n\n"+
                    string.Join("\n\n",decisions.Select(d=>d.ReviewerName+" · "+d.Role+" · "+d.Decision+"\n"+d.Evidence));
            }else info.Text="Select a submitted candidate to see its exact-commit decisions. Changes here apply to this project.";
            rows.Controls.Add(info,0,4);
            var buttons=Theme.Flow();buttons.Controls.Add(Theme.Button("Close",()=>dialog.DialogResult=DialogResult.Cancel));
            buttons.Controls.Add(Theme.Button("Save gate",()=>dialog.DialogResult=DialogResult.OK,"check",true));rows.Controls.Add(buttons,0,5);
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            using var gate=await Host.Guard.AcquireWriteLockAsync(room.Workspace,lifetime.Token);
            await Task.Run(()=>Host.Board.SetReviewPolicy(room,policy.Revision,(int)number.Value,qa.Checked,lead.Checked));
            SetStatus("Review policy saved. Exact-commit approval is still mandatory.");
        });
    }
    private async Task ArchiveCandidate()
    {
        var c=candidateList?.Current;if(c is null)return;
        if(!Dialogs.Confirm(this,"Archive candidate",c.Title+"\n\nRemove the checkout only if clean and the exact submitted commit is preserved in main. Proposal history stays available. No force deletion.","Archive verified checkout"))return;
        await RunAction(async()=>{
            var result=await Host.Candidates.ArchiveForSupervisorAsync(c.Workspace,c.Id,lifetime.Token);
            if(!result.Success)throw new InvalidOperationException(result.Summary);
            SetStatus(result.Summary);
        });
    }
    private async Task AskCoordinator()
    {
        var c=candidateList?.Current;var a=snapshot.Agents.FirstOrDefault(a=>a.Role=="coordinator");
        if(c is null||a is null||snapshot.Room is null){SetStatus("Select a candidate and register a coordinator.",true);return;}
        var msg=Dialogs.Ask(this,"Message coordinator","Review or integration instruction","Review candidate "+c.Id+" and report evidence before proposing integration.",4000,true);
        if(msg is not null)await PostMessage(snapshot.Room,msg,a.Id);
    }
    private Control CreateActivity()
    {
        jobList=new(j=>[j.ToolName,j.Status,AgentName(j.SessionId),j.CreatedAtUtc.ToLocalTime().ToString("g")],("Job",170),("Status",90),("Agent",110),("Created",145));
        callList=new(c=>[c.ToolName,c.Success?"OK":"Error",AgentName(c.SessionId),c.DurationMs+" ms"],("Tool",170),("Result",80),("Agent",110),("Duration",90));
        sessionList=new(s=>[AgentName(s.Id),s.Status,s.ToolCallCount.ToString(),s.UpdatedAtUtc.ToLocalTime().ToString("g")],("Session",170),("State",100),("Calls",60),("Updated",150));
        checkpointList=new(c=>[c.Label,c.Branch,c.CommitSha[..Math.Min(8,c.CommitSha.Length)]],("Checkpoint",190),("Branch",100),("Commit",110));
        activityDetails=Theme.Reader(true);
        var tabs=new ActivityTabs();
        activityTabs=tabs;
        errorList=new(c=>[c.ToolName,c.ErrorCode??"Error",AgentName(c.SessionId),c.CreatedAtUtc.ToLocalTime().ToString("g")],("Tool",150),("Error",155),("Agent",120),("Time",130));
        errorList.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity&&activityTabs?.SelectedIndex==4&&errorList.Current is {} c){selectedLog=null;activityDetails!.Text=$"{c.ToolName} · {c.ErrorCode}\n{c.Summary}\n\n{c.Workspace}\n{c.SessionId}";UpdateJobActions();}};
        foreach(var (label,list) in new (string,Control)[]{("Jobs",jobList),("Calls",callList),("Sessions",sessionList),("Git",checkpointList),("Errors",errorList)})
        tabs.Add(label,list);
        jobList.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity&&activityTabs?.SelectedIndex==0)ShowJob();};
        callList.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity&&activityTabs?.SelectedIndex==1&&callList.Current is {} c){selectedLog=null;activityDetails.Text=$"{c.ToolName}\n{c.Summary}\n\n{c.Workspace}\n{c.SessionId}\n{c.CreatedAtUtc:O}\n{c.ErrorCode}";UpdateJobActions();}};
        sessionList.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity&&activityTabs?.SelectedIndex==2&&sessionList.Current is {} s)activityDetails.Text=$"{s.Id}\n{s.Workspace}\n{s.Status}\nCalls: {s.ToolCallCount}\nErrors: {s.ErrorCount}\n{s.SteeringNote}";};
        checkpointList.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity&&activityTabs?.SelectedIndex==3&&checkpointList.Current is {} c)activityDetails.Text=$"{c.Label}\n{c.Workspace}\n{c.Branch}\n{c.CommitSha}\n{c.CreatedAtUtc:O}";};
                tabs.SelectedIndexChanged+=(_,_)=>{
            selectedLog=null;logHasMore=false;activityDetails.Clear();
            if(tabs.SelectedIndex==0)ShowJob();
            UpdateJobActions();
        };
        cancelJobButton=Theme.Button("Cancel job",async()=>await CancelJob(),"close");
        logMoreButton=Theme.Button("Next log page",async()=>await NextLog(),"changes");
        return Page("Activity","Bounded local execution history · real exit results and log pages.",SplitView(tabs,activityDetails,480),
            Theme.Button("Read output",async()=>await ReadJobLog(),"changes"),logMoreButton,cancelJobButton,Theme.Button("New session",async()=>await NewSession(),"plus"),Theme.Button("Steering note",async()=>await SteeringNote(),"chat"));
    }
    private async Task NewSession()
    {
        if(!Dialogs.Confirm(this,"Start fresh engineering session?","Changes the default local session for subsequent calls. Named agent identities and existing jobs remain separate.","Start session"))return;
        await RunAction(async()=>{
            var ws=RequireWorkspace();
            var s=await Task.Run(()=>Host.Database.CreateAndActivateSession(ws));
            SetStatus("Started local session "+s.Id);
        });
    }
    private async Task SteeringNote()
    {
        var id=Host.Database.ActiveSessionId;
        var s=await Task.Run(()=>Host.Database.GetSession(id));
        var note=Dialogs.Ask(this,"Local session steering","Instructions for the current local engineering session",s?.SteeringNote??"",2000,true);
        if(note is null)return;
        await RunAction(async()=>{
            if(Host.Database.ActiveSessionId!=id)throw new InvalidOperationException("Active session changed; reopen the note.");
            await Task.Run(()=>Host.Database.SetSteeringNote(note,id));
            SetStatus("Steering note saved.");
        });
    }
    private void ShowJob()
    {
        if(activityDetails is null)return;
        var j=jobList?.Current;
        selectedLog=null;logHasMore=false;
        activityDetails.Text=j is null?"Select a job or tool call.":$"{j.ToolName} · {j.Status}\n{j.Id}\n{j.Workspace}\n{j.CreatedAtUtc:O}\n\n{j.ErrorMessage}\n{j.LogExecId}";
        UpdateJobActions();
    }
    private void UpdateJobActions()
    {
        if(cancelJobButton is not null)cancelJobButton.Enabled=activityTabs?.SelectedIndex==0&&jobList?.Current?.Status is "running" or "queued";
        if(logMoreButton is not null)logMoreButton.Enabled=selectedLog is not null&&logHasMore;
    }
    private Task<bool> CancelJob()=>RunAction(async()=>{
        var j=jobList?.Current??throw new InvalidOperationException("Select a job.");
        bool sent=await Task.Run(()=>Host.Jobs.CancelJob(j.Id));SetStatus(sent?"Cancellation requested. Waiting for actual terminal state.":"Job is no longer active.");
    });
    private Task<bool> ReadJobLog()=>RunAction(async()=>{
        string? id=null;
        if(activityTabs?.SelectedIndex==0)id=jobList?.Current?.LogExecId;
        else if(activityTabs?.SelectedIndex is 1 or 4)
        {
            var call=activityTabs.SelectedIndex==1?callList?.Current:errorList?.Current;
            if(call is not null)recentExecutionIds.TryGetValue(call.Id,out id);
        }
        if(id is null)throw new InvalidOperationException("No execution log is available for this selection. Direct-call log references are retained for recent calls in the current host lifetime.");
        selectedLog=id;logNextLine=1;await LoadLogPage();
    });
    private Task<bool> NextLog()=>RunAction(LoadLogPage);
    private async Task LoadLogPage()
    {
        var id=selectedLog??throw new InvalidOperationException("No selected log.");
        var data=await Task.Run(()=>Host.Logs.ReadRange(id,logNextLine,150));
        if(selectedLog!=id)return;
        activityDetails!.Text=$"{id} · lines {data.StartLine}–{data.EndLine} of {data.TotalLines}\n\n"+data.Content;
        logNextLine=data.EndLine+1;logHasMore=data.HasMore;UpdateJobActions();
    }
    private Control CreateSettings()
    {
        settingsDetails=Theme.Reader();
        return Page("Settings","Owner configuration and actual capabilities. No hidden account or telemetry.",Theme.Wrap(settingsDetails),
            Theme.Button("Appearance",async()=>await EditAppearance(),"settings"),Theme.Button("Listener and resources",async()=>await EditRestartSettings(),"settings"),Theme.Button("Edit autonomy",async()=>await EditAutonomy(),"settings"),Theme.Button("Copy config path",()=>Clipboard.SetText(paths.ConfigFile),"copy"),
            Theme.Button("Diagnostics",()=>{using var dlg=new DiagnosticsDialog(paths,Host.Config,false);dlg.ShowDialog(this);},"activity"),Theme.Button("Copy tool catalog",CopyCatalog,"copy"),
            Theme.Button("Connections",OpenConnections,"connect",true));
    }
    private async Task EditRestartSettings()
    {
        var pending=RestartPreferences.Load(paths);
        using var dlg=new RestartSettingsDialog(pending??RestartPreferences.From(Host.Config),pending is not null);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            await Task.Run(()=>{if(dlg.Discard)RestartPreferences.Clear(paths);else dlg.Result.Save(paths);});
            SetStatus(dlg.Discard?"Pending settings discarded.":"Settings saved for next desktop launch; running host unchanged.");
        });
    }
    private async Task EditAppearance()
    {
        using var dialog=new Form{Text="Appearance",Size=new Size(485,300),StartPosition=FormStartPosition.CenterParent,
            BackColor=Theme.Base,ForeColor=Theme.Text,Font=Theme.Body,ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false};
        dialog.Shown+=(_,_)=>NativeAppearance.Apply(dialog);
        var panel=Theme.Rows(54,38,-1,42);panel.Padding=new Padding(16);dialog.Controls.Add(panel);
        panel.Controls.Add(Theme.Label("Theme preset",false,Theme.Heading),0,0);
        var choice=Theme.Combo();choice.Dock=DockStyle.Fill;
        var names=new[]{"Graphite Blue","Deep Violet","Slate Mono","Light"};
        var ids=new[]{"graphite","violet","mono","light"};
        choice.Items.AddRange(names);choice.SelectedIndex=Math.Max(0,Array.IndexOf(ids,Host.Config.DesktopTheme));
        panel.Controls.Add(choice,0,1);
        var note=Theme.Label("Theme is applied on the next launch. RAMCA will not restart while agents are working.",true);
        note.MaximumSize=new Size(410,0);panel.Controls.Add(note,0,2);
        var buttons=Theme.Flow();buttons.Controls.Add(Theme.Button("Cancel",()=>dialog.DialogResult=DialogResult.Cancel));
        buttons.Controls.Add(Theme.Button("Save preset",()=>dialog.DialogResult=DialogResult.OK,"check",true));panel.Controls.Add(buttons,0,3);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            await Task.Run(()=>Host.Config.SaveSupervisorDesktopTheme(paths,ids[choice.SelectedIndex]));
            SetStatus("Appearance saved for next launch.");
        });
    }
    private async Task EditAutonomy()
    {
        using var dlg=new AutonomyDialog(Host.Config.Autonomy);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            await Task.Run(()=>Host.Config.SaveSupervisorAutonomy(paths,dlg.Result));
            SetStatus("Host policy saved. New calls use the updated ceiling; running calls may finish.");
        });
    }
    private void CopyCatalog()
    {
        if(host is null)return;
        Clipboard.SetText(string.Join("\n",Host.Registry.All.Select(t=>t.Name+" · "+t.Description)));
        SetStatus("Copied live tool catalog without credentials.");
    }
    private void UpdatePages()
    {
        if(host is null)return;
        switch(page)
        {
            case "Workspaces":workspaceList?.SetRows(snapshot.Workspaces,w=>w.Path);break;
            case "Team":teamList?.SetRows(snapshot.Agents,a=>a.Id);ShowAgent();break;
            case "Tasks":tasksList?.SetRows(snapshot.Tasks,t=>t.Id);ShowTask();break;
            case "Changes":UpdateEdits();break;
            case "Candidates":candidateList?.SetRows(snapshot.Candidates,c=>c.Id);if(candidateReviewButton is not null)candidateReviewButton.Enabled=candidateList?.Current?.SubmittedCommit is not null;break;
            case "Activity":
                refreshingActivity=true;
                try
                {
                    jobList?.SetRows(snapshot.Jobs,j=>j.Id);callList?.SetRows(snapshot.Calls,c=>c.Id.ToString());
                    errorList?.SetRows(snapshot.Calls.Where(c=>!c.Success).ToArray(),c=>c.Id.ToString());
                    sessionList?.SetRows(snapshot.Sessions,s=>s.Id);checkpointList?.SetRows(snapshot.Checkpoints,c=>c.Id);
                }
                finally{refreshingActivity=false;}
                UpdateJobActions();break;
            case "Settings":
                if(settingsDetails is not null)
                {
                    var c=Host.Config;
                    var summary=$"PORTABLE HOST\n{paths.RootDir}\n{Host.BoundLocalUrl}\n\nPOLICY (current host defaults)\nFile writes: {c.Autonomy.AllowFileWrites}\nDeletes: {c.Autonomy.AllowFileDeletes}\nCommands: {c.Autonomy.AllowCommands}\nShell: {c.Autonomy.AllowShellScripts}\nGit commits: {c.Autonomy.AllowGitCommits}\nGit push: {c.Autonomy.GitPushPolicy}\nBranch changes: {c.Autonomy.AllowGitBranchChanges}\n\nAPPEARANCE\nActive preset: {Theme.Preset}\nSaved preset: {c.DesktopTheme}\n\nRESOURCES\nMax concurrent jobs: {c.Resources.MaxConcurrentJobs}\nParallel reads: {c.Resources.MaxParallelReadSteps}\nLog retention: {c.Retention.MaxLogAgeDays} days\nMax single log bytes: {c.Retention.MaxSingleLogBytes}\n\nTRANSPORT\nRegistered tools: {Host.Registry.All.Count}\nUniversal sessions: {Host.Universal.ActiveSessionCount}\nPrivate tunnel running: {Host.Tunnel.IsRunning}\n\nEdit autonomy here; listener, scheduler, request and log limits can be staged in Listener and resources for next launch. Named collaboration has additional enforced restrictions; arbitrary shell commands and direct shared Git mutations are denied.\nDirector restrictions and owner ceilings are available in Team.";
                    if(settingsDetails.Text!=summary)settingsDetails.Text=summary;
                }break;
        }
    }
    private void OpenConnections()
    {
        if(host is null||closing)return;
        using var dlg=new ConnectionDialog(this,Host,snapshot.Workspace,snapshot.Room?.Name??"Engineering");
        dlg.ShowDialog(this);InvalidateSnapshot();
    }
    private async Task ResumeAgent()
    {
        if(teamList?.Current is not {} a||snapshot.Room is not {} room)return;
        if(!Dialogs.Confirm(this,"Resume "+a.Name,"A fresh invitation can reattach this durable identity. Redemption rotates its old board credential.","Copy resume invitation"))return;
        await RunAction(async()=>{
            var conn=await Host.Universal.ShareAsync(room.Workspace,lifetime.Token,collaborative:true,roomName:room.Name);
            try
            {
                var invite=await Task.Run(()=>Host.Board.CreateOwnerInvitation(room,a.Id,a.Role,1));
                Clipboard.SetText(conn.Instructions+"\nIMPORTANT: Resume existing username "+a.Name+" using agent_join with inviteCode="+invite.Code+". Do not register a new identity.");
            }catch{conn.Access.Revoke();throw;}
            SetStatus("Private replacement invitation copied. Prior attachment remains valid until redemption.");
        });
    }
}

internal sealed class DiffPane:UserControl
{
    private readonly RichTextBox unified=Theme.Reader(true),before=Theme.Reader(true),after=Theme.Reader(true);
    private readonly Label title=Theme.Label("",true,Theme.Small),position=Theme.Label("",true,Theme.Small);
    private readonly SplitContainer split=Theme.Split(first:300);
    private readonly Panel canvas=Theme.Surface();
    private readonly Button previous,next,more,back;
    private readonly List<string[]> hunks=[];
    private string diff="",heading="";
    private int hunk,page;
    private const int PageLines=250;
    private bool sideBySide;
    internal DiffPane(string initial)
    {
        Dock=DockStyle.Fill;BackColor=Theme.Panel;
        var rows=Theme.Rows(36,34,-1);var toolbar=Theme.Flow();
        toolbar.Controls.Add(Theme.Button("Unified",()=>Mode(false),"changes"));toolbar.Controls.Add(Theme.Button("Split",()=>Mode(true),"split"));
        toolbar.Controls.Add(Theme.Button("Copy",()=>{if(diff.Length>0)Clipboard.SetText(diff);},"copy"));
        previous=Theme.Button("Previous hunk",()=>MoveHunk(-1),"");next=Theme.Button("Next hunk",()=>MoveHunk(1),"");
        toolbar.Controls.Add(previous);toolbar.Controls.Add(next);
        var scroller=Theme.Surface(Theme.Base);scroller.AutoScroll=true;toolbar.Dock=DockStyle.Top;scroller.Controls.Add(toolbar);
        rows.Controls.Add(scroller,0,0);
        var info=Theme.Flow();back=Theme.Button("Earlier lines",()=>{page--;Render();});
        more=Theme.Button("More lines",()=>{page++;Render();});info.Controls.Add(back);info.Controls.Add(more);info.Controls.Add(position);info.Controls.Add(title);
        rows.Controls.Add(info,0,1);rows.Controls.Add(canvas,0,2);Controls.Add(rows);
        split.Panel1.Controls.Add(before);split.Panel2.Controls.Add(after);canvas.Controls.Add(split);canvas.Controls.Add(unified);Mode(false);Clear(initial);
    }
    internal void Clear(string message)
    {
        diff="";heading="";title.Text="";position.Text="";hunks.Clear();hunk=page=0;
        unified.Text=message;before.Text=message;after.Clear();UpdateButtons();
    }
    internal void ShowDiff(string text,string label)
    {
        // Backend returns at most 512 KiB for candidate review. Keep a single
        // bounded raw diff and render only the current hunk/page.
        diff=text.Length>524288?text[..524288]+"\n[display limit reached]":text;
        heading=label;hunks.Clear();hunk=page=0;
        var lines=diff.Split('\n').Select(l=>l.TrimEnd('\r')).ToArray();
        var starts=Enumerable.Range(0,lines.Length).Where(i=>lines[i].StartsWith("@@ ",StringComparison.Ordinal)).ToArray();
        if(starts.Length==0)hunks.Add(lines);
        else
        {
            string[] metadata=[];
            for(int i=0;i<starts.Length;i++)
            {
                var start=starts[i];var end=i+1<starts.Length?starts[i+1]:lines.Length;
                var headerEnd=end;
                // A new file's metadata belongs with its following hunk.
                for(int j=start+1;j<end;j++)if(lines[j].StartsWith("diff --git ",StringComparison.Ordinal)){headerEnd=j;break;}
                if(i==0)metadata=lines[..start];
                hunks.Add(metadata.Concat(lines[start..headerEnd]).ToArray());
                metadata=lines[headerEnd..end];
            }
        }
        Render();
    }
    private void MoveHunk(int delta){hunk=Math.Clamp(hunk+delta,0,Math.Max(0,hunks.Count-1));page=0;Render();}
    private void UpdateButtons()
    {
        previous.Enabled=hunk>0;next.Enabled=hunk+1<hunks.Count;
        back.Enabled=page>0;more.Enabled=hunks.Count>0&&(page+1)*PageLines<hunks[hunk].Length;
    }
    private void Render()
    {
        if(hunks.Count==0){UpdateButtons();return;}
        var lines=hunks[hunk];var start=page*PageLines;var end=Math.Min(start+PageLines,lines.Length);
        title.Text=heading.Length>80?heading[..80]+"…":heading;
        position.Text=$"Hunk {hunk+1}/{hunks.Count} · lines {start+1}–{end}/{lines.Length}";
        Theme.WriteDiff(unified,string.Join("\n",lines[start..end]));
        var l=new List<string>();var r=new List<string>();
        int oldLine=0,newLine=0;
        for(int i=0;i<end;i++)
        {
            var line=lines[i];
            if(line.StartsWith("@@ ",StringComparison.Ordinal))
            {
                var m=System.Text.RegularExpressions.Regex.Match(line,@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@");
                if(m.Success){oldLine=int.Parse(m.Groups[1].Value);newLine=int.Parse(m.Groups[2].Value);}
                if(i>=start){l.Add(line);r.Add(line);}continue;
            }
            bool del=line.StartsWith("-")&&!line.StartsWith("---");
            bool add=line.StartsWith("+")&&!line.StartsWith("+++");
            bool context=line.StartsWith(" ");
            if(del){if(i>=start){l.Add($"- {oldLine,5}  {line[1..]}");r.Add("");}oldLine++;}
            else if(add){if(i>=start){l.Add("");r.Add($"+ {newLine,5}  {line[1..]}");}newLine++;}
            else if(context){if(i>=start){l.Add($"  {oldLine,5}  {line[1..]}");r.Add($"  {newLine,5}  {line[1..]}");}oldLine++;newLine++;}
            else if(i>=start){l.Add(line);r.Add(line);}
        }
        Theme.WriteDiff(before,string.Join("\n",l));Theme.WriteDiff(after,string.Join("\n",r));UpdateButtons();
    }
    private void Mode(bool side){sideBySide=side;split.Visible=sideBySide;unified.Visible=!sideBySide;if(sideBySide)split.BringToFront();else unified.BringToFront();}
}