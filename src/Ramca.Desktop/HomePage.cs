using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

// Home = mission control. One calm page that answers: what is happening, who is
// working on what, and what needs me — with every item one click from its detail.
internal sealed partial class MainWindow
{
    private TableLayoutPanel? homeRoot;
    private KpiStrip? homeKpis;
    private FeedList? homeFeed;
    private StackPanel? homeAgents;
    private Panel? homeAttention;
    private Label? homeSubtitle,homeAgentsEmpty;
    private ComboBox? homeRecipient;
    private TextBox? homeComposer;
    private RamcaButton? homeSend;
    private string feedFilter="All",attentionSignature="",recipientSignature="";
    private readonly Dictionary<string,RamcaButton> feedChips=new();
    private readonly Dictionary<string,AgentCard> agentCards=new();
    private readonly HashSet<string> expandedAgents=new();
    private static readonly (string Key,string Icon,string Tip)[] FeedFilters=
    [
        ("All","activity","Everything, newest first"),
        ("Messages","chat","Board messages, decisions, blockers and review requests"),
        ("Edits","file-edit","Journaled file edits with +/− line counts"),
        ("Commands","terminal","Shell commands, builds, tests, Git and jobs"),
        ("Tasks","board","Task and candidate updates"),
        ("Errors","error","Failures, blockers and blocked tasks"),
    ];

    private Control CreateHome()
    {
        var root=Theme.Rows(64,Theme.Dpi(108),0,-1);homeRoot=root;
        var head=Theme.Cols(-1,Theme.Auto);
        var titles=Theme.Flow(true);titles.Controls.Add(Theme.Label("Home",false,Theme.Heading));
        homeSubtitle=Theme.Label("Starting RAMCA…",true,Theme.Small);homeSubtitle.Margin=new Padding(1,0,8,4);titles.Controls.Add(homeSubtitle);
        head.Controls.Add(titles,0,0);
        var actions=Theme.Flow();actions.Margin=new Padding(0,14,0,0);
        actions.Controls.Add(Theme.Button("New task",NewTask,"plus",ButtonKind.Secondary,"Create a task on the board (Ctrl+N)"));
        actions.Controls.Add(Theme.Button("Console",()=>{Navigate("Console");consoleInput?.Focus();},"terminal",ButtonKind.Secondary,"Run a shell command in this workspace (Ctrl+`)"));
        actions.Controls.Add(InviteButton("Invite agent"));
        head.Controls.Add(actions,1,0);
        root.Controls.Add(head,0,0);

        homeKpis=new KpiStrip();
        homeKpis.Activated+=k=>{
            if(k.Key=="errors"){Navigate("Activity");activityTabs?.Select(ActErrors);}
            else if(k.Page.Length>0)Navigate(k.Page);
        };
        root.Controls.Add(homeKpis,0,1);
        homeAttention=new BufferedPanel{Dock=DockStyle.Fill,BackColor=Theme.Base,Margin=Padding.Empty};
        root.Controls.Add(homeAttention,0,2);

        var main=Theme.Cols(-1,Theme.Dpi(350));main.Margin=new Padding(0,6,0,0);
        var feedCard=new Card("Live activity","Messages, edits, commands, tasks and errors in one place — newest first","activity"){Dock=DockStyle.Fill,Margin=new Padding(0,0,12,0)};
        var feedRows=Theme.Rows(42,-1,50);feedRows.BackColor=Theme.Panel;
        var chips=Theme.Flow();
        foreach(var (key,icon,tip) in FeedFilters)
        {
            var k=key;var chip=Theme.Button(k,()=>SetFeedFilter(k),icon,ButtonKind.Ghost,tip);
            feedChips[k]=chip;chips.Controls.Add(chip);
        }
        var chipHost=Theme.Surface();chipHost.AutoScroll=true;chips.Dock=DockStyle.Top;chipHost.Controls.Add(chips);
        feedRows.Controls.Add(chipHost,0,0);
        homeFeed=new FeedList{EmptyText="Nothing has happened yet",EmptyHint="Invite an agent or run a command. Every message, edit, command, task and error shows up here."};
        homeFeed.Activated+=OpenFeedItem;
        feedRows.Controls.Add(homeFeed,0,1);
        var composer=Theme.Cols(Theme.Dpi(180),-1,Theme.Auto);composer.Padding=new Padding(0,10,0,0);composer.BackColor=Theme.Panel;
        homeRecipient=Theme.Combo();homeRecipient.Dock=DockStyle.Fill;homeRecipient.Margin=new Padding(0,3,8,0);
        Theme.Tip(homeRecipient,"Who receives the message: everyone in the room, or one agent privately.");
        homeRecipient.Items.Add(new Recipient(null,"Everyone"));homeRecipient.SelectedIndex=0;
        homeComposer=Theme.Input(false,"Message everyone in the room…   Enter to send");homeComposer.Dock=DockStyle.Fill;homeComposer.MaxLength=4000;homeComposer.Margin=new Padding(0,4,8,0);
        homeSend=Theme.Button("Send",()=>_=SendHomeMessage(),"send",ButtonKind.Primary,"Send (Enter)");
        homeComposer.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;_=SendHomeMessage();}};
        homeComposer.TextChanged+=(_,_)=>UpdateHomeSend();
        homeRecipient.SelectedIndexChanged+=(_,_)=>{
            if(homeComposer is null)return;
            var r=homeRecipient.SelectedItem as Recipient;
            homeComposer.PlaceholderText=r?.Id is null?"Message everyone in the room…   Enter to send":"Private message to "+AgentName(r.Id)+"…   Enter to send";
        };
        composer.Controls.Add(homeRecipient,0,0);composer.Controls.Add(homeComposer,1,0);composer.Controls.Add(homeSend,2,0);
        feedRows.Controls.Add(composer,0,2);
        feedCard.Body.Controls.Add(feedRows);
        main.Controls.Add(feedCard,0,0);

        var agentsCard=new Card("Agents","Live presence and current work — click a card to expand","team"){Dock=DockStyle.Fill,Margin=Padding.Empty};
        agentsCard.Actions.Controls.Add(Theme.IconButton("invite",()=>_=QuickShare(true),"Copy a team invitation (Ctrl+I)"));
        homeAgents=new StackPanel();
        homeAgentsEmpty=Theme.Label("No agents yet.\n\nCopy a team invitation and paste it into an AI chat. The first agent to join becomes Director and can plan work for the others.",true,Theme.Small);
        homeAgentsEmpty.AutoSize=false;homeAgentsEmpty.Height=Theme.Dpi(120);homeAgentsEmpty.Margin=new Padding(2,6,2,0);
        homeAgents.Controls.Add(homeAgentsEmpty);
        agentsCard.Body.Controls.Add(homeAgents);
        main.Controls.Add(agentsCard,1,0);
        root.Controls.Add(main,0,3);
        SetFeedFilter("All");
        return root;
    }

    private static bool FeedMatch(string filter,FeedItem i)=>filter switch
    {
        "Messages"=>i.Kind==FeedKind.Message,
        "Edits"=>i.Kind==FeedKind.Edit,
        "Commands"=>i.Kind is FeedKind.Command or FeedKind.Job or FeedKind.Git,
        "Tasks"=>i.Kind is FeedKind.Task or FeedKind.Candidate,
        "Errors"=>i.Tone==Tone.Danger,
        _=>true
    };
    private void SetFeedFilter(string key)
    {
        feedFilter=key;
        foreach(var (k,b) in feedChips){b.Selected=k==key;b.Invalidate();}
        if(host is not null)UpdateHome();
    }
    private static void SetChipBadge(RamcaButton b,string? text,Tone tone)
    {
        if(b.Badge==text&&b.BadgeTone==tone)return;
        b.Badge=text;b.BadgeTone=tone;b.AutoSize=false;b.Size=b.GetPreferredSize(Size.Empty);b.Invalidate();
    }

    private void UpdateHome()
    {
        if(homeFeed is null||homeKpis is null||homeSubtitle is null)return;
        var s=snapshot;
        homeSubtitle.Text=s.Workspace is null?"No workspace selected — add or choose a trusted project to begin."
            :$"{WorkspaceName(s.Workspace)}   ·   room {s.Room?.Name??"—"}   ·   {Fmt.Plural(s.Agents.Length,"agent")}   ·   listener {Host.BoundLocalUrl}";
        var active=s.Agents.Count(a=>Fmt.Presence(a.LastSeenAt).Tone==Tone.Success);
        int open=s.Tasks.Count(t=>t.Status=="open"),progress=s.Tasks.Count(t=>t.Status=="in_progress"),blocked=s.Tasks.Count(t=>t.Status=="blocked");
        var since=DateTimeOffset.UtcNow.AddHours(-24);
        var edits=s.Edits.Where(e=>e.CreatedAtUtc>=since&&!e.Reverted).ToArray();
        int running=s.Jobs.Count(j=>j.Status is "running" or "queued"),errors=RecentErrors(s),review=s.Candidates.Count(c=>c.State=="submitted");
        homeKpis.SetTiles(
        [
            new("agents","team","Agents",$"{active}/{s.Agents.Length}",s.Agents.Length==0?"Invite one to start":active>0?"active now":"none active right now",active>0?Tone.Success:Tone.Neutral,"Team","Registered agents. Active = seen in the last 3 minutes."),
            new("tasks","board","Tasks",(open+progress+blocked).ToString(),blocked>0?$"{blocked} blocked · {progress} in progress":$"{progress} in progress · {open} open",blocked>0?Tone.Danger:Tone.Accent,"Tasks","Open, in-progress and blocked tasks in this room"),
            new("changes","diff","Changes · 24h",edits.Length.ToString(),$"+{edits.Sum(e=>e.LinesAdded)}  −{edits.Sum(e=>e.LinesRemoved)} lines",Tone.Info,"Changes","Journaled edits in the last 24 hours"),
            new("jobs","play","Running",running.ToString(),running>0?"jobs in progress":"nothing running",running>0?Tone.Accent:Tone.Neutral,"Activity","Queued and running jobs"),
            new("errors","error","Errors · 24h",errors.ToString(),errors>0?"needs a look":"all clear",errors>0?Tone.Danger:Tone.Success,"Activity","Failed tool calls and jobs in the last 24 hours"),
            new("review","branch","To review",review.ToString(),review>0?"candidates waiting for you":"nothing waiting",review>0?Tone.Warning:Tone.Neutral,"Candidates","Candidates submitted for review and integration"),
        ]);
        UpdateAttention(s);
        var all=BuildFeed(s,false);
        var errorCount=all.Count(i=>i.Tone==Tone.Danger);
        if(feedChips.TryGetValue("Errors",out var errorChip))SetChipBadge(errorChip,errorCount>0?errorCount.ToString():null,Tone.Danger);
        homeFeed.SetItems(all.Where(i=>FeedMatch(feedFilter,i)).Take(250).ToList());
        homeFeed.EmptyText=feedFilter=="All"?"Nothing has happened yet":"Nothing in "+feedFilter.ToLowerInvariant()+" yet";
        UpdateAgentCards(s,all);
        UpdateHomeRecipients(s);
        UpdateHomeSend();
    }

    private List<(string Key,string Icon,Tone Tone,string Text,string Action,Action Run)> AttentionItems(Snapshot s)
    {
        var list=new List<(string,string,Tone,string,string,Action)>();
        if(s.Workspace is null){list.Add(("ws","folder",Tone.Accent,"No workspace selected. Add or choose a trusted project folder to begin.","Open Workspaces",()=>Navigate("Workspaces")));return list;}
        if(Host.Registry.IsPaused)list.Add(("paused","pause",Tone.Warning,"Writes are paused. Agents cannot change files or run mutating commands until you resume.","Resume writes",TogglePause));
        var submitted=s.Candidates.Where(c=>c.State=="submitted").ToArray();
        if(submitted.Length>0)
            list.Add(("cand"+submitted.Length,"branch",Tone.Warning,$"{Fmt.Plural(submitted.Length,"candidate")} awaiting your review"+(submitted.Length==1?": "+submitted[0].Title:""),"Review",
                ()=>{Navigate("Candidates");candidateList?.SelectWhere(c=>c.State=="submitted");}));
        foreach(var t in s.Tasks.Where(t=>t.Status=="blocked").Take(2))
        {
            var id=t.Id;
            list.Add(("blocked:"+t.Id+t.Revision,"warning",Tone.Danger,"Task blocked: "+t.Title+(t.OwnerId is {} o?"  ("+AgentName(o)+")":""),"Open task",()=>{Navigate("Tasks");SelectTask(id);}));
        }
        var hour=DateTimeOffset.UtcNow.AddHours(-1);
        var failed=s.Jobs.Where(j=>Fmt.JobStatus(j.Status).Tone==Tone.Danger&&(j.CompletedAtUtc??j.CreatedAtUtc)>=hour).ToArray();
        if(failed.Length>0)
        {
            var first=failed[0].Id;
            list.Add(("jobs"+failed.Length,"error",Tone.Danger,$"{Fmt.Plural(failed.Length,"job")} failed in the last hour (latest: {failed[0].ToolName})","Inspect",
                ()=>{Navigate("Activity");activityTabs?.Select(ActJobs);jobList?.SelectWhere(j=>j.Id==first);}));
        }
        if(s.Agents.Length==0)
            list.Add(("invite","invite",Tone.Accent,"No agents on this board yet. Copy a team invitation into an AI chat — the first to join becomes Director.","Copy invitation",()=>_=QuickShare(true)));
        return list;
    }
    private void UpdateAttention(Snapshot s)
    {
        if(homeAttention is null||homeRoot is null)return;
        var items=AttentionItems(s).Take(4).ToList();
        var sig=string.Join("|",items.Select(i=>i.Key+i.Text));
        if(sig==attentionSignature)return;attentionSignature=sig;
        foreach(Control c in homeAttention.Controls.Cast<Control>().ToArray())c.Dispose();
        homeAttention.Controls.Clear();
        int rowHeight=Theme.Dpi(42),gap=6;
        for(int i=items.Count-1;i>=0;i--)
        {
            var it=items[i];
            homeAttention.Controls.Add(AttentionRow(it.Icon,it.Tone,it.Text,it.Action,it.Run,rowHeight));
            homeAttention.Controls.Add(new Panel{Dock=DockStyle.Top,Height=gap,BackColor=Theme.Base});
        }
        homeRoot.RowStyles[2].Height=items.Count==0?0:items.Count*(rowHeight+gap)+4;
    }
    private static Control AttentionRow(string icon,Tone tone,string text,string action,Action run,int height)
    {
        var color=Theme.ToneSurface(tone,Theme.Base);
        var row=new BufferedPanel{Dock=DockStyle.Top,Height=height,BackColor=color,Padding=new Padding(14,5,6,5)};
        row.Paint+=(_,e)=>{using var b=new SolidBrush(Theme.ToneText(tone));e.Graphics.FillRectangle(b,0,0,3,row.Height);};
        var layout=Theme.Cols(Theme.Auto,-1,Theme.Auto);layout.BackColor=color;
        var glyph=new IconView(icon,tone,20){Soft=false,Margin=new Padding(0,6,10,0)};
        var label=Theme.Label(text,false,Theme.Body);label.AutoSize=false;label.Dock=DockStyle.Fill;label.TextAlign=ContentAlignment.MiddleLeft;label.AutoEllipsis=true;label.Margin=Padding.Empty;
        var button=Theme.Button(action,run,"",ButtonKind.Secondary,action);
        layout.Controls.Add(glyph,0,0);layout.Controls.Add(label,1,0);layout.Controls.Add(button,2,0);
        row.Controls.Add(layout);
        return row;
    }

    private static string CallIcon(ToolCallRecord c)=>c.ToolName=="run_command"?"terminal":c.Category switch
    {
        "build" or "test"=>"play","git"=>"branch","execution"=>"terminal","editing"=>"file-edit","code_intel"=>"search","board"=>"chat",_=>"activity"
    };
    /// <summary>Unified timeline. Home hides routine read calls; Activity › All shows everything.</summary>
    private List<FeedItem> BuildFeed(Snapshot s,bool everything)
    {
        var items=new List<FeedItem>(512);
        foreach(var e in s.Events)
        {
            var (label,tone,icon)=Fmt.EventKind(e.Kind);
            var target=e.Target is null?"everyone":AgentName(e.Target);
            var title=(e.Kind=="message"?"":label.ToLowerInvariant()+" ")+"→ "+target;
            items.Add(new("ev:"+e.Sequence,e.CreatedAt,FeedKind.Message,e.Author,AgentName(e.Author),icon,tone,title,Fmt.OneLine(e.Body),
                e.Target is not null?"Private":e.Kind!="message"?label:null,e.Target is not null?Tone.Muted:tone,Source:e));
        }
        foreach(var ed in s.Edits)
        {
            var (verb,icon,tone)=Fmt.EditOperation(ed.Operation);
            var shared=Same(ed.Workspace,s.Workspace);
            items.Add(new("ed:"+ed.EditId,ed.CreatedAtUtc,FeedKind.Edit,ed.SessionId,AgentName(ed.SessionId),icon,ed.Reverted?Tone.Muted:tone,
                verb+" "+Path.GetFileName(ed.RelativePath),ed.RelativePath+(shared?"":"  ·  in candidate "+RelativeCandidate(ed.Workspace)),
                ed.Reverted?"Reverted":null,Tone.Muted,ed.Reverted?-1:ed.LinesAdded,ed.Reverted?-1:ed.LinesRemoved,ed));
        }
        foreach(var c in s.Calls)
        {
            bool command=c.Category is "execution" or "build" or "test" or "git";
            if(c.Success&&!everything&&!command)continue;
            if(c.Success&&c.Category=="editing")continue;
            if(c.Success)
                items.Add(new("call:"+c.Id,c.CreatedAtUtc,FeedKind.Command,c.SessionId,AgentName(c.SessionId),CallIcon(c),command?Tone.Accent:Tone.Muted,
                    (command?"ran ":"used ")+c.ToolName,Fmt.OneLine(c.Summary),Fmt.Duration(c.DurationMs),Tone.Muted,Source:c));
            else
                items.Add(new("call:"+c.Id,c.CreatedAtUtc,FeedKind.Error,c.SessionId,AgentName(c.SessionId),"error",Tone.Danger,
                    c.ToolName+" failed",Fmt.OneLine((c.ErrorCode??"error")+" · "+c.Summary),"Error",Tone.Danger,Source:c));
        }
        foreach(var j in s.Jobs)
        {
            var (label,tone)=Fmt.JobStatus(j.Status);
            var at=j.CompletedAtUtc??j.StartedAtUtc??j.CreatedAtUtc;
            items.Add(new("job:"+j.Id+":"+j.Status,at,tone==Tone.Danger?FeedKind.Error:FeedKind.Job,j.SessionId,AgentName(j.SessionId),
                tone==Tone.Danger?"error":j.Status=="running"?"play":"clock",tone,"job "+j.ToolName,
                Fmt.OneLine(j.ErrorMessage??(j.Status is "running" or "queued"?"In progress":"Finished")),label,tone,Source:j));
        }
        foreach(var t in s.Tasks)
        {
            var (label,tone)=Fmt.TaskStatus(t.Status);
            items.Add(new("task:"+t.Id+":"+t.Revision,t.UpdatedAt,FeedKind.Task,t.OwnerId,t.OwnerId is null?"":AgentName(t.OwnerId),"board",tone,
                (t.OwnerId is null?"Task: ":"task: ")+t.Title,Fmt.OneLine(t.Evidence??t.Details),label,tone,Source:t));
        }
        foreach(var c in s.Candidates)
        {
            var (label,tone)=Fmt.CandidateState(c.State);
            items.Add(new("cand:"+c.Id+":"+c.State,c.UpdatedUtc,FeedKind.Candidate,c.AgentId,c.Username,"branch",tone,"candidate: "+c.Title,
                c.SubmittedCommit is null?"Private worktree":"Commit "+Fmt.Short(c.SubmittedCommit),label,tone,Source:c));
        }
        foreach(var g in s.Checkpoints)
            items.Add(new("git:"+g.Id,g.CreatedAtUtc,FeedKind.Git,null,"","commit",Tone.Info,"Checkpoint · "+g.Label,g.Branch+" @ "+Fmt.Short(g.CommitSha),Source:g));
        return items.OrderByDescending(i=>i.At).Take(everything?400:300).ToList();
    }
    /// <summary>Deep link: opens the page that owns the item and selects it.</summary>
    private void OpenFeedItem(FeedItem item)
    {
        switch(item.Source)
        {
            case BoardEvent ev:
            {
                Navigate("Chat");
                var peer=ev.Target is null?null:ev.Author=="owner"?ev.Target:ev.Author;
                if(peer is null)primaryChat.SelectEveryone();else primaryChat.SelectAgent(peer);
                break;
            }
            case EditJournalRecord ed:
                Navigate("Changes");
                if(editFilter is not null)editFilter.Text="";
                changesMode="all";foreach(var (n,b) in changeChips){b.Selected=n=="all";b.Invalidate();}
                UpdateEdits();editList?.SelectWhere(x=>x.EditId==ed.EditId);break;
            case BoardTask t:Navigate("Tasks");SelectTask(t.Id);break;
            case AgentCandidate c:Navigate("Candidates");candidateList?.SelectWhere(x=>x.Id==c.Id);break;
            case JobRecord j:Navigate("Activity");activityTabs?.Select(ActJobs);jobList?.SelectWhere(x=>x.Id==j.Id);break;
            case ToolCallRecord call:
                Navigate("Activity");activityTabs?.Select(call.Success?ActCalls:ActErrors);
                (call.Success?callList:errorList)?.SelectWhere(x=>x.Id==call.Id);break;
            case GitCheckpointRecord g:Navigate("Activity");activityTabs?.Select(ActGit);checkpointList?.SelectWhere(x=>x.Id==g.Id);break;
        }
    }
    private void MessageAgent(BoardAgent a){Navigate("Chat");primaryChat.SelectAgent(a.Id);}
    private void UpdateAgentCards(Snapshot s,List<FeedItem> feed)
    {
        if(homeAgents is null||homeAgentsEmpty is null)return;
        var ids=s.Agents.Select(a=>a.Id).ToHashSet();
        foreach(var gone in agentCards.Keys.Where(k=>!ids.Contains(k)).ToArray()){agentCards[gone].Dispose();agentCards.Remove(gone);}
        var ordered=s.Agents.OrderByDescending(a=>a.Role=="coordinator").ThenByDescending(a=>a.LastSeenAt).ToArray();
        var since=DateTimeOffset.UtcNow.AddHours(-24);
        foreach(var a in ordered)
        {
            var edits=s.Edits.Where(e=>e.SessionId==a.Id&&!e.Reverted).ToArray();
            var task=s.Tasks.Where(t=>t.OwnerId==a.Id&&t.Status=="in_progress").Select(t=>t.Title).FirstOrDefault()
                ??s.Tasks.Where(t=>t.OwnerId==a.Id&&t.Status!="done").Select(t=>t.Title).FirstOrDefault();
            var summary=new AgentSummary(a,task,edits.Length,edits.Sum(e=>e.LinesAdded),edits.Sum(e=>e.LinesRemoved),
                s.Jobs.Count(j=>j.SessionId==a.Id&&j.Status is "running" or "queued"),
                s.Calls.Count(c=>c.SessionId==a.Id&&!c.Success&&c.CreatedAtUtc>=since),
                feed.Where(f=>f.ActorId==a.Id).Take(4).ToArray());
            if(agentCards.TryGetValue(a.Id,out var card))card.Update(summary);
            else
            {
                card=new AgentCard(summary,expandedAgents.Contains(a.Id)||s.Agents.Length<=2,MessageAgent,ag=>_=EditAgentPolicy(ag),ag=>_=ResumeAgent(ag));
                card.Toggled+=c=>{if(c.Expanded)expandedAgents.Add(c.Data.Agent.Id);else expandedAgents.Remove(c.Data.Agent.Id);homeAgents.Fit();};
                agentCards[a.Id]=card;homeAgents.Controls.Add(card);
            }
        }
        homeAgentsEmpty.Visible=ordered.Length==0;
        homeAgents.Controls.SetChildIndex(homeAgentsEmpty,0);
        for(int i=0;i<ordered.Length;i++)homeAgents.Controls.SetChildIndex(agentCards[ordered[i].Id],i+1);
        homeAgents.Fit();
    }
    private void UpdateHomeRecipients(Snapshot s)
    {
        if(homeRecipient is null)return;
        var sig=string.Join("|",s.Agents.Select(a=>a.Id+a.Name));
        if(sig==recipientSignature)return;recipientSignature=sig;
        var current=(homeRecipient.SelectedItem as Recipient)?.Id;
        homeRecipient.Items.Clear();homeRecipient.Items.Add(new Recipient(null,"Everyone"));
        foreach(var a in s.Agents)homeRecipient.Items.Add(new Recipient(a.Id,a.Name+"  (private)"));
        var index=0;
        for(int i=0;i<homeRecipient.Items.Count;i++)if((homeRecipient.Items[i] as Recipient)?.Id==current)index=i;
        homeRecipient.SelectedIndex=index;
    }
    private void UpdateHomeSend()
    {
        if(homeSend is null||homeComposer is null)return;
        homeSend.BlockedReason=snapshot.Room is null?"Create or select a room first.":string.IsNullOrWhiteSpace(homeComposer.Text)?"Type a message first.":null;
    }
    private async Task SendHomeMessage()
    {
        if(homeComposer is null||homeRecipient is null)return;
        var text=homeComposer.Text.Trim();if(text.Length==0)return;
        if(snapshot.Room is not {} room){SetStatus("Create or select a room first.",Tone.Warning);return;}
        var target=(homeRecipient.SelectedItem as Recipient)?.Id;
        if(await PostMessage(room,text,target))homeComposer.Clear();
    }
}
