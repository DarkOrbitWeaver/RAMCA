using System.Diagnostics;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

internal sealed partial class MainWindow
{
    private const int ActAll = 0, ActJobs = 1, ActCalls = 2, ActErrors = 3, ActSessions = 4, ActGit = 5;
    private DataList<FeedItem>? allList;
    private DataList<JobRecord>? jobList;
    private DataList<ToolCallRecord>? callList, errorList;
    private DataList<SessionRecord>? sessionList;
    private DataList<GitCheckpointRecord>? checkpointList;
    private RichTextBox? activityDetails;
    private RamcaButton? readOutputButton, cancelJobButton, logMoreButton;
    private string? selectedLog;
    private ActivityTabs? activityTabs;
    private SplitContainer? activityInspectorSplit;
    private bool refreshingActivity;
    private Task? activityPreviewTask;
    private int activityPreviewVersion;
    private string? activityPreviewKey;
    private Label? setToolPreferences;
    private int logNextLine = 1;
    private bool logHasMore;

    private static string KindLabel(FeedKind kind)
    {
        switch (kind)
        {
            case FeedKind.Message: return "Message";
            case FeedKind.Edit: return "Edit";
            case FeedKind.Command: return "Call";
            case FeedKind.Job: return "Job";
            case FeedKind.Task: return "Task";
            case FeedKind.Candidate: return "Candidate";
            case FeedKind.Git: return "Git";
            default: return "Error";
        }
    }

    private static Tone KindTone(FeedItem item)
    {
        switch (item.Kind)
        {
            case FeedKind.Error: return Tone.Danger;
            case FeedKind.Message: return Tone.Info;
            case FeedKind.Edit: return Tone.Accent;
            case FeedKind.Task: return Tone.Warning;
            case FeedKind.Candidate: return Tone.Warning;
            case FeedKind.Git: return Tone.Info;
            default: return Tone.Neutral;
        }
    }

    private Control CreateActivity()
    {
        var timeline = new DataList<FeedItem>(
            item => [Fmt.Time(item.At), KindLabel(item.Kind), item.Actor.Length > 0 ? item.Actor : "—", item.Title + (item.Detail.Length > 0 ? "  —  " + item.Detail : ""), item.Badge ?? ""],
            ("Time", 62), ("Type", 104), ("Agent", 130), ("What", 380), ("Result", 100));
        allList = timeline;
        timeline.Style = (item, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Tone: Tone.Muted);
                case 1:
                    return new CellStyle(Tone: KindTone(item), Pill: true);
                case 2:
                    if (item.ActorId is not null && item.Actor.Length > 0) return new CellStyle(Avatar: true, AvatarId: item.ActorId);
                    return new CellStyle(Tone: Tone.Muted);
                case 3:
                    return new CellStyle(Icon: item.Icon, IconTone: item.Tone == Tone.Neutral ? Tone.Muted : item.Tone, Tone: item.Tone == Tone.Danger ? Tone.Danger : null);
                default:
                    return new CellStyle(Tone: item.BadgeTone, Pill: true);
            }
        };
        timeline.EmptyText = "No activity yet";
        timeline.EmptyHint = "Messages, edits, commands, jobs, tasks and checkpoints appear here as one timeline.";

        var jobs = new DataList<JobRecord>(
            job => [job.ToolName, Fmt.JobStatus(job.Status).Label, AgentName(job.SessionId), Fmt.Ago(job.CreatedAtUtc)],
            ("Job", 180), ("Status", 120), ("Agent", 130), ("Created", 110));
        jobList = jobs;
        jobs.Style = (job, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Icon: "clock", IconTone: Fmt.JobStatus(job.Status).Tone);
                case 1:
                    return new CellStyle(Tone: Fmt.JobStatus(job.Status).Tone, Pill: true, Dot: true);
                case 2:
                    return new CellStyle(Avatar: true, AvatarId: job.SessionId);
                default:
                    return new CellStyle(Tone: Tone.Muted);
            }
        };
        jobs.EmptyText = "No jobs yet";
        jobs.EmptyHint = "Long-running builds, tests and commands started as jobs appear here.";

        var calls = new DataList<ToolCallRecord>(
            call => [call.ToolName, call.Success ? "OK" : "Error", AgentName(call.SessionId), Fmt.Duration(call.DurationMs), Fmt.Ago(call.CreatedAtUtc)],
            ("Tool", 180), ("Result", 90), ("Agent", 130), ("Duration", 90), ("When", 90));
        callList = calls;
        calls.Style = (call, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Icon: CallIcon(call), IconTone: call.Success ? Tone.Muted : Tone.Danger);
                case 1:
                    return new CellStyle(Tone: call.Success ? Tone.Success : Tone.Danger, Pill: true);
                case 2:
                    return new CellStyle(Avatar: true, AvatarId: call.SessionId);
                default:
                    return new CellStyle(Tone: Tone.Muted);
            }
        };
        calls.EmptyText = "No tool calls yet";

        var errors = new DataList<ToolCallRecord>(
            call => [call.ToolName, call.ErrorCode ?? "error", AgentName(call.SessionId), Fmt.Ago(call.CreatedAtUtc)],
            ("Tool", 170), ("Error", 170), ("Agent", 130), ("When", 90));
        errorList = errors;
        errors.Style = (call, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Icon: "error", IconTone: Tone.Danger);
                case 1:
                    return new CellStyle(Tone: Tone.Danger, Pill: true);
                case 2:
                    return new CellStyle(Avatar: true, AvatarId: call.SessionId);
                default:
                    return new CellStyle(Tone: Tone.Muted);
            }
        };
        errors.EmptyText = "No errors";
        errors.EmptyHint = "Failed tool calls appear here with their error code and summary.";

        var sessions = new DataList<SessionRecord>(
            session => [AgentName(session.Id), Fmt.Humanize(session.Status), session.ToolCallCount.ToString(), session.ErrorCount.ToString(), Fmt.Ago(session.UpdatedAtUtc)],
            ("Session", 180), ("State", 100), ("Calls", 70), ("Errors", 70), ("Updated", 100));
        sessionList = sessions;
        sessions.Style = (session, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Avatar: true, AvatarId: session.Id);
                case 1:
                    return new CellStyle(Tone: Tone.Info);
                case 3:
                    return new CellStyle(Tone: session.ErrorCount > 0 ? Tone.Danger : Tone.Muted);
                default:
                    return new CellStyle(Tone: Tone.Muted);
            }
        };
        sessions.EmptyText = "No sessions yet";

        var checkpoints = new DataList<GitCheckpointRecord>(
            checkpoint => [checkpoint.Label, checkpoint.Branch, Fmt.Short(checkpoint.CommitSha), Fmt.Ago(checkpoint.CreatedAtUtc)],
            ("Checkpoint", 200), ("Branch", 120), ("Commit", 90), ("When", 100));
        checkpointList = checkpoints;
        checkpoints.Style = (checkpoint, column) =>
        {
            switch (column)
            {
                case 0:
                    return new CellStyle(Icon: "commit", IconTone: Tone.Info);
                case 1:
                    return new CellStyle(Icon: "branch", IconTone: Tone.Muted);
                default:
                    return new CellStyle(Tone: Tone.Muted);
            }
        };
        checkpoints.EmptyText = "No Git checkpoints yet";

        activityDetails = Theme.Reader();
        var tabs = new ActivityTabs();
        activityTabs = tabs;
        tabs.Add("All", timeline, "activity", "One timeline of everything");
        tabs.Add("Jobs", jobs, "clock", "Queued, running and finished jobs");
        tabs.Add("Calls", calls, "log", "Every tool call with result and duration");
        tabs.Add("Errors", errors, "error", "Failed tool calls");
        tabs.Add("Sessions", sessions, "user", "Local and agent sessions");
        tabs.Add("Git", checkpoints, "commit", "Git checkpoints");

        foreach (var view in new ListView[] { timeline, jobs, calls, errors, sessions, checkpoints })
        {
            view.SelectedIndexChanged += (_, _) =>
            {
                if (refreshingActivity) return;
                QueueActivityPreview();
            };
        }

        foreach (var view in new ListView[] { timeline, jobs, calls, errors })
        {
            view.ItemActivate += (_, _) => QueueActivityPreview(true);
        }

        tabs.SelectedIndexChanged += (_, _) =>
        {
            QueueActivityPreview();
        };

        readOutputButton = Theme.Button("Refresh output", () => QueueActivityPreview(true), "refresh", ButtonKind.Secondary, "Reload the selected execution output");
        logMoreButton = Theme.Button("Next page", () => _ = NextLog(), "chevron-down", ButtonKind.Secondary, "Load the next 150 log lines");
        cancelJobButton = Theme.Button("Cancel job", () => _ = CancelJob(), "stop", ButtonKind.Danger, "Request cancellation; the job reports its real terminal state");
        var more = MoreButton(
            new MenuEntry("New local session…", "plus", () => _ = NewSession(), Tip: "Start a fresh default session for local calls"),
            new MenuEntry("Steering note…", "send", () => _ = SteeringNote(), Tip: "Instructions attached to the current local session"));

        return Page("Activity", "Everything that ran — jobs, tool calls, errors, sessions and Git checkpoints — with real results and logs.",
            activityInspectorSplit=SplitView(tabs, DetailPanel(Theme.Wrap(activityDetails), readOutputButton, logMoreButton, cancelJobButton, more), 480),
            Theme.Button("Console", () => { Navigate("Console"); consoleInput?.Focus(); }, "terminal", ButtonKind.Secondary, "Run commands in this project"));
    }

    private void UpdateActivity()
    {
        if (activityTabs is null) return;
        refreshingActivity = true;
        try
        {
            allList?.SetRows(BuildFeed(snapshot, true), item => item.Key);
            jobList?.SetRows(snapshot.Jobs, job => job.Id);
            callList?.SetRows(snapshot.Calls, call => call.Id.ToString());
            errorList?.SetRows(snapshot.Calls.Where(call => !call.Success).ToArray(), call => call.Id.ToString());
            sessionList?.SetRows(snapshot.Sessions, session => session.Id);
            checkpointList?.SetRows(snapshot.Checkpoints, checkpoint => checkpoint.Id);

        }
        finally
        {
            refreshingActivity = false;
        }

        activityTabs.SetBadge(ActJobs, snapshot.Jobs.Count(job => job.Status is "running" or "queued"), Tone.Accent);
        activityTabs.SetBadge(ActErrors, snapshot.Calls.Count(call => !call.Success), Tone.Danger);
        QueueActivityPreview();
        UpdateJobActions();
    }

    private object? ActivitySelection()
    {
        switch (activityTabs?.SelectedIndex)
        {
            case ActAll: return allList?.Current?.Source;
            case ActJobs: return jobList?.Current;
            case ActCalls: return callList?.Current;
            case ActErrors: return errorList?.Current;
            case ActSessions: return sessionList?.Current;
            case ActGit: return checkpointList?.Current;
            default: return null;
        }
    }

    private string? LogIdFor(object? item)
    {
        switch (item)
        {
            case JobRecord job:
                return job.LogExecId;
            case ToolCallRecord call:
                return recentExecutionIds.TryGetValue(call.Id, out var logId) ? logId : null;
            default:
                return null;
        }
    }

    private void ShowActivityDetail()
    {
        if (activityDetails is null) return;
        var item = ActivitySelection();
        UpdateJobActions();
        if (selectedLog is not null) return;

        var box = activityDetails;
        switch (item)
        {
            case JobRecord job:
            {
                var (label, tone) = Fmt.JobStatus(job.Status);
                RichWriter.Show(box, "job:" + job.Id + job.Status + job.CompletedAtUtc, writer =>
                {
                    writer.Title("Job · " + job.ToolName).Subtitle(label, Theme.ToneText(tone));
                    writer.Section("Details")
                        .Field("Agent", AgentName(job.SessionId), AgentColors.For(job.SessionId))
                        .Field("Created", Fmt.Stamp(job.CreatedAtUtc))
                        .Field("Started", job.StartedAtUtc is { } started ? Fmt.Stamp(started) : "—")
                        .Field("Completed", job.CompletedAtUtc is { } done ? Fmt.Stamp(done) : "—")
                        .Field("Workspace", job.Workspace)
                        .Field("Job ID", job.Id)
                        .Field("Log", job.LogExecId ?? "No log");
                    if (!string.IsNullOrWhiteSpace(job.ErrorMessage))
                    {
                        writer.Section("Error").Line(job.ErrorMessage, Theme.ErrorText);
                    }
                    writer.Gap().Note(job.LogExecId is null
                        ? "This job has no execution log."
                        : "Choose Read output (or double-click the row) to page through the log.");
                });
                break;
            }
            case ToolCallRecord call:
            {
                RichWriter.Show(box, "call:" + call.Id, writer =>
                {
                    var subtitle = call.Success ? "Succeeded in " + Fmt.Duration(call.DurationMs) : "Failed · " + (call.ErrorCode ?? "error");
                    var subtitleColor = call.Success ? Theme.SuccessText : Theme.ErrorText;
                    writer.Title(call.ToolName).Subtitle(subtitle, subtitleColor);
                    writer.Section("Summary").Line(Host.Credentials.Redact(call.Summary), call.Success ? null : Theme.ErrorText);
                    writer.Section("Details")
                        .Field("Agent", AgentName(call.SessionId), AgentColors.For(call.SessionId))
                        .Field("Category", Fmt.Humanize(call.Category))
                        .Field("When", Fmt.Stamp(call.CreatedAtUtc))
                        .Field("Workspace", call.Workspace)
                        .Field("Session", call.SessionId);
                    writer.Gap().Note(LogIdFor(call) is null
                        ? "Direct-call output logs are kept for recent calls in this RAMCA session only."
                        : "Output loads automatically when available.");
                });
                break;
            }
            case SessionRecord session:
            {
                RichWriter.Show(box, "session:" + session.Id + session.ToolCallCount + session.Status, writer =>
                {
                    writer.Title(AgentName(session.Id)).Subtitle(Fmt.Humanize(session.Status));
                    writer.Section("Details")
                        .Field("Calls", session.ToolCallCount.ToString())
                        .Field("Errors", session.ErrorCount.ToString(), session.ErrorCount > 0 ? Theme.ErrorText : null)
                        .Field("Created", Fmt.Stamp(session.CreatedAtUtc))
                        .Field("Updated", Fmt.Stamp(session.UpdatedAtUtc))
                        .Field("Workspace", session.Workspace)
                        .Field("Session ID", session.Id);
                    if (!string.IsNullOrWhiteSpace(session.SteeringNote))
                    {
                        writer.Section("Steering note").Line(session.SteeringNote);
                    }
                });
                break;
            }
            case GitCheckpointRecord checkpoint:
            {
                RichWriter.Show(box, "git:" + checkpoint.Id, writer =>
                {
                    writer.Title("Checkpoint · " + checkpoint.Label).Subtitle(checkpoint.Branch + " @ " + Fmt.Short(checkpoint.CommitSha), Theme.InfoText);
                    writer.Section("Details")
                        .Field("Commit", checkpoint.CommitSha)
                        .Field("Branch", checkpoint.Branch)
                        .Field("When", Fmt.Stamp(checkpoint.CreatedAtUtc))
                        .Field("By", AgentName(checkpoint.SessionId))
                        .Field("Workspace", checkpoint.Workspace);
                });
                break;
            }
            case BoardEvent boardEvent:
            {
                var (label, tone, _) = Fmt.EventKind(boardEvent.Kind);
                RichWriter.Show(box, "ev:" + boardEvent.Sequence, writer =>
                {
                    var target = boardEvent.Target is null ? "everyone" : AgentName(boardEvent.Target);
                    writer.Title(AgentName(boardEvent.Author) + " → " + target, AgentColors.For(boardEvent.Author))
                        .Subtitle(label + "  ·  " + Fmt.Stamp(boardEvent.CreatedAt), Theme.ToneText(tone));
                    writer.Section("Message").Line(boardEvent.Body);
                    writer.Gap().Note("Double-click on Home or open Chat to reply.");
                });
                break;
            }
            case EditJournalRecord edit:
            {
                var (verb, _, tone) = Fmt.EditOperation(edit.Operation);
                RichWriter.Show(box, "ed:" + edit.EditId + edit.Reverted, writer =>
                {
                    writer.Title(edit.RelativePath).Subtitle(AgentName(edit.SessionId) + " " + verb + " this file  ·  " + Fmt.Stamp(edit.CreatedAtUtc), Theme.ToneText(tone));
                    writer.Section("Change")
                        .Field("Change", EditChangeLabel(edit))
                        .Field("State", edit.Reverted ? "Reverted" : "In effect")
                        .Field("Where", RelativeCandidate(edit.Workspace))
                        .Field("Edit ID", edit.EditId);
                    writer.Gap().Note("Open Changes to inspect the diff or undo it safely.");
                });
                break;
            }
            case BoardTask task:
            {
                var (label, tone) = Fmt.TaskStatus(task.Status);
                RichWriter.Show(box, "task:" + task.Id + task.Revision, writer =>
                {
                    writer.Title(task.Title).Subtitle(label + "  ·  revision " + task.Revision, Theme.ToneText(tone));
                    writer.Section("Details").Line(string.IsNullOrWhiteSpace(task.Details) ? "No details." : task.Details);
                    writer.Section("Assignment")
                        .Field("Owner", task.OwnerId is null ? "Unassigned" : AgentName(task.OwnerId))
                        .Field("Evidence", task.Evidence);
                });
                break;
            }
            case AgentCandidate candidate:
            {
                var (label, tone) = Fmt.CandidateState(candidate.State);
                RichWriter.Show(box, "cand:" + candidate.Id + candidate.State, writer =>
                {
                    writer.Title(candidate.Title).Subtitle(candidate.Username + "  ·  " + label, Theme.ToneText(tone));
                    writer.Section("Commits")
                        .Field("Base", candidate.BaseCommit)
                        .Field("Submitted", candidate.SubmittedCommit ?? "Not submitted");
                    writer.Section("Reported evidence").Line(candidate.Evidence ?? "None");
                });
                break;
            }
            default:
                RichWriter.Show(box, "none", writer => writer.Title("Nothing selected").Note("Select a row to see its details. Double-click a job or call to read its output."));
                break;
        }
    }

    private void UpdateJobActions()
    {
        var item = ActivitySelection();
        if (cancelJobButton is not null)
        {
            var canCancel = item is JobRecord { Status: "running" or "queued" };
            cancelJobButton.BlockedReason = canCancel ? null : "Select a running or queued job.";
        }

        if (logMoreButton is not null)
        {
            if (selectedLog is null) logMoreButton.BlockedReason = "Read an output first.";
            else if (logHasMore) logMoreButton.BlockedReason = null;
            else logMoreButton.BlockedReason = "End of the log reached.";
        }

        if (readOutputButton is not null)
        {
            if (LogIdFor(item) is not null) readOutputButton.BlockedReason = null;
            else if (item is null) readOutputButton.BlockedReason = "Select a job or tool call.";
            else readOutputButton.BlockedReason = "No execution log is available for this item. Direct-call logs are kept for recent calls in this RAMCA session.";
        }
    }

    private Task<bool> CancelJob() => RunAction(async () =>
    {
        if (ActivitySelection() is not JobRecord job) throw new InvalidOperationException("Select a job.");
        var sent = await Task.Run(() => Host.Jobs.CancelJob(job.Id));
        Notify(sent ? "Cancellation requested. Waiting for the real terminal state." : "The job is no longer active.", sent ? Tone.Warning : Tone.Muted);
    });

    private void QueueActivityPreview(bool force = false)
    {
        if (closing || host is null || activityDetails is null) return;
        var item = ActivitySelection();
        var log = LogIdFor(item);
        var key = log is null ? null : log + ":" + (item is JobRecord job ? job.Status : "call");
        if (!force && key == activityPreviewKey)
        {
            if (log is null) ShowActivityDetail();
            return;
        }
        activityPreviewKey = key;
        activityPreviewVersion++;
        selectedLog = null;
        logHasMore = false;
        ShowActivityDetail();
        if (log is not null && activityPreviewTask is not { IsCompleted: false })
            activityPreviewTask = AutoReadLogAsync();
    }

    private async Task AutoReadLogAsync()
    {
        while (!closing)
        {
            int version = activityPreviewVersion;
            try
            {
                await Task.Delay(100, lifetime.Token);
                if (version != activityPreviewVersion) continue;
                var log = LogIdFor(ActivitySelection());
                if (log is null) return;
                var data = await Task.Run(() => Host.Logs.ReadRange(log, 1, 150), lifetime.Token);
                if (version != activityPreviewVersion) continue;
                if (closing) return;
                selectedLog = log;
                ShowLogPage(data);
                return;
            }
            catch (OperationCanceledException) when (closing) { return; }
            catch (Exception ex)
            {
                if (version != activityPreviewVersion) continue;
                if (!closing && activityDetails is not null)
                    RichWriter.Show(activityDetails, "log-error:" + version, writer => writer.Title("Output unavailable").Note(Host.Credentials.Redact(ex.Message)));
                return;
            }
        }
    }

    private Task<bool> NextLog() => RunAction(LoadLogPage);

    private async Task LoadLogPage()
    {
        var logId = selectedLog ?? throw new InvalidOperationException("No selected log.");
        var data = await Task.Run(() => Host.Logs.ReadRange(logId, logNextLine, 150));
        if (selectedLog != logId || activityDetails is null) return;
        ShowLogPage(data);
    }

    private void ShowLogPage(LogSliceResult data)
    {
        if (activityDetails is null) return;
        var logId = data.ExecutionId;
        RichWriter.Show(activityDetails, "log:" + logId + ":" + data.StartLine + ":" + data.EndLine + ":" + data.TotalBytes, writer =>
        {
            writer.Title("Output log")
                .Subtitle($"{logId}  ·  lines {data.StartLine}–{data.EndLine} of {data.TotalLines}")
                .Gap()
                .Code(data.Content);
            if (data.WasCapTruncated) writer.Note("The retained log reached its size limit.");
        });

        logNextLine = data.EndLine + 1;
        logHasMore = data.HasMore;
        UpdateJobActions();
    }

    internal async Task SmokeAutomaticActivityOutput(string executionId)
    {
        Navigate("Activity");
        await SmokeRefreshSnapshot();
        activityTabs!.Select(ActCalls);
        if(!callList!.SelectWhere(c=>LogIdFor(c)==executionId))
            throw new InvalidOperationException("Execution not present in Activity.");
        if(activityPreviewTask is not null)await activityPreviewTask;
        if(selectedLog!=executionId||!activityDetails!.Text.Contains("Output log"))
            throw new InvalidOperationException("Selecting a call did not load its output.");
        await SmokeRefreshSnapshot();
        if(LogIdFor(ActivitySelection())!=executionId||selectedLog!=executionId)
            throw new InvalidOperationException("Refresh lost the activity selection or log.");
    }

    private async Task NewSession()
    {
        if (!Dialogs.Confirm(this, "Start a fresh local session?", "Changes the default local session for subsequent desktop and owner calls. Named agent identities and existing jobs stay separate.", "Start session")) return;
        await RunAction(async () =>
        {
            var workspace = RequireWorkspace();
            var session = await Task.Run(() => Host.Database.CreateAndActivateSession(workspace));
            Notify("Started local session " + session.Id, Tone.Success);
        });
    }

    private async Task SteeringNote()
    {
        if (host is null) return;
        var sessionId = Host.Database.ActiveSessionId;
        var session = await Task.Run(() => Host.Database.GetSession(sessionId));
        if(session is null || !Same(session.Workspace,snapshot.Workspace))
        {
            SetStatus("The shared direct session belongs to another workspace. Steer the external chat directly or choose a named agent.",Tone.Warning);
            return;
        }
        var note = Dialogs.Ask(this, "Direct session instruction", "Stored for "+WorkspaceName(session.Workspace)+". The agent must explicitly read the supervisor note; this is not a live message. Leave empty to clear.", session.SteeringNote ?? "", 2000, true, allowEmpty: true);
        if (note is null) return;

        await RunAction(async () =>
        {
            if (Host.Database.ActiveSessionId != sessionId) throw new InvalidOperationException("The active session changed; reopen the note.");
            await Task.Run(() => Host.Database.SetSteeringNote(note, sessionId));
            Notify("Instruction saved. Delivery is not confirmed.", Tone.Success);
        });
    }

    // Settings
    private Label? setEndpoint, setPublic, setTunnel, setHome, setAppearance;
    private FlowLayoutPanel? setPolicy;
    private string setPolicySignature = "";
    private readonly Dictionary<string, Label> settingsValues = new();
    private readonly Dictionary<string, RamcaButton> themeButtons = new();
    private static readonly (string Id, string Name)[] ThemePresets = [("graphite", "Graphite Blue"), ("violet", "Deep Violet"), ("mono", "Slate Mono"), ("light", "Light")];

    private static TableLayoutPanel KeyValues(out Func<string, Label> add)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Theme.Panel,
            Margin = Padding.Empty,
            Padding = new Padding(0, 4, 0, 0)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        add = key =>
        {
            var row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            table.Controls.Add(Theme.Label(key, true, Theme.Small), 0, row);

            var value = Theme.Label("—", false, Theme.Body);
            value.AutoSize = false;
            value.AutoEllipsis = true;
            value.Dock = DockStyle.Fill;
            table.Controls.Add(value, 1, row);
            return value;
        };
        return table;
    }

    private Control CreateSettings()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Theme.Base,
            Padding = new Padding(0, 4, 0, 0)
        };

        Card Make(string title, string subtitle, string icon, int height)
        {
            var card = new Card(title, subtitle, icon) { Size = new Size(460, height) };
            flow.Controls.Add(card);
            return card;
        }

        var connection = Make("Connection", "How agents reach this RAMCA host", "connect", 236);
        var connectionRows = KeyValues(out var addConnection);
        setEndpoint = addConnection("Local listener");
        setPublic = addConnection("Public invitations");
        setTunnel = addConnection("Private tunnel");
        setHome = addConnection("Portable home");
        connection.Body.Controls.Add(connectionRows);
        connection.Actions.Controls.Add(Theme.Button("Connections…", OpenConnections, "connect", ButtonKind.Primary, "Invitations, local MCP, private tunnel and keys (Ctrl+Shift+K)"));

        var autonomy = Make("Host autonomy", "Owner ceiling for every agent and transport", "shield", 236);
        setPolicy = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
        autonomy.Body.Controls.Add(setPolicy);
        autonomy.Actions.Controls.Add(Theme.Button("Edit…", () => _ = EditAutonomy(), "settings", ButtonKind.Secondary, "Change what any agent may do on this host"));

        var look = Make("Appearance", "Saved now and applied on the next launch — active work is never restarted", "settings", 190);
        var swatches = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
        foreach (var (themeId, themeName) in ThemePresets)
        {
            var button = Theme.Button(themeName, () => _ = SaveTheme(themeId), "", ButtonKind.Secondary, "Use the " + themeName + " preset after the next launch");
            themeButtons[themeId] = button;
            swatches.Controls.Add(button);
        }

        setAppearance = Theme.Label("", true, Theme.Small);
        setAppearance.Dock = DockStyle.Top;
        setAppearance.AutoSize = false;
        setAppearance.Height = 40;
        look.Body.Controls.Add(setAppearance);
        look.Body.Controls.Add(swatches);

        var resources = Make("Listener & resources", "Limits are staged and applied on the next launch", "activity", 236);
        var resourceRows = KeyValues(out var addResource);
        settingsValues["port"] = addResource("Listener port");
        settingsValues["jobs"] = addResource("Concurrent jobs");
        settingsValues["reads"] = addResource("Parallel reads");
        settingsValues["retention"] = addResource("Log retention");
        settingsValues["pending"] = addResource("Pending changes");
        resources.Body.Controls.Add(resourceRows);
        resources.Actions.Controls.Add(Theme.Button("Edit…", () => _ = EditRestartSettings(), "settings", ButtonKind.Secondary, "Stage listener and resource limits for the next launch"));

        var agentTools = Make("AI tool efficiency", "Reduce repeated result data while keeping compatible clients working", "terminal", 190);
        setToolPreferences = Theme.Label("", true);
        setToolPreferences.Dock=DockStyle.Fill;setToolPreferences.AutoSize=false;
        agentTools.Body.Controls.Add(setToolPreferences);
        agentTools.Actions.Controls.Add(Theme.Button("Preferences…",()=>_=EditToolPreferences(),"settings",ButtonKind.Secondary));

        var tools = Make("Diagnostics & tools", "Checks and handy shortcuts", "terminal", 190);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
        foreach (var button in new Control[]
        {
            Theme.Button("Run diagnostics", ShowDiagnostics, "activity", ButtonKind.Secondary, "Detect development tools and check the connection"),
            Theme.Button("Copy tool catalog", CopyCatalog, "copy", ButtonKind.Ghost, "Copy the live list of tools (no credentials)"),
            Theme.Button("Copy config path", () => { Clipboard.SetText(paths.ConfigFile); Notify("Config path copied.", Tone.Success); }, "copy", ButtonKind.Ghost, paths.ConfigFile),
            Theme.Button("Open portable folder", OpenPortableFolder, "folder", ButtonKind.Ghost, "Open RAMCA's portable home in Explorer"),
            Theme.Button("Keyboard shortcuts", ShowShortcuts, "help", ButtonKind.Ghost, "Every shortcut in one place (F1)"),
        })
        {
            button.Margin = new Padding(0, 0, 6, 6);
            buttons.Controls.Add(button);
        }
        tools.Body.Controls.Add(buttons);

        void FitSettings()
        {
            int available = Math.Max(200, flow.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 18);
            int columns = available >= Theme.Dpi(880) ? 2 : 1;
            int width = Math.Min(Theme.Dpi(700), available / columns - 10);
            foreach (Control card in flow.Controls)
                if (card.Width != width) card.Width = width;
        }
        flow.SizeChanged += (_, _) => FitSettings();
        FitSettings();
        return Page("Settings", "Connections, permissions and preferences.", flow);
    }

    private void UpdateSettings()
    {
        if (setEndpoint is null || setPublic is null || setTunnel is null || setHome is null || setAppearance is null || setPolicy is null) return;
        var config = Host.Config;
        if(setToolPreferences is not null)setToolPreferences.Text=$"Results: {config.Integrations.McpResultMode} · catalog: {config.Integrations.McpToolProfile}\nCatalog changes require restart and client rediscovery. Compatibility mode is safest if unsure.";

        setEndpoint.Text = Host.BoundLocalUrl;

        var activeKeys = Host.Universal.ActiveSessionCount;
        if (activeKeys == 0) setPublic.Text = "None active";
        else setPublic.Text = Fmt.Plural(activeKeys, "active key");
        setPublic.ForeColor = activeKeys == 0 ? Theme.Text : Theme.InfoText;

        if (Host.Tunnel.IsRunning) setTunnel.Text = "Running";
        else if (LocalIdeBridge.Execution.ChatGptTunnelSetup.IsConfigured(paths)) setTunnel.Text = "Configured · stopped";
        else setTunnel.Text = "Not configured";
        setTunnel.ForeColor = Host.Tunnel.IsRunning ? Theme.SuccessText : Theme.Text;

        setHome.Text = paths.RootDir;
        settingsValues["port"].Text = config.Connection.Port == 0 ? "Automatic" : config.Connection.Port.ToString();
        settingsValues["jobs"].Text = config.Resources.MaxConcurrentJobs.ToString();
        settingsValues["reads"].Text = config.Resources.MaxParallelReadSteps.ToString();
        settingsValues["retention"].Text = $"{config.Retention.MaxLogAgeDays} days · max {config.Retention.MaxSingleLogBytes / 1048576.0:0.#} MiB per log";

        var pending = RestartPreferences.Load(paths) is not null;
        settingsValues["pending"].Text = pending ? "Staged — applies on next launch" : "None";
        settingsValues["pending"].ForeColor = pending ? Theme.WarningText : Theme.Text;

        var autonomy = config.Autonomy;
        var flags = new (string Label, bool On, string Tip)[]
        {
            ("File writes", autonomy.AllowFileWrites, "Create and change files"),
            ("Deletes", autonomy.AllowFileDeletes, "Delete files"),
            ("Commands", autonomy.AllowCommands, "Run approved developer executables"),
            ("Shell scripts", autonomy.AllowShellScripts, "Run PowerShell scripts"),
            ("Dependencies", autonomy.AllowDependencyInstall, "Install packages"),
            ("Git commits", autonomy.AllowGitCommits, "Create commits"),
            ("Git push", autonomy.GitPushPolicy == "allow", "Push to remotes"),
            ("Worktrees", autonomy.AllowGitWorktrees, "Ordinary Git worktrees"),
            ("Branch changes", autonomy.AllowGitBranchChanges, "Switch or create branches"),
            ("Portable temp", autonomy.RedirectChildTempToPortable, "Redirect child temp files into the portable home"),
        };

        var signature = string.Join(",", flags.Select(flag => flag.On));
        if (signature != setPolicySignature)
        {
            setPolicySignature = signature;
            foreach (Control control in setPolicy.Controls.Cast<Control>().ToArray())
            {
                control.Dispose();
            }
            setPolicy.Controls.Clear();
            foreach (var flag in flags)
            {
                var pill = new Pill(flag.Label, flag.On ? Tone.Success : Tone.Danger, true);
                Theme.Tip(pill, flag.Tip + (flag.On ? " — allowed" : " — blocked"));
                setPolicy.Controls.Add(pill);
            }
        }

        string ThemeName(string? id) => ThemePresets.FirstOrDefault(preset => preset.Id == id).Name ?? "Graphite Blue";
        var saved = string.IsNullOrEmpty(config.DesktopTheme) ? "graphite" : config.DesktopTheme;
        setAppearance.Text = $"Active: {ThemeName(Theme.Preset)}   ·   Saved for next launch: {ThemeName(saved)}";

        foreach (var (themeId, button) in themeButtons)
        {
            var selected = themeId == saved;
            if (button.Selected == selected) continue;
            button.Selected = selected;
            button.Invalidate();
        }
    }

    private async Task EditToolPreferences()
    {
        using var dialog=Dialogs.Window("AI tool preferences",new Size(600,390));
        var rows=Theme.Rows(56,26,38,26,38,-1,48);rows.Padding=new Padding(18);
        rows.Controls.Add(Theme.Label("AI tool efficiency",false,Theme.Heading),0,0);
        var modes=new[]{"auto","text","structured"};var profiles=new[]{"standard","compact"};
        var mode=Theme.Combo();mode.Items.AddRange(new object[]{"Compatible (automatic)","Text only (single result)","Structured only (single result)"});
        mode.SelectedIndex=Math.Max(0,Array.IndexOf(modes,Host.Config.Integrations.McpResultMode));mode.Dock=DockStyle.Fill;
        var profile=Theme.Combo();profile.Items.AddRange(new object[]{"Standard (all routine tools)","Compact (small catalog + discovery)"});
        profile.SelectedIndex=Math.Max(0,Array.IndexOf(profiles,Host.Config.Integrations.McpToolProfile));profile.Dock=DockStyle.Fill;
        rows.Controls.Add(Theme.Label("Result format",true),0,1);rows.Controls.Add(mode,0,2);
        rows.Controls.Add(Theme.Label("Tool catalog (next launch)",true),0,3);rows.Controls.Add(profile,0,4);
        var info=Theme.Reader();info.Text="Single-result modes reduce duplicate payloads. Use Compatible if a client cannot read the result. Compact may require more tool discovery calls; choose it only when it improves your workflow. Existing client catalogs may need refreshing.";rows.Controls.Add(Theme.Wrap(info),0,5);
        var actions=Theme.Flow();actions.FlowDirection=FlowDirection.RightToLeft;
        var save=Theme.Button("Save",()=>dialog.DialogResult=DialogResult.OK,"check",ButtonKind.Primary);
        var cancel=Theme.Button("Cancel",()=>dialog.DialogResult=DialogResult.Cancel);
        actions.Controls.Add(save);actions.Controls.Add(cancel);rows.Controls.Add(actions,0,6);dialog.Controls.Add(rows);dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{await Task.Run(()=>Host.Config.SaveSupervisorToolPreferences(paths,modes[mode.SelectedIndex],profiles[profile.SelectedIndex]));Notify("Saved. Result mode applies to new calls; catalog on next launch.",Tone.Success);});
    }

    private async Task SaveTheme(string id)
    {
        await RunAction(async () =>
        {
            await Task.Run(() => Host.Config.SaveSupervisorDesktopTheme(paths, id));
            Notify("Theme saved. It is applied the next time RAMCA starts.", Tone.Success);
        });
    }

    private void OpenPortableFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + paths.RootDir + "\"") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            SetStatus(error.Message, true);
        }
    }

    private async Task EditRestartSettings()
    {
        var pending = RestartPreferences.Load(paths);
        using var dialog = new RestartSettingsDialog(pending ?? RestartPreferences.From(Host.Config), pending is not null);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await RunAction(async () =>
        {
            await Task.Run(() =>
            {
                if (dialog.Discard) RestartPreferences.Clear(paths);
                else dialog.Result.Save(paths);
            });
            Notify(dialog.Discard ? "Pending settings discarded." : "Settings saved for the next launch. The running host is unchanged.", Tone.Success);
        });
    }

    private async Task EditAutonomy()
    {
        using var dialog = new AutonomyDialog(Host.Config.Autonomy);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await RunAction(async () =>
        {
            await Task.Run(() => Host.Config.SaveSupervisorAutonomy(paths, dialog.Result));
            Notify("Host policy saved. New calls use the updated ceiling; running calls may finish.", Tone.Success);
        });
    }

    private void CopyCatalog()
    {
        if (host is null) return;
        Clipboard.SetText(string.Join("\n", Host.Registry.All.Select(tool => tool.Name + " · " + tool.Description)));
        Notify("Live tool catalog copied (no credentials).", Tone.Success);
    }
}
