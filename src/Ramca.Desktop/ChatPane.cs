using System.Drawing.Drawing2D;
using System.Text;
using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

internal sealed record Recipient(string? Id,string Name)
{
    public override string ToString()=>Name;
}

// Conversation list (everyone + one private thread per agent) with presence and unread
// badges; readable, selectable message blocks and a separate owner-only peer transcript.
internal sealed class ChatPane:UserControl
{
    private readonly ListBox conversations=new(){DrawMode=DrawMode.OwnerDrawFixed,BorderStyle=BorderStyle.None,IntegralHeight=false,Dock=DockStyle.Fill};
    private readonly RichTextBox history=Theme.Reader();
    private const string PeerDiscussion="$peer-discussions";
    private readonly TableLayoutPanel rightLayout;
    private readonly Control composerRow;
    private readonly TextBox input=Theme.Input(true);
    private readonly RamcaButton send;
    private readonly Label title=Theme.Label("Everyone",false,Theme.Title),subtitle=Theme.Label("",true,Theme.Small),
        status=Theme.Label("",true,Theme.Small),counter=Theme.Label("0 / 4000",true,Theme.Small);
    private readonly Panel avatar=new BufferedPanel{Size=new Size(36,36),Margin=new Padding(0,10,10,0)};
    private readonly Dictionary<string,string> drafts=new();
    private readonly Dictionary<string,long> lastRead=new();
    private readonly List<BoardEvent> older=[];
    private readonly Func<BoardRoom,string,string?,Task<bool>> post;
    private readonly Func<BoardRoom,string?,bool,long,Task<IReadOnlyList<BoardEvent>>> loadOlder;
    private List<Recipient> recipients=[new(null,"Everyone"),new(PeerDiscussion,"Agent chat")];
    private BoardRoom? room;
    private string? current;
    private IReadOnlyList<BoardAgent> agents=[];
    private IReadOnlyList<BoardEvent> latest=[];
    private IReadOnlyDictionary<string,long> acks=new Dictionary<string,long>();
    private string rendered="",conversationPaintKey="",avatarKey="";
    private bool switching,sending,peerComposerHidden,loadingEarlier;
    private int hot=-1;
    private long baseline;
    private bool IsPeerView=>current==PeerDiscussion;
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    internal int UnreadTotal{get;private set;}

    internal ChatPane(Func<BoardRoom,string,string?,Task<bool>> post,Func<BoardRoom,string?,bool,long,Task<IReadOnlyList<BoardEvent>>> loadOlder,Action split,bool secondary=false,Action? pins=null)
    {
        this.post=post;this.loadOlder=loadOlder;
        Dock=DockStyle.Fill;BackColor=Theme.Panel;
        var layout=Theme.Cols(204,-1);layout.BackColor=Theme.Panel;Controls.Add(layout);
        layout.SizeChanged+=(_,_)=>{
            int width=layout.ClientSize.Width;
            int desired=Theme.Dpi(width<Theme.Dpi(480)?130:width<Theme.Dpi(620)?168:204);
            if(layout.ColumnStyles[0].Width!=desired){layout.ColumnStyles[0].Width=desired;conversations.Invalidate();}
        };
        var left=Theme.Rows(40,-1);left.BackColor=Theme.Bar;left.Padding=new Padding(8,6,8,8);
        var caption=Theme.Label(secondary?"SPLIT VIEW":"CONVERSATIONS",true,Theme.Caption);caption.Margin=new Padding(6,12,0,0);
        left.Controls.Add(caption,0,0);left.Controls.Add(conversations,0,1);
        conversations.BackColor=Theme.Bar;conversations.ItemHeight=Math.Min(255,Theme.Dpi(50));NativeAppearance.DarkControl(conversations);
        conversations.DrawItem+=DrawConversation;
        conversations.SelectedIndexChanged+=(_,_)=>{if(!switching)ChangeChannel();};
        conversations.MouseMove+=(_,e)=>{var i=conversations.IndexFromPoint(e.Location);if(i!=hot){hot=i;conversations.Invalidate();}};
        conversations.MouseLeave+=(_,_)=>{hot=-1;conversations.Invalidate();};
        Theme.Tips.SetToolTip(conversations,"Everyone = public room messages. Agent discussions = peer-to-peer messages visible to the owner. Each agent also has a private thread with you.");
        layout.Controls.Add(left,0,0);

        var right=Theme.Rows(62,-1,26,80);rightLayout=right;right.Padding=new Padding(16,2,16,12);right.BackColor=Theme.Panel;
        var head=Theme.Cols(Theme.Auto,-1,Theme.Auto);head.BackColor=Theme.Panel;
        avatar.BackColor=Theme.Panel;avatar.Paint+=PaintAvatar;head.Controls.Add(avatar,0,0);
        var titles=Theme.Rows(30,24);titles.Padding=new Padding(0,6,0,0);
        title.AutoSize=false;title.AutoEllipsis=true;title.Dock=DockStyle.Fill;title.TextAlign=ContentAlignment.MiddleLeft;title.Margin=Padding.Empty;
        subtitle.AutoSize=false;subtitle.AutoEllipsis=true;subtitle.Dock=DockStyle.Fill;subtitle.TextAlign=ContentAlignment.MiddleLeft;subtitle.Margin=Padding.Empty;
        titles.Controls.Add(title,0,0);titles.Controls.Add(subtitle,0,1);
        head.Controls.Add(titles,1,0);
        var buttons=Theme.Flow();buttons.Margin=new Padding(0,14,0,0);
        buttons.Controls.Add(Theme.IconButton("clock",()=>_=Earlier(),"Load earlier messages"));
        if(pins is not null)buttons.Controls.Add(Theme.IconButton("pin",pins,"Pinned decisions for this room"));
        buttons.Controls.Add(Theme.IconButton(secondary?"close":"split",split,secondary?"Close the split view":"Split view — follow two conversations side by side"));
        head.Controls.Add(buttons,2,0);
        right.Controls.Add(head,0,0);
        history.WordWrap=true;history.ScrollBars=RichTextBoxScrollBars.Vertical;
        history.AccessibleName="Conversation messages";history.HideSelection=false;
        NativeAppearance.DarkControl(history);NativeAppearance.DarkControl(input);
        right.Controls.Add(Theme.Wrap(history,8),0,1);
        var statusRow=Theme.Cols(-1,Theme.Auto);statusRow.BackColor=Theme.Panel;
        status.Margin=new Padding(0,5,0,0);counter.Margin=new Padding(0,5,0,0);
        statusRow.Controls.Add(status,0,0);statusRow.Controls.Add(counter,1,0);right.Controls.Add(statusRow,0,2);
        var composer=Theme.Cols(-1,Theme.Auto);composerRow=composer;composer.BackColor=Theme.Panel;
        input.Dock=DockStyle.Fill;input.MaxLength=4000;input.Margin=new Padding(0,4,10,0);input.Font=Theme.Body;
        send=Theme.Button("Send",()=>_=Send(),"send",ButtonKind.Primary,"Send (Enter). Shift+Enter adds a new line.");send.Margin=new Padding(0,4,0,0);
        composer.Controls.Add(input,0,0);composer.Controls.Add(send,1,0);right.Controls.Add(composer,0,3);
        layout.Controls.Add(right,1,0);
        input.TextChanged+=(_,_)=>{UpdateSend();counter.Text=$"{input.TextLength} / 4000";counter.ForeColor=input.TextLength>3800?Theme.WarningText:Theme.Muted;};
        input.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&!e.Shift){e.SuppressKeyPress=true;_=Send();}};
        RebuildConversations();UpdateHeader();UpdateSend();
    }
    internal void UpdateState(BoardRoom? nextRoom,IReadOnlyList<BoardAgent> nextAgents,IReadOnlyList<BoardEvent> events,IReadOnlyDictionary<string,long> acknowledged)
    {
        bool roomChanged=room?.Id!=nextRoom?.Id;
        if(roomChanged)
        {
            SaveDraft();older.Clear();rendered="";lastRead.Clear();current=null;
            baseline=events.Count>0?events.Max(e=>e.Sequence):0;
        }
        room=nextRoom;latest=events;acks=acknowledged;
        bool membersChanged=roomChanged||!agents.Select(a=>(a.Id,a.Name,a.Role)).SequenceEqual(nextAgents.Select(a=>(a.Id,a.Name,a.Role)));
        agents=nextAgents;
        if(membersChanged)
        {
            if(current is not null&&!IsPeerView&&agents.All(a=>a.Id!=current))current=null;
            RebuildConversations();
            if(roomChanged)input.Text=drafts.GetValueOrDefault(Key(current),"");
        }
        UpdateHeader();UpdateSend();Render();RefreshUnread();
    }
    private void RebuildConversations()
    {
        recipients=[new(null,"Everyone"),new(PeerDiscussion,"Agent chat"),..agents.OrderByDescending(a=>a.Role=="coordinator").ThenBy(a=>a.Name,StringComparer.OrdinalIgnoreCase).Select(a=>new Recipient(a.Id,a.Name))];
        switching=true;
        try
        {
            conversations.BeginUpdate();conversations.Items.Clear();
            foreach(var r in recipients)conversations.Items.Add(r);
            conversations.SelectedIndex=Math.Max(0,recipients.FindIndex(r=>r.Id==current));
            conversations.EndUpdate();
        }
        finally{switching=false;}
    }
    internal void SelectAgent(string id){var i=recipients.FindIndex(r=>r.Id==id);if(i>=0)conversations.SelectedIndex=i;}
    internal void SelectEveryone(){if(conversations.Items.Count>0)conversations.SelectedIndex=0;}
    internal void SelectPeerDiscussions()=>SelectAgent(PeerDiscussion);
    internal void MarkRead(){RefreshUnread();}
    internal async Task SmokeSend(string recipient,string message)
    {
        SelectAgent(recipient);input.Text=message;await Send();
        if(input.Text.Length!=0)throw new InvalidOperationException("UI composer did not confirm save.");
    }
    internal string SmokeHistory=>history.Text;
    internal bool SmokeReadOnlyPeerView=>IsPeerView&&!input.Enabled&&!composerRow.Visible;
    internal bool SmokeAtTail=>NativeAppearance.IsAtVerticalEnd(history);
    private string Key(string? id)=>(room?.Id??"none")+":"+(id??"everyone");
    private string NameOf(string id)=>id=="owner"?"You":agents.FirstOrDefault(a=>a.Id==id)?.Name??id;
    private void SaveDraft(){if(IsPeerView)return;drafts[Key(current)]=input.Text;if(drafts.Count>128)drafts.Remove(drafts.Keys.First());}
    private void ChangeChannel()
    {
        SaveDraft();
        current=(conversations.SelectedItem as Recipient)?.Id;
        input.Text=drafts.GetValueOrDefault(Key(current),"");
        rendered="";UpdateHeader();UpdateSend();Render();RefreshUnread();
        if(room is not null&&latest.Count>0&&!older.Concat(latest).Any(e=>InConversation(e,current)))_=Earlier();
    }
    private void UpdateSend()
    {
        bool peer=IsPeerView;
        if(peerComposerHidden!=peer){peerComposerHidden=peer;composerRow.Visible=!peer;rightLayout.RowStyles[3].Height=Theme.Dpi(peer?0:80);}
        counter.Visible=!peer;
        send.BlockedReason=peer?"Select Everyone or an individual agent to reply.":room is null?"No room selected.":sending?"Sending…":string.IsNullOrWhiteSpace(input.Text)?"Type a message first.":null;
        input.Enabled=room is not null&&!sending&&!peer;
        input.AccessibleName=peer?"Read-only peer transcript":current is null?"Message everyone":"Message "+NameOf(current);
        var target=current is null?"everyone in "+(room?.Name??"the room"):NameOf(current)+" privately";
        input.PlaceholderText=room is null?"Select a workspace and room to chat":"Message "+target+"…   Enter to send · Shift+Enter for a new line";
    }
    private async Task Send()
    {
        if(room is not {} r||IsPeerView||sending||string.IsNullOrWhiteSpace(input.Text))return;
        var message=input.Text.Trim();var id=current;sending=true;UpdateSend();
        try{if(await post(r,message,id)){if(room?.Id==r.Id&&current==id)input.Clear();else drafts[r.Id+":"+(id??"everyone")]="";}}
        finally{sending=false;UpdateSend();}
    }
    private async Task Earlier()
    {
        if(room is not {} r||loadingEarlier)return;
        var id=current;
        if(older.Count(e=>InConversation(e,id))>=400){status.Text="Earlier-message buffer is full · history remains saved locally";return;}
        var before=older.Concat(latest).Where(e=>InConversation(e,id)).Select(e=>e.Sequence).DefaultIfEmpty(long.MaxValue).Min();
        loadingEarlier=true;
        try
        {
            var page=await loadOlder(r,id==PeerDiscussion?null:id,id==PeerDiscussion,before);
            if(room?.Id!=r.Id||current!=id)return;
            if(page.Count==0){status.Text="No earlier messages in this conversation.";return;}
            var seen=older.Concat(latest).Select(e=>e.Sequence).ToHashSet();
            older.AddRange(page.Where(e=>seen.Add(e.Sequence)));
            // Keep the selected transcript intact; reclaim loaded pages from other views first.
            if(older.Count>500)
            {
                var discard=older.Where(e=>!InConversation(e,id)).OrderBy(e=>e.Sequence).Take(older.Count-500).Select(e=>e.Sequence).ToHashSet();
                older.RemoveAll(e=>discard.Contains(e.Sequence));
            }
            Render(false);
        }
        finally{loadingEarlier=false;}
    }
    private static bool InConversation(BoardEvent e,string? id)=>id switch
    {
        null=>e.Target is null,
        PeerDiscussion=>e.Author!="owner"&&e.Target is not null&&e.Target!="owner",
        _=>(e.Author=="owner"&&e.Target==id)||(e.Author==id&&e.Target=="owner")
    };
    private int Unread(string? id)
    {
        var since=lastRead.TryGetValue(Key(id),out var seen)?seen:baseline;
        return latest.Count(e=>e.Sequence>since&&e.Author!="owner"&&InConversation(e,id));
    }
    private void RefreshUnread()
    {
        if(Visible)
        {
            long max=0;foreach(var e in latest)if(e.Sequence>max&&InConversation(e,current))max=e.Sequence;
            if(max>0&&(!lastRead.TryGetValue(Key(current),out var seen)||seen<max))lastRead[Key(current)]=max;
        }
        UnreadTotal=recipients.Sum(r=>Unread(r.Id));
        var key=string.Join("|",recipients.Select(r=>r.Id+":"+Unread(r.Id)))+"/"+string.Join("|",agents.Select(a=>a.Id+":"+Fmt.Presence(a.LastSeenAt).Tone));
        if(key!=conversationPaintKey){conversationPaintKey=key;conversations.Invalidate();}
    }
    private void UpdateHeader()
    {
        if(current is null)
        {
            title.Text="Everyone";title.ForeColor=Theme.Text;
            subtitle.Text=room is null?"No room selected":$"{room.Name}  ·  {Fmt.Plural(agents.Count,"agent")}  ·  public room";
        }
        else if(IsPeerView)
        {
            title.Text="Agent chat";title.ForeColor=Theme.Text;
            subtitle.Text="Agent-to-agent · owner view · read-only";
        }
        else
        {
            var a=agents.FirstOrDefault(x=>x.Id==current);
            title.Text=a?.Name??current;title.ForeColor=AgentColors.For(current);
            subtitle.Text=a is null?"Private conversation":$"{Fmt.Role(a.Role)}  ·  {Fmt.Presence(a.LastSeenAt).Label}  ·  last seen {Fmt.Ago(a.LastSeenAt)}  ·  private to you and {a.Name}";
        }
        var key=(current??"everyone")+":"+title.Text;
        if(key!=avatarKey){avatarKey=key;avatar.Invalidate();}
    }
    private void PaintAvatar(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(Theme.Panel);var r=new Rectangle(0,0,avatar.Width-1,avatar.Height-1);
        if(current is null||IsPeerView)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var b=new SolidBrush(Theme.ToneSurface(Tone.Accent)))g.FillEllipse(b,r);
            Glyph.Draw(g,IsPeerView?"team":"chat",Rectangle.Inflate(r,-9,-9),Theme.AccentText);
        }
        else Theme.DrawAvatar(g,r,title.Text,current);
    }
    private void DrawConversation(object? sender,DrawItemEventArgs e)
    {
        var g=e.Graphics;var bounds=e.Bounds;
        using(var background=new SolidBrush(Theme.Bar))g.FillRectangle(background,bounds);
        if(e.Index<0||e.Index>=recipients.Count)return;
        var r=recipients[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0,isHot=e.Index==hot;
        var card=new Rectangle(bounds.X+2,bounds.Y+2,bounds.Width-4,bounds.Height-4);
        var fill=selected?Theme.Selection:isHot?Theme.NeutralHover:Theme.Bar;
        if(selected||isHot)Theme.FillRound(g,card,7,fill);
        int av=Theme.Dpi(30);var avatarRect=new Rectangle(card.X+Theme.Dpi(8),card.Y+(card.Height-av)/2,av,av);
        string sub;
        var smoothing=g.SmoothingMode;
        bool compact=card.Width<Theme.Dpi(144);
        if(r.Id is null||r.Id==PeerDiscussion)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if(!compact){using(var chip=new SolidBrush(Theme.ToneSurface(Tone.Accent,fill)))g.FillEllipse(chip,avatarRect);
                Glyph.Draw(g,r.Id==PeerDiscussion?"team":"chat",Rectangle.Inflate(avatarRect,-Theme.Dpi(8),-Theme.Dpi(8)),Theme.AccentText);}
            g.SmoothingMode=smoothing;
            sub=r.Id==PeerDiscussion?"Agent-to-agent":"Public room";
        }
        else
        {
            var a=agents.FirstOrDefault(x=>x.Id==r.Id);
            if(!compact)Theme.DrawAvatar(g,avatarRect,r.Name,r.Id);
            if(a is not null)
            {
                var (presence,tone)=Fmt.Presence(a.LastSeenAt);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                if(!compact){using(var ring=new SolidBrush(fill))g.FillEllipse(ring,avatarRect.Right-Theme.Dpi(10),avatarRect.Bottom-Theme.Dpi(10),Theme.Dpi(11),Theme.Dpi(11));
                    using(var dot=new SolidBrush(Theme.ToneText(tone)))g.FillEllipse(dot,avatarRect.Right-Theme.Dpi(8),avatarRect.Bottom-Theme.Dpi(8),Theme.Dpi(7),Theme.Dpi(7));}
                g.SmoothingMode=smoothing;
                sub=Fmt.Role(a.Role)+" · "+presence;
            }
            else sub="Private";
        }
        int x=compact?card.X+Theme.Dpi(8):avatarRect.Right+Theme.Dpi(10),right=card.Right-Theme.Dpi(8);
        var unread=Unread(r.Id);
        if(unread>0)
        {
            var text=unread>99?"99+":unread.ToString();var size=Theme.MeasurePill(text,null,false,Theme.Dpi(18));
            Theme.DrawPill(g,new Rectangle(right-size.Width,card.Y+(card.Height-size.Height)/2,size.Width,size.Height),text,Tone.Accent,null,false,fill);
            right-=size.Width+Theme.Dpi(6);
        }
        TextRenderer.DrawText(g,r.Name,unread>0?Theme.Bold:Theme.Body,new Rectangle(x,card.Y+Theme.Dpi(5),Math.Max(1,right-x),Theme.Dpi(20)),r.Id is null||r.Id==PeerDiscussion?Theme.Text:AgentColors.For(r.Id),F);
        TextRenderer.DrawText(g,sub,Theme.Small,new Rectangle(x,card.Y+Theme.Dpi(25),Math.Max(1,right-x),Theme.Dpi(16)),Theme.Muted,F);
    }
    private void Render(bool bottom=true)
    {
        var id=current;
        var visible=older.Concat(latest).DistinctBy(e=>e.Sequence).OrderBy(e=>e.Sequence).Where(e=>InConversation(e,id)).ToArray();
        var sig=(room?.Id??"")+":"+id+":"+string.Join(",",visible.Select(e=>e.Sequence))+":"+(visible.Any(e=>e.Author=="owner")?string.Join(",",acks.OrderBy(p=>p.Key).Select(p=>p.Value)):"")+":"+string.Join(",",agents.Select(a=>a.Id+":"+a.Name));
        if(sig==rendered)return;
        // The entire transcript is one selectable native rich edit, not hundreds of HWNDs.
        // On incoming updates preserve the reader's selection and viewport unless following the tail.
        bool sameView=rendered.Length>0;
        var scroll=NativeAppearance.ReadScroll(history);
        int selection=history.SelectionStart,length=history.SelectionLength;
        var oldText=history.Text;
        int top=oldText.Length==0?0:history.GetCharIndexFromPosition(new Point(2,2));
        int topY=oldText.Length==0?0:history.GetPositionFromCharIndex(top).Y;
        string anchor=oldText.Length>top?oldText.Substring(top,Math.Min(120,oldText.Length-top)):"";
        bool following=oldText.Length==0||NativeAppearance.IsAtVerticalEnd(history);
        bool preserve=sameView&&(!bottom||!following||length>0);
        rendered=sig;

        var transcript=new ChatTranscript();
        if(room is null)transcript.Empty("No room selected","Select a workspace and room to start chatting.");
        else if(visible.Length==0)
            transcript.Empty(IsPeerView?"No agent discussions yet":"No messages yet",
                IsPeerView?"Direct messages between agents appear here. Select Everyone or an agent to send your own message.":
                id is null?"Public messages are visible to every agent in "+room.Name+".":"Private conversation with "+NameOf(id)+".");
        else
        {
            DateTime? day=null;
            foreach(var e in visible)
            {
                var local=e.CreatedAt.ToLocalTime();
                if(day!=local.Date){day=local.Date;transcript.Day(DayLabel(local));}
                var mine=e.Author=="owner";
                var author=mine?"You":NameOf(e.Author);
                var color=mine?Theme.AccentText:AgentColors.For(e.Author);
                var target=IsPeerView&&e.Target is not null?NameOf(e.Target):null;
                var kind=e.Kind=="message"?(string.Empty,Tone.Muted):Kind(e.Kind);
                transcript.Message(author,target,Fmt.Time(e.CreatedAt),kind.Item1,kind.Item2,color,e.Body,mine?Receipt(e):null);
            }
        }
        history.SuspendLayout();
        try
        {
            history.Rtf=transcript.Build();
            var updated=history.Text;
            if(preserve)
            {
                int offset=anchor.Length>0?updated.IndexOf(anchor,StringComparison.Ordinal):-1;
                // Restore an identifiable reading position after prepending older events.
                // If content is non-unique or rotated out, preserve native scroll instead.
                if(offset>=0&&updated.IndexOf(anchor,offset+1,StringComparison.Ordinal)<0)
                {
                    var shift=offset-top;
                    history.Select(Math.Clamp(selection+shift,0,updated.Length),Math.Min(length,Math.Max(0,updated.Length-Math.Clamp(selection+shift,0,updated.Length))));
                    var now=NativeAppearance.ReadScroll(history);
                    var y=history.GetPositionFromCharIndex(offset).Y;
                    NativeAppearance.RestoreScroll(history,new Point(scroll.X,Math.Max(0,now.Y+y-topY)));
                }
                else
                {
                    history.Select(Math.Clamp(selection,0,updated.Length),Math.Min(length,Math.Max(0,updated.Length-selection)));
                    NativeAppearance.RestoreScroll(history,scroll);
                }
            }
            else
            {
                history.Select(bottom?history.TextLength:0,0);
                history.ScrollToCaret();
                if(bottom)NativeAppearance.ScrollToBottom(history);
            }
        }
        finally{history.ResumeLayout();}
        status.Text=room is null?"No room":$"{Fmt.Plural(visible.Length,"message")} · saved locally";
    }
    private static (string,Tone) Kind(string value){var (label,tone,_)=Fmt.EventKind(value);return(label,tone);}
    private static string DayLabel(DateTimeOffset local)=>local.Date==DateTime.Today?"Today":local.Date==DateTime.Today.AddDays(-1)?"Yesterday":local.ToString("dddd d MMMM");
    private string Receipt(BoardEvent e)
    {
        if(e.Target is not null)return acks.GetValueOrDefault(e.Target)>=e.Sequence?"✓✓ Read by "+NameOf(e.Target):"✓ Delivered · not yet acknowledged";
        var count=agents.Count(a=>acks.GetValueOrDefault(a.Id)>=e.Sequence);
        return agents.Count>0&&count==agents.Count?"✓✓ Acknowledged by everyone":$"✓ Saved · {count} of {agents.Count} acknowledged";
    }
}

// One RTF document gives every message a distinct heading, generous rhythm and
// selectable, wrapping full text without a native control or GDI handle per message.
internal sealed class ChatTranscript
{
    private readonly StringBuilder body=new();
    private readonly List<Color> colors=[];
    private int C(Color value)
    {
        int i=colors.IndexOf(value);
        if(i<0){i=colors.Count;colors.Add(value);}
        return i+1;
    }
    private void Text(string value)
    {
        foreach(char ch in value)
            switch(ch)
            {
                case '\\':body.Append(@"\\");break;
                case '{':body.Append(@"\{");break;
                case '}':body.Append(@"\}");break;
                case '\r':break;
                case '\n':body.Append(@"\line ");break;
                case '\t':body.Append(@"\tab ");break;
                default:
                    if(ch>=32&&ch<127)body.Append(ch);
                    else if(ch>=32)body.Append(@"\u").Append(unchecked((short)ch)).Append('?');
                    break;
            }
    }
    private void Run(string text,int halfPoints,Color color,bool bold=false,Color? highlight=null)
    {
        body.Append(@"\f0\fs").Append(halfPoints).Append(@"\cf").Append(C(color))
            .Append(bold?@"\b":@"\b0").Append(@"\highlight").Append(highlight is {} h?C(h):0).Append(' ');
        Text(text);body.Append(@"\b0\highlight0 ");
    }
    private void Para(int before,int after,int left=300,int right=300,bool center=false,Color? accent=null)
    {
        body.Append(@"\pard\plain\f0\li").Append(left).Append(@"\ri").Append(right)
            .Append(@"\sb").Append(before).Append(@"\sa").Append(after)
            .Append(@"\sl280\slmult1").Append(center?@"\qc":@"\ql");
        if(accent is {} edge)body.Append(@"\brdrl\brdrs\brdrw25\brsp90\brdrcf").Append(C(edge));
        body.Append(' ');
    }
    private void End()=>body.Append(@"\par ").AppendLine();
    internal void Day(string label)
    {
        Para(120,160,0,0,true);Run(label,18,Theme.Muted,true);End();
    }
    internal void Empty(string title,string hint)
    {
        Para(500,120,240,240,true);Run(title,24,Theme.Text,true);End();
        Para(0,160,360,360,true);Run(hint,21,Theme.Muted);End();
    }
    internal void Message(string author,string? target,string time,string kind,Tone tone,Color authorColor,string message,string? receipt)
    {
        var side=Theme.Blend(authorColor,Theme.Panel,0.65f);
        Para(215,75,300,300,accent:side);
        Run(author,21,authorColor,true);
        if(target is not null){Run("  →  ",19,Theme.Muted);Run(target,20,Theme.Text,true);}
        Run("   "+time,18,Theme.Muted);
        if(kind.Length>0){Run("  ·  ",18,Theme.Muted);Run(kind,18,Theme.ToneText(tone),true);}
        End();
        Para(0,receipt is null?205:45,300,300,accent:side);
        Run(message.Replace("\r\n","\n").Replace('\r','\n'),22,Theme.Text);
        End();
        if(receipt is not null)
        {
            Para(0,205,300,300,accent:side);Run(receipt,18,Theme.Muted);End();
        }
    }
    internal string Build()
    {
        var rtf=new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl{\f0 Segoe UI;}}{\colortbl;");
        foreach(var c in colors)rtf.Append(@"\red").Append(c.R).Append(@"\green").Append(c.G).Append(@"\blue").Append(c.B).Append(';');
        return rtf.Append('}').Append(body).Append('}').ToString();
    }
}
