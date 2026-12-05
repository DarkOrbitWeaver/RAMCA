using System.Drawing.Drawing2D;
using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

internal sealed record Recipient(string? Id,string Name)
{
    public override string ToString()=>Name;
}

// Conversation list (everyone + one private thread per agent) with presence and unread
// badges; history with coloured author names, kind tags, day separators, grouping and receipts.
internal sealed class ChatPane:UserControl
{
    private readonly ListBox conversations=new(){DrawMode=DrawMode.OwnerDrawFixed,BorderStyle=BorderStyle.None,IntegralHeight=false,Dock=DockStyle.Fill};
    private readonly RichTextBox history=Theme.Reader();
    private readonly TextBox input=Theme.Input(true);
    private readonly RamcaButton send;
    private readonly Label title=Theme.Label("Everyone",false,Theme.Title),subtitle=Theme.Label("",true,Theme.Small),
        status=Theme.Label("",true,Theme.Small),counter=Theme.Label("0 / 4000",true,Theme.Small);
    private readonly Panel avatar=new BufferedPanel{Size=new Size(36,36),Margin=new Padding(0,10,10,0)};
    private readonly Dictionary<string,string> drafts=new();
    private readonly Dictionary<string,long> lastRead=new();
    private readonly List<BoardEvent> older=[];
    private readonly Func<BoardRoom,string,string?,Task<bool>> post;
    private readonly Func<BoardRoom,int,Task<IReadOnlyList<BoardEvent>>> loadOlder;
    private List<Recipient> recipients=[new(null,"Everyone")];
    private BoardRoom? room;
    private string? current;
    private IReadOnlyList<BoardAgent> agents=[];
    private IReadOnlyList<BoardEvent> latest=[];
    private IReadOnlyDictionary<string,long> acks=new Dictionary<string,long>();
    private string rendered="",conversationPaintKey="",avatarKey="";
    private bool switching,sending;
    private int olderOffset,hot=-1;
    private long baseline;
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    internal int UnreadTotal{get;private set;}

    internal ChatPane(Func<BoardRoom,string,string?,Task<bool>> post,Func<BoardRoom,int,Task<IReadOnlyList<BoardEvent>>> loadOlder,Action split,bool secondary=false,Action? pins=null)
    {
        this.post=post;this.loadOlder=loadOlder;
        Dock=DockStyle.Fill;BackColor=Theme.Panel;
        var layout=Theme.Cols(220,-1);layout.BackColor=Theme.Panel;Controls.Add(layout);
        var left=Theme.Rows(40,-1);left.BackColor=Theme.Bar;left.Padding=new Padding(8,6,8,8);
        var caption=Theme.Label(secondary?"SPLIT VIEW":"CONVERSATIONS",true,Theme.Caption);caption.Margin=new Padding(6,12,0,0);
        left.Controls.Add(caption,0,0);left.Controls.Add(conversations,0,1);
        conversations.BackColor=Theme.Bar;conversations.ItemHeight=Math.Min(255,Theme.Dpi(50));NativeAppearance.DarkControl(conversations);
        conversations.DrawItem+=DrawConversation;
        conversations.SelectedIndexChanged+=(_,_)=>{if(!switching)ChangeChannel();};
        conversations.MouseMove+=(_,e)=>{var i=conversations.IndexFromPoint(e.Location);if(i!=hot){hot=i;conversations.Invalidate();}};
        conversations.MouseLeave+=(_,_)=>{hot=-1;conversations.Invalidate();};
        Theme.Tips.SetToolTip(conversations,"Everyone = the whole room. Each agent also has a private thread with you.");
        layout.Controls.Add(left,0,0);

        var right=Theme.Rows(62,-1,26,98);right.Padding=new Padding(16,2,16,12);right.BackColor=Theme.Panel;
        var head=Theme.Cols(Theme.Auto,-1,Theme.Auto);head.BackColor=Theme.Panel;
        avatar.BackColor=Theme.Panel;avatar.Paint+=PaintAvatar;head.Controls.Add(avatar,0,0);
        var titles=Theme.Flow(true);title.Margin=new Padding(0,12,0,0);subtitle.Margin=Padding.Empty;titles.Controls.Add(title);titles.Controls.Add(subtitle);
        head.Controls.Add(titles,1,0);
        var buttons=Theme.Flow();buttons.Margin=new Padding(0,14,0,0);
        buttons.Controls.Add(Theme.IconButton("clock",()=>_=Earlier(),"Load earlier messages"));
        if(pins is not null)buttons.Controls.Add(Theme.IconButton("pin",pins,"Pinned decisions for this room"));
        buttons.Controls.Add(Theme.IconButton(secondary?"close":"split",split,secondary?"Close the split view":"Split view — follow two conversations side by side"));
        head.Controls.Add(buttons,2,0);
        right.Controls.Add(head,0,0);
        right.Controls.Add(Theme.Wrap(history,4),0,1);
        var statusRow=Theme.Cols(-1,Theme.Auto);statusRow.BackColor=Theme.Panel;
        status.Margin=new Padding(0,5,0,0);counter.Margin=new Padding(0,5,0,0);
        statusRow.Controls.Add(status,0,0);statusRow.Controls.Add(counter,1,0);right.Controls.Add(statusRow,0,2);
        var composer=Theme.Cols(-1,Theme.Auto);composer.BackColor=Theme.Panel;
        input.Dock=DockStyle.Fill;input.MaxLength=4000;input.Margin=new Padding(0,4,10,0);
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
            SaveDraft();older.Clear();olderOffset=0;rendered="";lastRead.Clear();current=null;
            baseline=events.Count>0?events.Max(e=>e.Sequence):0;
        }
        room=nextRoom;latest=events;acks=acknowledged;
        bool membersChanged=roomChanged||!agents.Select(a=>(a.Id,a.Name,a.Role)).SequenceEqual(nextAgents.Select(a=>(a.Id,a.Name,a.Role)));
        agents=nextAgents;
        if(membersChanged)
        {
            if(current is not null&&agents.All(a=>a.Id!=current))current=null;
            RebuildConversations();
            if(roomChanged)input.Text=drafts.GetValueOrDefault(Key(current),"");
        }
        Render();RefreshUnread();UpdateHeader();UpdateSend();
    }
    private void RebuildConversations()
    {
        recipients=[new(null,"Everyone"),..agents.OrderByDescending(a=>a.Role=="coordinator").ThenBy(a=>a.Name,StringComparer.OrdinalIgnoreCase).Select(a=>new Recipient(a.Id,a.Name))];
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
    internal void MarkRead(){RefreshUnread();}
    internal async Task SmokeSend(string recipient,string message)
    {
        SelectAgent(recipient);input.Text=message;await Send();
        if(input.Text.Length!=0)throw new InvalidOperationException("UI composer did not confirm save.");
    }
    internal string SmokeHistory=>history.Text;
    private string Key(string? id)=>(room?.Id??"none")+":"+(id??"everyone");
    private string NameOf(string id)=>id=="owner"?"You":agents.FirstOrDefault(a=>a.Id==id)?.Name??id;
    private void SaveDraft(){drafts[Key(current)]=input.Text;if(drafts.Count>128)drafts.Remove(drafts.Keys.First());}
    private void ChangeChannel()
    {
        SaveDraft();
        current=(conversations.SelectedItem as Recipient)?.Id;
        input.Text=drafts.GetValueOrDefault(Key(current),"");
        rendered="";Render();RefreshUnread();UpdateHeader();UpdateSend();
    }
    private void UpdateSend()
    {
        send.BlockedReason=room is null?"No room selected.":sending?"Sending…":string.IsNullOrWhiteSpace(input.Text)?"Type a message first.":null;
        input.Enabled=room is not null&&!sending;
        var target=current is null?"everyone in "+(room?.Name??"the room"):NameOf(current)+" privately";
        input.PlaceholderText=room is null?"Select a workspace and room to chat":"Message "+target+"…   Enter to send · Shift+Enter for a new line";
    }
    private async Task Send()
    {
        if(room is not {} r||sending||string.IsNullOrWhiteSpace(input.Text))return;
        var message=input.Text.Trim();var id=current;sending=true;UpdateSend();
        try{if(await post(r,message,id)){if(room?.Id==r.Id&&current==id)input.Clear();else drafts[r.Id+":"+(id??"everyone")]="";}}
        finally{sending=false;UpdateSend();}
    }
    private async Task Earlier()
    {
        if(room is not {} r)return;
        var page=await loadOlder(r,latest.Count+olderOffset);
        if(room?.Id!=r.Id||page.Count==0){status.Text="No earlier messages.";return;}
        olderOffset+=page.Count;older.InsertRange(0,page);
        if(older.Count>400)older.RemoveRange(0,older.Count-400);
        rendered="";Render(false);
    }
    private static bool InConversation(BoardEvent e,string? id)=>id is null?e.Target is null:(e.Author=="owner"&&e.Target==id)||(e.Author==id&&e.Target=="owner");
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
            subtitle.Text=room is null?"No room selected":$"{room.Name}  ·  {Fmt.Plural(agents.Count,"agent")}  ·  visible to the whole room";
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
        if(current is null)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var b=new SolidBrush(Theme.ToneSurface(Tone.Accent)))g.FillEllipse(b,r);
            Glyph.Draw(g,"chat",Rectangle.Inflate(r,-9,-9),Theme.AccentText);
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
        if(r.Id is null)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var chip=new SolidBrush(Theme.ToneSurface(Tone.Accent,fill)))g.FillEllipse(chip,avatarRect);
            g.SmoothingMode=smoothing;
            Glyph.Draw(g,"chat",Rectangle.Inflate(avatarRect,-Theme.Dpi(8),-Theme.Dpi(8)),Theme.AccentText);
            sub=(room?.Name??"Room")+" · everyone";
        }
        else
        {
            var a=agents.FirstOrDefault(x=>x.Id==r.Id);
            Theme.DrawAvatar(g,avatarRect,r.Name,r.Id);
            if(a is not null)
            {
                var (presence,tone)=Fmt.Presence(a.LastSeenAt);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using(var ring=new SolidBrush(fill))g.FillEllipse(ring,avatarRect.Right-Theme.Dpi(10),avatarRect.Bottom-Theme.Dpi(10),Theme.Dpi(11),Theme.Dpi(11));
                using(var dot=new SolidBrush(Theme.ToneText(tone)))g.FillEllipse(dot,avatarRect.Right-Theme.Dpi(8),avatarRect.Bottom-Theme.Dpi(8),Theme.Dpi(7),Theme.Dpi(7));
                g.SmoothingMode=smoothing;
                sub=Fmt.Role(a.Role)+" · "+presence;
            }
            else sub="Private";
        }
        int x=avatarRect.Right+Theme.Dpi(10),right=card.Right-Theme.Dpi(8);
        var unread=Unread(r.Id);
        if(unread>0)
        {
            var text=unread>99?"99+":unread.ToString();var size=Theme.MeasurePill(text,null,false,Theme.Dpi(18));
            Theme.DrawPill(g,new Rectangle(right-size.Width,card.Y+(card.Height-size.Height)/2,size.Width,size.Height),text,Tone.Accent,null,false,fill);
            right-=size.Width+Theme.Dpi(6);
        }
        TextRenderer.DrawText(g,r.Name,unread>0?Theme.Bold:Theme.Body,new Rectangle(x,card.Y+Theme.Dpi(5),Math.Max(1,right-x),Theme.Dpi(20)),r.Id is null?Theme.Text:AgentColors.For(r.Id),F);
        TextRenderer.DrawText(g,sub,Theme.Small,new Rectangle(x,card.Y+Theme.Dpi(25),Math.Max(1,right-x),Theme.Dpi(16)),Theme.Muted,F);
    }
    private void Render(bool bottom=true)
    {
        var id=current;
        var visible=older.Concat(latest).DistinctBy(e=>e.Sequence).OrderBy(e=>e.Sequence).Where(e=>InConversation(e,id)).ToArray();
        var sig=(room?.Id??"")+":"+id+":"+string.Join(",",visible.Select(e=>e.Sequence))+":"+string.Join(",",acks.OrderBy(p=>p.Key).Select(p=>p.Value))+":"+agents.Count;
        if(sig==rendered)return;
        var scroll=NativeAppearance.ReadScroll(history);
        var wasAtEnd=history.GetCharIndexFromPosition(new Point(4,Math.Max(0,history.ClientSize.Height-5)))>=Math.Max(0,history.TextLength-80);
        bool preserve=rendered.Length>0&&!wasAtEnd;rendered=sig;history.SuspendLayout();history.Clear();
        if(room is null)Center("No room selected","Select a workspace and a room to start chatting.");
        else if(visible.Length==0)
            Center("No messages yet",id is null?"Messages here reach every agent in "+room.Name+" on their next board read.":"Private thread with "+NameOf(id)+". Only you and this agent can read it.");
        else
        {
            DateTime? day=null;BoardEvent? previous=null;
            foreach(var e in visible)
            {
                var local=e.CreatedAt.ToLocalTime();
                if(day!=local.Date){day=local.Date;Separator(DayLabel(local));previous=null;}
                bool grouped=previous is not null&&previous.Author==e.Author&&previous.Kind==e.Kind&&e.CreatedAt-previous.CreatedAt<TimeSpan.FromMinutes(5);
                if(!grouped)Header(e);
                Append(e.Body+"\n",Theme.Body,Theme.Text,Theme.Dpi(20));
                if(e.Author=="owner")Receipt(e);
                previous=e;
            }
        }
        history.SelectionStart=bottom&&!preserve?history.TextLength:0;history.ScrollToCaret();history.ResumeLayout();
        if(preserve)NativeAppearance.RestoreScroll(history,scroll);
        status.Text=room is null?"No room":$"{room.Name}  ·  {Fmt.Plural(visible.Length,"message")} shown  ·  saved locally";
    }
    private void Append(string text,Font font,Color color,int indent=0,HorizontalAlignment align=HorizontalAlignment.Left)
    {
        history.SelectionStart=history.TextLength;history.SelectionLength=0;
        history.SelectionFont=font;history.SelectionColor=color;history.SelectionIndent=indent;history.SelectionAlignment=align;
        history.AppendText(text);
    }
    private void Center(string heading,string hint)
    {
        Append("\n\n"+heading+"\n",Theme.Title,Theme.Muted,0,HorizontalAlignment.Center);
        Append(hint+"\n",Theme.Small,Theme.Faint,0,HorizontalAlignment.Center);
    }
    private void Separator(string label)=>Append("\n—   "+label+"   —\n",Theme.Small,Theme.Faint,0,HorizontalAlignment.Center);
    private static string DayLabel(DateTimeOffset local)=>local.Date==DateTime.Today?"Today":local.Date==DateTime.Today.AddDays(-1)?"Yesterday":local.ToString("dddd d MMMM");
    private void Header(BoardEvent e)
    {
        var mine=e.Author=="owner";var color=mine?Theme.AccentText:AgentColors.For(e.Author);
        Append("\n●  ",Theme.Small,color);
        Append(mine?"You":NameOf(e.Author),Theme.Bold,color);
        Append("   "+Fmt.Time(e.CreatedAt),Theme.Small,Theme.Faint);
        if(e.Kind!="message"){var (label,tone,_)=Fmt.EventKind(e.Kind);Append("   "+label.ToUpperInvariant(),Theme.Caption,Theme.ToneText(tone));}
        Append("\n",Theme.Small,Theme.Muted);
    }
    private void Receipt(BoardEvent e)
    {
        string text;
        if(e.Target is not null)text=acks.GetValueOrDefault(e.Target)>=e.Sequence?"✓✓ Read by "+NameOf(e.Target):"✓ Delivered · not yet acknowledged";
        else
        {
            var count=agents.Count(a=>acks.GetValueOrDefault(a.Id)>=e.Sequence);
            text=agents.Count>0&&count==agents.Count?"✓✓ Acknowledged by everyone":$"✓ Saved · {count} of {agents.Count} acknowledged";
        }
        Append(text+"\n",Theme.Small,Theme.Faint,Theme.Dpi(20));
    }
}
