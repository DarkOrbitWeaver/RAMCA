using System.Drawing.Drawing2D;
using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

/// <summary>Stable, distinct colour per agent so a name reads the same in chat, feed, lists and cards.</summary>
internal static class AgentColors
{
    private static readonly string[] Dark = ["#6ea8fe", "#f4a261", "#63d297", "#c792ea", "#ff7b8a", "#4fd1c5", "#e9c46a", "#f78fb3", "#9fa8ff", "#8bd46e"];
    private static readonly string[] LightSet = ["#1f5fbf", "#b5560f", "#1c7a45", "#7a3cc2", "#c0263f", "#0f766e", "#8a6a00", "#b42d74", "#4650c8", "#3b7a17"];

    internal static Color For(string? key)
    {
        if (key is null || key == "owner") return Theme.AccentText;

        uint hash = 2166136261;
        foreach (char c in key)
        {
            hash = (hash ^ c) * 16777619;
        }

        string[] palette = Theme.Light ? LightSet : Dark;
        return Theme.C(palette[hash % (uint)palette.Length]);
    }

    internal static string Initials(string name)
    {
        string[] parts = name.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "?";
        if (parts.Length == 1)
        {
            return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : parts[0].ToUpperInvariant();
        }

        return (parts[0][..1] + parts[1][..1]).ToUpperInvariant();
    }
}

/// <summary>Human wording for states. One place, so labels and colours never disagree between pages.</summary>
internal static class Fmt
{
    internal static string Ago(DateTimeOffset time)
    {
        TimeSpan age = DateTimeOffset.UtcNow - time;
        if (age.TotalSeconds < 45) return "just now";
        if (age.TotalMinutes < 60) return $"{Math.Max(1, (int)age.TotalMinutes)}m ago";
        if (age.TotalHours < 24) return $"{(int)age.TotalHours}h ago";
        if (age.TotalDays < 7) return $"{(int)age.TotalDays}d ago";
        return time.ToLocalTime().ToString("MMM d");
    }

    internal static string Time(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm");

    internal static string Stamp(DateTimeOffset time) => time.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm:ss");

    internal static string Short(string? sha)
    {
        if (string.IsNullOrEmpty(sha)) return "—";
        return sha[..Math.Min(8, sha.Length)];
    }

    internal static string Duration(long ms)
    {
        if (ms < 1000) return ms + " ms";
        if (ms < 60000) return (ms / 1000.0).ToString("0.0") + " s";
        return $"{ms / 60000} min {ms / 1000 % 60} s";
    }

    internal static string OneLine(string? text, int max = 160)
    {
        if (string.IsNullOrEmpty(text)) return "";

        string joined = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return joined.Length > max ? joined[..max] + "…" : joined;
    }

    internal static string Plural(int count, string one, string? many = null)
    {
        string word = count == 1 ? one : many ?? one + "s";
        return count + " " + word;
    }

    internal static string Humanize(string text)
    {
        if (text.Length == 0) return text;
        return char.ToUpperInvariant(text[0]) + text[1..].Replace('_', ' ');
    }

    internal static string Role(string role)
    {
        switch (role)
        {
            case "coordinator": return "Director";
            case "worker": return "Worker";
            case "reviewer": return "Reviewer";
            case "qa": return "QA";
            default: return role.Length > 0 ? Humanize(role) : "Member";
        }
    }

    internal static Tone RoleTone(string role)
    {
        switch (role)
        {
            case "coordinator": return Tone.Accent;
            case "reviewer": return Tone.Info;
            case "qa": return Tone.Warning;
            default: return Tone.Neutral;
        }
    }

    internal static string RoleDescription(string role)
    {
        switch (role)
        {
            case "coordinator":
                return "Director — plans and assigns tasks, reviews and combines candidates, can request integration and can approve shell commands for other agents. Your local approval is always required.";
            case "reviewer":
                return "Reviewer — read-only. Inspects submitted candidates and records exact-commit review decisions.";
            case "qa":
                return "QA — verifies work. Can build and test, and can run shell commands only when the Director approves them. Cannot edit source.";
            default:
                return "Worker — claims tasks, edits through the journal, runs builds and tests, and submits candidates. Shell commands need the Director's approval.";
        }
    }

    internal static (string Label, Tone Tone) Presence(DateTimeOffset lastSeen)
    {
        TimeSpan age = DateTimeOffset.UtcNow - lastSeen;
        if (age < TimeSpan.FromMinutes(3)) return ("Active", Tone.Success);
        if (age < TimeSpan.FromMinutes(20)) return ("Idle", Tone.Warning);
        return ("Away", Tone.Muted);
    }

    internal static (string Label, Tone Tone) TaskStatus(string status)
    {
        switch (status)
        {
            case "open": return ("Open", Tone.Info);
            case "in_progress": return ("In progress", Tone.Accent);
            case "blocked": return ("Blocked", Tone.Danger);
            case "done": return ("Done", Tone.Success);
            default: return (Humanize(status), Tone.Neutral);
        }
    }

    internal static (string Label, Tone Tone) JobStatus(string status)
    {
        string lower = status.ToLowerInvariant();
        if (lower.Contains("fail") || lower.Contains("error") || lower.Contains("interrupt")) return (Humanize(status), Tone.Danger);
        if (lower.Contains("cancel")) return (Humanize(status), Tone.Warning);
        if (lower.Contains("succe") || lower.Contains("complete") || lower == "done") return (Humanize(status), Tone.Success);
        if (lower == "running") return ("Running", Tone.Accent);
        return (Humanize(status), Tone.Muted);
    }

    internal static (string Label, Tone Tone) CandidateState(string state)
    {
        switch (state)
        {
            case "submitted": return ("Awaiting review", Tone.Warning);
            case "integrated": return ("Integrated", Tone.Success);
            case "archived": return ("Archived", Tone.Muted);
            case "creation_failed": return ("Creation failed", Tone.Danger);
            case "rejected":
            case "abandoned": return (Humanize(state), Tone.Danger);
            default: return (Humanize(state), Tone.Info);
        }
    }

    internal static (string Label, Tone Tone, string Icon) EventKind(string kind)
    {
        switch (kind)
        {
            case "blocker": return ("Blocker", Tone.Danger, "warning");
            case "decision": return ("Decision", Tone.Accent, "check");
            case "review_request": return ("Review request", Tone.Warning, "eye");
            case "status": return ("Status", Tone.Info, "info");
            case "steering": return ("Steering", Tone.Accent, "send");
            default: return ("Message", Tone.Neutral, "chat");
        }
    }

    internal static bool IsArtifactEdit(string op) => op is "artifact_import" or "artifact_upload";

    internal static (string Verb, string Icon, Tone Tone) EditOperation(string op)
    {
        if (IsArtifactEdit(op)) return ("imported", "file-plus", Tone.Success);
        string lower = op.ToLowerInvariant();
        if (lower.Contains("rename")) return ("renamed", "rename", Tone.Info);
        if (lower.Contains("delete")) return ("deleted", "file-minus", Tone.Danger);
        if (lower.Contains("create") || lower.Contains("new")) return ("created", "file-plus", Tone.Success);
        if (lower.Contains("revert")) return ("reverted", "undo", Tone.Warning);
        return ("edited", "file-edit", Tone.Accent);
    }
}

/// <summary>Rounded status chip: soft tinted background, coloured text, optional dot.</summary>
internal sealed class Pill : Control
{
    private Tone tone;
    private readonly bool dot;

    internal Pill(string text = "", Tone tone = Tone.Neutral, bool dot = false)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.SmallBold;
        Margin = new Padding(0, 5, 8, 5);
        this.tone = tone;
        this.dot = dot;
        Text = text;
        Size = Theme.MeasurePill(Text, Font, dot, 22);
    }

    internal Tone Tone => tone;

    internal void Set(string text, Tone next, string? tip = null)
    {
        if (tip is not null) Theme.Tip(this, tip);
        if (Text == text && tone == next) return;

        Text = text;
        tone = next;
        Size = Theme.MeasurePill(Text, Font, dot, 22);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color parent = Theme.OpaqueParent(this);
        e.Graphics.Clear(parent);
        if (Text.Length > 0)
        {
            Theme.DrawPill(e.Graphics, ClientRectangle, Text, tone, Font, dot, parent);
        }
    }
}

/// <summary>Glyph in a soft tinted circle. Used for banners, option rows and status.</summary>
internal sealed class IconView : Control
{
    private string icon;
    private Tone tone;
    internal bool Soft = true;

    internal IconView(string icon, Tone tone = Tone.Accent, int size = 32)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.icon = icon;
        this.tone = tone;
        Size = new Size(size, size);
        Margin = new Padding(0, 2, 10, 2);
    }

    internal void Set(string nextIcon, Tone nextTone)
    {
        if (icon == nextIcon && tone == nextTone) return;

        icon = nextIcon;
        tone = nextTone;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color parent = Theme.OpaqueParent(this);
        g.Clear(parent);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        if (Soft)
        {
            using var brush = new SolidBrush(Theme.ToneSurface(tone, parent));
            g.FillEllipse(brush, bounds);
        }

        int inset = Soft ? (int)(Width * 0.24f) : 1;
        Glyph.Draw(g, icon, Rectangle.Inflate(bounds, -inset, -inset), Theme.ToneText(tone));
    }
}

/// <summary>Rounded container with a title row and an actions area.</summary>
internal sealed class Card : Panel
{
    internal readonly Panel Body = new BufferedPanel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
    internal readonly FlowLayoutPanel Actions = Theme.Flow();
    private readonly Panel header = new BufferedPanel { Dock = DockStyle.Top, BackColor = Theme.Panel };
    private readonly string icon, title, subtitle;

    internal Card(string title, string? subtitle = null, string icon = "")
    {
        this.title = title;
        this.subtitle = subtitle ?? "";
        this.icon = icon;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Panel;
        Padding = new Padding(16, 12, 16, 14);
        Margin = new Padding(0, 0, 14, 14);
        header.Height = Theme.Dpi(this.subtitle.Length > 0 ? 52 : 36);
        Actions.Dock = DockStyle.Right;
        header.Controls.Add(Actions);
        header.Paint += (_, e) =>
        {
            Graphics g = e.Graphics;
            int x = 0;
            if (this.icon.Length > 0)
            {
                Glyph.Draw(g, this.icon, new Rectangle(0, Theme.Dpi(2), Theme.Dpi(18), Theme.Dpi(18)), Theme.AccentText);
                x = Theme.Dpi(26);
            }

            TextRenderer.DrawText(g, this.title, Theme.Title, new Point(x, 0), Theme.Text, TextFormatFlags.NoPrefix);
            if (this.subtitle.Length > 0)
            {
                var subtitleRect = new Rectangle(
                    x,
                    Theme.Dpi(24),
                    Math.Max(1, header.Width - x - Actions.Width - 8),
                    Theme.Dpi(18));
                TextRenderer.DrawText(g, this.subtitle, Theme.Small, subtitleRect, Theme.Muted,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        };
        Controls.Add(Body);
        Controls.Add(header);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.OpaqueParent(this));
        Theme.FillRound(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10, Theme.Panel, Theme.Border);
    }
}

/// <summary>Transient confirmation in the bottom-right corner. Click to dismiss.</summary>
internal sealed class Toast : Control
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 4200 };
    private Tone tone = Tone.Info;

    internal Toast()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Visible = false;
        Font = Theme.Body;
        Cursor = Cursors.Hand;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Visible = false;
        };
        Click += (_, _) =>
        {
            timer.Stop();
            Visible = false;
        };
    }

    internal void Show(string text, Tone next)
    {
        tone = next;
        Text = text;

        Size textSize = TextRenderer.MeasureText(text, Font, new Size(Theme.Dpi(380), 0), TextFormatFlags.WordBreak);
        Size = new Size(
            Math.Min(Theme.Dpi(460), textSize.Width + Theme.Dpi(64)),
            Math.Max(Theme.Dpi(46), textSize.Height + Theme.Dpi(26)));

        using (var path = Theme.Round(new RectangleF(0, 0, Width, Height), 10))
        {
            Region = new Region(path);
        }

        Reposition();
        Visible = true;
        BringToFront();
        Invalidate();
        timer.Stop();
        timer.Start();
    }

    internal void Reposition()
    {
        if (Parent is { } parent)
        {
            Location = new Point(
                Math.Max(0, parent.ClientSize.Width - Width - Theme.Dpi(20)),
                Math.Max(0, parent.ClientSize.Height - Height - Theme.Dpi(44)));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Raised);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var pen = new Pen(Theme.Blend(Theme.ToneText(tone), Theme.Border, 0.55f), 2))
        {
            g.DrawPath(pen, Theme.Round(new RectangleF(1, 1, Width - 2, Height - 2), 10));
        }

        int iconSize = Theme.Dpi(20);
        Glyph.Draw(g, Theme.ToneIcon(tone), new Rectangle(Theme.Dpi(14), (Height - iconSize) / 2, iconSize, iconSize), Theme.ToneText(tone));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Theme.Dpi(44), 0, Width - Theme.Dpi(56), Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Vertical stack whose children always span its width (option rows, agent cards).</summary>
internal sealed class StackPanel : FlowLayoutPanel
{
    private bool fitting;

    internal StackPanel()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoScroll = true;
        Dock = DockStyle.Fill;
        BackColor = Theme.Panel;
        Padding = Padding.Empty;
        Margin = Padding.Empty;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        Fit();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        Fit();
    }

    internal void Fit()
    {
        if (fitting) return;
        fitting = true;
        try
        {
            int width = ClientSize.Width - Padding.Horizontal - 1;
            foreach (Control control in Controls)
            {
                int target = Math.Max(60, width - control.Margin.Horizontal);
                if (control.Width != target) control.Width = target;
            }
        }
        finally
        {
            fitting = false;
        }
    }
}

/// <summary>Formatted, read-only detail views (labels, values, sections) instead of raw text dumps.</summary>
internal sealed class RichWriter
{
    private readonly RichTextBox box;

    internal RichWriter(RichTextBox box) => this.box = box;

    private RichWriter Append(string text, Font font, Color color, int indent = 0)
    {
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionFont = font;
        box.SelectionColor = color;
        box.SelectionIndent = indent;
        box.AppendText(text);
        return this;
    }

    internal RichWriter Title(string text, Color? color = null) => Append(text + "\n", Theme.Title, color ?? Theme.Text);

    internal RichWriter Subtitle(string text, Color? color = null) => Append(text + "\n", Theme.Small, color ?? Theme.Muted);

    internal RichWriter Section(string text) => Append("\n" + text.ToUpperInvariant() + "\n", Theme.Caption, Theme.Muted);

    internal RichWriter Field(string label, string? value, Color? color = null)
        => Append(label + "\t", Theme.Small, Theme.Muted)
            .Append((string.IsNullOrWhiteSpace(value) ? "—" : value) + "\n", Theme.Body, color ?? Theme.Text);

    internal RichWriter Line(string text, Color? color = null) => Append(text + "\n", Theme.Body, color ?? Theme.Text);

    internal RichWriter Note(string text) => Append(text + "\n", Theme.Small, Theme.Muted);

    internal RichWriter Bullet(string text, Color? dot = null, Color? color = null)
        => Append("●  ", Theme.Small, dot ?? Theme.Muted, 4)
            .Append(text + "\n", Theme.Body, color ?? Theme.Text, 4);

    internal RichWriter Code(string text, Color? color = null) => Append(text + "\n", Theme.Mono, color ?? Theme.Text);

    internal RichWriter Gap() => Append("\n", Theme.Small, Theme.Muted);

    /// <summary>Re-renders only when the signature changes, so periodic refreshes never flicker.</summary>
    internal static void Show(RichTextBox box, string signature, Action<RichWriter> build)
    {
        if (box.Tag as string == signature) return;

        box.Tag = signature;
        box.SuspendLayout();
        box.Clear();
        box.SelectionTabs = new[] { Theme.Dpi(136) };
        build(new RichWriter(box));
        box.SelectionStart = 0;
        box.SelectionLength = 0;
        box.ScrollToCaret();
        box.ResumeLayout();
    }
}

internal enum FeedKind { Message, Edit, Command, Job, Task, Candidate, Git, Error }

/// <summary>One entry of the unified timeline (message, edit, command, job, task, candidate, checkpoint).</summary>
internal sealed record FeedItem(string Key, DateTimeOffset At, FeedKind Kind, string? ActorId, string Actor, string Icon, Tone Tone,
    string Title, string Detail, string? Badge = null, Tone BadgeTone = Tone.Neutral, int Added = -1, int Removed = -1, object? Source = null);

/// <summary>Compact receipt list; selection and the visible scroll anchor survive refreshes.</summary>
internal sealed class FeedList : ListBox
{
    private List<FeedItem> items = [];
    private int hoverIndex = -1;
    private string signature = "";
    private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    // EndEllipsis makes MeasureText(Size.Empty) report a bogus tiny width, so measure without it.
    private const TextFormatFlags MeasureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    internal event Action<FeedItem>? Activated;
    internal string EmptyText = "Nothing has happened yet";
    internal string EmptyHint = "";

    internal FeedItem? Current => SelectedIndex >= 0 && SelectedIndex < items.Count ? items[SelectedIndex] : null;
    internal bool AtLatest => Items.Count==0 || TopIndex==0;
    internal void JumpLatest(){if(Items.Count>0)TopIndex=0;}

    internal FeedList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = Math.Min(255, Theme.Dpi(46));
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        Dock = DockStyle.Fill;
        NativeAppearance.DarkControl(this);
        MouseMove += (_, e) => SetHot(IndexFromPoint(e.Location));
        MouseLeave += (_, _) => SetHot(-1);
        MouseClick += (_, e) =>
        {
            int index = IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Left && index >= 0 && index < items.Count) Activated?.Invoke(items[index]);
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && Current is { } item)
            {
                e.SuppressKeyPress = true;
                Activated?.Invoke(item);
            }
        };
        Theme.Tips.SetToolTip(this, "Click an event or press Enter to inspect it.");
    }

    private void SetHot(int index)
    {
        if (index == hoverIndex) return;

        int old = hoverIndex;
        hoverIndex = index;
        if (old >= 0 && old < Items.Count) Invalidate(GetItemRectangle(old));
        if (hoverIndex >= 0 && hoverIndex < Items.Count) Invalidate(GetItemRectangle(hoverIndex));
    }

    internal void SetItems(List<FeedItem> next)
    {
        string nextSignature = string.Join("|", next.Select(i => $"{i.Key}:{i.Badge}:{i.Tone}:{i.Title}:{i.Detail}:{i.Added}:{i.Removed}:{i.Actor}"));
        if (nextSignature == signature) return;

        signature = nextSignature;
        string? selectedKey = Current?.Key;
        int topIndex = TopIndex;
        string? topKey = topIndex > 0 && topIndex < items.Count ? items[topIndex].Key : null;
        BeginUpdate();
        try
        {
            items = next;
            Items.Clear();
            foreach (FeedItem item in next)
            {
                Items.Add(item.Key);
            }

            hoverIndex = -1;
            if (selectedKey is not null)
            {
                int index = next.FindIndex(i => i.Key == selectedKey);
                if (index >= 0) SelectedIndex = index;
            }

            if (topKey is not null)
            {
                int index = next.FindIndex(i => i.Key == topKey);
                if (index >= 0) TopIndex = index;
                else if (topIndex < Items.Count) TopIndex = topIndex;
            }
            else if (Items.Count > 0) TopIndex = 0;
        }
        finally
        {
            EndUpdate();
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        Graphics g = e.Graphics;
        Rectangle bounds = e.Bounds;
        if (e.Index < 0 || e.Index >= items.Count)
        {
            using var empty = new SolidBrush(Theme.Panel);
            g.FillRectangle(empty, bounds);
            return;
        }

        FeedItem item = items[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0;
        bool isHovered = e.Index == hoverIndex;
        Color background;
        if (selected) background = Theme.Selection;
        else if (isHovered) background = Theme.Blend(Theme.NeutralHover, Theme.Panel, 0.75f);
        else background = Theme.Panel;
        using (var brush = new SolidBrush(background))
        {
            g.FillRectangle(brush, bounds);
        }

        using (var line = new Pen(Theme.Blend(Theme.Border, Theme.Panel, 0.55f)))
        {
            g.DrawLine(line, bounds.X + Theme.Dpi(34), bounds.Bottom - 1, bounds.Right - 8, bounds.Bottom - 1);
        }

        int pad = Theme.Dpi(12);
        int iconSize = Theme.Dpi(17);
        var glyph = new Rectangle(bounds.X + pad, bounds.Y + Theme.Dpi(8), iconSize, iconSize);
        Glyph.Draw(g, item.Icon, glyph, Theme.ToneText(item.Tone == Tone.Neutral ? Tone.Muted : item.Tone));
        int x = glyph.Right + Theme.Dpi(9);
        int right = bounds.Right - pad - (isHovered || selected ? Theme.Dpi(24) : 0);
        int top = bounds.Y + Theme.Dpi(3);
        int lineHeight = Theme.Dpi(19);

        string ago = item.At.LocalDateTime.Date == DateTime.Today ? Fmt.Time(item.At) : item.At.LocalDateTime.ToString("MMM d");
        int agoWidth = TextRenderer.MeasureText(g, ago, Theme.Small, Size.Empty, MeasureFlags).Width;
        TextRenderer.DrawText(g, ago, Theme.Small, new Rectangle(right - agoWidth, top, agoWidth + 2, lineHeight), Theme.Faint, TextFlags);

        int titleRight = right - agoWidth - Theme.Dpi(10);
        int textX = x;
        // The receipt is primary; the actual actor is secondary, never a fabricated AI identity.

        Color titleColor = item.Tone == Tone.Danger ? Theme.ErrorText : item.Tone == Tone.Success ? Theme.SuccessText : Theme.Text;
        TextRenderer.DrawText(g, item.Title, item.Kind is FeedKind.Edit or FeedKind.Error or FeedKind.Job ? Theme.Bold : Theme.Body, new Rectangle(textX, top, Math.Max(1, titleRight - textX), lineHeight), titleColor, TextFlags);

        int detailY = top + lineHeight + Theme.Dpi(1);
        int detailRight = right;
        if (item.Added >= 0 || item.Removed >= 0)
        {
            string minus = "−" + Math.Max(0, item.Removed);
            string plus = "+" + Math.Max(0, item.Added);
            int minusWidth = TextRenderer.MeasureText(g, minus, Theme.SmallBold, Size.Empty, MeasureFlags).Width;
            int plusWidth = TextRenderer.MeasureText(g, plus, Theme.SmallBold, Size.Empty, MeasureFlags).Width;
            TextRenderer.DrawText(g, minus, Theme.SmallBold, new Rectangle(right - minusWidth, detailY, minusWidth + 2, lineHeight), Theme.RemovedText, TextFlags);
            TextRenderer.DrawText(g, plus, Theme.SmallBold, new Rectangle(right - minusWidth - plusWidth - Theme.Dpi(6), detailY, plusWidth + 2, lineHeight), Theme.AddedText, TextFlags);
            detailRight = right - minusWidth - plusWidth - Theme.Dpi(14);
        }

        if (item.Badge is { Length: > 0 })
        {
            Size badgeSize = Theme.MeasurePill(item.Badge, null, false, Theme.Dpi(18));
            Theme.DrawPill(g,
                new Rectangle(detailRight - badgeSize.Width, detailY + (lineHeight - badgeSize.Height) / 2, badgeSize.Width, badgeSize.Height),
                item.Badge, item.BadgeTone, null, false, background);
            detailRight -= badgeSize.Width + Theme.Dpi(8);
        }

        string detail = (item.Actor.Length > 0 && item.Actor != "Direct / local" ? item.Actor + " · " : "") + item.Detail;
        TextRenderer.DrawText(g, detail, Theme.Small, new Rectangle(x, detailY, Math.Max(1, detailRight - x - Theme.Dpi(4)), lineHeight), Theme.Muted, TextFlags);

        if (isHovered || selected)
        {
            int glyphSize = Theme.Dpi(16);
            Glyph.Draw(g, "chevron-right", new Rectangle(bounds.Right - pad - glyphSize, bounds.Y + (bounds.Height - glyphSize) / 2, glyphSize, glyphSize), Theme.Muted);
        }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F || items.Count != 0 || !IsHandleCreated) return;

        using var g = Graphics.FromHwnd(Handle);
        int top = Theme.Dpi(40);
        int width = Math.Max(10, ClientSize.Width - 40);
        TextRenderer.DrawText(g, EmptyText, Theme.Title, new Rectangle(20, top, width, Theme.Dpi(26)), Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        if (EmptyHint.Length > 0)
        {
            TextRenderer.DrawText(g, EmptyHint, Theme.Small, new Rectangle(20, top + Theme.Dpi(28), width, Theme.Dpi(80)), Theme.Faint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
internal sealed class TaskColumn : Panel
{
    private readonly ListBox list = new() { DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None, IntegralHeight = false, Dock = DockStyle.Fill };
    private readonly Panel header = new BufferedPanel { Dock = DockStyle.Top };
    private readonly Label empty;
    private List<BoardTask> tasks = [];
    private readonly string title;
    private readonly Tone tone;
    private readonly Func<string, string> agentName;
    private int hoverIndex = -1;
    private bool suppress;
    private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    private const TextFormatFlags MeasureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    internal event Action<BoardTask>? Picked, Activated;

    internal BoardTask? Current => list.SelectedIndex >= 0 && list.SelectedIndex < tasks.Count ? tasks[list.SelectedIndex] : null;

    internal int Count => tasks.Count;

    internal TaskColumn(string title, Tone tone, string emptyText, Func<string, string> agentName)
    {
        this.title = title;
        this.tone = tone;
        this.agentName = agentName;
        Dock = DockStyle.Fill;
        BackColor = Theme.Base;
        Padding = new Padding(4, 0, 4, 0);
        Margin = Padding.Empty;

        header.Height = Theme.Dpi(36);
        header.BackColor = Theme.Base;
        header.Paint += PaintHeader;

        list.BackColor = Theme.Base;
        list.ItemHeight = Math.Min(255, Theme.Dpi(78));
        NativeAppearance.DarkControl(list);
        list.DrawItem += DrawCard;
        list.SelectedIndexChanged += (_, _) =>
        {
            if (!suppress && Current is { } task) Picked?.Invoke(task);
        };
        list.DoubleClick += (_, _) =>
        {
            if (Current is { } task) Activated?.Invoke(task);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && Current is { } task)
            {
                e.SuppressKeyPress = true;
                Activated?.Invoke(task);
            }
        };
        list.MouseMove += (_, e) => SetHot(list.IndexFromPoint(e.Location));
        list.MouseLeave += (_, _) => SetHot(-1);
        Theme.Tips.SetToolTip(list, "Select a task to see details and actions. Double-click to manage it.");

        empty = Theme.Label(emptyText, true, Theme.Small);
        empty.AutoSize = false;
        empty.Dock = DockStyle.Top;
        empty.Height = Theme.Dpi(44);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.ForeColor = Theme.Faint;

        Controls.Add(list);
        Controls.Add(empty);
        Controls.Add(header);
    }

    private void SetHot(int index)
    {
        if (index == hoverIndex) return;

        int old = hoverIndex;
        hoverIndex = index;
        if (old >= 0 && old < list.Items.Count) list.Invalidate(list.GetItemRectangle(old));
        if (hoverIndex >= 0 && hoverIndex < list.Items.Count) list.Invalidate(list.GetItemRectangle(hoverIndex));
    }

    internal void SetTasks(IReadOnlyList<BoardTask> next)
    {
        empty.Visible = next.Count == 0;
        if (tasks.SequenceEqual(next)) return;

        string? selectedId = Current?.Id;
        suppress = true;
        list.BeginUpdate();
        try
        {
            tasks = next.ToList();
            list.Items.Clear();
            foreach (BoardTask task in tasks)
            {
                list.Items.Add(task.Id);
            }

            hoverIndex = -1;
            if (selectedId is not null)
            {
                int index = tasks.FindIndex(t => t.Id == selectedId);
                if (index >= 0) list.SelectedIndex = index;
            }
        }
        finally
        {
            list.EndUpdate();
            suppress = false;
        }

        header.Invalidate();
    }

    internal void ClearSelection()
    {
        suppress = true;
        list.ClearSelected();
        suppress = false;
    }

    internal bool SelectTask(string id)
    {
        int index = tasks.FindIndex(t => t.Id == id);
        if (index < 0) return false;

        list.SelectedIndex = index;
        list.Focus();
        return true;
    }

    private void PaintHeader(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Base);

        int dotSize = Theme.Dpi(9);
        int dotY = (header.Height - dotSize) / 2;
        SmoothingMode smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(Theme.ToneText(tone)))
        {
            g.FillEllipse(brush, Theme.Dpi(4), dotY, dotSize, dotSize);
        }
        g.SmoothingMode = smoothing;

        string label = title.ToUpperInvariant();
        int labelWidth = TextRenderer.MeasureText(g, label, Theme.SmallBold, Size.Empty, MeasureFlags).Width;
        TextRenderer.DrawText(g, label, Theme.SmallBold, new Rectangle(Theme.Dpi(19), 0, labelWidth + 4, header.Height), Theme.Text, TextFlags);

        var countRect = new Rectangle(Theme.Dpi(25) + labelWidth, (header.Height - Theme.Dpi(18)) / 2, Theme.Dpi(44), Theme.Dpi(18));
        Theme.DrawPill(g, countRect, tasks.Count.ToString(), Tone.Neutral, null, false, Theme.Base);
    }

    private static string Lease(DateTimeOffset lease)
    {
        TimeSpan left = lease - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) return "lease expired";
        if (left.TotalMinutes < 60) return $"{(int)Math.Ceiling(left.TotalMinutes)}m left";
        return $"{(int)left.TotalHours}h left";
    }

    private void DrawCard(object? sender, DrawItemEventArgs e)
    {
        Graphics g = e.Graphics;
        using (var background = new SolidBrush(Theme.Base))
        {
            g.FillRectangle(background, e.Bounds);
        }

        if (e.Index < 0 || e.Index >= tasks.Count) return;

        BoardTask task = tasks[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0;
        bool isHovered = e.Index == hoverIndex;
        var card = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 3, e.Bounds.Width - 5, e.Bounds.Height - 7);
        Color fill;
        if (selected) fill = Theme.Selection;
        else if (isHovered) fill = Theme.Raised;
        else fill = Theme.Panel;
        Color border = selected ? Theme.Accent : Theme.Border;
        Theme.FillRound(g, card, 7, fill, border);

        using (var stripe = new SolidBrush(Theme.ToneText(tone)))
        {
            g.FillRectangle(stripe, card.X + 1, card.Y + Theme.Dpi(9), 3, Math.Max(4, card.Height - Theme.Dpi(18)));
        }

        int x = card.X + Theme.Dpi(12);
        int width = Math.Max(10, card.Width - Theme.Dpi(20));
        TextRenderer.DrawText(g, task.Title, Theme.Bold, new Rectangle(x, card.Y + Theme.Dpi(7), width, Theme.Dpi(38)), Theme.Text,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        int y = card.Bottom - Theme.Dpi(25);
        if (task.OwnerId is { } owner)
        {
            string name = agentName(owner);
            Theme.DrawAvatar(g, new Rectangle(x, y + Theme.Dpi(1), Theme.Dpi(18), Theme.Dpi(18)), name, owner);
            TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(x + Theme.Dpi(24), y, width / 2, Theme.Dpi(20)), AgentColors.For(owner), TextFlags);
        }
        else
        {
            TextRenderer.DrawText(g, "Unassigned", Theme.Small, new Rectangle(x, y, width / 2, Theme.Dpi(20)), Theme.Muted, TextFlags);
        }

        string meta = (task.Status == "in_progress" && task.LeaseUntil is { } lease ? Lease(lease) + "  ·  " : "") + "rev " + task.Revision;
        TextRenderer.DrawText(g, meta, Theme.Small, new Rectangle(x, y, width, Theme.Dpi(20)), Theme.Faint, TextFlags | TextFormatFlags.Right);
    }
}
