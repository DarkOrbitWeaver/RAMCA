using System.Diagnostics;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

internal sealed partial class MainWindow
{
    private const int ActAll=0,ActJobs=1,ActCalls=2,ActErrors=3,ActSessions=4,ActGit=5;
    private DataList<FeedItem>? allList;
    private DataList<JobRecord>? jobList;
    private DataList<ToolCallRecord>? callList,errorList;
    private DataList<SessionRecord>? sessionList;
    private DataList<GitCheckpointRecord>? checkpointList;
    private RichTextBox? activityDetails;
    private RamcaButton? readOutputButton,cancelJobButton,logMoreButton;
    private string? selectedLog;
    private ActivityTabs? activityTabs;
    private bool refreshingActivity;
    private int logNextLine=1;
    private bool logHasMore;

    private static string KindLabel(FeedKind k)=>k switch
    {
        FeedKind.Message=>"Message",FeedKind.Edit=>"Edit",FeedKind.Command=>"Call",FeedKind.Job=>"Job",
        FeedKind.Task=>"Task",FeedKind.Candidate=>"Candidate",FeedKind.Git=>"Git",_=>"Error"
    };
    private static Tone KindTone(FeedItem i)=>i.Kind switch
    {
        FeedKind.Error=>Tone.Danger,FeedKind.Message=>Tone.Info,FeedKind.Edit=>Tone.Accent,FeedKind.Task=>Tone.Warning,
        FeedKind.Candidate=>Tone.Warning,FeedKind.Git=>Tone.Info,_=>Tone.Neutral
    };

    private Control CreateActivity()
    {
        var all=new DataList<FeedItem>(i=>[Fmt.Time(i.At),KindLabel(i.Kind),i.Actor.Length>0?i.Actor:"—",i.Title+(i.Detail.Length>0?"  —  "+i.Detail:""),i.Badge??""],
            ("Time",62),("Type",104),("Agent",130),("What",380),("Result",100));
        allList=all;
        all.Style=(i,col)=>col switch
        {
            0=>new CellStyle(Tone:Tone.Muted),
            1=>new CellStyle(Tone:KindTone(i),Pill:true),
            2=>i.ActorId is not null&&i.Actor.Length>0?new CellStyle(Avatar:true,AvatarId:i.ActorId):new CellStyle(Tone:Tone.Muted),
            3=>new CellStyle(Icon:i.Icon,IconTone:i.Tone==Tone.Neutral?Tone.Muted:i.Tone,Tone:i.Tone==Tone.Danger?Tone.Danger:null),
            _=>new CellStyle(Tone:i.BadgeTone,Pill:true)
        };
        all.EmptyText="No activity yet";all.EmptyHint="Messages, edits, commands, jobs, tasks and checkpoints appear here as one timeline.";
        var jobs=new DataList<JobRecord>(j=>[j.ToolName,Fmt.JobStatus(j.Status).Label,AgentName(j.SessionId),Fmt.Ago(j.CreatedAtUtc)],("Job",180),("Status",120),("Agent",130),("Created",110));
        jobList=jobs;
        jobs.Style=(j,col)=>col switch
        {
            0=>new CellStyle(Icon:"clock",IconTone:Fmt.JobStatus(j.Status).Tone),
            1=>new CellStyle(Tone:Fmt.JobStatus(j.Status).Tone,Pill:true,Dot:true),
            2=>new CellStyle(Avatar:true,AvatarId:j.SessionId),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        jobs.EmptyText="No jobs yet";jobs.EmptyHint="Long-running builds, tests and commands started as jobs appear here.";
        var calls=new DataList<ToolCallRecord>(c=>[c.ToolName,c.Success?"OK":"Error",AgentName(c.SessionId),Fmt.Duration(c.DurationMs),Fmt.Ago(c.CreatedAtUtc)],
            ("Tool",180),("Result",90),("Agent",130),("Duration",90),("When",90));
        callList=calls;
        calls.Style=(c,col)=>col switch
        {
            0=>new CellStyle(Icon:CallIcon(c),IconTone:c.Success?Tone.Muted:Tone.Danger),
            1=>new CellStyle(Tone:c.Success?Tone.Success:Tone.Danger,Pill:true),
            2=>new CellStyle(Avatar:true,AvatarId:c.SessionId),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        calls.EmptyText="No tool calls yet";
        var errors=new DataList<ToolCallRecord>(c=>[c.ToolName,c.ErrorCode??"error",AgentName(c.SessionId),Fmt.Ago(c.CreatedAtUtc)],("Tool",170),("Error",170),("Agent",130),("When",90));
        errorList=errors;
        errors.Style=(c,col)=>col switch
        {
            0=>new CellStyle(Icon:"error",IconTone:Tone.Danger),
            1=>new CellStyle(Tone:Tone.Danger,Pill:true),
            2=>new CellStyle(Avatar:true,AvatarId:c.SessionId),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        errors.EmptyText="No errors";errors.EmptyHint="Failed tool calls appear here with their error code and summary.";
        var sessions=new DataList<SessionRecord>(s=>[AgentName(s.Id),Fmt.Humanize(s.Status),s.ToolCallCount.ToString(),s.ErrorCount.ToString(),Fmt.Ago(s.UpdatedAtUtc)],
            ("Session",180),("State",100),("Calls",70),("Errors",70),("Updated",100));
        sessionList=sessions;
        sessions.Style=(s,col)=>col switch
        {
            0=>new CellStyle(Avatar:true,AvatarId:s.Id),
            1=>new CellStyle(Tone:Tone.Info),
            3=>new CellStyle(Tone:s.ErrorCount>0?Tone.Danger:Tone.Muted),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        sessions.EmptyText="No sessions yet";
        var checkpoints=new DataList<GitCheckpointRecord>(c=>[c.Label,c.Branch,Fmt.Short(c.CommitSha),Fmt.Ago(c.CreatedAtUtc)],("Checkpoint",200),("Branch",120),("Commit",90),("When",100));
        checkpointList=checkpoints;
        checkpoints.Style=(c,col)=>col switch
        {
            0=>new CellStyle(Icon:"commit",IconTone:Tone.Info),
            1=>new CellStyle(Icon:"branch",IconTone:Tone.Muted),
            _=>new CellStyle(Tone:Tone.Muted)
        };
        checkpoints.EmptyText="No Git checkpoints yet";
        activityDetails=Theme.Reader();
        var tabs=new ActivityTabs();activityTabs=tabs;
        tabs.Add("All",all,"activity","One timeline of everything");
        tabs.Add("Jobs",jobs,"clock","Queued, running and finished jobs");
        tabs.Add("Calls",calls,"log","Every tool call with result and duration");
        tabs.Add("Errors",errors,"error","Failed tool calls");
        tabs.Add("Sessions",sessions,"user","Local and agent sessions");
        tabs.Add("Git",checkpoints,"commit","Git checkpoints");
        foreach(var view in new ListView[]{all,jobs,calls,errors,sessions,checkpoints})
            view.SelectedIndexChanged+=(_,_)=>{if(!refreshingActivity){selectedLog=null;logHasMore=false;ShowActivityDetail();}};
        foreach(var view in new ListView[]{all,jobs,calls,errors})view.ItemActivate+=(_,_)=>_=ReadJobLog();
        tabs.SelectedIndexChanged+=(_,_)=>{selectedLog=null;logHasMore=false;ShowActivityDetail();};
        readOutputButton=Theme.Button("Read output",()=>_=ReadJobLog(),"log",ButtonKind.Primary,"Load the execution log for the selected job or call (double-click a row)");
        logMoreButton=Theme.Button("Next page",()=>_=NextLog(),"chevron-down",ButtonKind.Secondary,"Load the next 150 log lines");
        cancelJobButton=Theme.Button("Cancel job",()=>_=CancelJob(),"stop",ButtonKind.Danger,"Request cancellation; the job reports its real terminal state");
        var more=MoreButton(
            new MenuEntry("New local session…","plus",()=>_=NewSession(),Tip:"Start a fresh default session for local calls"),
            new MenuEntry("Steering note…","send",()=>_=SteeringNote(),Tip:"Instructions attached to the current local session"));
        return Page("Activity","Everything that ran — jobs, tool calls, errors, sessions and Git checkpoints — with real results and logs.",
            SplitView(tabs,DetailPanel(Theme.Wrap(activityDetails),readOutputButton,logMoreButton,cancelJobButton,more),660));
    }
    private void UpdateActivity()
    {
        if(activityTabs is null)return;
        refreshingActivity=true;
        try
        {
            allList?.SetRows(BuildFeed(snapshot,true),i=>i.Key);
            jobList?.SetRows(snapshot.Jobs,j=>j.Id);
            callList?.SetRows(snapshot.Calls,c=>c.Id.ToString());
            errorList?.SetRows(snapshot.Calls.Where(c=>!c.Success).ToArray(),c=>c.Id.ToString());
            sessionList?.SetRows(snapshot.Sessions,s=>s.Id);
            checkpointList?.SetRows(snapshot.Checkpoints,c=>c.Id);
            foreach(var view in new ListView?[]{allList,jobList,callList,errorList,sessionList,checkpointList})view?.Invalidate();
        }
        finally{refreshingActivity=false;}
        activityTabs.SetBadge(ActJobs,snapshot.Jobs.Count(j=>j.Status is "running" or "queued"),Tone.Accent);
        activityTabs.SetBadge(ActErrors,snapshot.Calls.Count(c=>!c.Success),Tone.Danger);
        if(selectedLog is null)ShowActivityDetail();else UpdateJobActions();
    }
    private object? ActivitySelection()=>activityTabs?.SelectedIndex switch
    {
        ActAll=>allList?.Current?.Source,
        ActJobs=>jobList?.Current,
        ActCalls=>callList?.Current,
        ActErrors=>errorList?.Current,
        ActSessions=>sessionList?.Current,
        ActGit=>checkpointList?.Current,
        _=>null
    };
    private string? LogIdFor(object? item)=>item switch
    {
        JobRecord j=>j.LogExecId,
        ToolCallRecord c=>recentExecutionIds.TryGetValue(c.Id,out var id)?id:null,
        _=>null
    };
    private void ShowActivityDetail()
    {
        if(activityDetails is null)return;
        var item=ActivitySelection();
        UpdateJobActions();
        if(selectedLog is not null)return;
        var box=activityDetails;
        switch(item)
        {
            case JobRecord j:
            {
                var (label,tone)=Fmt.JobStatus(j.Status);
                RichWriter.Show(box,"job:"+j.Id+j.Status+j.CompletedAtUtc,x=>{
                    x.Title("Job · "+j.ToolName).Subtitle(label,Theme.ToneText(tone));
                    x.Section("Details").Field("Agent",AgentName(j.SessionId),AgentColors.For(j.SessionId)).Field("Created",Fmt.Stamp(j.CreatedAtUtc))
                        .Field("Started",j.StartedAtUtc is {} started?Fmt.Stamp(started):"—").Field("Completed",j.CompletedAtUtc is {} done?Fmt.Stamp(done):"—")
                        .Field("Workspace",j.Workspace).Field("Job ID",j.Id).Field("Log",j.LogExecId??"No log");
                    if(!string.IsNullOrWhiteSpace(j.ErrorMessage))x.Section("Error").Line(j.ErrorMessage,Theme.ErrorText);
                    x.Gap().Note(j.LogExecId is null?"This job has no execution log.":"Choose Read output (or double-click the row) to page through the log.");
                });
                break;
            }
            case ToolCallRecord c:
            {
                RichWriter.Show(box,"call:"+c.Id,x=>{
                    x.Title(c.ToolName).Subtitle(c.Success?"Succeeded in "+Fmt.Duration(c.DurationMs):"Failed · "+(c.ErrorCode??"error"),c.Success?Theme.SuccessText:Theme.ErrorText);
                    x.Section("Summary").Line(Host.Credentials.Redact(c.Summary),c.Success?null:Theme.ErrorText);
                    x.Section("Details").Field("Agent",AgentName(c.SessionId),AgentColors.For(c.SessionId)).Field("Category",Fmt.Humanize(c.Category))
                        .Field("When",Fmt.Stamp(c.CreatedAtUtc)).Field("Workspace",c.Workspace).Field("Session",c.SessionId);
                    x.Gap().Note(LogIdFor(c) is null?"Direct-call output logs are kept for recent calls in this RAMCA session only.":"Choose Read output to page through the log.");
                });
                break;
            }
            case SessionRecord s:
            {
                RichWriter.Show(box,"session:"+s.Id+s.ToolCallCount+s.Status,x=>{
                    x.Title(AgentName(s.Id)).Subtitle(Fmt.Humanize(s.Status));
                    x.Section("Details").Field("Calls",s.ToolCallCount.ToString()).Field("Errors",s.ErrorCount.ToString(),s.ErrorCount>0?Theme.ErrorText:null)
                        .Field("Created",Fmt.Stamp(s.CreatedAtUtc)).Field("Updated",Fmt.Stamp(s.UpdatedAtUtc)).Field("Workspace",s.Workspace).Field("Session ID",s.Id);
                    if(!string.IsNullOrWhiteSpace(s.SteeringNote))x.Section("Steering note").Line(s.SteeringNote);
                });
                break;
            }
            case GitCheckpointRecord g:
            {
                RichWriter.Show(box,"git:"+g.Id,x=>{
                    x.Title("Checkpoint · "+g.Label).Subtitle(g.Branch+" @ "+Fmt.Short(g.CommitSha),Theme.InfoText);
                    x.Section("Details").Field("Commit",g.CommitSha).Field("Branch",g.Branch).Field("When",Fmt.Stamp(g.CreatedAtUtc)).Field("By",AgentName(g.SessionId)).Field("Workspace",g.Workspace);
                });
                break;
            }
            case BoardEvent e:
            {
                var (label,tone,_)=Fmt.EventKind(e.Kind);
                RichWriter.Show(box,"ev:"+e.Sequence,x=>{
                    x.Title(AgentName(e.Author)+" → "+(e.Target is null?"everyone":AgentName(e.Target)),AgentColors.For(e.Author)).Subtitle(label+"  ·  "+Fmt.Stamp(e.CreatedAt),Theme.ToneText(tone));
                    x.Section("Message").Line(e.Body);
                    x.Gap().Note("Double-click on Home or open Chat to reply.");
                });
                break;
            }
            case EditJournalRecord ed:
            {
                var (verb,_,tone)=Fmt.EditOperation(ed.Operation);
                RichWriter.Show(box,"ed:"+ed.EditId+ed.Reverted,x=>{
                    x.Title(ed.RelativePath).Subtitle(AgentName(ed.SessionId)+" "+verb+" this file  ·  "+Fmt.Stamp(ed.CreatedAtUtc),Theme.ToneText(tone));
                    x.Section("Change").Field("Lines",$"+{ed.LinesAdded}  −{ed.LinesRemoved}").Field("State",ed.Reverted?"Reverted":"In effect").Field("Where",RelativeCandidate(ed.Workspace)).Field("Edit ID",ed.EditId);
                    x.Gap().Note("Open Changes to inspect the diff or undo it safely.");
                });
                break;
            }
            case BoardTask t:
            {
                var (label,tone)=Fmt.TaskStatus(t.Status);
                RichWriter.Show(box,"task:"+t.Id+t.Revision,x=>{
                    x.Title(t.Title).Subtitle(label+"  ·  revision "+t.Revision,Theme.ToneText(tone));
                    x.Section("Details").Line(string.IsNullOrWhiteSpace(t.Details)?"No details.":t.Details);
                    x.Section("Assignment").Field("Owner",t.OwnerId is null?"Unassigned":AgentName(t.OwnerId)).Field("Evidence",t.Evidence);
                });
                break;
            }
            case AgentCandidate cand:
            {
                var (label,tone)=Fmt.CandidateState(cand.State);
                RichWriter.Show(box,"cand:"+cand.Id+cand.State,x=>{
                    x.Title(cand.Title).Subtitle(cand.Username+"  ·  "+label,Theme.ToneText(tone));
                    x.Section("Commits").Field("Base",cand.BaseCommit).Field("Submitted",cand.SubmittedCommit??"Not submitted");
                    x.Section("Reported evidence").Line(cand.Evidence??"None");
                });
                break;
            }
            default:
                RichWriter.Show(box,"none",x=>x.Title("Nothing selected").Note("Select a row to see its details. Double-click a job or call to read its output."));
                break;
        }
    }
    private void UpdateJobActions()
    {
        var item=ActivitySelection();
        if(cancelJobButton is not null)cancelJobButton.BlockedReason=item is JobRecord {Status:"running" or "queued"}?null:"Select a running or queued job.";
        if(logMoreButton is not null)logMoreButton.BlockedReason=selectedLog is null?"Read an output first.":logHasMore?null:"End of the log reached.";
        if(readOutputButton is not null)readOutputButton.BlockedReason=LogIdFor(item) is not null?null:item is null?"Select a job or tool call.":
            "No execution log is available for this item. Direct-call logs are kept for recent calls in this RAMCA session.";
    }
    private Task<bool> CancelJob()=>RunAction(async()=>{
        if(ActivitySelection() is not JobRecord j)throw new InvalidOperationException("Select a job.");
        bool sent=await Task.Run(()=>Host.Jobs.CancelJob(j.Id));
        Notify(sent?"Cancellation requested. Waiting for the real terminal state.":"The job is no longer active.",sent?Tone.Warning:Tone.Muted);
    });
    private Task<bool> ReadJobLog()=>RunAction(async()=>{
        var id=LogIdFor(ActivitySelection())??throw new InvalidOperationException("No execution log is available for this selection. Direct-call log references are retained for recent calls in the current host lifetime.");
        selectedLog=id;logNextLine=1;await LoadLogPage();
    });
    private Task<bool> NextLog()=>RunAction(LoadLogPage);
    private async Task LoadLogPage()
    {
        var id=selectedLog??throw new InvalidOperationException("No selected log.");
        var data=await Task.Run(()=>Host.Logs.ReadRange(id,logNextLine,150));
        if(selectedLog!=id||activityDetails is null)return;
        RichWriter.Show(activityDetails,"log:"+id+":"+data.StartLine,x=>x.Title("Output log").Subtitle($"{id}  ·  lines {data.StartLine}–{data.EndLine} of {data.TotalLines}").Gap().Code(data.Content));
        logNextLine=data.EndLine+1;logHasMore=data.HasMore;UpdateJobActions();
    }
    private async Task NewSession()
    {
        if(!Dialogs.Confirm(this,"Start a fresh local session?","Changes the default local session for subsequent desktop and owner calls. Named agent identities and existing jobs stay separate.","Start session"))return;
        await RunAction(async()=>{
            var ws=RequireWorkspace();
            var s=await Task.Run(()=>Host.Database.CreateAndActivateSession(ws));
            Notify("Started local session "+s.Id,Tone.Success);
        });
    }
    private async Task SteeringNote()
    {
        if(host is null)return;
        var id=Host.Database.ActiveSessionId;
        var s=await Task.Run(()=>Host.Database.GetSession(id));
        var note=Dialogs.Ask(this,"Local session steering","Instructions for the current local engineering session (leave empty to clear)",s?.SteeringNote??"",2000,true,allowEmpty:true);
        if(note is null)return;
        await RunAction(async()=>{
            if(Host.Database.ActiveSessionId!=id)throw new InvalidOperationException("The active session changed; reopen the note.");
            await Task.Run(()=>Host.Database.SetSteeringNote(note,id));
            Notify("Steering note saved.",Tone.Success);
        });
    }

    // ───────────── Settings ─────────────
    private Label? setEndpoint,setPublic,setTunnel,setHome,setAppearance;
    private FlowLayoutPanel? setPolicy;
    private string setPolicySignature="";
    private readonly Dictionary<string,Label> settingsValues=new();
    private readonly Dictionary<string,RamcaButton> themeButtons=new();
    private static readonly (string Id,string Name)[] ThemePresets=[("graphite","Graphite Blue"),("violet","Deep Violet"),("mono","Slate Mono"),("light","Light")];
    private static TableLayoutPanel KeyValues(out Func<string,Label> add)
    {
        var t=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,BackColor=Theme.Panel,Margin=Padding.Empty,Padding=new Padding(0,4,0,0)};
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        add=key=>{
            var row=t.RowCount;t.RowCount=row+1;t.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            t.Controls.Add(Theme.Label(key,true,Theme.Small),0,row);
            var value=Theme.Label("—",false,Theme.Body);value.AutoSize=false;value.AutoEllipsis=true;value.Dock=DockStyle.Fill;
            t.Controls.Add(value,1,row);return value;
        };
        return t;
    }
    private Control CreateSettings()
    {
        var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.LeftToRight,WrapContents=true,BackColor=Theme.Base,Padding=new Padding(0,4,0,0)};
        Card Make(string title,string subtitle,string icon,int height){var c=new Card(title,subtitle,icon){Size=new Size(460,height)};flow.Controls.Add(c);return c;}

        var connection=Make("Connection","How agents reach this RAMCA host","connect",236);
        var connectionRows=KeyValues(out var addConnection);
        setEndpoint=addConnection("Local listener");setPublic=addConnection("Public invitations");setTunnel=addConnection("Private tunnel");setHome=addConnection("Portable home");
        connection.Body.Controls.Add(connectionRows);
        connection.Actions.Controls.Add(Theme.Button("Connections…",OpenConnections,"connect",ButtonKind.Primary,"Invitations, local MCP, private tunnel and keys (Ctrl+Shift+K)"));

        var autonomy=Make("Host autonomy","Owner ceiling for every agent and transport","shield",236);
        setPolicy=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true,BackColor=Theme.Panel,Padding=new Padding(0,6,0,0)};
        autonomy.Body.Controls.Add(setPolicy);
        autonomy.Actions.Controls.Add(Theme.Button("Edit…",()=>_=EditAutonomy(),"settings",ButtonKind.Secondary,"Change what any agent may do on this host"));

        var look=Make("Appearance","Saved now and applied on the next launch — active work is never restarted","settings",190);
        var swatches=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46,WrapContents=false,BackColor=Theme.Panel,Padding=new Padding(0,6,0,0)};
        foreach(var (id,name) in ThemePresets)
        {
            var themeId=id;var b=Theme.Button(name,()=>_=SaveTheme(themeId),"",ButtonKind.Secondary,"Use the "+name+" preset after the next launch");
            themeButtons[id]=b;swatches.Controls.Add(b);
        }
        setAppearance=Theme.Label("",true,Theme.Small);setAppearance.Dock=DockStyle.Top;setAppearance.AutoSize=false;setAppearance.Height=40;
        look.Body.Controls.Add(setAppearance);look.Body.Controls.Add(swatches);

        var resources=Make("Listener & resources","Limits are staged and applied on the next launch","activity",236);
        var resourceRows=KeyValues(out var addResource);
        settingsValues["port"]=addResource("Listener port");settingsValues["jobs"]=addResource("Concurrent jobs");
        settingsValues["reads"]=addResource("Parallel reads");settingsValues["retention"]=addResource("Log retention");settingsValues["pending"]=addResource("Pending changes");
        resources.Body.Controls.Add(resourceRows);
        resources.Actions.Controls.Add(Theme.Button("Edit…",()=>_=EditRestartSettings(),"settings",ButtonKind.Secondary,"Stage listener and resource limits for the next launch"));

        var tools=Make("Diagnostics & tools","Checks and handy shortcuts","terminal",190);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true,BackColor=Theme.Panel,Padding=new Padding(0,6,0,0)};
        foreach(var b in new Control[]
        {
            Theme.Button("Run diagnostics",ShowDiagnostics,"activity",ButtonKind.Secondary,"Detect development tools and check the connection"),
            Theme.Button("Copy tool catalog",CopyCatalog,"copy",ButtonKind.Ghost,"Copy the live list of tools (no credentials)"),
            Theme.Button("Copy config path",()=>{Clipboard.SetText(paths.ConfigFile);Notify("Config path copied.",Tone.Success);},"copy",ButtonKind.Ghost,paths.ConfigFile),
            Theme.Button("Open portable folder",OpenPortableFolder,"folder",ButtonKind.Ghost,"Open RAMCA's portable home in Explorer"),
            Theme.Button("Keyboard shortcuts",ShowShortcuts,"help",ButtonKind.Ghost,"Every shortcut in one place (F1)"),
        }){b.Margin=new Padding(0,0,6,6);buttons.Controls.Add(b);}
        tools.Body.Controls.Add(buttons);

        return Page("Settings","Owner configuration and real capabilities. No hidden account, telemetry or background service.",flow);
    }
    private void UpdateSettings()
    {
        if(setEndpoint is null||setPublic is null||setTunnel is null||setHome is null||setAppearance is null||setPolicy is null)return;
        var c=Host.Config;
        setEndpoint.Text=Host.BoundLocalUrl;
        var keys=Host.Universal.ActiveSessionCount;
        setPublic.Text=keys==0?"None active":Fmt.Plural(keys,"active key");setPublic.ForeColor=keys==0?Theme.Text:Theme.InfoText;
        setTunnel.Text=Host.Tunnel.IsRunning?"Running":LocalIdeBridge.Execution.ChatGptTunnelSetup.IsConfigured(paths)?"Configured · stopped":"Not configured";
        setTunnel.ForeColor=Host.Tunnel.IsRunning?Theme.SuccessText:Theme.Text;
        setHome.Text=paths.RootDir;
        settingsValues["port"].Text=c.Connection.Port==0?"Automatic":c.Connection.Port.ToString();
        settingsValues["jobs"].Text=c.Resources.MaxConcurrentJobs.ToString();
        settingsValues["reads"].Text=c.Resources.MaxParallelReadSteps.ToString();
        settingsValues["retention"].Text=$"{c.Retention.MaxLogAgeDays} days · max {c.Retention.MaxSingleLogBytes/1048576.0:0.#} MiB per log";
        var pending=RestartPreferences.Load(paths) is not null;
        settingsValues["pending"].Text=pending?"Staged — applies on next launch":"None";settingsValues["pending"].ForeColor=pending?Theme.WarningText:Theme.Text;
        var a=c.Autonomy;
        var flags=new (string Label,bool On,string Tip)[]
        {
            ("File writes",a.AllowFileWrites,"Create and change files"),("Deletes",a.AllowFileDeletes,"Delete files"),
            ("Commands",a.AllowCommands,"Run approved developer executables"),("Shell scripts",a.AllowShellScripts,"Run PowerShell scripts"),
            ("Dependencies",a.AllowDependencyInstall,"Install packages"),("Git commits",a.AllowGitCommits,"Create commits"),
            ("Git push",a.GitPushPolicy=="allow","Push to remotes"),("Worktrees",a.AllowGitWorktrees,"Ordinary Git worktrees"),
            ("Branch changes",a.AllowGitBranchChanges,"Switch or create branches"),("Portable temp",a.RedirectChildTempToPortable,"Redirect child temp files into the portable home"),
        };
        var sig=string.Join(",",flags.Select(f=>f.On));
        if(sig!=setPolicySignature)
        {
            setPolicySignature=sig;
            foreach(Control x in setPolicy.Controls.Cast<Control>().ToArray())x.Dispose();
            setPolicy.Controls.Clear();
            foreach(var f in flags){var p=new Pill(f.Label,f.On?Tone.Success:Tone.Danger,true);Theme.Tip(p,f.Tip+(f.On?" — allowed":" — blocked"));setPolicy.Controls.Add(p);}
        }
        string Name(string? id)=>ThemePresets.FirstOrDefault(t=>t.Id==id).Name??"Graphite Blue";
        var saved=string.IsNullOrEmpty(c.DesktopTheme)?"graphite":c.DesktopTheme;
        setAppearance.Text=$"Active: {Name(Theme.Preset)}   ·   Saved for next launch: {Name(saved)}";
        foreach(var (id,b) in themeButtons){var selected=id==saved;if(b.Selected!=selected){b.Selected=selected;b.Invalidate();}}
    }
    private async Task SaveTheme(string id)
    {
        await RunAction(async()=>{
            await Task.Run(()=>Host.Config.SaveSupervisorDesktopTheme(paths,id));
            Notify("Theme saved. It is applied the next time RAMCA starts.",Tone.Success);
        });
    }
    private void OpenPortableFolder()
    {
        try{Process.Start(new ProcessStartInfo("explorer.exe","\""+paths.RootDir+"\""){UseShellExecute=true});}
        catch(Exception ex){SetStatus(ex.Message,true);}
    }
    private async Task EditRestartSettings()
    {
        var pending=RestartPreferences.Load(paths);
        using var dlg=new RestartSettingsDialog(pending??RestartPreferences.From(Host.Config),pending is not null);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            await Task.Run(()=>{if(dlg.Discard)RestartPreferences.Clear(paths);else dlg.Result.Save(paths);});
            Notify(dlg.Discard?"Pending settings discarded.":"Settings saved for the next launch. The running host is unchanged.",Tone.Success);
        });
    }
    private async Task EditAutonomy()
    {
        using var dlg=new AutonomyDialog(Host.Config.Autonomy);
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        await RunAction(async()=>{
            await Task.Run(()=>Host.Config.SaveSupervisorAutonomy(paths,dlg.Result));
            Notify("Host policy saved. New calls use the updated ceiling; running calls may finish.",Tone.Success);
        });
    }
    private void CopyCatalog()
    {
        if(host is null)return;
        Clipboard.SetText(string.Join("\n",Host.Registry.All.Select(t=>t.Name+" · "+t.Description)));
        Notify("Live tool catalog copied (no credentials).",Tone.Success);
    }
}
