using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

// RAMCA is a bridge, not a chat client. One activity surface; details are on demand.
internal sealed partial class MainWindow
{
    private FeedList? homeFeed;
    private TextBox? activitySearch;
    private ComboBox? activityFilter, activityPeriod;
    private Label? activitySummary;
    private RamcaButton? olderButton, latestButton, teamButton, terminalButton, steerButton, attentionButton;
    private int historyPages=1;
    private sealed record ReadBatch(FeedItem[] Receipts);
    private FeedList? readBatchList;
    private string? historyWorkspace;
    private const int MaxHistoryPages=5;

    private Control CreateHome()
    {
        var root=Theme.Rows(42,34,-1,36);
        root.Padding=new Padding(12,8,12,6);
        root.BackColor=Theme.Base;

        var header=Theme.Cols(-1,Theme.Auto);
        var title=Theme.Label("Activity",false,Theme.Title);
        title.Margin=new Padding(1,8,0,0);
        header.Controls.Add(title,0,0);
        var actions=Theme.Flow();
        attentionButton=Theme.Button("",OpenAttention,"warning",ButtonKind.Ghost,"Show current requests, blocked tasks and active jobs");
        attentionButton.Visible=false;actions.Controls.Add(attentionButton);
        teamButton=Theme.Button("Team",()=>ShowTeamMenu(teamButton!),"team",ButtonKind.Ghost,"Room, tasks, messages and permissions");
        teamButton.Visible=false;actions.Controls.Add(teamButton);
        var allChanges=Theme.IconButton("diff",()=>Navigate("Changes"),"Inspect all file edits and proposals");
        actions.Controls.Add(allChanges);
        actions.Controls.Add(Theme.IconButton("clock",()=>Navigate("Activity"),"Detailed history and sessions"));
        header.Controls.Add(actions,1,0);root.Controls.Add(header,0,0);

        var controls=Theme.Cols(-1,112,90,36);
        activitySearch=Theme.Input(false,"Filter activity…");activitySearch.Dock=DockStyle.Fill;activitySearch.Margin=new Padding(0,3,6,0);
        activitySearch.TextChanged+=(_,_)=>UpdateHome();
        activityFilter=Theme.Combo();activityFilter.Dock=DockStyle.Fill;activityFilter.Margin=new Padding(0,2,6,0);
        activityFilter.Items.AddRange(new object[]{"Work","Everything","Reads","Edits","Commands","Jobs","Errors","Messages","Tasks","Git"});
        activityFilter.SelectedIndex=0;activityFilter.SelectedIndexChanged+=(_,_)=>UpdateHome();
        Theme.Tip(activityFilter,"Work groups consecutive source inspections and hides routine polling and internal calls. Everything includes recorded calls.");
        activityPeriod=Theme.Combo();activityPeriod.Dock=DockStyle.Fill;activityPeriod.Margin=new Padding(0,2,4,0);
        activityPeriod.Items.AddRange(new object[]{"Recent","Today","7 days"});
        activityPeriod.SelectedIndex=0;activityPeriod.SelectedIndexChanged+=(_,_)=>UpdateHome();
        controls.Controls.Add(activitySearch,0,0);controls.Controls.Add(activityFilter,1,0);controls.Controls.Add(activityPeriod,2,0);
        controls.Controls.Add(Theme.IconButton("refresh",InvalidateSnapshot,"Refresh (F5)"),3,0);
        root.Controls.Add(controls,0,1);

        homeFeed=new FeedList{EmptyText="No recorded work",EmptyHint="Connect an assistant to this workspace. Its edits, commands and results will appear here."};
        homeFeed.Activated+=OpenFeedItem;
        root.Controls.Add(homeFeed,0,2);

        var footer=Theme.Cols(-1,Theme.Auto);
        activitySummary=Theme.Label("",true,Theme.Small);activitySummary.AutoEllipsis=true;activitySummary.Dock=DockStyle.Fill;
        activitySummary.TextAlign=ContentAlignment.MiddleLeft;
        footer.Controls.Add(activitySummary,0,0);
        var bottomActions=Theme.Flow();
        olderButton=Theme.Button("Older",LoadMoreHistory,"clock",ButtonKind.Ghost,"Load another bounded page of stored calls, jobs, edits and messages");
        terminalButton=Theme.Button("Terminal",()=>{Navigate("Console");consoleInput?.Focus();},"terminal",ButtonKind.Ghost,"Open supervised PowerShell (Ctrl+`)");
        steerButton=Theme.Button("Steer",()=>ShowSteeringMenu(steerButton!),"send",ButtonKind.Ghost,"Save an instruction or send a board message; not a live chat");
        latestButton=Theme.Button("Latest",()=>{homeFeed?.JumpLatest();if(latestButton is not null)latestButton.Visible=false;},"chevron-up",ButtonKind.Ghost,"Jump to the newest recorded activity");latestButton.Visible=false;
        bottomActions.Controls.Add(latestButton);bottomActions.Controls.Add(olderButton);bottomActions.Controls.Add(terminalButton);bottomActions.Controls.Add(steerButton);
        footer.Controls.Add(bottomActions,1,0);root.Controls.Add(footer,0,3);
        return root;
    }

    private void ResetActivityFilter()
    {
        if(activitySearch is not null)activitySearch.Text="";
        if(activityFilter is not null)activityFilter.SelectedIndex=0;
        if(activityPeriod is not null)activityPeriod.SelectedIndex=0;
        homeFeed?.SetItems([]);
    }
    private void LoadMoreHistory()
    {
        if(historyPages>=MaxHistoryPages)return;
        historyPages++;InvalidateSnapshot();
        SetStatus("Loading older recorded activity…");
    }
    private void UpdateHome()
    {
        if(homeFeed is null || activitySummary is null || host is null)return;
        var s=snapshot;
        if(!Same(historyWorkspace,s.Workspace))
        {
            historyWorkspace=s.Workspace;homeFeed.SetItems([]);
        }
        var kind=activityFilter?.SelectedItem?.ToString()??"Work";
        var query=activitySearch?.Text.Trim()??"";
        var period=activityPeriod?.SelectedItem?.ToString();
        var all=BuildFeed(s,kind!="Work");
        var start=period=="Today"?DateTimeOffset.Now.Date:period=="7 days"?DateTimeOffset.Now.AddDays(-7).Date:DateTime.MinValue;
        bool Match(FeedItem item)
        {
            if(item.At.LocalDateTime<start)return false;
            if(query.Length>0 && !$"{item.Actor} {item.Title} {item.Detail} {item.Badge}".Contains(query,StringComparison.OrdinalIgnoreCase))return false;
            return kind switch
            {
                "Reads"=>item.Source is ToolCallRecord c && IsInspection(c),
                "Edits"=>item.Kind==FeedKind.Edit,
                "Commands"=>item.Source is ToolCallRecord c && c.Category is "execution" or "build" or "test" or "git",
                "Jobs"=>item.Source is JobRecord,
                "Errors"=>item.Tone==Tone.Danger,
                "Messages"=>item.Kind==FeedKind.Message,
                "Tasks"=>item.Kind is FeedKind.Task or FeedKind.Candidate,
                "Git"=>item.Kind==FeedKind.Git || item.Source is ToolCallRecord c && c.Category=="git",
                _=>true
            };
        }
        var visible=all.Where(Match).OrderByDescending(i=>i.Source is JobRecord j && j.Status is "running" or "queued")
            .ThenByDescending(i=>i.At).ToList();
        if(kind=="Work" && query.Length==0)visible=CollapseInspectionRuns(visible);
        homeFeed.SetItems(visible);
        if(latestButton is not null)latestButton.Visible=!homeFeed.AtLatest;
        homeFeed.EmptyText=kind=="Work"&&query.Length==0?"No recorded work":"No matching activity";
        var active=s.Jobs.Count(j=>j.Status is "running" or "queued");
        var review=s.Candidates.Count(c=>c.State=="submitted");
        var blocked=s.Tasks.Count(t=>t.Status=="blocked");
        activitySummary.Text=visible.Count==0?"":$"{visible.Count} entries"+(active>0?$" · {active} active":"");
        if(olderButton is not null)
        {
            olderButton.Visible=s.Workspace is not null;
            olderButton.BlockedReason=historyPages>=MaxHistoryPages?"Showing the bounded history window (up to 500 per source).":null;
        }
        if(teamButton is not null)teamButton.Visible=s.Agents.Length>0 || s.Tasks.Length>0 || review>0;
        if(attentionButton is not null)
        {
            var count=review+blocked+active;
            attentionButton.Text=count>0?$"{count} active":"";
            attentionButton.Visible=count>0;
        }
    }

    private void OpenAttention()
    {
        var candidate=snapshot.Candidates.FirstOrDefault(c=>c.State=="submitted");
        if(candidate is not null){Navigate("Candidates");candidateList?.SelectWhere(c=>c.Id==candidate.Id);return;}
        var task=snapshot.Tasks.FirstOrDefault(t=>t.Status=="blocked");
        if(task is not null){Navigate("Tasks");SelectTask(task.Id);return;}
        var job=snapshot.Jobs.FirstOrDefault(j=>j.Status is "running" or "queued");
        if(job is not null){Navigate("Activity");activityTabs?.Select(ActJobs);jobList?.SelectWhere(j=>j.Id==job.Id);}
    }
    private void ShowMenu(Control anchor, params MenuEntry[] entries)
    {
        if(host is null||closing)return;
        var menu=Theme.Menu(entries);
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(anchor,new Point(0,anchor.Height+1));
    }
    private void ShowWorkspaceMenu(Control anchor)
    {
        ShowMenu(anchor,
            new("Settings","settings",()=>Navigate("Settings"),"Ctrl+,"),
            new("Find action…","search",OpenPalette,"Ctrl+K"),
            new("Manage projects…","folder",()=>Navigate("Workspaces")),
            new("Manage public invitations…","key",OpenPublicKeys),
            new("Copy MCP endpoint","copy",CopyEndpoint),
            MenuEntry.Separator,
            new("Collaboration…","team",()=>ShowTeamMenu(anchor)),
            new("Diagnostics…","activity",ShowDiagnostics),
            new("Keyboard shortcuts","help",ShowShortcuts,"F1"));
    }
    private void ShowTeamMenu(Control anchor)
    {
        var entries=new List<MenuEntry>{
            new("Agents and permissions","team",()=>Navigate("Team")),
            new("Tasks","board",()=>Navigate("Tasks")),
            new("Messages","chat",()=>Navigate("Chat")),
            new("Review proposals","branch",()=>Navigate("Candidates")),
            new("Pinned decisions…","pin",ShowPins),
            MenuEntry.Separator,
            new("New room…","plus",CreateRoom)};
        foreach(var room in snapshot.Rooms)
        {
            var id=room.Id;entries.Add(new MenuEntry((snapshot.Room?.Id==id?"✓ ":"")+"Room: "+room.Name,"",()=>{
                selectedRoomId=id;historyPages=1;ResetActivityFilter();InvalidateSnapshot();SetStatus("Viewing room "+room.Name);
            }));
        }
        ShowMenu(anchor,entries.ToArray());
    }
    private void ShowSteeringMenu(Control anchor)
    {
        if(snapshot.Agents.Length==0){_=SteeringNote();return;}
        var entries=new List<MenuEntry>{
            new("Direct session instruction…","send",()=>_=SteeringNote(),Tip:"Saved note; the agent must read it."),
            new("Message everyone…","chat",()=>_=PromptBoardInstruction(null))};
        foreach(var agent in snapshot.Agents){var id=agent.Id;entries.Add(new MenuEntry("Message "+agent.Name+"…","chat",()=>_=PromptBoardInstruction(id)));}
        ShowMenu(anchor,entries.ToArray());
    }
    private async Task PromptBoardInstruction(string? target)
    {
        if(snapshot.Room is not {} room)return;
        var message=Dialogs.Ask(this,"Steer agent","Instruction for "+(target is null?"everyone":AgentName(target))+" (available on next board read)","",4000,true);
        if(!string.IsNullOrWhiteSpace(message))await PostMessage(room,message,target);
    }

    private static bool IsInspection(ToolCallRecord call) => call.Success &&
        (call.ToolName is "read_file" or "read_range" or "read_context" or "preview_edit" or "project_context" or "project_discover" or "repo_tree" or "filename_search" or "text_search" or "symbol_search" or "dependency_inspect");
    // Collapse only adjacent recorded inspection receipts with the same session
    // and workspace. This does not infer task membership or chat identity.
    private static List<FeedItem> CollapseInspectionRuns(List<FeedItem> items)
    {
        var result=new List<FeedItem>(items.Count);
        for(int i=0;i<items.Count;)
        {
            var first=items[i];
            if(first.Source is not ToolCallRecord c || !IsInspection(c)){result.Add(first);i++;continue;}
            int end=i+1;
            while(end<items.Count && items[end].Source is ToolCallRecord next && IsInspection(next) &&
                next.SessionId==c.SessionId && Same(next.Workspace,c.Workspace) &&
                (items[end-1].At-items[end].At).TotalSeconds<=15)end++;
            if(end-i==1){result.Add(first);i=end;continue;}
            var receipts=items.GetRange(i,end-i).ToArray();
            result.Add(new FeedItem("reads:"+first.Key,first.At,FeedKind.Command,first.ActorId,first.Actor,"search",Tone.Muted,
                $"Inspected source · {receipts.Length} calls","Consecutive recorded inspection calls",Source:new ReadBatch(receipts)));
            i=end;
        }
        return result;
    }
    private Control CreateReadBatch()
    {
        readBatchList=new FeedList{EmptyText="No inspection receipts"};
        readBatchList.Activated+=OpenFeedItem;
        return readBatchList;
    }

    private static string CallIcon(ToolCallRecord call) => call.Category switch
    {
        "build" or "test" => "play", "git" => "branch", "execution" => "terminal",
        "editing" => "file-edit", "code_intel" => "search", "board" => "chat", _ => "activity"
    };
    private List<FeedItem> BuildFeed(Snapshot state, bool everything)
    {
        var items = new List<FeedItem>(512);

        foreach (var boardEvent in state.Events)
        {
            var (label, tone, icon) = Fmt.EventKind(boardEvent.Kind);
            var target = boardEvent.Target is null ? "everyone" : AgentName(boardEvent.Target);
            var title = (boardEvent.Kind == "message" ? "" : label.ToLowerInvariant() + " ") + "→ " + target;

            string? badge;
            if (boardEvent.Target is not null) badge = "Private";
            else if (boardEvent.Kind != "message") badge = label;
            else badge = null;

            var badgeTone = boardEvent.Target is not null ? Tone.Muted : tone;
            items.Add(new("ev:" + boardEvent.Sequence, boardEvent.CreatedAt, FeedKind.Message, boardEvent.Author, AgentName(boardEvent.Author), icon, tone, title, Fmt.OneLine(boardEvent.Body),
                badge, badgeTone, Source: boardEvent));
        }

        foreach (var edit in state.Edits)
        {
            var (verb, icon, tone) = Fmt.EditOperation(edit.Operation);
            var shared = Same(edit.Workspace, state.Workspace);
            var detail = edit.RelativePath + (shared ? "" : "  ·  in candidate " + RelativeCandidate(edit.Workspace));
            items.Add(new("ed:" + edit.EditId, edit.CreatedAtUtc, FeedKind.Edit, edit.SessionId, AgentName(edit.SessionId), icon, edit.Reverted ? Tone.Muted : tone,
                verb + " " + Path.GetFileName(edit.RelativePath), detail,
                edit.Reverted ? "Reverted" : null, Tone.Muted, !edit.Reverted && verifiedEditCounts.TryGetValue(edit.EditId,out var counts) ? counts.Added : -1, !edit.Reverted && verifiedEditCounts.TryGetValue(edit.EditId,out counts) ? counts.Removed : -1, edit));
        }

        var jobLogs=state.Jobs.Where(j=>j.LogExecId is not null).Select(j=>j.LogExecId!).ToHashSet();
        foreach (var call in state.Calls)
        {
            var isCommand = call.Category is "execution" or "build" or "test" or "git";
            if (!everything && recentExecutionIds.TryGetValue(call.Id,out var logId) && jobLogs.Contains(logId)) continue;
            bool inspection=IsInspection(call);
            if (call.Success && !everything && !isCommand && !inspection) continue;
            if (call.Success && call.Category == "editing" && !inspection) continue;

            if (call.Success)
            {
                items.Add(new("call:" + call.Id, call.CreatedAtUtc, FeedKind.Command, call.SessionId, AgentName(call.SessionId), CallIcon(call), isCommand ? Tone.Accent : Tone.Muted,
                    (isCommand ? "ran " : "used ") + call.ToolName, Fmt.OneLine(call.Summary), Fmt.Duration(call.DurationMs), Tone.Muted, Source: call));
                continue;
            }

            items.Add(new("call:" + call.Id, call.CreatedAtUtc, FeedKind.Error, call.SessionId, AgentName(call.SessionId), "error", Tone.Danger,
                call.ToolName + " failed", Fmt.OneLine((call.ErrorCode ?? "error") + " · " + call.Summary), "Error", Tone.Danger, Source: call));
        }

        foreach (var job in state.Jobs)
        {
            var (label, tone) = Fmt.JobStatus(job.Status);
            var at = job.CompletedAtUtc ?? job.StartedAtUtc ?? job.CreatedAtUtc;

            string icon;
            if (tone == Tone.Danger) icon = "error";
            else if (job.Status == "running") icon = "play";
            else icon = "clock";

            var detail = job.ErrorMessage ?? (job.Status is "running" or "queued" ? "In progress" : "Finished");
            items.Add(new("job:" + job.Id + ":" + job.Status, at, tone == Tone.Danger ? FeedKind.Error : FeedKind.Job, job.SessionId, AgentName(job.SessionId),
                icon, tone, "job " + job.ToolName, Fmt.OneLine(detail), label, tone, Source: job));
        }

        foreach (var task in state.Tasks)
        {
            var (label, tone) = Fmt.TaskStatus(task.Status);
            var actor = task.OwnerId is null ? "" : AgentName(task.OwnerId);
            var titlePrefix = task.OwnerId is null ? "Task: " : "task: ";
            items.Add(new("task:" + task.Id + ":" + task.Revision, task.UpdatedAt, FeedKind.Task, task.OwnerId, actor, "board", tone,
                titlePrefix + task.Title, Fmt.OneLine(task.Evidence ?? task.Details), label, tone, Source: task));
        }

        foreach (var candidate in state.Candidates)
        {
            var (label, tone) = Fmt.CandidateState(candidate.State);
            var detail = candidate.SubmittedCommit is null ? "Private worktree" : "Commit " + Fmt.Short(candidate.SubmittedCommit);
            items.Add(new("cand:" + candidate.Id + ":" + candidate.State, candidate.UpdatedUtc, FeedKind.Candidate, candidate.AgentId, candidate.Username, "branch", tone, "candidate: " + candidate.Title,
                detail, label, tone, Source: candidate));
        }

        foreach (var checkpoint in state.Checkpoints)
        {
            items.Add(new("git:" + checkpoint.Id, checkpoint.CreatedAtUtc, FeedKind.Git, null, "", "commit", Tone.Info, "Checkpoint · " + checkpoint.Label, checkpoint.Branch + " @ " + Fmt.Short(checkpoint.CommitSha), Source: checkpoint));
        }

        return items.OrderByDescending(item => item.At).ToList();
    }

    /// <summary>Deep link: opens the page that owns the item and selects it.</summary>
    private void OpenFeedItem(FeedItem item)
    {
        switch (item.Source)
        {
            case ReadBatch group:
                Navigate("ReadBatch");
                readBatchList?.SetItems(group.Receipts.ToList());
                break;
            case BoardEvent boardEvent:
            {
                Navigate("Chat");
                string? peer = null;
                if (boardEvent.Target is not null)
                {
                    peer = boardEvent.Author == "owner" ? boardEvent.Target : boardEvent.Author;
                }
                if (peer is null) primaryChat.SelectEveryone();
                else primaryChat.SelectAgent(peer);
                break;
            }
            case EditJournalRecord edit:
                Navigate("Changes");
                if (editFilter is not null) editFilter.Text = "";
                changesMode = "all";
                foreach (var (name, chip) in changeChips)
                {
                    chip.Selected = name == "all";
                    chip.Invalidate();
                }
                UpdateEdits();
                if(editList?.SelectWhere(record => record.EditId == edit.EditId)==true && editInspectorSplit is not null)
                    editInspectorSplit.Panel1Collapsed=true;
                break;
            case BoardTask task:
                Navigate("Tasks");
                SelectTask(task.Id);
                break;
            case AgentCandidate candidate:
                Navigate("Candidates");
                if(candidateList?.SelectWhere(record => record.Id == candidate.Id)==true && candidateInspectorSplit is not null)
                    candidateInspectorSplit.Panel1Collapsed=true;
                break;
            case JobRecord job:
                Navigate("Activity");
                activityTabs?.Select(ActJobs);
                if(jobList?.SelectWhere(record => record.Id == job.Id)==true && activityInspectorSplit is not null)
                    activityInspectorSplit.Panel1Collapsed=true;
                break;
            case ToolCallRecord call:
                Navigate("Activity");
                activityTabs?.Select(call.Success ? ActCalls : ActErrors);
                if((call.Success ? callList : errorList)?.SelectWhere(record => record.Id == call.Id)==true && activityInspectorSplit is not null)
                    activityInspectorSplit.Panel1Collapsed=true;
                break;
            case GitCheckpointRecord checkpoint:
                Navigate("Activity");
                activityTabs?.Select(ActGit);
                if(checkpointList?.SelectWhere(record => record.Id == checkpoint.Id)==true && activityInspectorSplit is not null)
                    activityInspectorSplit.Panel1Collapsed=true;
                break;
        }
    }

    internal async Task SmokeTimeline(string editId)
    {
        Navigate("Home");await SmokeRefreshSnapshot();
        if(!workspaceSplit.Panel2Collapsed || homeFeed is null)
            throw new InvalidOperationException("Default workspace is not timeline-only.");
        var item=BuildFeed(snapshot,false).Single(i=>i.Source is EditJournalRecord e && e.EditId==editId);
        OpenFeedItem(item);
        if(page!="Changes" || editInspectorSplit?.Panel1Collapsed!=true || editList?.Current?.EditId!=editId)
            throw new InvalidOperationException("Timeline edit did not open its exact inspection directly.");
        if(editPreviewTask is not null)await editPreviewTask;
        Navigate("Home");
        var inspections=CollapseInspectionRuns(BuildFeed(snapshot,false));
        var group=inspections.FirstOrDefault(i=>i.Source is ReadBatch);
        if(group is null)throw new InvalidOperationException("Consecutive inspection receipts were not grouped.");
        OpenFeedItem(group);
        if(page!="ReadBatch"||readBatchList?.Items.Count<2)throw new InvalidOperationException("Inspection group did not expand into original receipts.");
        Navigate("Home");
    }

    private void MessageAgent(BoardAgent agent)
    {
        Navigate("Chat");
        primaryChat.SelectAgent(agent.Id);
    }

}
