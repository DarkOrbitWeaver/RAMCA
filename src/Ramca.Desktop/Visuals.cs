using System.Drawing.Drawing2D;

namespace Ramca.Desktop;

// The palette and compact sizing follow the supplied RAMCA design system.
internal static class Theme
{
    internal static Color C(string hex)=>ColorTranslator.FromHtml(hex);
    internal static Color OpaqueParent(Control c){for(var p=c.Parent;p is not null;p=p.Parent)if(p.BackColor.A==255)return p.BackColor;return Panel;}
    internal static Color Base=C("#0e0e11"), Bar=C("#111115"), Panel=C("#141418"),
        Raised=C("#1a1a20"), Border=C("#26262e"), Text=C("#e6e6ea"), Muted=C("#9a9aa6"),
        Accent=C("#3a74c4"), AccentText=C("#8fb8ee"), Selection=C("#182234"),
        Success=C("#5fc58a"), Warning=C("#e8b64f"), Error=C("#e5646e");
    internal static string Preset{get;private set;}="graphite";
    internal static bool Light=>Preset=="light";
    internal static Color AccentHover=C("#4787d7"),NeutralHover=C("#24242d"),ApprovalSurface=C("#221c0f");
    internal static Color AddedSurface=C("#12261a"),RemovedSurface=C("#2a161a");
    internal static Color AddedText=>Light?C("#23673c"):Success;
    internal static Color RemovedText=>Light?C("#a22d39"):Error;
    internal static Color WarningText=>Light?C("#855b0e"):Warning;
    internal static Color SuccessText=>Light?C("#23673c"):Success;
    internal static Color ErrorText=>Light?C("#a22d39"):Error;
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
    }
    internal static readonly Font Body=new("Segoe UI",9.75f), Small=new("Segoe UI",8.5f),
        Bold=new("Segoe UI",9.75f,FontStyle.Bold), Heading=new("Segoe UI",15,FontStyle.Bold),
        Mono=new("Consolas",9.5f);
    internal static Panel Surface(Color? color=null)=>new BufferedPanel{BackColor=color??Panel,Dock=DockStyle.Fill};
    internal static Label Label(string text,bool muted=false,Font? font=null)=>new()
    {
        Text=text,AutoSize=true,ForeColor=muted?Muted:Text,Font=font??Body,Margin=new Padding(0,4,8,4)
    };
    internal static FlowLayoutPanel Flow(bool vertical=false)=>new()
    {
        AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,
        FlowDirection=vertical?FlowDirection.TopDown:FlowDirection.LeftToRight,
        Margin=Padding.Empty,Padding=Padding.Empty,BackColor=Color.Transparent
    };
    internal static TextBox Input(bool multiline=false)=>new()
    {
        Font=Body,BackColor=Base,ForeColor=Text,BorderStyle=BorderStyle.FixedSingle,
        Multiline=multiline,ScrollBars=multiline?ScrollBars.Vertical:ScrollBars.None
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
    {
        var b=new RamcaButton{Text=text,IconKey=icon,Primary=primary,AutoSize=true,MinimumSize=new Size(32,32)};
        b.Click+=(_,_)=>action(); return b;
    }
    internal static TableLayoutPanel Rows(params int[] heights)
    {
        var p=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,Margin=Padding.Empty,Padding=Padding.Empty};
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(var h in heights)p.RowStyles.Add(h<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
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
}

internal sealed class BufferedPanel:Panel
{
    internal BufferedPanel(){DoubleBuffered=true;ResizeRedraw=true;}
}
internal sealed class RamcaButton:Button
{
    internal string IconKey="";
    internal bool Primary;
    internal bool Selected;
    internal bool Ghost;
    private float hoverAmount;
    private System.Windows.Forms.Timer? transition;
    private bool hover,pressed;
    internal RamcaButton()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        ForeColor=Theme.Text;BackColor=Theme.Panel;Font=Theme.Body;Cursor=Cursors.Hand;Margin=new Padding(0,0,6,0);
        Padding=new Padding(12,6,12,6);
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        var s=TextRenderer.MeasureText(Text,Font);return new Size(Math.Max(MinimumSize.Width,s.Width+24+(IconKey.Length>0?24:0)),Math.Max(32,s.Height+12));
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;AnimateHover();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;pressed=false;AnimateHover();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
    private void AnimateHover()
    {
        if(!NativeAppearance.MotionEnabled){hoverAmount=hover?1:0;Invalidate();return;}
        if(transition is null)
        {
            transition=new System.Windows.Forms.Timer{Interval=16};
            transition.Tick+=(_,_)=>{
                hoverAmount=Math.Clamp(hoverAmount+(hover?0.133f:-0.133f),0,1);
                Invalidate();if(hoverAmount is 0 or 1)transition.Stop();
            };
        }
        transition.Start();
    }
    private static Color Mix(Color a,Color b,float t)=>Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
    protected override void Dispose(bool disposing){if(disposing)transition?.Dispose();base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Theme.OpaqueParent(this));
        var rect=new RectangleF(0.75f,0.75f,Width-1.5f,Height-1.5f);
        using var path=new GraphicsPath();float r=6;
        path.AddArc(rect.X,rect.Y,r*2,r*2,180,90);path.AddArc(rect.Right-r*2,rect.Y,r*2,r*2,270,90);
        path.AddArc(rect.Right-r*2,rect.Bottom-r*2,r*2,r*2,0,90);path.AddArc(rect.X,rect.Bottom-r*2,r*2,r*2,90,90);path.CloseFigure();
        var bg=!Enabled?Theme.Bar:pressed?Theme.Selection:Selected?Theme.Selection:Primary?Mix(Theme.Accent,Theme.AccentHover,hoverAmount):Mix(Ghost?Theme.OpaqueParent(this):Theme.Raised,Theme.NeutralHover,hoverAmount);
        using var brush=new SolidBrush(bg);g.FillPath(brush,path);
        using var pen=new Pen(Focused?Theme.AccentText:Selected?Theme.Accent:Ghost?bg:Theme.Border,Focused?2:1);g.DrawPath(pen,path);
        var fg=Enabled?(Primary&&!Selected?Color.White:Theme.Text):Theme.Muted;
        int x=12;
        if(IconKey.Length>0){Glyph.Draw(g,IconKey,new Rectangle(x,(Height-18)/2,18,18),fg);x+=24;}
        TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Math.Max(1,Width-x-8),Height),fg,TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
    }
}

internal static class Glyph
{
    internal static void Draw(Graphics g,string key,Rectangle rect,Color color)
    {
        var state=g.Save();g.TranslateTransform(rect.X,rect.Y);g.ScaleTransform(rect.Width/20f,rect.Height/20f);
        using var p=new Pen(color,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        void L(params Point[] pts)=>g.DrawLines(p,pts);
        void R(int x,int y,int w,int h)=>g.DrawRectangle(p,x,y,w,h);
        Point P(int x,int y)=>new(x,y);
        switch(key)
        {
            case "chat": L(P(3,4),P(17,4),P(17,14),P(8,14),P(4,17),P(4,14),P(3,14),P(3,4));break;
            case "folder":L(P(3,6),P(8,6),P(10,8),P(17,8),P(17,16),P(3,16),P(3,6));break;
            case "changes":L(P(4,6),P(16,6));L(P(4,10),P(12,10));L(P(4,14),P(16,14));break;
            case "tasks":for(int i=5;i<=15;i+=5){L(P(3,i),P(5,i+2),P(7,i-1));L(P(10,i),P(17,i));}break;
            case "branch":L(P(5,3),P(5,17));L(P(5,7),P(11,7),P(15,11),P(15,15));g.DrawEllipse(p,3,1,4,4);g.DrawEllipse(p,13,13,4,4);break;
            case "activity":L(P(2,10),P(6,10),P(8,5),P(11,15),P(13,10),P(18,10));break;
            case "team":g.DrawEllipse(p,4,3,6,6);g.DrawArc(p,1,10,12,10,180,180);g.DrawEllipse(p,12,4,5,5);g.DrawArc(p,11,10,8,9,180,180);break;
            case "settings":g.DrawEllipse(p,6,6,8,8);L(P(10,2),P(10,5));L(P(10,15),P(10,18));L(P(2,10),P(5,10));L(P(15,10),P(18,10));break;
            case "connect":L(P(7,3),P(7,7));L(P(13,3),P(13,7));L(P(5,7),P(15,7),P(15,11),P(10,15),P(5,11),P(5,7));L(P(10,15),P(10,18));break;
            case "pause":L(P(7,4),P(7,16));L(P(13,4),P(13,16));break;
            case "send":L(P(2,3),P(18,10),P(2,17),P(5,10),P(2,3));L(P(5,10),P(18,10));break;
            case "split":R(3,4,14,12);L(P(10,4),P(10,16));break;
            case "copy":R(6,6,10,11);L(P(4,14),P(3,14),P(3,3),P(13,3));break;
            case "undo":L(P(3,8),P(8,3));L(P(3,8),P(8,13));g.DrawArc(p,3,7,14,11,270,180);break;
            case "plus":L(P(10,3),P(10,17));L(P(3,10),P(17,10));break;
            case "check":L(P(4,10),P(8,14),P(16,5));break;
            case "close":L(P(5,5),P(15,15));L(P(5,15),P(15,5));break;
            default:g.DrawEllipse(p,4,4,12,12);break;
        }
        g.Restore(state);
    }
}

// Owner-drawn virtual rows: no one-control-per-event allocation.
internal sealed class DataList<T>:ListView
{
    private IReadOnlyList<T> rows=[];
    private readonly Func<T,string[]> fields;
    internal IReadOnlyList<T> Rows=>rows;
    internal T? Current=>SelectedIndices.Count>0 && SelectedIndices[0]<rows.Count?rows[SelectedIndices[0]]:default;
    internal DataList(Func<T,string[]> fields,params (string Header,int Width)[] columns)
    {
        this.fields=fields;Dock=DockStyle.Fill;View=View.Details;VirtualMode=true;FullRowSelect=true;
        MultiSelect=false;HideSelection=false;OwnerDraw=true;BorderStyle=BorderStyle.None;
        BackColor=Theme.Panel;ForeColor=Theme.Text;Font=Theme.Body;HeaderStyle=ColumnHeaderStyle.Nonclickable;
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
        RetrieveVirtualItem+=(_,e)=>e.Item=new ListViewItem(this.fields(rows[e.ItemIndex]));
        NativeAppearance.DarkControl(this);DrawColumnHeader+=(_,e)=>{using var brush=new SolidBrush(Theme.Raised);e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,e.Header?.Text??"",Theme.Small,Rectangle.Inflate(e.Bounds,-7,0),Theme.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);};
        DrawSubItem+=(_,e)=>{var sel=e.Item?.Selected==true;using var brush=new SolidBrush(sel?Theme.Selection:Theme.Panel);e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,e.SubItem?.Text??"",Theme.Body,Rectangle.Inflate(e.Bounds,-6,0),sel?Theme.AccentText:Theme.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);};
    }
    internal void SetRows(IReadOnlyList<T> next,Func<T,string> key)
    {
        if(rows.SequenceEqual(next))return;
        var current=Current;var old=current is null?null:key(current);
        BeginUpdate();try
        {
            rows=next;VirtualListSize=rows.Count;SelectedIndices.Clear();
            if(old is not null){for(int i=0;i<rows.Count;i++)if(key(rows[i])==old){SelectedIndices.Add(i);break;}}
            Invalidate();
        }finally{EndUpdate();}
    }
}
