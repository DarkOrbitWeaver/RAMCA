using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

// Home is mission control. One calm page that answers: what is happening, who is
// working on what, and what needs me. Every item is one click from its detail.
internal sealed partial class MainWindow
{
    private TableLayoutPanel? homeRoot;
    private KpiStrip? homeKpis;
    private FeedList? homeFeed;
    private StackPanel? homeAgents;
    private Panel? homeAttention;
    private Label? homeSubtitle;
    private Label? homeAgentsEmpty;
    private TableLayoutPanel? homeMain, homeFeedRows;
    private Control? homeAgentPanel, homeMessageBar;
    private ComboBox? homeRecipient;
    private TextBox? homeComposer;
    private RamcaButton? homeSend;
    private string feedFilter = "All";
    private string attentionSignature = "";
    private string recipientSignature = "";
    private readonly Dictionary<string, RamcaButton> feedChips = new();
    private readonly Dictionary<string, AgentCard> agentCards = new();
    private readonly HashSet<string> expandedAgents = new();

    private static readonly (string Key, string Icon, string Tip)[] FeedFilters =
    [
        ("All", "activity", "Everything, newest first"),
        ("Messages", "chat", "Board messages, decisions, blockers and review requests"),
        ("Edits", "file-edit", "Journaled file edits with +/− line counts"),
        ("Commands", "terminal", "Shell commands, builds, tests, Git and jobs"),
        ("Tasks", "board", "Task and candidate updates"),
        ("Errors", "error", "Failures, blockers and blocked tasks"),
    ];

    private Control CreateHome()
    {
        var root = Theme.Rows(64, 0, 0, -1);
        homeRoot = root;

        var head = Theme.Cols(-1, Theme.Auto);
        var titles = Theme.Flow(true);
        titles.Controls.Add(Theme.Label("Overview", false, Theme.Heading));
        homeSubtitle = Theme.Label("Starting RAMCA…", true, Theme.Small);
        homeSubtitle.Margin = new Padding(1, 0, 8, 4);
        titles.Controls.Add(homeSubtitle);
        head.Controls.Add(titles, 0, 0);

        var actions = Theme.Flow();
        actions.Margin = new Padding(0, 14, 0, 0);
        actions.Controls.Add(Theme.Button("New task", NewTask, "plus", ButtonKind.Secondary, "Create a task on the board (Ctrl+N)"));
        actions.Controls.Add(Theme.Button("Console", () => { Navigate("Console"); consoleInput?.Focus(); }, "terminal", ButtonKind.Secondary, "Run a shell command in this workspace (Ctrl+`)"));

        head.Controls.Add(actions, 1, 0);
        root.Controls.Add(head, 0, 0);

        homeKpis = new KpiStrip();
        homeKpis.Activated += tile =>
        {
            if (tile.Key == "errors")
            {
                Navigate("Activity");
                activityTabs?.Select(ActErrors);
            }
            else if (tile.Page.Length > 0)
            {
                Navigate(tile.Page);
            }
        };
        root.Controls.Add(homeKpis, 0, 1);

        homeAttention = new BufferedPanel { Dock = DockStyle.Fill, BackColor = Theme.Base, Margin = Padding.Empty };
        root.Controls.Add(homeAttention, 0, 2);

        var main = Theme.Cols(-1, Theme.Dpi(310));
        homeMain = main;
        main.Margin = new Padding(0, 6, 0, 0);

        var feedCard = new Card("Live activity", "Messages, edits, commands, tasks and errors in one place — newest first", "activity")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 12, 0)
        };
        var feedRows = Theme.Rows(42, -1, 0);
        homeFeedRows = feedRows;
        feedRows.BackColor = Theme.Panel;

        var chips = Theme.Flow();
        foreach (var (key, icon, tip) in FeedFilters)
        {
            var chip = Theme.Button(key, () => SetFeedFilter(key), icon, ButtonKind.Ghost, tip);
            feedChips[key] = chip;
            chips.Controls.Add(chip);
        }

        var chipHost = Theme.Surface();
        chipHost.AutoScroll = true;
        chips.Dock = DockStyle.Top;
        chipHost.Controls.Add(chips);
        feedRows.Controls.Add(chipHost, 0, 0);

        homeFeed = new FeedList
        {
            EmptyText = "Nothing has happened yet",
            EmptyHint = "Invite an agent or run a command. Every message, edit, command, task and error shows up here."
        };
        homeFeed.Activated += OpenFeedItem;
        feedRows.Controls.Add(homeFeed, 0, 1);

        var composer = Theme.Cols(Theme.Dpi(150), -1, Theme.Auto);
        homeMessageBar = composer;
        composer.Padding = new Padding(0, 10, 0, 0);
        composer.BackColor = Theme.Panel;

        homeRecipient = Theme.Combo();
        homeRecipient.Dock = DockStyle.Fill;
        homeRecipient.Margin = new Padding(0, 3, 8, 0);
        Theme.Tip(homeRecipient, "Who receives the message: everyone in the room, or one agent privately.");
        homeRecipient.Items.Add(new Recipient(null, "Everyone"));
        homeRecipient.SelectedIndex = 0;

        homeComposer = Theme.Input(false, "Message everyone in the room…   Enter to send");
        homeComposer.Dock = DockStyle.Fill;
        homeComposer.MaxLength = 4000;
        homeComposer.Margin = new Padding(0, 4, 8, 0);

        homeSend = Theme.Button("Send", () => _ = SendHomeMessage(), "send", ButtonKind.Primary, "Send (Enter)");
        homeComposer.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            _ = SendHomeMessage();
        };
        homeComposer.TextChanged += (_, _) => UpdateHomeSend();
        homeRecipient.SelectedIndexChanged += (_, _) =>
        {
            if (homeComposer is null) return;
            var recipient = homeRecipient.SelectedItem as Recipient;
            homeComposer.PlaceholderText = recipient?.Id is null
                ? "Message everyone in the room…   Enter to send"
                : "Private message to " + AgentName(recipient.Id) + "…   Enter to send";
        };

        composer.Controls.Add(homeRecipient, 0, 0);
        composer.Controls.Add(homeComposer, 1, 0);
        composer.Controls.Add(homeSend, 2, 0);
        feedRows.Controls.Add(composer, 0, 2);
        feedCard.Body.Controls.Add(feedRows);
        main.Controls.Add(feedCard, 0, 0);

        var agentsCard = new Card("Agents", "Live presence and current work — click a card to expand", "team")
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        agentsCard.Actions.Controls.Add(Theme.IconButton("team", () => Navigate("Team"), "Manage agents and permissions"));
        homeAgentPanel = agentsCard;

        homeAgents = new StackPanel();
        homeAgentsEmpty = Theme.Label(
            "No agents yet.\n\nCopy a team invitation and paste it into an AI chat. The first agent to join becomes Director and can plan work for the others.",
            true,
            Theme.Small);
        homeAgentsEmpty.AutoSize = false;
        homeAgentsEmpty.Height = Theme.Dpi(120);
        homeAgentsEmpty.Margin = new Padding(2, 6, 2, 0);
        homeAgents.Controls.Add(homeAgentsEmpty);
        agentsCard.Body.Controls.Add(homeAgents);
        main.Controls.Add(agentsCard, 1, 0);
        root.Controls.Add(main, 0, 3);

        SetFeedFilter("All");
        return root;
    }

    private static bool FeedMatch(string filter, FeedItem item)
    {
        switch (filter)
        {
            case "Messages": return item.Kind == FeedKind.Message;
            case "Edits": return item.Kind == FeedKind.Edit;
            case "Commands": return item.Kind is FeedKind.Command or FeedKind.Job or FeedKind.Git;
            case "Tasks": return item.Kind is FeedKind.Task or FeedKind.Candidate;
            case "Errors": return item.Tone == Tone.Danger;
            default: return true;
        }
    }

    private void SetFeedFilter(string key)
    {
        feedFilter = key;
        foreach (var (chipKey, chip) in feedChips)
        {
            chip.Selected = chipKey == key;
            chip.Invalidate();
        }
        if (host is not null) UpdateHome();
    }

    private static void SetChipBadge(RamcaButton chip, string? text, Tone tone)
    {
        if (chip.Badge == text && chip.BadgeTone == tone) return;
        chip.Badge = text;
        chip.BadgeTone = tone;
        chip.AutoSize = false;
        chip.Size = chip.GetPreferredSize(Size.Empty);
        chip.Invalidate();
    }

    private void UpdateHome()
    {
        if (homeFeed is null || homeKpis is null || homeSubtitle is null) return;
        var state = snapshot;

        if (state.Workspace is null)
        {
            homeSubtitle.Text = "No workspace selected — add or choose a trusted project to begin.";
        }
        else
        {
            homeSubtitle.Text = $"{WorkspaceName(state.Workspace)}   ·   {state.Room?.Name ?? "No room"}";
        }

        var activeAgents = state.Agents.Count(agent => Fmt.Presence(agent.LastSeenAt).Tone == Tone.Success);
        var openTasks = state.Tasks.Count(task => task.Status == "open");
        var progressTasks = state.Tasks.Count(task => task.Status == "in_progress");
        var blockedTasks = state.Tasks.Count(task => task.Status == "blocked");
        var since = DateTimeOffset.UtcNow.AddHours(-24);
        var edits = state.Edits.Where(edit => edit.CreatedAtUtc >= since && !edit.Reverted).ToArray();
        var runningJobs = state.Jobs.Count(job => job.Status is "running" or "queued");
        var errors = RecentErrors(state);
        var review = state.Candidates.Count(candidate => candidate.State == "submitted");

        string agentsHint;
        if (state.Agents.Length == 0) agentsHint = "Invite one to start";
        else if (activeAgents > 0) agentsHint = "active now";
        else agentsHint = "none active right now";

        string tasksHint;
        if (blockedTasks > 0) tasksHint = $"{blockedTasks} blocked · {progressTasks} in progress";
        else tasksHint = $"{progressTasks} in progress · {openTasks} open";

        var jobsHint = runningJobs > 0 ? "jobs in progress" : "nothing running";
        var errorsHint = errors > 0 ? "needs a look" : "all clear";
        var reviewHint = review > 0 ? "candidates waiting for you" : "nothing waiting";

        var agentsTone = activeAgents > 0 ? Tone.Success : Tone.Neutral;
        var tasksTone = blockedTasks > 0 ? Tone.Danger : Tone.Accent;
        var jobsTone = runningJobs > 0 ? Tone.Accent : Tone.Neutral;
        var errorsTone = errors > 0 ? Tone.Danger : Tone.Success;
        var reviewTone = review > 0 ? Tone.Warning : Tone.Neutral;

        bool hasTeam = state.Agents.Length > 0;
        if (homeMain is not null) homeMain.ColumnStyles[1].Width = hasTeam ? Theme.Dpi(310) : 0;
        if (homeAgentPanel is not null) homeAgentPanel.Visible = hasTeam;
        if (homeFeedRows is not null) homeFeedRows.RowStyles[2].Height = hasTeam ? Theme.Dpi(50) : 0;
        if (homeMessageBar is not null) homeMessageBar.Visible = hasTeam;
        if (homeRoot is not null) homeRoot.RowStyles[1].Height = hasTeam || runningJobs > 0 || errors > 0 || review > 0 || openTasks > 0 || progressTasks > 0 ? Theme.Dpi(108) : 0;
        homeKpis.SetTiles(
        [
            new("agents", "team", "Agents", $"{activeAgents}/{state.Agents.Length}", agentsHint, agentsTone, "Team", "Registered agents. Active = seen in the last 3 minutes."),
            new("tasks", "board", "Tasks", (openTasks + progressTasks + blockedTasks).ToString(), tasksHint, tasksTone, "Tasks", "Open, in-progress and blocked tasks in this room"),
            new("changes", "diff", "Changes · 24h", edits.Length.ToString(), $"+{edits.Sum(edit => edit.LinesAdded)}  −{edits.Sum(edit => edit.LinesRemoved)} lines", Tone.Info, "Changes", "Journaled edits in the last 24 hours"),
            new("jobs", "play", "Running", runningJobs.ToString(), jobsHint, jobsTone, "Activity", "Queued and running jobs"),
            new("errors", "error", "Errors · 24h", errors.ToString(), errorsHint, errorsTone, "Activity", "Failed tool calls and jobs in the last 24 hours"),
            new("review", "branch", "To review", review.ToString(), reviewHint, reviewTone, "Candidates", "Candidates submitted for review and integration"),
        ]);

        UpdateAttention(state);

        var allItems = BuildFeed(state, false);
        var errorCount = allItems.Count(item => item.Tone == Tone.Danger);
        if (feedChips.TryGetValue("Errors", out var errorChip))
        {
            SetChipBadge(errorChip, errorCount > 0 ? errorCount.ToString() : null, Tone.Danger);
        }

        homeFeed.SetItems(allItems.Where(item => FeedMatch(feedFilter, item)).Take(250).ToList());
        homeFeed.EmptyText = feedFilter == "All" ? "Nothing has happened yet" : "Nothing in " + feedFilter.ToLowerInvariant() + " yet";

        UpdateAgentCards(state, allItems);
        UpdateHomeRecipients(state);
        UpdateHomeSend();
    }

    private List<(string Key, string Icon, Tone Tone, string Text, string Action, Action Run)> AttentionItems(Snapshot state)
    {
        var items = new List<(string, string, Tone, string, string, Action)>();
        if (state.Workspace is null)
        {
            items.Add(("ws", "folder", Tone.Accent, "No workspace selected. Add or choose a trusted project folder to begin.", "Open Workspaces", () => Navigate("Workspaces")));
            return items;
        }

        if (Host.Registry.IsPaused)
        {
            items.Add(("paused", "pause", Tone.Warning, "Writes are paused. Agents cannot change files or run mutating commands until you resume.", "Resume writes", TogglePause));
        }

        var submitted = state.Candidates.Where(candidate => candidate.State == "submitted").ToArray();
        if (submitted.Length > 0)
        {
            var titleSuffix = submitted.Length == 1 ? ": " + submitted[0].Title : "";
            items.Add(("cand" + submitted.Length, "branch", Tone.Warning, $"{Fmt.Plural(submitted.Length, "candidate")} awaiting your review" + titleSuffix, "Review",
                () => { Navigate("Candidates"); candidateList?.SelectWhere(candidate => candidate.State == "submitted"); }));
        }

        foreach (var task in state.Tasks.Where(task => task.Status == "blocked").Take(2))
        {
            var taskId = task.Id;
            var ownerSuffix = task.OwnerId is { } ownerId ? "  (" + AgentName(ownerId) + ")" : "";
            items.Add(("blocked:" + task.Id + task.Revision, "warning", Tone.Danger, "Task blocked: " + task.Title + ownerSuffix, "Open task",
                () => { Navigate("Tasks"); SelectTask(taskId); }));
        }

        var hourAgo = DateTimeOffset.UtcNow.AddHours(-1);
        var failed = state.Jobs
            .Where(job => Fmt.JobStatus(job.Status).Tone == Tone.Danger && (job.CompletedAtUtc ?? job.CreatedAtUtc) >= hourAgo)
            .ToArray();
        if (failed.Length > 0)
        {
            var firstJobId = failed[0].Id;
            items.Add(("jobs" + failed.Length, "error", Tone.Danger, $"{Fmt.Plural(failed.Length, "job")} failed in the last hour (latest: {failed[0].ToolName})", "Inspect",
                () => { Navigate("Activity"); activityTabs?.Select(ActJobs); jobList?.SelectWhere(job => job.Id == firstJobId); }));
        }

        if (state.Agents.Length == 0)
        {
            items.Add(("invite", "invite", Tone.Accent, "No named agents yet. Connect an assistant directly, or start a team.", "Connect", OpenConnections));
        }

        return items;
    }

    private void UpdateAttention(Snapshot state)
    {
        if (homeAttention is null || homeRoot is null) return;
        var items = AttentionItems(state).Take(4).ToList();
        var signature = string.Join("|", items.Select(item => item.Key + item.Text));
        if (signature == attentionSignature) return;
        attentionSignature = signature;

        foreach (Control control in homeAttention.Controls.Cast<Control>().ToArray())
        {
            control.Dispose();
        }
        homeAttention.Controls.Clear();

        var rowHeight = Theme.Dpi(42);
        const int gap = 6;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            homeAttention.Controls.Add(AttentionRow(item.Icon, item.Tone, item.Text, item.Action, item.Run, rowHeight));
            homeAttention.Controls.Add(new Panel { Dock = DockStyle.Top, Height = gap, BackColor = Theme.Base });
        }

        homeRoot.RowStyles[2].Height = items.Count == 0 ? 0 : items.Count * (rowHeight + gap) + 4;
    }

    private static Control AttentionRow(string icon, Tone tone, string text, string action, Action run, int height)
    {
        var background = Theme.ToneSurface(tone, Theme.Base);
        var row = new BufferedPanel { Dock = DockStyle.Top, Height = height, BackColor = background, Padding = new Padding(14, 5, 6, 5) };
        row.Paint += (_, e) =>
        {
            using var brush = new SolidBrush(Theme.ToneText(tone));
            e.Graphics.FillRectangle(brush, 0, 0, 3, row.Height);
        };

        var layout = Theme.Cols(Theme.Auto, -1, Theme.Auto);
        layout.BackColor = background;

        var glyph = new IconView(icon, tone, 20) { Soft = false, Margin = new Padding(0, 6, 10, 0) };
        var label = Theme.Label(text, false, Theme.Body);
        label.AutoSize = false;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.AutoEllipsis = true;
        label.Margin = Padding.Empty;

        var button = Theme.Button(action, run, "", ButtonKind.Secondary, action);
        layout.Controls.Add(glyph, 0, 0);
        layout.Controls.Add(label, 1, 0);
        layout.Controls.Add(button, 2, 0);
        row.Controls.Add(layout);
        return row;
    }

    private static string CallIcon(ToolCallRecord call)
    {
        if (call.ToolName == "run_command") return "terminal";
        switch (call.Category)
        {
            case "build" or "test": return "play";
            case "git": return "branch";
            case "execution": return "terminal";
            case "editing": return "file-edit";
            case "code_intel": return "search";
            case "board": return "chat";
            default: return "activity";
        }
    }

    /// <summary>Unified timeline. Home hides routine read calls; Activity › All shows everything.</summary>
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
                edit.Reverted ? "Reverted" : null, Tone.Muted, edit.Reverted ? -1 : edit.LinesAdded, edit.Reverted ? -1 : edit.LinesRemoved, edit));
        }

        foreach (var call in state.Calls)
        {
            var isCommand = call.Category is "execution" or "build" or "test" or "git";
            if (call.Success && !everything && !isCommand) continue;
            if (call.Success && call.Category == "editing") continue;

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

        return items.OrderByDescending(item => item.At).Take(everything ? 400 : 300).ToList();
    }

    /// <summary>Deep link: opens the page that owns the item and selects it.</summary>
    private void OpenFeedItem(FeedItem item)
    {
        switch (item.Source)
        {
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
                editList?.SelectWhere(record => record.EditId == edit.EditId);
                break;
            case BoardTask task:
                Navigate("Tasks");
                SelectTask(task.Id);
                break;
            case AgentCandidate candidate:
                Navigate("Candidates");
                candidateList?.SelectWhere(record => record.Id == candidate.Id);
                break;
            case JobRecord job:
                Navigate("Activity");
                activityTabs?.Select(ActJobs);
                jobList?.SelectWhere(record => record.Id == job.Id);
                break;
            case ToolCallRecord call:
                Navigate("Activity");
                activityTabs?.Select(call.Success ? ActCalls : ActErrors);
                (call.Success ? callList : errorList)?.SelectWhere(record => record.Id == call.Id);
                break;
            case GitCheckpointRecord checkpoint:
                Navigate("Activity");
                activityTabs?.Select(ActGit);
                checkpointList?.SelectWhere(record => record.Id == checkpoint.Id);
                break;
        }
    }

    private void MessageAgent(BoardAgent agent)
    {
        Navigate("Chat");
        primaryChat.SelectAgent(agent.Id);
    }

    private void UpdateAgentCards(Snapshot state, List<FeedItem> feed)
    {
        if (homeAgents is null || homeAgentsEmpty is null) return;

        var agentIds = state.Agents.Select(agent => agent.Id).ToHashSet();
        foreach (var gone in agentCards.Keys.Where(key => !agentIds.Contains(key)).ToArray())
        {
            agentCards[gone].Dispose();
            agentCards.Remove(gone);
        }

        var ordered = state.Agents.OrderByDescending(agent => agent.Role == "coordinator").ThenByDescending(agent => agent.LastSeenAt).ToArray();
        var since = DateTimeOffset.UtcNow.AddHours(-24);

        foreach (var agent in ordered)
        {
            var edits = state.Edits.Where(edit => edit.SessionId == agent.Id && !edit.Reverted).ToArray();
            var task = state.Tasks.Where(t => t.OwnerId == agent.Id && t.Status == "in_progress").Select(t => t.Title).FirstOrDefault()
                ?? state.Tasks.Where(t => t.OwnerId == agent.Id && t.Status != "done").Select(t => t.Title).FirstOrDefault();
            var summary = new AgentSummary(agent, task, edits.Length, edits.Sum(edit => edit.LinesAdded), edits.Sum(edit => edit.LinesRemoved),
                state.Jobs.Count(job => job.SessionId == agent.Id && job.Status is "running" or "queued"),
                state.Calls.Count(call => call.SessionId == agent.Id && !call.Success && call.CreatedAtUtc >= since),
                feed.Where(feedItem => feedItem.ActorId == agent.Id).Take(4).ToArray());

            if (agentCards.TryGetValue(agent.Id, out var card))
            {
                card.Update(summary);
                continue;
            }

            card = new AgentCard(summary, expandedAgents.Contains(agent.Id) || state.Agents.Length <= 2, MessageAgent, item => _ = EditAgentPolicy(item), item => _ = ResumeAgent(item));
            card.Toggled += toggledCard =>
            {
                if (toggledCard.Expanded) expandedAgents.Add(toggledCard.Data.Agent.Id);
                else expandedAgents.Remove(toggledCard.Data.Agent.Id);
                homeAgents.Fit();
            };
            agentCards[agent.Id] = card;
            homeAgents.Controls.Add(card);
        }

        homeAgentsEmpty.Visible = ordered.Length == 0;
        homeAgents.Controls.SetChildIndex(homeAgentsEmpty, 0);
        for (var i = 0; i < ordered.Length; i++)
        {
            homeAgents.Controls.SetChildIndex(agentCards[ordered[i].Id], i + 1);
        }
        homeAgents.Fit();
    }

    private void UpdateHomeRecipients(Snapshot state)
    {
        if (homeRecipient is null) return;
        var signature = string.Join("|", state.Agents.Select(agent => agent.Id + agent.Name));
        if (signature == recipientSignature) return;
        recipientSignature = signature;

        var current = (homeRecipient.SelectedItem as Recipient)?.Id;
        homeRecipient.Items.Clear();
        homeRecipient.Items.Add(new Recipient(null, "Everyone"));
        foreach (var agent in state.Agents)
        {
            homeRecipient.Items.Add(new Recipient(agent.Id, agent.Name + "  (private)"));
        }

        var index = 0;
        for (var i = 0; i < homeRecipient.Items.Count; i++)
        {
            if ((homeRecipient.Items[i] as Recipient)?.Id == current) index = i;
        }
        homeRecipient.SelectedIndex = index;
    }

    private void UpdateHomeSend()
    {
        if (homeSend is null || homeComposer is null) return;
        if (snapshot.Room is null) homeSend.BlockedReason = "Create or select a room first.";
        else if (string.IsNullOrWhiteSpace(homeComposer.Text)) homeSend.BlockedReason = "Type a message first.";
        else homeSend.BlockedReason = null;
    }

    private async Task SendHomeMessage()
    {
        if (homeComposer is null || homeRecipient is null) return;
        var text = homeComposer.Text.Trim();
        if (text.Length == 0) return;
        if (snapshot.Room is not { } room)
        {
            SetStatus("Create or select a room first.", Tone.Warning);
            return;
        }

        var target = (homeRecipient.SelectedItem as Recipient)?.Id;
        if (await PostMessage(room, text, target)) homeComposer.Clear();
    }
}
