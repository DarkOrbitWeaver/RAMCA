using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Ramca.Desktop;

/// <summary>Semantic intent shared by buttons, pills, icons, banners and status text.</summary>
internal enum Tone { Neutral, Accent, Success, Warning, Danger, Info, Muted }

/// <summary>Visual weight of a button. Each view should expose at most one Primary action.</summary>
internal enum ButtonKind { Secondary, Primary, Ghost, Danger, Success, Warning }

// Design tokens. The palette and compact sizing follow the RAMCA design system;
// semantic tones give every state (ok, running, attention, destructive) one consistent colour.
internal static class Theme
{
    internal static Color C(string hex)=>ColorTranslator.FromHtml(hex);
    internal static Color OpaqueParent(Control c){for(var p=c.Parent;p is not null;p=p.Parent)if(p.BackColor.A==255)return p.BackColor;return Panel;}
    internal static Color Base=C("#0e0e11"), Bar=C("#111115"), Panel=C("#141418"),
        Raised=C("#1a1a20"), Border=C("#26262e"), Text=C("#e6e6ea"), Muted=C("#9a9aa6"),
        Accent=C("#3a74c4"), AccentText=C("#8fb8ee"), Selection=C("#182234"),
        Success=C("#5fc58a"), Warning=C("#e8b64f"), Error=C("#e5646e"), Info=C("#5aa9e6");
    internal static string Preset{get;private set;}="graphite";
    internal static bool Light=>Preset=="light";
    internal static Color AccentHover=C("#4787d7"),NeutralHover=C("#24242d"),ApprovalSurface=C("#221c0f");
    internal static Color AddedSurface=C("#12261a"),RemovedSurface=C("#2a161a");
    internal static Color AddedText=>Light?C("#23673c"):Success;
    internal static Color RemovedText=>Light?C("#a22d39"):Error;
    internal static Color WarningText=>Light?C("#855b0e"):Warning;
    internal static Color SuccessText=>Light?C("#23673c"):Success;
    internal static Color ErrorText=>Light?C("#a22d39"):Error;
    internal static Color InfoText=>Light?C("#1d5d99"):Info;
    /// <summary>Very quiet text: timestamps, separators, hints.</summary>
    internal static Color Faint=>Blend(Muted,Panel,0.72f);

    // Loaded before controls exist so native HWNDs and rich-text formatting
    // never retain old palette colors. Explicit restart preserves active jobs.
    internal static void ApplyPreset(string? preset)
    {
        Preset=preset is "violet" or "mono" or "light"?preset:"graphite";
        var palette=Preset switch
        {
            "violet"=>new[]{"#0d0c13","#11101a","#15131f","#1c1929","#262338","#e6e6ea","#9a9aa6","#54489e","#b8acee","#25203d","#6959b6","#28233c"},
            "mono"=>new[]{"#0f0f10","#121213","#161617","#1d1d1f","#2a2a2c","#e6e6ea","#9a9aa6","#5a606b","#b9c2cf","#24262b","#6f7785","#29292b"},
            "light"=>new[]{"#f6f6f8","#ededf1","#ffffff","#ebebf0","#d9d9e0","#1c1c22","#5c5c68","#2f64b0","#24579e","#dde8f8","#3c74c4","#e2e2e8"},
            _=>new[]{"#0e0e11","#111115","#141418","#1a1a20","#26262e","#e6e6ea","#9a9aa6","#3a74c4","#8fb8ee","#182234","#4787d7","#24242d"}
        };
        Base=C(palette[0]);Bar=C(palette[1]);Panel=C(palette[2]);Raised=C(palette[3]);Border=C(palette[4]);Text=C(palette[5]);
        Muted=C(palette[6]);Accent=C(palette[7]);AccentText=C(palette[8]);Selection=C(palette[9]);AccentHover=C(palette[10]);NeutralHover=C(palette[11]);
        ApprovalSurface=C(Light?"#fff2d7":"#221c0f");AddedSurface=C(Light?"#e1f3e7":"#12261a");RemovedSurface=C(Light?"#f9e3e6":"#2a161a");
        Info=C(Light?"#1d5d99":"#5aa9e6");
    }

    internal static Color Blend(Color fg,Color bg,float amount)=>Color.FromArgb(
        Math.Clamp((int)(bg.R+(fg.R-bg.R)*amount),0,255),
        Math.Clamp((int)(bg.G+(fg.G-bg.G)*amount),0,255),
        Math.Clamp((int)(bg.B+(fg.B-bg.B)*amount),0,255));
    internal static Color ToneText(Tone tone)=>tone switch
    {
        Tone.Accent=>AccentText, Tone.Success=>SuccessText, Tone.Warning=>WarningText,
        Tone.Danger=>ErrorText, Tone.Info=>InfoText, Tone.Muted=>Muted, _=>Text
    };
    /// <summary>Soft tinted background used behind pills, badges and icon chips.</summary>
    internal static Color ToneSurface(Tone tone,Color? over=null)=>tone is Tone.Neutral or Tone.Muted
        ?Blend(Text,over??Panel,Light?0.07f:0.09f)
        :Blend(ToneText(tone),over??Panel,Light?0.13f:0.18f);
    internal static string ToneIcon(Tone tone)=>tone switch
    {
        Tone.Success=>"success", Tone.Danger=>"error", Tone.Warning=>"warning", _=>"info"
    };

    internal static float DpiFactor{get;}=ComputeDpi();
    private static float ComputeDpi(){try{using var g=Graphics.FromHwnd(IntPtr.Zero);return Math.Clamp(g.DpiX/96f,1f,4f);}catch{return 1f;}}
    /// <summary>Scales an owner-drawn measurement (row heights, avatars) with the system DPI.</summary>
    internal static int Dpi(int value)=>(int)Math.Round(value*DpiFactor);

    internal static readonly Font Body=new("Segoe UI",9.75f), Small=new("Segoe UI",8.5f),
        Bold=new("Segoe UI",9.75f,FontStyle.Bold), Heading=new("Segoe UI Semibold",15f),
        Mono=new("Consolas",9.5f), SmallBold=new("Segoe UI Semibold",8.5f),
        Title=new("Segoe UI Semibold",11f), Display=new("Segoe UI Semibold",18f), Caption=new("Segoe UI Semibold",7.75f);

    /// <summary>One shared tooltip provider: every actionable control explains itself.</summary>
    internal static readonly ToolTip Tips=new(){AutoPopDelay=15000,InitialDelay=380,ReshowDelay=90,ShowAlways=true};
    /// <summary>Main-window hook that surfaces "why is this unavailable" in the status bar.</summary>
    internal static Action<string>? BlockedNotice;
    internal static T Tip<T>(T control,string? text) where T:Control
    {
        if(control is RamcaButton b){b.Tip=text;return control;}
        Tips.SetToolTip(control,text??"");
        if(!string.IsNullOrWhiteSpace(text))control.AccessibleDescription=text;
        return control;
    }

    internal static Panel Surface(Color? color=null)=>new BufferedPanel{BackColor=color??Panel,Dock=DockStyle.Fill};
    internal static Label Label(string text,bool muted=false,Font? font=null)=>new()
    {
        Text=text,AutoSize=true,ForeColor=muted?Muted:Text,Font=font??Body,Margin=new Padding(0,4,8,4),UseMnemonic=false
    };
    internal static Label Toned(string text,Tone tone,Font? font=null){var l=Label(text,false,font);l.ForeColor=ToneText(tone);return l;}
    internal static Label Section(string text){var l=Label(text.ToUpperInvariant(),true,Caption);l.Margin=new Padding(2,14,0,6);return l;}
    internal static FlowLayoutPanel Flow(bool vertical=false)=>new()
    {
        AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,
        FlowDirection=vertical?FlowDirection.TopDown:FlowDirection.LeftToRight,
        Margin=Padding.Empty,Padding=Padding.Empty,BackColor=Color.Transparent
    };
    internal static TextBox Input(bool multiline=false,string? placeholder=null)=>new()
    {
        Font=Body,BackColor=Base,ForeColor=Text,BorderStyle=BorderStyle.FixedSingle,
        Multiline=multiline,ScrollBars=multiline?ScrollBars.Vertical:ScrollBars.None,PlaceholderText=placeholder??""
    };
    internal static RichTextBox Reader(bool mono=false)=>new()
    {
        Dock=DockStyle.Fill,ReadOnly=true,BackColor=Panel,ForeColor=Text,
        Font=mono?Mono:Body,BorderStyle=BorderStyle.None,DetectUrls=false,
        WordWrap=!mono,HideSelection=false
    };
    internal static ComboBox Combo()=>new DarkCombo()
    {
        DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,
        BackColor=Raised,ForeColor=Text,Font=Body
    };
    internal static Button Button(string text,Action action,string icon="",bool primary=false)
        =>Button(text,action,icon,primary?ButtonKind.Primary:ButtonKind.Secondary);
    internal static RamcaButton Button(string text,Action action,string icon,ButtonKind kind,string? tip=null)
    {
        var b=new RamcaButton{Text=text,IconKey=icon,Kind=kind,AutoSize=true,MinimumSize=new Size(32,32),AccessibleName=text};
        b.Click+=(_,_)=>action();
        if(tip is not null)b.Tip=tip;
        return b;
    }
    /// <summary>Square, icon-only button. The tooltip doubles as the accessible name.</summary>
    internal static RamcaButton IconButton(string icon,Action action,string tip,ButtonKind kind=ButtonKind.Ghost)
    {
        var b=Button("",action,icon,kind,tip);
        b.IconOnly=true;b.AccessibleName=tip;b.AutoSize=false;b.Size=new Size(32,32);
        return b;
    }

    internal const int Fill=-1, Auto=-2;
    private static SizeType Kind(int v)=>v==Auto?SizeType.AutoSize:v<0?SizeType.Percent:SizeType.Absolute;
    private static float Amount(int v)=>v==Auto?0:v<0?100:v;
    /// <summary>Single-column table. Positive = pixels, Fill (-1) = remaining space, Auto (-2) = content size.</summary>
    internal static TableLayoutPanel Rows(params int[] heights)
    {
        var p=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,Margin=Padding.Empty,Padding=Padding.Empty};
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(var h in heights)p.RowStyles.Add(new RowStyle(Kind(h),Amount(h)));
        return p;
    }
    /// <summary>Single-row table. Positive = pixels, Fill (-1) = remaining space, Auto (-2) = content size.</summary>
    internal static TableLayoutPanel Cols(params int[] widths)
    {
        var p=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=widths.Length,RowCount=1,Margin=Padding.Empty,Padding=Padding.Empty};
        p.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        foreach(var w in widths)p.ColumnStyles.Add(new ColumnStyle(Kind(w),Amount(w)));
        return p;
    }
    internal static SplitContainer Split(bool horizontal=false,int first=250)=>new()
    {
        Dock=DockStyle.Fill,Orientation=horizontal?Orientation.Horizontal:Orientation.Vertical,
        BackColor=Border,SplitterWidth=5,Size=new Size(950,650),SplitterDistance=first,
        Panel1MinSize=120,Panel2MinSize=120
    };
    internal static Panel Wrap(Control child,int padding=12)
    {
        var p=Surface();p.Padding=new Padding(padding);p.Controls.Add(child);child.Dock=DockStyle.Fill;return p;
    }
    internal static void WriteDiff(RichTextBox view,string diff)
    {
        view.SuspendLayout();view.Clear();
        foreach(var line in diff.Split('\n'))
        {
            view.SelectionColor=line.StartsWith("+")&&!line.StartsWith("+++")?AddedText:
                line.StartsWith("-")&&!line.StartsWith("---")?RemovedText:line.StartsWith("@@")?AccentText:Text;
            view.SelectionBackColor=line.StartsWith("+")&&!line.StartsWith("+++")?AddedSurface:
                line.StartsWith("-")&&!line.StartsWith("---")?RemovedSurface:Panel;
            view.AppendText(line.TrimEnd('\r')+Environment.NewLine);
        }
        view.Select(0,0);view.ScrollToCaret();view.ResumeLayout();
    }

    internal static GraphicsPath Round(RectangleF r,float radius)
    {
        var p=new GraphicsPath();var d=Math.Max(1f,Math.Min(radius*2,Math.Min(r.Width,r.Height)));
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();
        return p;
    }
    internal static void FillRound(Graphics g,RectangleF r,float radius,Color fill,Color? border=null)
    {
        var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Round(r,radius))
        {
            using(var b=new SolidBrush(fill))g.FillPath(b,path);
            if(border is {} c){using var pen=new Pen(c);g.DrawPath(pen,path);}
        }
        g.SmoothingMode=old;
    }
    internal static Size MeasurePill(string text,Font? font=null,bool dot=false,int height=20)
    {
        var s=TextRenderer.MeasureText(text,font??SmallBold,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
        return new Size(s.Width+16+(dot?10:0),height);
    }
    internal static Size DrawPill(Graphics g,Rectangle bounds,string text,Tone tone,Font? font=null,bool dot=false,Color? over=null)
    {
        var f=font??SmallBold;var size=MeasurePill(text,f,dot,bounds.Height);
        var r=new Rectangle(bounds.X,bounds.Y,Math.Min(size.Width,Math.Max(12,bounds.Width)),bounds.Height);
        FillRound(g,r,r.Height/2f,ToneSurface(tone,over));
        var fg=ToneText(tone);int x=r.X+8;
        if(dot)
        {
            var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var b=new SolidBrush(fg))g.FillEllipse(b,x,r.Y+r.Height/2f-3,6,6);
            g.SmoothingMode=old;x+=10;
        }
        TextRenderer.DrawText(g,text,f,new Rectangle(x,r.Y,Math.Max(1,r.Right-x-6),r.Height),fg,
            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        return r.Size;
    }
    private static readonly Dictionary<int,Font> avatarFonts=new();
    private static Font AvatarFont(int height)
    {
        if(!avatarFonts.TryGetValue(height,out var f))avatarFonts[height]=f=new Font("Segoe UI Semibold",Math.Max(6f,height*0.38f),FontStyle.Regular,GraphicsUnit.Pixel);
        return f;
    }
    /// <summary>Initials in a soft circle. Colour is stable per agent so a name looks the same everywhere.</summary>
    internal static void DrawAvatar(Graphics g,Rectangle r,string name,string? id)
    {
        var color=AgentColors.For(id??name);
        var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var b=new SolidBrush(Blend(color,Panel,Light?0.20f:0.28f)))g.FillEllipse(b,r);
        using(var p=new Pen(Blend(color,Panel,0.60f),1f))g.DrawEllipse(p,r.X+0.5f,r.Y+0.5f,r.Width-1f,r.Height-1f);
        g.SmoothingMode=old;
        TextRenderer.DrawText(g,AgentColors.Initials(name),AvatarFont(r.Height),r,Light?Blend(Color.Black,color,0.30f):Blend(Color.White,color,0.45f),
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
    }
    internal static Bitmap IconBitmap(string key,Color color,int size=16)
    {
        var bmp=new Bitmap(size,size);
        using var g=Graphics.FromImage(bmp);g.SmoothingMode=SmoothingMode.AntiAlias;
        Glyph.Draw(g,key,new Rectangle(0,0,size,size),color);
        return bmp;
    }
    /// <summary>Dark, icon-rich dropdown menu. Destructive entries are tinted red.</summary>
    internal static ContextMenuStrip Menu(params MenuEntry[] entries)
    {
        var menu=new ContextMenuStrip{Renderer=new DarkMenuRenderer(),ShowImageMargin=true,ShowItemToolTips=true,Font=Body,BackColor=Raised,ForeColor=Text};
        var blockable=new List<(ToolStripMenuItem Item,MenuEntry Entry,Tone Tone)>();
        foreach(var e in entries)
        {
            if(e.Text=="-"){menu.Items.Add(new ToolStripSeparator());continue;}
            var tone=e.Kind switch{ButtonKind.Danger=>Tone.Danger,ButtonKind.Warning=>Tone.Warning,ButtonKind.Success=>Tone.Success,_=>Tone.Neutral};
            var item=new ToolStripMenuItem(e.Text){ShortcutKeyDisplayString=e.Shortcut,Tag=tone,Padding=new Padding(2,5,2,5),ToolTipText=e.Tip};
            if(e.Icon.Length>0)item.Image=IconBitmap(e.Icon,ToneText(tone==Tone.Neutral?Tone.Muted:tone),16);
            item.Click+=(_,_)=>{
                var reason=e.Blocked?.Invoke();
                if(reason is not null){BlockedNotice?.Invoke(reason);return;}
                e.Action();
            };
            if(e.Blocked is not null)blockable.Add((item,e,tone));
            menu.Items.Add(item);
        }
        menu.Opening+=(_,_)=>{
            foreach(var (item,entry,tone) in blockable)
            {
                var reason=entry.Blocked!.Invoke();
                item.Tag=reason is null?tone:Tone.Muted;
                item.ToolTipText=reason is null?entry.Tip:"Unavailable — "+reason;
            }
        };
        return menu;
    }
}

internal sealed record MenuEntry(string Text,string Icon,Action Action,string? Shortcut=null,ButtonKind Kind=ButtonKind.Secondary,Func<string?>? Blocked=null,string? Tip=null)
{
    internal static readonly MenuEntry Separator=new("-","",()=>{});
}

internal sealed class DarkMenuColors:ProfessionalColorTable
{
    public override Color MenuItemSelected=>Theme.NeutralHover;
    public override Color MenuItemSelectedGradientBegin=>Theme.NeutralHover;
    public override Color MenuItemSelectedGradientEnd=>Theme.NeutralHover;
    public override Color MenuItemPressedGradientBegin=>Theme.Selection;
    public override Color MenuItemPressedGradientEnd=>Theme.Selection;
    public override Color MenuItemBorder=>Theme.Border;
    public override Color MenuBorder=>Theme.Border;
    public override Color ToolStripDropDownBackground=>Theme.Raised;
    public override Color ImageMarginGradientBegin=>Theme.Raised;
    public override Color ImageMarginGradientMiddle=>Theme.Raised;
    public override Color ImageMarginGradientEnd=>Theme.Raised;
    public override Color SeparatorDark=>Theme.Border;
    public override Color SeparatorLight=>Theme.Border;
}
internal sealed class DarkMenuRenderer:ToolStripProfessionalRenderer
{
    internal DarkMenuRenderer():base(new DarkMenuColors()){RoundedEdges=false;}
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor=!e.Item.Enabled?Theme.Muted:e.Item.Tag is Tone tone?Theme.ToneText(tone):Theme.Text;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e){e.ArrowColor=Theme.Muted;base.OnRenderArrow(e);}
}

internal sealed class BufferedPanel:Panel
{
    internal BufferedPanel(){DoubleBuffered=true;ResizeRedraw=true;}
}

/// <summary>
/// Owner-drawn button with semantic variants, hover animation, focus ring, optional
/// icon, count badge, dropdown chevron, and a "blocked" state: instead of a dead,
/// greyed-out control, a blocked button explains why it is unavailable (tooltip,
/// balloon and status bar) when hovered or clicked.
/// </summary>
internal sealed class RamcaButton:Button
{
    internal string IconKey="";
    internal ButtonKind Kind=ButtonKind.Secondary;
    internal bool Selected,IconOnly,Dropdown,NavStyle;
    internal string? Badge;
    internal Tone BadgeTone=Tone.Accent;
    internal string? AvatarId;
    internal Tone? Dot;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal bool Primary{get=>Kind==ButtonKind.Primary;set=>Kind=value?ButtonKind.Primary:Kind==ButtonKind.Primary?ButtonKind.Secondary:Kind;}
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal bool Ghost{get=>Kind==ButtonKind.Ghost;set=>Kind=value?ButtonKind.Ghost:Kind==ButtonKind.Ghost?ButtonKind.Secondary:Kind;}
    private string? tip,blocked;
    private float hoverAmount;
    private System.Windows.Forms.Timer? transition;
    private bool hover,pressed;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal string? Tip{get=>tip;set{tip=value;RefreshTip();}}
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal string? BlockedReason{get=>blocked;set{if(blocked==value)return;blocked=value;RefreshTip();Invalidate();}}
    internal bool Blocked=>blocked is not null;
    private void RefreshTip()
    {
        var text=blocked is null?tip:tip is null?"Unavailable — "+blocked:tip+"\n\nUnavailable — "+blocked;
        Theme.Tips.SetToolTip(this,text??"");
        AccessibleDescription=text;
    }
    internal RamcaButton()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        ForeColor=Theme.Text;BackColor=Theme.Panel;Font=Theme.Body;Cursor=Cursors.Hand;Margin=new Padding(0,0,6,0);
        Padding=new Padding(12,6,12,6);
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        if(IconOnly)return new Size(Math.Max(32,MinimumSize.Width),Math.Max(32,MinimumSize.Height));
        var s=TextRenderer.MeasureText(Text,Font);
        int w=s.Width+24+(IconKey.Length>0||AvatarId is not null?24:0)+(Badge is {Length:>0}?Theme.MeasurePill(Badge,null,false,18).Width+6:0)+(Dropdown?16:0);
        return new Size(Math.Max(MinimumSize.Width,w),Math.Max(32,s.Height+12));
    }
    protected override void OnClick(EventArgs e)
    {
        if(blocked is not null)
        {
            Theme.Tips.Show(blocked,this,0,Height+4,2600);
            Theme.BlockedNotice?.Invoke(blocked);
            return;
        }
        base.OnClick(e);
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;AnimateHover();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;pressed=false;AnimateHover();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
    private void AnimateHover()
    {
        if(!NativeAppearance.MotionEnabled){hoverAmount=hover?1:0;Invalidate();return;}
        if(transition is null)
        {
            transition=new System.Windows.Forms.Timer{Interval=16};
            transition.Tick+=(_,_)=>{
                hoverAmount=Math.Clamp(hoverAmount+(hover?0.14f:-0.14f),0,1);
                Invalidate();if(hoverAmount is 0 or 1)transition.Stop();
            };
        }
        transition.Start();
    }
    protected override void Dispose(bool disposing){if(disposing)transition?.Dispose();base.Dispose(disposing);}
    private (Color Bg,Color Fg,Color Border) Palette(Color parent,bool off)
    {
        bool flat=Kind==ButtonKind.Ghost||NavStyle;
        if(off)return (flat?parent:Theme.Bar,Theme.Blend(Theme.Muted,parent,0.70f),flat?parent:Theme.Border);
        if(Selected)return (Theme.Selection,Theme.AccentText,NavStyle?Theme.Selection:Theme.Accent);
        if(pressed)return (Theme.Selection,Theme.Text,Theme.Selection);
        Color Mix(Color rest,Color hot)=>Theme.Blend(hot,rest,hoverAmount);
        switch(Kind)
        {
            case ButtonKind.Primary:
            {
                var bg=Mix(Theme.Accent,Theme.AccentHover);return (bg,Color.White,bg);
            }
            case ButtonKind.Danger: case ButtonKind.Success: case ButtonKind.Warning:
            {
                var c=Theme.ToneText(Kind==ButtonKind.Danger?Tone.Danger:Kind==ButtonKind.Success?Tone.Success:Tone.Warning);
                var rest=Theme.Blend(c,Theme.Raised,Theme.Light?0.10f:0.15f);var hot=Theme.Blend(c,Theme.Raised,Theme.Light?0.20f:0.28f);
                return (Mix(rest,hot),c,Theme.Blend(c,Theme.Border,0.45f));
            }
            case ButtonKind.Ghost:
            {
                var bg=Mix(parent,Theme.NeutralHover);return (bg,Theme.Text,bg);
            }
            default:
                return (Mix(Theme.Raised,Theme.NeutralHover),Theme.Text,Theme.Border);
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        var parent=Theme.OpaqueParent(this);g.Clear(parent);
        bool off=!Enabled||blocked is not null;
        var (bg,fg,border)=Palette(parent,off);
        var rect=new RectangleF(0.75f,0.75f,Width-1.5f,Height-1.5f);
        using(var path=Theme.Round(rect,6))
        {
            using(var brush=new SolidBrush(bg))g.FillPath(brush,path);
            if(border!=bg){using var pen=new Pen(border);g.DrawPath(pen,path);}
            if(Focused&&ShowFocusCues){using var ring=new Pen(Theme.AccentText,2);g.DrawPath(ring,path);}
        }
        if(NavStyle&&Selected){using var marker=new SolidBrush(Theme.AccentText);g.FillRectangle(marker,1,8,3,Math.Max(4,Height-16));}
        int x=IconOnly?(Width-18)/2:12;
        if(AvatarId is not null&&!IconOnly){Theme.DrawAvatar(g,new Rectangle(x-1,(Height-20)/2,20,20),Text,AvatarId);x+=25;}
        else if(IconKey.Length>0){Glyph.Draw(g,IconKey,new Rectangle(x,(Height-18)/2,18,18),fg);x+=24;}
        if(IconOnly)
        {
            if(Badge is {Length:>0}||Dot is not null)
            {
                using var dot=new SolidBrush(Theme.ToneText(Dot??BadgeTone));g.FillEllipse(dot,Width-11,5,7,7);
            }
            return;
        }
        int right=Width-8;
        if(Dropdown){Glyph.Draw(g,"chevron-down",new Rectangle(right-14,(Height-14)/2,14,14),fg);right-=18;}
        if(Dot is {} presence){using var dot=new SolidBrush(Theme.ToneText(presence));g.FillEllipse(dot,right-9,(Height-8)/2f,8,8);right-=16;}
        if(Badge is {Length:>0})
        {
            var size=Theme.MeasurePill(Badge,null,false,18);
            Theme.DrawPill(g,new Rectangle(right-size.Width,(Height-18)/2,size.Width,18),Badge,BadgeTone,null,false,bg);
            right-=size.Width+6;
        }
        TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Math.Max(1,right-x),Height),fg,
            TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
    }
}

/// <summary>Vector icon set drawn on a 20×20 grid. Crisp at any DPI; no image assets.</summary>
internal static class Glyph
{
    internal static void Draw(Graphics g,string key,Rectangle rect,Color color)
    {
        var state=g.Save();g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(rect.X,rect.Y);g.ScaleTransform(rect.Width/20f,rect.Height/20f);
        using var p=new Pen(color,1.6f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        using var fill=new SolidBrush(color);
        void L(params Point[] pts)=>g.DrawLines(p,pts);
        void R(int x,int y,int w,int h)=>g.DrawRectangle(p,x,y,w,h);
        void O(float x,float y,float w,float h)=>g.DrawEllipse(p,x,y,w,h);
        void A(float x,float y,float w,float h,float start,float sweep)=>g.DrawArc(p,x,y,w,h,start,sweep);
        void Dot(float x,float y,float r=1.2f)=>g.FillEllipse(fill,x-r,y-r,r*2,r*2);
        void File(){L(P(5,2),P(12,2),P(16,6),P(16,18),P(5,18),P(5,2));L(P(12,2),P(12,6),P(16,6));}
        static Point P(int x,int y)=>new(x,y);
        switch(key)
        {
            case "home":L(P(3,10),P(10,3),P(17,10));L(P(5,8),P(5,17),P(15,17),P(15,8));L(P(8,17),P(8,12),P(12,12),P(12,17));break;
            case "chat":L(P(3,4),P(17,4),P(17,14),P(8,14),P(4,17),P(4,14),P(3,14),P(3,4));break;
            case "folder":L(P(2,5),P(8,5),P(10,7),P(18,7),P(18,16),P(2,16),P(2,5));break;
            case "changes":L(P(4,6),P(16,6));L(P(4,10),P(12,10));L(P(4,14),P(16,14));break;
            case "diff":File();L(P(8,8),P(12,8));L(P(10,6),P(10,10));L(P(8,14),P(12,14));break;
            case "tasks":for(int i=5;i<=15;i+=5){L(P(3,i),P(5,i+2),P(7,i-1));L(P(10,i),P(17,i));}break;
            case "board":R(2,3,16,14);L(P(7,3),P(7,17));L(P(12,3),P(12,17));break;
            case "branch":L(P(5,3),P(5,17));L(P(5,7),P(11,7),P(15,11),P(15,15));O(3,1,4,4);O(13,13,4,4);break;
            case "merge":O(3,1,4,4);O(3,15,4,4);O(13,8,4,4);L(P(5,5),P(5,15));L(P(5,6),P(9,10),P(13,10));break;
            case "activity":L(P(2,10),P(6,10),P(8,5),P(11,15),P(13,10),P(18,10));break;
            case "team":O(4,3,6,6);A(1,10,12,10,180,180);O(12,4,5,5);A(11,10,8,9,180,180);break;
            case "user":O(6,2,8,8);A(3,11,14,12,180,180);break;
            case "invite":O(3,3,7,7);A(1,11,11,10,180,180);L(P(15,6),P(15,12));L(P(12,9),P(18,9));break;
            case "settings":
                O(6,6,8,8);
                for(int a=0;a<360;a+=45)
                {
                    var rad=a*Math.PI/180;float cx=(float)Math.Cos(rad),cy=(float)Math.Sin(rad);
                    g.DrawLine(p,10+cx*5.6f,10+cy*5.6f,10+cx*8.4f,10+cy*8.4f);
                }
                break;
            case "connect":L(P(7,3),P(7,7));L(P(13,3),P(13,7));L(P(5,7),P(15,7),P(15,11),P(10,15),P(5,11),P(5,7));L(P(10,15),P(10,18));break;
            case "link":O(2,7,10,6);O(8,7,10,6);break;
            case "pause":L(P(7,4),P(7,16));L(P(13,4),P(13,16));break;
            case "play":L(P(6,4),P(15,10),P(6,16),P(6,4));break;
            case "stop":R(5,5,10,10);break;
            case "send":L(P(2,3),P(18,10),P(2,17),P(5,10),P(2,3));L(P(5,10),P(18,10));break;
            case "split":R(3,4,14,12);L(P(10,4),P(10,16));break;
            case "copy":R(6,6,10,11);L(P(4,14),P(3,14),P(3,3),P(13,3));break;
            case "undo":L(P(3,8),P(8,3));L(P(3,8),P(8,13));A(3,7,14,11,270,180);break;
            case "plus":L(P(10,3),P(10,17));L(P(3,10),P(17,10));break;
            case "check":L(P(4,10),P(8,14),P(16,5));break;
            case "close":L(P(5,5),P(15,15));L(P(5,15),P(15,5));break;
            case "terminal":R(2,3,16,14);L(P(5,8),P(8,10),P(5,12));L(P(10,13),P(14,13));break;
            case "refresh":A(3,3,14,14,20,290);L(P(16,1),P(15,5),P(11,4));break;
            case "search":O(3,3,10,10);L(P(11,11),P(17,17));break;
            case "filter":L(P(3,4),P(17,4),P(12,10),P(12,16),P(8,14),P(8,10),P(3,4));break;
            case "pin":L(P(7,3),P(13,3));L(P(8,3),P(8,8),P(5,11),P(15,11),P(12,8),P(12,3));L(P(10,11),P(10,17));break;
            case "shield":L(P(10,2),P(17,5),P(16,11),P(10,18),P(4,11),P(3,5),P(10,2));break;
            case "crown":L(P(3,15),P(3,6),P(7,10),P(10,4),P(13,10),P(17,6),P(17,15),P(3,15));break;
            case "key":O(2,7,7,7);L(P(9,10),P(18,10));L(P(15,10),P(15,13));L(P(17,10),P(17,13));break;
            case "archive":R(3,4,14,4);L(P(4,8),P(4,17),P(16,17),P(16,8));L(P(8,11),P(12,11));break;
            case "trash":L(P(4,5),P(16,5));L(P(8,5),P(8,3),P(12,3),P(12,5));L(P(5,5),P(6,17),P(14,17),P(15,5));break;
            case "warning":L(P(10,3),P(18,17),P(2,17),P(10,3));L(P(10,8),P(10,12));Dot(10,14.6f);break;
            case "info":O(2,2,16,16);L(P(10,9),P(10,14));Dot(10,6.2f);break;
            case "error":O(2,2,16,16);L(P(7,7),P(13,13));L(P(13,7),P(7,13));break;
            case "success":O(2,2,16,16);L(P(6,10),P(9,13),P(14,7));break;
            case "help":O(2,2,16,16);A(7,5,6,6,190,240);L(P(10,11),P(10,12));Dot(10,14.8f);break;
            case "bell":A(5,3,10,10,180,180);L(P(5,8),P(5,14));L(P(15,8),P(15,14));L(P(3,14),P(17,14));L(P(9,17),P(11,17));break;
            case "clock":O(2,2,16,16);L(P(10,5),P(10,10),P(13,12));break;
            case "file":File();break;
            case "file-plus":File();L(P(8,12),P(12,12));L(P(10,10),P(10,14));break;
            case "file-minus":File();L(P(8,12),P(13,12));break;
            case "file-edit":File();L(P(8,14),P(13,9));break;
            case "rename":L(P(3,10),P(16,10));L(P(12,6),P(16,10),P(12,14));break;
            case "commit":O(7,7,6,6);L(P(2,10),P(7,10));L(P(13,10),P(18,10));break;
            case "log":for(int y=5;y<=15;y+=5){Dot(4,y);L(P(7,y),P(17,y));}break;
            case "chevron-down":L(P(5,8),P(10,13),P(15,8));break;
            case "chevron-right":L(P(8,5),P(13,10),P(8,15));break;
            case "chevron-up":L(P(5,12),P(10,7),P(15,12));break;
            case "more":Dot(4,10,1.6f);Dot(10,10,1.6f);Dot(16,10,1.6f);break;
            case "external":L(P(11,3),P(17,3),P(17,9));L(P(17,3),P(9,11));L(P(14,12),P(14,17),P(3,17),P(3,6),P(8,6));break;
            case "lock":R(4,9,12,9);A(6,3,8,10,180,180);break;
            case "eye":O(2,5,16,10);O(7.5f,7.5f,5,5);break;
            case "logo":L(P(10,2),P(18,10),P(10,18),P(2,10),P(10,2));L(P(10,6),P(14,10),P(10,14),P(6,10),P(10,6));break;
            case "sidebar":R(2,3,16,14);L(P(7,3),P(7,17));break;
            case "dot":g.FillEllipse(fill,5,5,10,10);break;
            default:O(4,4,12,12);break;
        }
        g.Restore(state);
    }
}

/// <summary>Per-cell decoration for <see cref="DataList{T}"/>.</summary>
internal readonly record struct CellStyle(Tone? Tone=null,string? Icon=null,Tone? IconTone=null,bool Pill=false,bool Bold=false,
    bool Avatar=false,string? AvatarId=null,bool Dot=false,bool Diff=false);

// Owner-drawn virtual rows: no one-control-per-event allocation. Adds hover,
// selection marker, icons, pills, avatars, coloured diffs and an empty state.
internal sealed class DataList<T>:ListView
{
    private IReadOnlyList<T> rows=[];
    private readonly Func<T,string[]> fields;
    private int hot=-1;
    internal IReadOnlyList<T> Rows=>rows;
    internal T? Current=>SelectedIndices.Count>0 && SelectedIndices[0]<rows.Count?rows[SelectedIndices[0]]:default;
    internal Func<T,int,CellStyle>? Style;
    internal string EmptyText="Nothing here yet";
    internal string? EmptyHint;
    internal DataList(Func<T,string[]> fields,params (string Header,int Width)[] columns)
    {
        this.fields=fields;Dock=DockStyle.Fill;View=View.Details;VirtualMode=true;FullRowSelect=true;
        MultiSelect=false;HideSelection=false;OwnerDraw=true;BorderStyle=BorderStyle.None;ShowItemToolTips=true;
        BackColor=Theme.Panel;ForeColor=Theme.Text;Font=Theme.Body;HeaderStyle=ColumnHeaderStyle.Nonclickable;
        SmallImageList=new ImageList{ImageSize=new Size(1,Math.Max(24,Theme.Dpi(30)))};
        foreach(var c in columns)Columns.Add(c.Header,c.Width);
        if(columns.Length>0)
        {
            int minimum=columns[^1].Width;
            void FitLast()
            {
                var available=ClientSize.Width-Columns.Cast<ColumnHeader>().Take(Columns.Count-1).Sum(c=>c.Width);
                var width=Math.Max(minimum,available-2);
                if(Columns[^1].Width!=width)Columns[^1].Width=width;
            }
            SizeChanged+=(_,_)=>FitLast();HandleCreated+=(_,_)=>FitLast();
        }
        RetrieveVirtualItem+=(_,e)=>{
            var values=this.fields(rows[e.ItemIndex]);
            e.Item=new ListViewItem(values){ToolTipText=string.Join("  ·  ",values.Where(v=>v.Length>0))};
        };
        NativeAppearance.DarkControl(this);
        DrawColumnHeader+=(_,e)=>{
            using(var brush=new SolidBrush(Theme.Panel))e.Graphics.FillRectangle(brush,e.Bounds);
            using(var line=new Pen(Theme.Border))e.Graphics.DrawLine(line,e.Bounds.Left,e.Bounds.Bottom-1,e.Bounds.Right,e.Bounds.Bottom-1);
            var r=Rectangle.Inflate(e.Bounds,-8,0);if(e.ColumnIndex==0)r.X+=2;
            TextRenderer.DrawText(e.Graphics,(e.Header?.Text??"").ToUpperInvariant(),Theme.Caption,r,Theme.Muted,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        };
        DrawSubItem+=(_,e)=>DrawCell(e);
        MouseMove+=(_,e)=>SetHot(GetItemAt(e.X,e.Y)?.Index??-1);
        MouseLeave+=(_,_)=>SetHot(-1);
    }
    private void SetHot(int index)
    {
        if(index==hot)return;
        var old=hot;hot=index;
        if(old>=0&&old<rows.Count)Invalidate(GetItemRect(old));
        if(hot>=0&&hot<rows.Count)Invalidate(GetItemRect(hot));
    }
    private void DrawCell(DrawListViewSubItemEventArgs e)
    {
        if(e.Item is null||e.ItemIndex<0||e.ItemIndex>=rows.Count)return;
        var g=e.Graphics;var b=e.Bounds;bool selected=e.Item.Selected;
        var bg=selected?Theme.Selection:e.ItemIndex==hot?Theme.Blend(Theme.NeutralHover,Theme.Panel,0.75f):Theme.Panel;
        using(var brush=new SolidBrush(bg))g.FillRectangle(brush,b);
        if(selected&&e.ColumnIndex==0){using var marker=new SolidBrush(Theme.AccentText);g.FillRectangle(marker,b.X,b.Y+6,3,Math.Max(2,b.Height-12));}
        var text=e.SubItem?.Text??"";
        var style=Style?.Invoke(rows[e.ItemIndex],e.ColumnIndex)??default;
        int x=b.X+(e.ColumnIndex==0?12:7);
        var fg=style.Tone is {} tone?Theme.ToneText(tone):selected?Theme.AccentText:Theme.Text;
        if(style.Avatar&&text.Length>0){Theme.DrawAvatar(g,new Rectangle(x,b.Y+(b.Height-20)/2,20,20),text,style.AvatarId);x+=26;}
        else if(style.Icon is {Length:>0} icon){Glyph.Draw(g,icon,new Rectangle(x,b.Y+(b.Height-16)/2,16,16),style.IconTone is {} it?Theme.ToneText(it):Theme.Muted);x+=23;}
        if(style.Pill&&text.Length>0)
        {
            Theme.DrawPill(g,new Rectangle(x,b.Y+(b.Height-20)/2,Math.Max(12,b.Right-x-4),20),text,style.Tone??Tone.Neutral,null,style.Dot,bg);
            return;
        }
        if(style.Dot)
        {
            var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var d=new SolidBrush(fg))g.FillEllipse(d,x,b.Y+b.Height/2f-4,8,8);
            g.SmoothingMode=smoothing;x+=14;
        }
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        const TextFormatFlags measureFlags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        if(style.Diff&&text.Contains("  "))
        {
            var parts=text.Split("  ",2,StringSplitOptions.RemoveEmptyEntries);
            var first=parts[0];var size=TextRenderer.MeasureText(g,first,Theme.SmallBold,Size.Empty,measureFlags);
            TextRenderer.DrawText(g,first,Theme.SmallBold,new Rectangle(x,b.Y,Math.Max(1,b.Right-x),b.Height),Theme.AddedText,flags);
            if(parts.Length>1)TextRenderer.DrawText(g,parts[1],Theme.SmallBold,new Rectangle(x+size.Width+8,b.Y,Math.Max(1,b.Right-x-size.Width-8),b.Height),Theme.RemovedText,flags);
            return;
        }
        TextRenderer.DrawText(g,text,style.Bold?Theme.Bold:Theme.Body,new Rectangle(x,b.Y,Math.Max(1,b.Right-x-4),b.Height),fg,flags);
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg==0x000F&&rows.Count==0&&IsHandleCreated&&EmptyText.Length>0)
        {
            using var g=Graphics.FromHwnd(Handle);
            int top=Theme.Dpi(30)+Theme.Dpi(26);
            var width=Math.Max(10,ClientSize.Width-40);
            TextRenderer.DrawText(g,EmptyText,Theme.Title,new Rectangle(20,top,width,Theme.Dpi(26)),Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            if(EmptyHint is {Length:>0})
                TextRenderer.DrawText(g,EmptyHint,Theme.Small,new Rectangle(20,top+Theme.Dpi(28),width,Theme.Dpi(70)),Theme.Faint,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        }
    }
    internal void SetRows(IReadOnlyList<T> next,Func<T,string> key)
    {
        if(rows.SequenceEqual(next))return;
        var current=Current;var old=current is null?null:key(current);
        BeginUpdate();try
        {
            rows=next;VirtualListSize=rows.Count;SelectedIndices.Clear();
            if(old is not null){for(int i=0;i<rows.Count;i++)if(key(rows[i])==old){SelectedIndices.Add(i);break;}}
            hot=-1;Invalidate();
        }finally{EndUpdate();}
    }
    /// <summary>Selects and reveals the first matching row (used by Home deep links).</summary>
    internal bool SelectWhere(Func<T,bool> match)
    {
        for(int i=0;i<rows.Count;i++)
            if(match(rows[i])){SelectedIndices.Clear();SelectedIndices.Add(i);EnsureVisible(i);return true;}
        return false;
    }
}
