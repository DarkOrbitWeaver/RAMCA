using System.Drawing.Drawing2D;
using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

/// <summary>Stable, distinct colour per agent so a name reads the same in chat, feed, lists and cards.</summary>
internal static class AgentColors
{
    private static readonly string[] Dark={"#6ea8fe","#f4a261","#63d297","#c792ea","#ff7b8a","#4fd1c5","#e9c46a","#f78fb3","#9fa8ff","#8bd46e"};
    private static readonly string[] LightSet={"#1f5fbf","#b5560f","#1c7a45","#7a3cc2","#c0263f","#0f766e","#8a6a00","#b42d74","#4650c8","#3b7a17"};
    internal static Color For(string? key)
    {
        if(key is null||key=="owner")return Theme.AccentText;
        uint h=2166136261;
        foreach(var c in key)h=(h^c)*16777619;
        var set=Theme.Light?LightSet:Dark;
        return Theme.C(set[h%(uint)set.Length]);
    }
    internal static string Initials(string name)
    {
        var parts=name.Split(new[]{' ','_','-','.'},StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length==0)return "?";
        if(parts.Length==1)return parts[0].Length>=2?parts[0][..2].ToUpperInvariant():parts[0].ToUpperInvariant();
        return (parts[0][..1]+parts[1][..1]).ToUpperInvariant();
    }
}

/// <summary>Human wording for states. One place, so labels and colours never disagree between pages.</summary>
internal static class Fmt
{
    internal static string Ago(DateTimeOffset t)
    {
        var d=DateTimeOffset.UtcNow-t;
        if(d.TotalSeconds<45)return "just now";
        if(d.TotalMinutes<60)return $"{Math.Max(1,(int)d.TotalMinutes)}m ago";
        if(d.TotalHours<24)return $"{(int)d.TotalHours}h ago";
        if(d.TotalDays<7)return $"{(int)d.TotalDays}d ago";
        return t.ToLocalTime().ToString("MMM d");
    }
    internal static string Time(DateTimeOffset t)=>t.ToLocalTime().ToString("HH:mm");
    internal static string Stamp(DateTimeOffset t)=>t.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm:ss");
    internal static string Short(string? sha)=>string.IsNullOrEmpty(sha)?"—":sha[..Math.Min(8,sha.Length)];
    internal static string Duration(long ms)=>ms<1000?ms+" ms":ms<60000?(ms/1000.0).ToString("0.0")+" s":$"{ms/60000} min {ms/1000%60} s";
    internal static string OneLine(string? s,int max=160)
    {
        if(string.IsNullOrEmpty(s))return "";
        var t=string.Join(' ',s.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        return t.Length>max?t[..max]+"…":t;
    }
    internal static string Plural(int n,string one,string? many=null)=>n+" "+(n==1?one:many??one+"s");
    internal static string Humanize(string s)=>s.Length==0?s:char.ToUpperInvariant(s[0])+s[1..].Replace('_',' ');
    internal static string Role(string role)=>role switch{"coordinator"=>"Director","worker"=>"Worker","reviewer"=>"Reviewer","qa"=>"QA",_=>role.Length>0?Humanize(role):"Member"};
    internal static Tone RoleTone(string role)=>role switch{"coordinator"=>Tone.Accent,"reviewer"=>Tone.Info,"qa"=>Tone.Warning,_=>Tone.Neutral};
    internal static string RoleDescription(string role)=>role switch
    {
        "coordinator"=>"Director — plans and assigns tasks, reviews and combines candidates, can request integration and can approve shell commands for other agents. Your local approval is always required.",
        "reviewer"=>"Reviewer — read-only. Inspects submitted candidates and records exact-commit review decisions.",
        "qa"=>"QA — verifies work. Can build and test, and can run shell commands only when the Director approves them. Cannot edit source.",
        _=>"Worker — claims tasks, edits through the journal, runs builds and tests, and submits candidates. Shell commands need the Director's approval."
    };
    internal static (string Label,Tone Tone) Presence(DateTimeOffset lastSeen)
    {
        var age=DateTimeOffset.UtcNow-lastSeen;
        if(age<TimeSpan.FromMinutes(3))return ("Active",Tone.Success);
        if(age<TimeSpan.FromMinutes(20))return ("Idle",Tone.Warning);
        return ("Away",Tone.Muted);
    }
    internal static (string Label,Tone Tone) TaskStatus(string status)=>status switch
    {
        "open"=>("Open",Tone.Info),"in_progress"=>("In progress",Tone.Accent),"blocked"=>("Blocked",Tone.Danger),"done"=>("Done",Tone.Success),
        _=>(Humanize(status),Tone.Neutral)
    };
    internal static (string Label,Tone Tone) JobStatus(string status)
    {
        var s=status.ToLowerInvariant();
        if(s.Contains("fail")||s.Contains("error")||s.Contains("interrupt"))return (Humanize(status),Tone.Danger);
        if(s.Contains("cancel"))return (Humanize(status),Tone.Warning);
        if(s.Contains("succe")||s.Contains("complete")||s=="done")return (Humanize(status),Tone.Success);
        if(s=="running")return ("Running",Tone.Accent);
        return (Humanize(status),Tone.Muted);
    }
    internal static (string Label,Tone Tone) CandidateState(string state)=>state switch
    {
        "submitted"=>("Awaiting review",Tone.Warning),"integrated"=>("Integrated",Tone.Success),"archived"=>("Archived",Tone.Muted),
        "rejected" or "abandoned"=>(Humanize(state),Tone.Danger),_=>(Humanize(state),Tone.Info)
    };
    internal static (string Label,Tone Tone,string Icon) EventKind(string kind)=>kind switch
    {
        "blocker"=>("Blocker",Tone.Danger,"warning"),"decision"=>("Decision",Tone.Accent,"check"),
        "review_request"=>("Review request",Tone.Warning,"eye"),"status"=>("Status",Tone.Info,"info"),
        "steering"=>("Steering",Tone.Accent,"send"),_=>("Message",Tone.Neutral,"chat")
    };
    internal static (string Verb,string Icon,Tone Tone) EditOperation(string op)
    {
        var o=op.ToLowerInvariant();
        if(o.Contains("rename"))return ("renamed","rename",Tone.Info);
        if(o.Contains("delete"))return ("deleted","file-minus",Tone.Danger);
        if(o.Contains("create")||o.Contains("new"))return ("created","file-plus",Tone.Success);
        if(o.Contains("revert"))return ("reverted","undo",Tone.Warning);
        return ("edited","file-edit",Tone.Accent);
    }
}

/// <summary>Rounded status chip: soft tinted background, coloured text, optional dot.</summary>
internal sealed class Pill:Control
{
    private Tone tone;private readonly bool dot;
    internal Pill(string text="",Tone tone=Tone.Neutral,bool dot=false)
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        Font=Theme.SmallBold;Margin=new Padding(0,5,8,5);this.tone=tone;this.dot=dot;Text=text;Size=Theme.MeasurePill(Text,Font,dot,22);
    }
    internal Tone Tone=>tone;
    internal void Set(string text,Tone next,string? tip=null)
    {
        if(tip is not null)Theme.Tip(this,tip);
        if(Text==text&&tone==next)return;
        Text=text;tone=next;Size=Theme.MeasurePill(Text,Font,dot,22);Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var parent=Theme.OpaqueParent(this);e.Graphics.Clear(parent);
        if(Text.Length>0)Theme.DrawPill(e.Graphics,ClientRectangle,Text,tone,Font,dot,parent);
    }
}

/// <summary>Glyph in a soft tinted circle. Used for banners, option rows and status.</summary>
internal sealed class IconView:Control
{
    private string icon;private Tone tone;
    internal bool Soft=true;
    internal IconView(string icon,Tone tone=Tone.Accent,int size=32)
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        this.icon=icon;this.tone=tone;Size=new Size(size,size);Margin=new Padding(0,2,10,2);
    }
    internal void Set(string nextIcon,Tone nextTone){if(icon==nextIcon&&tone==nextTone)return;icon=nextIcon;tone=nextTone;Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;var parent=Theme.OpaqueParent(this);g.Clear(parent);g.SmoothingMode=SmoothingMode.AntiAlias;
        var r=new Rectangle(0,0,Width-1,Height-1);
        if(Soft){using var b=new SolidBrush(Theme.ToneSurface(tone,parent));g.FillEllipse(b,r);}
        int inset=Soft?(int)(Width*0.24f):1;
        Glyph.Draw(g,icon,Rectangle.Inflate(r,-inset,-inset),Theme.ToneText(tone));
    }
}

/// <summary>Rounded container with a title row and an actions area.</summary>
internal sealed class Card:Panel
{
    internal readonly Panel Body=new BufferedPanel{Dock=DockStyle.Fill,BackColor=Theme.Panel};
    internal readonly FlowLayoutPanel Actions=Theme.Flow();
    private readonly Panel header=new BufferedPanel{Dock=DockStyle.Top,BackColor=Theme.Panel};
    private readonly string icon,title,subtitle;
    internal Card(string title,string? subtitle=null,string icon="")
    {
        this.title=title;this.subtitle=subtitle??"";this.icon=icon;
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Theme.Panel;Padding=new Padding(16,12,16,14);Margin=new Padding(0,0,14,14);
        header.Height=Theme.Dpi(this.subtitle.Length>0?52:36);
        Actions.Dock=DockStyle.Right;header.Controls.Add(Actions);
        header.Paint+=(_,e)=>{
            var g=e.Graphics;int x=0;
            if(this.icon.Length>0){Glyph.Draw(g,this.icon,new Rectangle(0,Theme.Dpi(2),Theme.Dpi(18),Theme.Dpi(18)),Theme.AccentText);x=Theme.Dpi(26);}
            TextRenderer.DrawText(g,this.title,Theme.Title,new Point(x,0),Theme.Text,TextFormatFlags.NoPrefix);
            if(this.subtitle.Length>0)
                TextRenderer.DrawText(g,this.subtitle,Theme.Small,new Rectangle(x,Theme.Dpi(24),Math.Max(1,header.Width-x-Actions.Width-8),Theme.Dpi(18)),Theme.Muted,
                    TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        };
        Controls.Add(Body);Controls.Add(header);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.OpaqueParent(this));
        Theme.FillRound(e.Graphics,new RectangleF(0.5f,0.5f,Width-1.5f,Height-1.5f),10,Theme.Panel,Theme.Border);
    }
}

/// <summary>Transient confirmation in the bottom-right corner. Click to dismiss.</summary>
internal sealed class Toast:Control
{
    private readonly System.Windows.Forms.Timer timer=new(){Interval=4200};
    private Tone tone=Tone.Info;
    internal Toast()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        Visible=false;Font=Theme.Body;Cursor=Cursors.Hand;
        timer.Tick+=(_,_)=>{timer.Stop();Visible=false;};
        Click+=(_,_)=>{timer.Stop();Visible=false;};
    }
    internal void Show(string text,Tone next)
    {
        tone=next;Text=text;
        var size=TextRenderer.MeasureText(text,Font,new Size(Theme.Dpi(380),0),TextFormatFlags.WordBreak);
        Size=new Size(Math.Min(Theme.Dpi(460),size.Width+Theme.Dpi(64)),Math.Max(Theme.Dpi(46),size.Height+Theme.Dpi(26)));
        using(var path=Theme.Round(new RectangleF(0,0,Width,Height),10))Region=new Region(path);
        Reposition();Visible=true;BringToFront();Invalidate();timer.Stop();timer.Start();
    }
    internal void Reposition(){if(Parent is {} p)Location=new Point(Math.Max(0,p.ClientSize.Width-Width-Theme.Dpi(20)),Math.Max(0,p.ClientSize.Height-Height-Theme.Dpi(44)));}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(Theme.Raised);g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(Theme.Blend(Theme.ToneText(tone),Theme.Border,0.55f),2))g.DrawPath(pen,Theme.Round(new RectangleF(1,1,Width-2,Height-2),10));
        int s=Theme.Dpi(20);
        Glyph.Draw(g,Theme.ToneIcon(tone),new Rectangle(Theme.Dpi(14),(Height-s)/2,s,s),Theme.ToneText(tone));
        TextRenderer.DrawText(g,Text,Font,new Rectangle(Theme.Dpi(44),0,Width-Theme.Dpi(56),Height),Theme.Text,
            TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
    }
    protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
}

/// <summary>Vertical stack whose children always span its width (option rows, agent cards).</summary>
internal sealed class StackPanel:FlowLayoutPanel
{
    private bool fitting;
    internal StackPanel()
    {
        FlowDirection=FlowDirection.TopDown;WrapContents=false;AutoScroll=true;Dock=DockStyle.Fill;
        BackColor=Theme.Panel;Padding=Padding.Empty;Margin=Padding.Empty;
    }
    protected override void OnResize(EventArgs eventargs){base.OnResize(eventargs);Fit();}
    protected override void OnControlAdded(ControlEventArgs e){base.OnControlAdded(e);Fit();}
    internal void Fit()
    {
        if(fitting)return;fitting=true;
        try
        {
            var width=ClientSize.Width-Padding.Horizontal-1;
            foreach(Control c in Controls){var w=Math.Max(60,width-c.Margin.Horizontal);if(c.Width!=w)c.Width=w;}
        }
        finally{fitting=false;}
    }
}

/// <summary>Formatted, read-only detail views (labels, values, sections) instead of raw text dumps.</summary>
internal sealed class RichWriter
{
    private readonly RichTextBox box;
    internal RichWriter(RichTextBox box){this.box=box;}
    private RichWriter Append(string text,Font font,Color color,int indent=0)
    {
        box.SelectionStart=box.TextLength;box.SelectionLength=0;
        box.SelectionFont=font;box.SelectionColor=color;box.SelectionIndent=indent;
        box.AppendText(text);return this;
    }
    internal RichWriter Title(string text,Color? color=null)=>Append(text+"\n",Theme.Title,color??Theme.Text);
    internal RichWriter Subtitle(string text,Color? color=null)=>Append(text+"\n",Theme.Small,color??Theme.Muted);
    internal RichWriter Section(string text)=>Append("\n"+text.ToUpperInvariant()+"\n",Theme.Caption,Theme.Muted);
    internal RichWriter Field(string label,string? value,Color? color=null)
        =>Append(label+"\t",Theme.Small,Theme.Muted).Append((string.IsNullOrWhiteSpace(value)?"—":value)+"\n",Theme.Body,color??Theme.Text);
    internal RichWriter Line(string text,Color? color=null)=>Append(text+"\n",Theme.Body,color??Theme.Text);
    internal RichWriter Note(string text)=>Append(text+"\n",Theme.Small,Theme.Muted);
    internal RichWriter Bullet(string text,Color? dot=null,Color? color=null)
        =>Append("●  ",Theme.Small,dot??Theme.Muted,4).Append(text+"\n",Theme.Body,color??Theme.Text,4);
    internal RichWriter Code(string text,Color? color=null)=>Append(text+"\n",Theme.Mono,color??Theme.Text);
    internal RichWriter Gap()=>Append("\n",Theme.Small,Theme.Muted);
    /// <summary>Re-renders only when the signature changes, so periodic refreshes never flicker.</summary>
    internal static void Show(RichTextBox box,string signature,Action<RichWriter> build)
    {
        if(box.Tag as string==signature)return;
        box.Tag=signature;box.SuspendLayout();box.Clear();
        box.SelectionTabs=new[]{Theme.Dpi(136)};
        build(new RichWriter(box));
        box.SelectionStart=0;box.SelectionLength=0;box.ScrollToCaret();box.ResumeLayout();
    }
}

internal sealed record Kpi(string Key,string Icon,string Label,string Value,string Sub,Tone Tone,string Page,string Tip);

/// <summary>Clickable summary tiles at the top of Home.</summary>
internal sealed class KpiStrip:Control
{
    private Kpi[] tiles=[];private int hot=-1;
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
    internal event Action<Kpi>? Activated;
    internal KpiStrip()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        Cursor=Cursors.Hand;Dock=DockStyle.Fill;Margin=Padding.Empty;
    }
    internal void SetTiles(Kpi[] next){if(tiles.SequenceEqual(next))return;tiles=next;Invalidate();}
    private Rectangle Tile(int i)
    {
        int gap=Theme.Dpi(10),w=(Width-gap*(tiles.Length-1))/Math.Max(1,tiles.Length);
        return new Rectangle(i*(w+gap),0,w,Height-Theme.Dpi(8));
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);int i=-1;
        for(int n=0;n<tiles.Length;n++)if(Tile(n).Contains(e.Location))i=n;
        if(i!=hot){hot=i;Theme.Tips.SetToolTip(this,i>=0?tiles[i].Tip:"");Invalidate();}
    }
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        for(int n=0;n<tiles.Length;n++)if(Tile(n).Contains(e.Location)){Activated?.Invoke(tiles[n]);return;}
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;var parent=Theme.OpaqueParent(this);g.Clear(parent);
        for(int i=0;i<tiles.Length;i++)
        {
            var t=tiles[i];var r=Tile(i);var fill=i==hot?Theme.Raised:Theme.Panel;
            Theme.FillRound(g,r,9,fill,i==hot?Theme.Blend(Theme.ToneText(t.Tone),Theme.Border,0.40f):Theme.Border);
            int pad=Theme.Dpi(13),chip=Theme.Dpi(30);
            var chipRect=new Rectangle(r.X+pad,r.Y+pad,chip,chip);
            var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var b=new SolidBrush(Theme.ToneSurface(t.Tone,fill)))g.FillEllipse(b,chipRect);
            g.SmoothingMode=smoothing;
            Glyph.Draw(g,t.Icon,Rectangle.Inflate(chipRect,-Theme.Dpi(7),-Theme.Dpi(7)),Theme.ToneText(t.Tone==Tone.Neutral?Tone.Accent:t.Tone));
            int tx=chipRect.Right+Theme.Dpi(10),tw=Math.Max(1,r.Right-tx-pad);
            TextRenderer.DrawText(g,t.Label.ToUpperInvariant(),Theme.Caption,new Rectangle(tx,r.Y+pad-Theme.Dpi(2),tw,Theme.Dpi(15)),Theme.Muted,F);
            TextRenderer.DrawText(g,t.Value,Theme.Display,new Rectangle(tx,r.Y+pad+Theme.Dpi(11),tw,Theme.Dpi(34)),Theme.Text,F);
            TextRenderer.DrawText(g,t.Sub,Theme.Small,new Rectangle(r.X+pad,r.Bottom-pad-Theme.Dpi(15),Math.Max(1,r.Width-pad*2),Theme.Dpi(18)),
                Theme.ToneText(t.Tone==Tone.Neutral?Tone.Muted:t.Tone),F);
        }
    }
}

internal enum FeedKind { Message, Edit, Command, Job, Task, Candidate, Git, Error }

/// <summary>One entry of the unified timeline (message, edit, command, job, task, candidate, checkpoint).</summary>
internal sealed record FeedItem(string Key,DateTimeOffset At,FeedKind Kind,string? ActorId,string Actor,string Icon,Tone Tone,
    string Title,string Detail,string? Badge=null,Tone BadgeTone=Tone.Neutral,int Added=-1,int Removed=-1,object? Source=null);

/// <summary>Owner-drawn unified activity feed: avatar, coloured author, kind icon, detail, +/− counts, badges.</summary>
internal sealed class FeedList:ListBox
{
    private List<FeedItem> items=[];private int hot=-1;private string signature="";
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    // EndEllipsis makes MeasureText(Size.Empty) report a bogus tiny width, so measure without it.
    private const TextFormatFlags FM=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    internal event Action<FeedItem>? Activated;
    internal string EmptyText="Nothing has happened yet";
    internal string EmptyHint="";
    internal FeedItem? Current=>SelectedIndex>=0&&SelectedIndex<items.Count?items[SelectedIndex]:null;
    internal FeedList()
    {
        DrawMode=DrawMode.OwnerDrawFixed;ItemHeight=Math.Min(255,Theme.Dpi(54));BorderStyle=BorderStyle.None;IntegralHeight=false;
        BackColor=Theme.Panel;ForeColor=Theme.Text;Font=Theme.Body;Dock=DockStyle.Fill;
        NativeAppearance.DarkControl(this);
        MouseMove+=(_,e)=>SetHot(IndexFromPoint(e.Location));
        MouseLeave+=(_,_)=>SetHot(-1);
        DoubleClick+=(_,_)=>{if(Current is {} c)Activated?.Invoke(c);};
        MouseClick+=(_,e)=>{var i=IndexFromPoint(e.Location);if(i>=0&&i<items.Count&&e.X>=Width-Theme.Dpi(46))Activated?.Invoke(items[i]);};
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&Current is {} c){e.SuppressKeyPress=true;Activated?.Invoke(c);}};
        Theme.Tips.SetToolTip(this,"Double-click, press Enter or click › to open the item where it lives.");
    }
    private void SetHot(int i)
    {
        if(i==hot)return;var old=hot;hot=i;
        if(old>=0&&old<Items.Count)Invalidate(GetItemRectangle(old));
        if(hot>=0&&hot<Items.Count)Invalidate(GetItemRectangle(hot));
    }
    internal void SetItems(List<FeedItem> next)
    {
        var sig=string.Join("|",next.Select(i=>i.Key+":"+i.Badge+":"+(int)i.Tone+":"+i.Title));
        if(sig==signature){Invalidate();return;}
        signature=sig;var key=Current?.Key;var top=TopIndex;
        BeginUpdate();
        try
        {
            items=next;Items.Clear();
            foreach(var i in next)Items.Add(i.Key);
            hot=-1;
            if(key is not null){var idx=next.FindIndex(i=>i.Key==key);if(idx>=0)SelectedIndex=idx;}
            if(top>0&&top<Items.Count)TopIndex=top;
        }
        finally{EndUpdate();}
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var g=e.Graphics;var r=e.Bounds;
        if(e.Index<0||e.Index>=items.Count){using var empty=new SolidBrush(Theme.Panel);g.FillRectangle(empty,r);return;}
        var it=items[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0,isHot=e.Index==hot;
        var bg=selected?Theme.Selection:isHot?Theme.Blend(Theme.NeutralHover,Theme.Panel,0.75f):Theme.Panel;
        using(var b=new SolidBrush(bg))g.FillRectangle(b,r);
        using(var line=new Pen(Theme.Blend(Theme.Border,Theme.Panel,0.55f)))g.DrawLine(line,r.X+Theme.Dpi(56),r.Bottom-1,r.Right-8,r.Bottom-1);
        int pad=Theme.Dpi(12),av=Theme.Dpi(30);
        var avatar=new Rectangle(r.X+pad,r.Y+(r.Height-av)/2,av,av);
        if(it.ActorId is not null&&it.Actor.Length>0)Theme.DrawAvatar(g,avatar,it.Actor,it.ActorId);
        else
        {
            var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var chip=new SolidBrush(Theme.ToneSurface(it.Tone,bg)))g.FillEllipse(chip,avatar);
            g.SmoothingMode=smoothing;
            Glyph.Draw(g,it.Icon,Rectangle.Inflate(avatar,-Theme.Dpi(8),-Theme.Dpi(8)),Theme.ToneText(it.Tone==Tone.Neutral?Tone.Muted:it.Tone));
        }
        int x=avatar.Right+Theme.Dpi(12),right=r.Right-pad-(isHot||selected?Theme.Dpi(24):0);
        int top=r.Y+Theme.Dpi(7),lineH=Theme.Dpi(20);
        var ago=Fmt.Ago(it.At);var agoWidth=TextRenderer.MeasureText(g,ago,Theme.Small,Size.Empty,FM).Width;
        TextRenderer.DrawText(g,ago,Theme.Small,new Rectangle(right-agoWidth,top,agoWidth+2,lineH),Theme.Faint,F);
        int titleRight=right-agoWidth-Theme.Dpi(10),tx=x;
        if(it.ActorId is not null)
        {
            int s=Theme.Dpi(14);
            Glyph.Draw(g,it.Icon,new Rectangle(tx,top+(lineH-s)/2,s,s),Theme.ToneText(it.Tone==Tone.Neutral?Tone.Muted:it.Tone));tx+=Theme.Dpi(20);
        }
        if(it.Actor.Length>0)
        {
            var w=TextRenderer.MeasureText(g,it.Actor,Theme.Bold,Size.Empty,FM).Width;
            TextRenderer.DrawText(g,it.Actor,Theme.Bold,new Rectangle(tx,top,Math.Max(1,titleRight-tx),lineH),it.ActorId is null?Theme.Text:AgentColors.For(it.ActorId),F);
            tx+=w+Theme.Dpi(5);
        }
        TextRenderer.DrawText(g,it.Title,Theme.Body,new Rectangle(tx,top,Math.Max(1,titleRight-tx),lineH),it.Tone==Tone.Danger?Theme.ErrorText:Theme.Text,F);
        int y2=top+lineH+Theme.Dpi(1),detailRight=right;
        if(it.Added>=0||it.Removed>=0)
        {
            var minus="−"+Math.Max(0,it.Removed);var plus="+"+Math.Max(0,it.Added);
            var mw=TextRenderer.MeasureText(g,minus,Theme.SmallBold,Size.Empty,FM).Width;var pw=TextRenderer.MeasureText(g,plus,Theme.SmallBold,Size.Empty,FM).Width;
            TextRenderer.DrawText(g,minus,Theme.SmallBold,new Rectangle(right-mw,y2,mw+2,lineH),Theme.RemovedText,F);
            TextRenderer.DrawText(g,plus,Theme.SmallBold,new Rectangle(right-mw-pw-Theme.Dpi(6),y2,pw+2,lineH),Theme.AddedText,F);
            detailRight=right-mw-pw-Theme.Dpi(14);
        }
        if(it.Badge is {Length:>0})
        {
            var size=Theme.MeasurePill(it.Badge,null,false,Theme.Dpi(18));
            Theme.DrawPill(g,new Rectangle(detailRight-size.Width,y2+(lineH-size.Height)/2,size.Width,size.Height),it.Badge,it.BadgeTone,null,false,bg);
            detailRight-=size.Width+Theme.Dpi(8);
        }
        TextRenderer.DrawText(g,it.Detail,Theme.Small,new Rectangle(x,y2,Math.Max(1,detailRight-x-Theme.Dpi(4)),lineH),Theme.Muted,F);
        if(isHot||selected)
        {
            int s=Theme.Dpi(16);
            Glyph.Draw(g,"chevron-right",new Rectangle(r.Right-pad-s,r.Y+(r.Height-s)/2,s,s),Theme.Muted);
        }
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg==0x000F&&items.Count==0&&IsHandleCreated)
        {
            using var g=Graphics.FromHwnd(Handle);
            int top=Theme.Dpi(40),width=Math.Max(10,ClientSize.Width-40);
            TextRenderer.DrawText(g,EmptyText,Theme.Title,new Rectangle(20,top,width,Theme.Dpi(26)),Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            if(EmptyHint.Length>0)
                TextRenderer.DrawText(g,EmptyHint,Theme.Small,new Rectangle(20,top+Theme.Dpi(28),width,Theme.Dpi(80)),Theme.Faint,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        }
    }
}

internal sealed record AgentSummary(BoardAgent Agent,string? Task,int Edits,int Added,int Removed,int ActiveJobs,int Errors,FeedItem[] Recent);

/// <summary>Collapsible, live agent card: presence, role, current task; expands to stats, recent work and quick actions.</summary>
internal sealed class AgentCard:Control
{
    private readonly RamcaButton message,permissions,resume;
    private bool hover;
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    private const TextFormatFlags FM=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    internal AgentSummary Data{get;private set;}
    internal bool Expanded{get;private set;}
    internal event Action<AgentCard>? Toggled;
    private static int Head=>Theme.Dpi(58);
    internal AgentCard(AgentSummary data,bool expanded,Action<BoardAgent> onMessage,Action<BoardAgent> onPermissions,Action<BoardAgent> onResume)
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        Data=data;Expanded=expanded;Margin=new Padding(0,0,0,Theme.Dpi(8));Cursor=Cursors.Hand;Font=Theme.Body;
        message=Theme.Button("Message",()=>onMessage(Data.Agent),"chat",ButtonKind.Secondary,"Open a private conversation with this agent");
        message.AutoSize=false;message.Size=message.GetPreferredSize(Size.Empty);
        permissions=Theme.IconButton("shield",()=>onPermissions(Data.Agent),"Permissions — restrict shell, edits, Git, tasks and more",ButtonKind.Secondary);
        resume=Theme.IconButton("link",()=>onResume(Data.Agent),"Copy a resume invitation that reattaches this identity in a new chat",ButtonKind.Secondary);
        Controls.Add(message);Controls.Add(permissions);Controls.Add(resume);
        Theme.Tips.SetToolTip(this,"Click to expand or collapse this agent's recent work");
        Relayout();
    }
    internal void Update(AgentSummary data){Data=data;Relayout();Invalidate();}
    private int ExpandedHeight=>Head+Theme.Dpi(28)+Theme.Dpi(21)*Math.Max(1,Math.Min(4,Data.Recent.Length))+Theme.Dpi(52);
    private void Relayout()
    {
        var h=Expanded?ExpandedHeight:Head;if(Height!=h)Height=h;
        foreach(Control b in Controls)b.Visible=Expanded;
        if(!Expanded)return;
        int y=Height-Theme.Dpi(44),x=Theme.Dpi(12);
        message.Location=new Point(x,y);x+=message.Width+Theme.Dpi(6);
        permissions.Location=new Point(x,y);x+=permissions.Width+Theme.Dpi(6);
        resume.Location=new Point(x,y);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if(e.Y>Head)return;
        Expanded=!Expanded;Relayout();Invalidate();Toggled?.Invoke(this);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;var parent=Theme.OpaqueParent(this);g.Clear(parent);
        var a=Data.Agent;var (presence,presenceTone)=Fmt.Presence(a.LastSeenAt);
        var fill=hover?Theme.Raised:Theme.Panel;
        Theme.FillRound(g,new Rectangle(0,0,Width-1,Height-1),9,fill,Theme.Border);
        int pad=Theme.Dpi(12),av=Theme.Dpi(34);
        var avatar=new Rectangle(pad,(Head-av)/2,av,av);Theme.DrawAvatar(g,avatar,a.Name,a.Id);
        var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var ring=new SolidBrush(fill))g.FillEllipse(ring,avatar.Right-Theme.Dpi(12),avatar.Bottom-Theme.Dpi(12),Theme.Dpi(13),Theme.Dpi(13));
        using(var dot=new SolidBrush(Theme.ToneText(presenceTone)))g.FillEllipse(dot,avatar.Right-Theme.Dpi(10),avatar.Bottom-Theme.Dpi(10),Theme.Dpi(9),Theme.Dpi(9));
        g.SmoothingMode=smoothing;
        int x=avatar.Right+Theme.Dpi(10),chevronX=Width-pad-Theme.Dpi(16);
        var nameWidth=TextRenderer.MeasureText(g,a.Name,Theme.Bold,Size.Empty,FM).Width;
        TextRenderer.DrawText(g,a.Name,Theme.Bold,new Rectangle(x,Theme.Dpi(9),Math.Max(1,chevronX-x),Theme.Dpi(20)),Theme.Text,F);
        int pillX=Math.Min(x+nameWidth+Theme.Dpi(8),Math.Max(x,chevronX-Theme.Dpi(70)));
        Theme.DrawPill(g,new Rectangle(pillX,Theme.Dpi(10),Math.Max(24,chevronX-pillX-Theme.Dpi(4)),Theme.Dpi(18)),Fmt.Role(a.Role),Fmt.RoleTone(a.Role),null,false,fill);
        var task=Data.Task is null?"No active task":Data.Task;
        TextRenderer.DrawText(g,presence+"  ·  "+task,Theme.Small,new Rectangle(x,Theme.Dpi(31),Math.Max(1,chevronX-x),Theme.Dpi(18)),Theme.Muted,F);
        Glyph.Draw(g,Expanded?"chevron-up":"chevron-down",new Rectangle(chevronX,(Head-Theme.Dpi(16))/2,Theme.Dpi(16),Theme.Dpi(16)),Theme.Muted);
        if(!Expanded)return;
        using(var line=new Pen(Theme.Border))g.DrawLine(line,pad,Head-1,Width-pad,Head-1);
        int sx=pad,sy=Head+Theme.Dpi(5),lh=Theme.Dpi(20);
        void Segment(string text,Color color,Font font)
        {
            var w=TextRenderer.MeasureText(g,text,font,Size.Empty,FM).Width;
            TextRenderer.DrawText(g,text,font,new Rectangle(sx,sy,w+2,lh),color,F);sx+=w+Theme.Dpi(10);
        }
        Segment(Fmt.Plural(Data.Edits,"edit"),Theme.Text,Theme.SmallBold);
        Segment("+"+Data.Added,Theme.AddedText,Theme.SmallBold);
        Segment("−"+Data.Removed,Theme.RemovedText,Theme.SmallBold);
        Segment(Fmt.Plural(Data.ActiveJobs,"active job"),Data.ActiveJobs>0?Theme.AccentText:Theme.Muted,Theme.SmallBold);
        Segment(Fmt.Plural(Data.Errors,"error"),Data.Errors>0?Theme.ErrorText:Theme.Muted,Theme.SmallBold);
        int y=Head+Theme.Dpi(28);
        if(Data.Recent.Length==0)TextRenderer.DrawText(g,"No recent activity in this snapshot",Theme.Small,new Rectangle(pad,y,Width-pad*2,lh),Theme.Faint,F);
        foreach(var item in Data.Recent.Take(4))
        {
            var time=Fmt.Time(item.At);var tw=TextRenderer.MeasureText(g,time,Theme.Small,Size.Empty,FM).Width;
            TextRenderer.DrawText(g,time,Theme.Small,new Rectangle(pad,y,tw+2,lh),Theme.Faint,F);
            int s=Theme.Dpi(13),ix=pad+tw+Theme.Dpi(8);
            Glyph.Draw(g,item.Icon,new Rectangle(ix,y+(lh-s)/2,s,s),Theme.ToneText(item.Tone==Tone.Neutral?Tone.Muted:item.Tone));
            TextRenderer.DrawText(g,item.Title+(item.Detail.Length>0?" — "+item.Detail:""),Theme.Small,new Rectangle(ix+s+Theme.Dpi(6),y,Math.Max(1,Width-ix-s-pad-Theme.Dpi(6)),lh),
                item.Tone==Tone.Danger?Theme.ErrorText:Theme.Text,F);
            y+=Theme.Dpi(21);
        }
    }
}

/// <summary>One lane of the task board. Cards show title, owner, lease and revision.</summary>
internal sealed class TaskColumn:Panel
{
    private readonly ListBox list=new(){DrawMode=DrawMode.OwnerDrawFixed,BorderStyle=BorderStyle.None,IntegralHeight=false,Dock=DockStyle.Fill};
    private readonly Panel header=new BufferedPanel{Dock=DockStyle.Top};
    private readonly Label empty;
    private List<BoardTask> tasks=[];
    private readonly string title;private readonly Tone tone;private readonly Func<string,string> agentName;
    private int hot=-1;private bool suppress;
    private const TextFormatFlags F=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    private const TextFormatFlags FM=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
    internal event Action<BoardTask>? Picked,Activated;
    internal BoardTask? Current=>list.SelectedIndex>=0&&list.SelectedIndex<tasks.Count?tasks[list.SelectedIndex]:null;
    internal int Count=>tasks.Count;
    internal TaskColumn(string title,Tone tone,string emptyText,Func<string,string> agentName)
    {
        this.title=title;this.tone=tone;this.agentName=agentName;
        Dock=DockStyle.Fill;BackColor=Theme.Base;Padding=new Padding(4,0,4,0);Margin=Padding.Empty;
        header.Height=Theme.Dpi(36);header.BackColor=Theme.Base;header.Paint+=PaintHeader;
        list.BackColor=Theme.Base;list.ItemHeight=Math.Min(255,Theme.Dpi(78));NativeAppearance.DarkControl(list);
        list.DrawItem+=DrawCard;
        list.SelectedIndexChanged+=(_,_)=>{if(!suppress&&Current is {} t)Picked?.Invoke(t);};
        list.DoubleClick+=(_,_)=>{if(Current is {} t)Activated?.Invoke(t);};
        list.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&Current is {} t){e.SuppressKeyPress=true;Activated?.Invoke(t);}};
        list.MouseMove+=(_,e)=>SetHot(list.IndexFromPoint(e.Location));
        list.MouseLeave+=(_,_)=>SetHot(-1);
        Theme.Tips.SetToolTip(list,"Select a task to see details and actions. Double-click to manage it.");
        empty=Theme.Label(emptyText,true,Theme.Small);empty.AutoSize=false;empty.Dock=DockStyle.Top;empty.Height=Theme.Dpi(44);
        empty.TextAlign=ContentAlignment.MiddleCenter;empty.ForeColor=Theme.Faint;
        Controls.Add(list);Controls.Add(empty);Controls.Add(header);
    }
    private void SetHot(int i)
    {
        if(i==hot)return;var old=hot;hot=i;
        if(old>=0&&old<list.Items.Count)list.Invalidate(list.GetItemRectangle(old));
        if(hot>=0&&hot<list.Items.Count)list.Invalidate(list.GetItemRectangle(hot));
    }
    internal void SetTasks(IReadOnlyList<BoardTask> next)
    {
        empty.Visible=next.Count==0;
        if(tasks.SequenceEqual(next)){list.Invalidate();header.Invalidate();return;}
        var key=Current?.Id;suppress=true;list.BeginUpdate();
        try
        {
            tasks=next.ToList();list.Items.Clear();
            foreach(var t in tasks)list.Items.Add(t.Id);
            hot=-1;
            if(key is not null){var i=tasks.FindIndex(t=>t.Id==key);if(i>=0)list.SelectedIndex=i;}
        }
        finally{list.EndUpdate();suppress=false;}
        header.Invalidate();
    }
    internal void ClearSelection(){suppress=true;list.ClearSelected();suppress=false;}
    internal bool SelectTask(string id)
    {
        var i=tasks.FindIndex(t=>t.Id==id);if(i<0)return false;
        list.SelectedIndex=i;list.Focus();return true;
    }
    private void PaintHeader(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(Theme.Base);
        int d=Theme.Dpi(9),y=(header.Height-d)/2;
        var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var b=new SolidBrush(Theme.ToneText(tone)))g.FillEllipse(b,Theme.Dpi(4),y,d,d);
        g.SmoothingMode=smoothing;
        var label=title.ToUpperInvariant();var width=TextRenderer.MeasureText(g,label,Theme.SmallBold,Size.Empty,FM).Width;
        TextRenderer.DrawText(g,label,Theme.SmallBold,new Rectangle(Theme.Dpi(19),0,width+4,header.Height),Theme.Text,F);
        Theme.DrawPill(g,new Rectangle(Theme.Dpi(25)+width,(header.Height-Theme.Dpi(18))/2,Theme.Dpi(44),Theme.Dpi(18)),tasks.Count.ToString(),Tone.Neutral,null,false,Theme.Base);
    }
    private static string Lease(DateTimeOffset lease)
    {
        var left=lease-DateTimeOffset.UtcNow;
        return left<=TimeSpan.Zero?"lease expired":left.TotalMinutes<60?$"{(int)Math.Ceiling(left.TotalMinutes)}m left":$"{(int)left.TotalHours}h left";
    }
    private void DrawCard(object? sender,DrawItemEventArgs e)
    {
        var g=e.Graphics;
        using(var background=new SolidBrush(Theme.Base))g.FillRectangle(background,e.Bounds);
        if(e.Index<0||e.Index>=tasks.Count)return;
        var t=tasks[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0,isHot=e.Index==hot;
        var r=new Rectangle(e.Bounds.X+2,e.Bounds.Y+3,e.Bounds.Width-5,e.Bounds.Height-7);
        Theme.FillRound(g,r,7,selected?Theme.Selection:isHot?Theme.Raised:Theme.Panel,selected?Theme.Accent:Theme.Border);
        using(var stripe=new SolidBrush(Theme.ToneText(tone)))g.FillRectangle(stripe,r.X+1,r.Y+Theme.Dpi(9),3,Math.Max(4,r.Height-Theme.Dpi(18)));
        int x=r.X+Theme.Dpi(12),w=Math.Max(10,r.Width-Theme.Dpi(20));
        TextRenderer.DrawText(g,t.Title,Theme.Bold,new Rectangle(x,r.Y+Theme.Dpi(7),w,Theme.Dpi(38)),Theme.Text,TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        int y=r.Bottom-Theme.Dpi(25);
        if(t.OwnerId is {} owner)
        {
            var name=agentName(owner);
            Theme.DrawAvatar(g,new Rectangle(x,y+Theme.Dpi(1),Theme.Dpi(18),Theme.Dpi(18)),name,owner);
            TextRenderer.DrawText(g,name,Theme.Small,new Rectangle(x+Theme.Dpi(24),y,w/2,Theme.Dpi(20)),AgentColors.For(owner),F);
        }
        else TextRenderer.DrawText(g,"Unassigned",Theme.Small,new Rectangle(x,y,w/2,Theme.Dpi(20)),Theme.Muted,F);
        var meta=(t.Status=="in_progress"&&t.LeaseUntil is {} lease?Lease(lease)+"  ·  ":"")+"rev "+t.Revision;
        TextRenderer.DrawText(g,meta,Theme.Small,new Rectangle(x,y,w,Theme.Dpi(20)),Theme.Faint,F|TextFormatFlags.Right);
    }
}
