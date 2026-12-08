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
    internal static Color C(string hex) => ColorTranslator.FromHtml(hex);

    internal static Color OpaqueParent(Control control)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.BackColor.A == 255) return parent.BackColor;
        }
        return Panel;
    }

    internal static Color Base = C("#0e0e11"), Bar = C("#111115"), Panel = C("#141418"),
        Raised = C("#1a1a20"), Border = C("#26262e"), Text = C("#e6e6ea"), Muted = C("#9a9aa6"),
        Accent = C("#3a74c4"), AccentText = C("#8fb8ee"), Selection = C("#182234"),
        Success = C("#5fc58a"), Warning = C("#e8b64f"), Error = C("#e5646e"), Info = C("#5aa9e6");

    internal static string Preset { get; private set; } = "graphite";
    internal static bool Light => Preset == "light";
    internal static Color AccentHover = C("#4787d7"), NeutralHover = C("#24242d"), ApprovalSurface = C("#221c0f");
    internal static Color AddedSurface = C("#12261a"), RemovedSurface = C("#2a161a");
    internal static Color AddedText => Light ? C("#23673c") : Success;
    internal static Color RemovedText => Light ? C("#a22d39") : Error;
    internal static Color WarningText => Light ? C("#855b0e") : Warning;
    internal static Color SuccessText => Light ? C("#23673c") : Success;
    internal static Color ErrorText => Light ? C("#a22d39") : Error;
    internal static Color InfoText => Light ? C("#1d5d99") : Info;

    /// <summary>Very quiet text: timestamps, separators, hints.</summary>
    internal static Color Faint => Blend(Muted, Panel, 0.72f);

    // Loaded before controls exist so native HWNDs and rich-text formatting
    // never retain old palette colors. Explicit restart preserves active jobs.
    internal static void ApplyPreset(string? preset)
    {
        Preset = preset is "violet" or "mono" or "light" ? preset : "graphite";
        var palette = Preset switch
        {
            "violet" => new[] { "#0d0c13", "#11101a", "#15131f", "#1c1929", "#262338", "#e6e6ea", "#9a9aa6", "#54489e", "#b8acee", "#25203d", "#6959b6", "#28233c" },
            "mono" => new[] { "#0f0f10", "#121213", "#161617", "#1d1d1f", "#2a2a2c", "#e6e6ea", "#9a9aa6", "#5a606b", "#b9c2cf", "#24262b", "#6f7785", "#29292b" },
            "light" => new[] { "#f6f6f8", "#ededf1", "#ffffff", "#ebebf0", "#d9d9e0", "#1c1c22", "#5c5c68", "#2f64b0", "#24579e", "#dde8f8", "#3c74c4", "#e2e2e8" },
            _ => new[] { "#0e0e11", "#111115", "#141418", "#1a1a20", "#26262e", "#e6e6ea", "#9a9aa6", "#3a74c4", "#8fb8ee", "#182234", "#4787d7", "#24242d" }
        };

        Base = C(palette[0]);
        Bar = C(palette[1]);
        Panel = C(palette[2]);
        Raised = C(palette[3]);
        Border = C(palette[4]);
        Text = C(palette[5]);
        Muted = C(palette[6]);
        Accent = C(palette[7]);
        AccentText = C(palette[8]);
        Selection = C(palette[9]);
        AccentHover = C(palette[10]);
        NeutralHover = C(palette[11]);
        ApprovalSurface = C(Light ? "#fff2d7" : "#221c0f");
        AddedSurface = C(Light ? "#e1f3e7" : "#12261a");
        RemovedSurface = C(Light ? "#f9e3e6" : "#2a161a");
        Info = C(Light ? "#1d5d99" : "#5aa9e6");
    }

    internal static Color Blend(Color fg, Color bg, float amount)
    {
        int red = Math.Clamp((int)(bg.R + (fg.R - bg.R) * amount), 0, 255);
        int green = Math.Clamp((int)(bg.G + (fg.G - bg.G) * amount), 0, 255);
        int blue = Math.Clamp((int)(bg.B + (fg.B - bg.B) * amount), 0, 255);
        return Color.FromArgb(red, green, blue);
    }

    internal static Color ToneText(Tone tone) => tone switch
    {
        Tone.Accent => AccentText,
        Tone.Success => SuccessText,
        Tone.Warning => WarningText,
        Tone.Danger => ErrorText,
        Tone.Info => InfoText,
        Tone.Muted => Muted,
        _ => Text
    };

    /// <summary>Soft tinted background used behind pills, badges and icon chips.</summary>
    internal static Color ToneSurface(Tone tone, Color? over = null)
    {
        Color background = over ?? Panel;
        if (tone is Tone.Neutral or Tone.Muted) return Blend(Text, background, Light ? 0.07f : 0.09f);
        return Blend(ToneText(tone), background, Light ? 0.13f : 0.18f);
    }

    internal static string ToneIcon(Tone tone) => tone switch
    {
        Tone.Success => "success",
        Tone.Danger => "error",
        Tone.Warning => "warning",
        _ => "info"
    };

    internal static float DpiFactor { get; } = ComputeDpi();

    private static float ComputeDpi()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Clamp(g.DpiX / 96f, 1f, 4f);
        }
        catch
        {
            return 1f;
        }
    }

    /// <summary>Scales an owner-drawn measurement (row heights, avatars) with the system DPI.</summary>
    internal static int Dpi(int value) => (int)Math.Round(value * DpiFactor);

    internal static readonly Font Body = new("Segoe UI", 9.75f), Small = new("Segoe UI", 8.5f),
        Bold = new("Segoe UI", 9.75f, FontStyle.Bold), Heading = new("Segoe UI Semibold", 15f),
        Mono = new("Consolas", 9.5f), SmallBold = new("Segoe UI Semibold", 8.5f),
        Title = new("Segoe UI Semibold", 11f), Display = new("Segoe UI Semibold", 18f), Caption = new("Segoe UI Semibold", 7.75f);

    /// <summary>One shared tooltip provider: every actionable control explains itself.</summary>
    internal static readonly ToolTip Tips = new() { AutoPopDelay = 15000, InitialDelay = 380, ReshowDelay = 90, ShowAlways = true };

    /// <summary>Main-window hook that surfaces "why is this unavailable" in the status bar.</summary>
    internal static Action<string>? BlockedNotice;

    internal static T Tip<T>(T control, string? text) where T : Control
    {
        if (control is RamcaButton button)
        {
            button.Tip = text;
            return control;
        }

        Tips.SetToolTip(control, text ?? "");
        if (!string.IsNullOrWhiteSpace(text)) control.AccessibleDescription = text;
        return control;
    }

    internal static Panel Surface(Color? color = null) => new BufferedPanel { BackColor = color ?? Panel, Dock = DockStyle.Fill };

    internal static Label Label(string text, bool muted = false, Font? font = null) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = muted ? Muted : Text,
        Font = font ?? Body,
        Margin = new Padding(0, 4, 8, 4),
        UseMnemonic = false
    };

    internal static Label Toned(string text, Tone tone, Font? font = null)
    {
        var label = Label(text, false, font);
        label.ForeColor = ToneText(tone);
        return label;
    }

    internal static Label Section(string text)
    {
        var label = Label(text.ToUpperInvariant(), true, Caption);
        label.Margin = new Padding(2, 14, 0, 6);
        return label;
    }

    internal static FlowLayoutPanel Flow(bool vertical = false) => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        FlowDirection = vertical ? FlowDirection.TopDown : FlowDirection.LeftToRight,
        Margin = Padding.Empty,
        Padding = Padding.Empty,
        BackColor = Color.Transparent
    };

    internal static TextBox Input(bool multiline = false, string? placeholder = null) => new()
    {
        Font = Body,
        BackColor = Base,
        ForeColor = Text,
        BorderStyle = BorderStyle.FixedSingle,
        Multiline = multiline,
        ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
        PlaceholderText = placeholder ?? ""
    };

    internal static RichTextBox Reader(bool mono = false) => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BackColor = Panel,
        ForeColor = Text,
        Font = mono ? Mono : Body,
        BorderStyle = BorderStyle.None,
        DetectUrls = false,
        WordWrap = !mono,
        HideSelection = false
    };

    internal static ComboBox Combo() => new DarkCombo
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat,
        BackColor = Raised,
        ForeColor = Text,
        Font = Body
    };

    internal static Button Button(string text, Action action, string icon = "", bool primary = false)
        => Button(text, action, icon, primary ? ButtonKind.Primary : ButtonKind.Secondary);

    internal static RamcaButton Button(string text, Action action, string icon, ButtonKind kind, string? tip = null)
    {
        var button = new RamcaButton
        {
            Text = text,
            IconKey = icon,
            Kind = kind,
            AutoSize = true,
            MinimumSize = new Size(32, 32),
            AccessibleName = text
        };
        button.Click += (_, _) => action();
        if (tip is not null) button.Tip = tip;
        return button;
    }

    /// <summary>Square, icon-only button. The tooltip doubles as the accessible name.</summary>
    internal static RamcaButton IconButton(string icon, Action action, string tip, ButtonKind kind = ButtonKind.Ghost)
    {
        var button = Button("", action, icon, kind, tip);
        button.IconOnly = true;
        button.AccessibleName = tip;
        button.AutoSize = false;
        button.Size = new Size(32, 32);
        return button;
    }

    internal const int Fill = -1, Auto = -2;

    private static SizeType Kind(int value)
    {
        if (value == Auto) return SizeType.AutoSize;
        if (value < 0) return SizeType.Percent;
        return SizeType.Absolute;
    }

    private static float Amount(int value)
    {
        if (value == Auto) return 0;
        if (value < 0) return 100;
        return value;
    }

    /// <summary>Single-column table. Positive = pixels, Fill (-1) = remaining space, Auto (-2) = content size.</summary>
    internal static TableLayoutPanel Rows(params int[] heights)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = heights.Length,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in heights)
            panel.RowStyles.Add(new RowStyle(Kind(height), Amount(height)));
        return panel;
    }

    /// <summary>Single-row table. Positive = pixels, Fill (-1) = remaining space, Auto (-2) = content size.</summary>
    internal static TableLayoutPanel Cols(params int[] widths)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = widths.Length,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var width in widths)
            panel.ColumnStyles.Add(new ColumnStyle(Kind(width), Amount(width)));
        return panel;
    }

    internal static SplitContainer Split(bool horizontal = false, int first = 250) => new()
    {
        Dock = DockStyle.Fill,
        Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
        BackColor = Border,
        SplitterWidth = 5,
        Size = new Size(950, 650),
        SplitterDistance = first,
        Panel1MinSize = 120,
        Panel2MinSize = 120
    };

    internal static Panel Wrap(Control child, int padding = 12)
    {
        var panel = Surface();
        panel.Padding = new Padding(padding);
        panel.Controls.Add(child);
        child.Dock = DockStyle.Fill;
        return panel;
    }

    internal static void WriteDiff(RichTextBox view, string diff)
    {
        view.SuspendLayout();
        view.Clear();
        foreach (var line in diff.Split('\n'))
        {
            bool added = line.StartsWith("+") && !line.StartsWith("+++");
            bool removed = line.StartsWith("-") && !line.StartsWith("---");

            if (added) view.SelectionColor = AddedText;
            else if (removed) view.SelectionColor = RemovedText;
            else if (line.StartsWith("@@")) view.SelectionColor = AccentText;
            else view.SelectionColor = Text;

            if (added) view.SelectionBackColor = AddedSurface;
            else if (removed) view.SelectionBackColor = RemovedSurface;
            else view.SelectionBackColor = Panel;

            view.AppendText(line.TrimEnd('\r') + Environment.NewLine);
        }
        view.Select(0, 0);
        view.ScrollToCaret();
        view.ResumeLayout();
    }

    internal static GraphicsPath Round(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Max(1f, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void FillRound(Graphics g, RectangleF bounds, float radius, Color fill, Color? border = null)
    {
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Round(bounds, radius))
        {
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (border is { } borderColor)
            {
                using var pen = new Pen(borderColor);
                g.DrawPath(pen, path);
            }
        }
        g.SmoothingMode = previous;
    }

    internal static Size MeasurePill(string text, Font? font = null, bool dot = false, int height = 20)
    {
        var size = TextRenderer.MeasureText(text, font ?? SmallBold, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        return new Size(size.Width + 16 + (dot ? 10 : 0), height);
    }

    internal static Size DrawPill(Graphics g, Rectangle bounds, string text, Tone tone, Font? font = null, bool dot = false, Color? over = null)
    {
        var textFont = font ?? SmallBold;
        var measured = MeasurePill(text, textFont, dot, bounds.Height);
        var pill = new Rectangle(bounds.X, bounds.Y,
            Math.Min(measured.Width, Math.Max(12, bounds.Width)), bounds.Height);

        FillRound(g, pill, pill.Height / 2f, ToneSurface(tone, over));

        var foreground = ToneText(tone);
        int textX = pill.X + 8;
        if (dot)
        {
            var previous = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(foreground))
                g.FillEllipse(brush, textX, pill.Y + pill.Height / 2f - 3, 6, 6);
            g.SmoothingMode = previous;
            textX += 10;
        }

        TextRenderer.DrawText(g, text, textFont,
            new Rectangle(textX, pill.Y, Math.Max(1, pill.Right - textX - 6), pill.Height), foreground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        return pill.Size;
    }

    private static readonly Dictionary<int, Font> avatarFonts = new();

    private static Font AvatarFont(int height)
    {
        if (!avatarFonts.TryGetValue(height, out var font))
        {
            font = new Font("Segoe UI Semibold", Math.Max(6f, height * 0.38f), FontStyle.Regular, GraphicsUnit.Pixel);
            avatarFonts[height] = font;
        }
        return font;
    }

    /// <summary>Initials in a soft circle. Colour is stable per agent so a name looks the same everywhere.</summary>
    internal static void DrawAvatar(Graphics g, Rectangle bounds, string name, string? id)
    {
        var color = AgentColors.For(id ?? name);
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(Blend(color, Panel, Light ? 0.20f : 0.28f)))
            g.FillEllipse(brush, bounds);
        using (var pen = new Pen(Blend(color, Panel, 0.60f), 1f))
            g.DrawEllipse(pen, bounds.X + 0.5f, bounds.Y + 0.5f, bounds.Width - 1f, bounds.Height - 1f);
        g.SmoothingMode = previous;

        TextRenderer.DrawText(g, AgentColors.Initials(name), AvatarFont(bounds.Height), bounds,
            Light ? Blend(Color.Black, color, 0.30f) : Blend(Color.White, color, 0.45f),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    internal static Bitmap IconBitmap(string key, Color color, int size = 16)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Glyph.Draw(g, key, new Rectangle(0, 0, size, size), color);
        return bitmap;
    }

    /// <summary>Dark, icon-rich dropdown menu. Destructive entries are tinted red.</summary>
    internal static ContextMenuStrip Menu(params MenuEntry[] entries)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = true,
            ShowItemToolTips = true,
            Font = Body,
            BackColor = Raised,
            ForeColor = Text
        };
        var blockable = new List<(ToolStripMenuItem Item, MenuEntry Entry, Tone Tone)>();

        foreach (var entry in entries)
        {
            if (entry.Text == "-")
            {
                menu.Items.Add(new ToolStripSeparator());
                continue;
            }

            var tone = entry.Kind switch
            {
                ButtonKind.Danger => Tone.Danger,
                ButtonKind.Warning => Tone.Warning,
                ButtonKind.Success => Tone.Success,
                _ => Tone.Neutral
            };
            var item = new ToolStripMenuItem(entry.Text)
            {
                ShortcutKeyDisplayString = entry.Shortcut,
                Tag = tone,
                Padding = new Padding(2, 5, 2, 5),
                ToolTipText = entry.Tip
            };
            if (entry.Icon.Length > 0)
                item.Image = IconBitmap(entry.Icon, ToneText(tone == Tone.Neutral ? Tone.Muted : tone), 16);

            item.Click += (_, _) =>
            {
                var reason = entry.Blocked?.Invoke();
                if (reason is not null)
                {
                    BlockedNotice?.Invoke(reason);
                    return;
                }
                entry.Action();
            };
            if (entry.Blocked is not null) blockable.Add((item, entry, tone));
            menu.Items.Add(item);
        }

        menu.Opening += (_, _) =>
        {
            foreach (var (item, entry, tone) in blockable)
            {
                var reason = entry.Blocked!.Invoke();
                item.Tag = reason is null ? tone : Tone.Muted;
                item.ToolTipText = reason is null ? entry.Tip : "Unavailable — " + reason;
            }
        };
        return menu;
    }
}

internal sealed record MenuEntry(string Text, string Icon, Action Action, string? Shortcut = null, ButtonKind Kind = ButtonKind.Secondary, Func<string?>? Blocked = null, string? Tip = null)
{
    internal static readonly MenuEntry Separator = new("-", "", () => { });
}

internal sealed class DarkMenuColors : ProfessionalColorTable
{
    public override Color MenuItemSelected => Theme.NeutralHover;
    public override Color MenuItemSelectedGradientBegin => Theme.NeutralHover;
    public override Color MenuItemSelectedGradientEnd => Theme.NeutralHover;
    public override Color MenuItemPressedGradientBegin => Theme.Selection;
    public override Color MenuItemPressedGradientEnd => Theme.Selection;
    public override Color MenuItemBorder => Theme.Border;
    public override Color MenuBorder => Theme.Border;
    public override Color ToolStripDropDownBackground => Theme.Raised;
    public override Color ImageMarginGradientBegin => Theme.Raised;
    public override Color ImageMarginGradientMiddle => Theme.Raised;
    public override Color ImageMarginGradientEnd => Theme.Raised;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    internal DarkMenuRenderer() : base(new DarkMenuColors())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (!e.Item.Enabled) e.TextColor = Theme.Muted;
        else if (e.Item.Tag is Tone tone) e.TextColor = Theme.ToneText(tone);
        else e.TextColor = Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Muted;
        base.OnRenderArrow(e);
    }
}

internal sealed class BufferedPanel : Panel
{
    internal BufferedPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}

/// <summary>
/// Owner-drawn button with semantic variants, hover animation, focus ring, optional
/// icon, count badge, dropdown chevron, and a "blocked" state: instead of a dead,
/// greyed-out control, a blocked button explains why it is unavailable (tooltip,
/// balloon and status bar) when hovered or clicked.
/// </summary>
internal sealed class RamcaButton : Button
{
    internal string IconKey = "";
    internal ButtonKind Kind = ButtonKind.Secondary;
    internal bool Selected, IconOnly, Dropdown, NavStyle = false;
    internal string? Badge;
    internal Tone BadgeTone = Tone.Accent;
    internal string? AvatarId = null;
    internal Tone? Dot = null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Primary
    {
        get => Kind == ButtonKind.Primary;
        set
        {
            if (value) Kind = ButtonKind.Primary;
            else if (Kind == ButtonKind.Primary) Kind = ButtonKind.Secondary;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Ghost
    {
        get => Kind == ButtonKind.Ghost;
        set
        {
            if (value) Kind = ButtonKind.Ghost;
            else if (Kind == ButtonKind.Ghost) Kind = ButtonKind.Secondary;
        }
    }

    private string? tip;
    private string? blocked;
    private float hoverAmount;
    private System.Windows.Forms.Timer? transition;
    private bool hover;
    private bool pressed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? Tip
    {
        get => tip;
        set
        {
            if (tip == value) return;
            tip = value;
            RefreshTip();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? BlockedReason
    {
        get => blocked;
        set
        {
            if (blocked == value) return;
            blocked = value;
            RefreshTip();
            Invalidate();
        }
    }

    internal bool Blocked => blocked is not null;

    private void RefreshTip()
    {
        string? text;
        if (blocked is null) text = tip;
        else if (tip is null) text = "Unavailable — " + blocked;
        else text = tip + "\n\nUnavailable — " + blocked;

        Theme.Tips.SetToolTip(this, text ?? "");
        AccessibleDescription = text;
    }

    internal RamcaButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        ForeColor = Theme.Text;
        BackColor = Theme.Panel;
        Font = Theme.Body;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 6, 0);
        Padding = new Padding(12, 6, 12, 6);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (IconOnly)
            return new Size(Math.Max(32, MinimumSize.Width), Math.Max(32, MinimumSize.Height));

        var textSize = TextRenderer.MeasureText(Text, Font);
        int width = textSize.Width + 24;
        if (IconKey.Length > 0 || AvatarId is not null) width += 24;
        if (Badge is { Length: > 0 }) width += Theme.MeasurePill(Badge, null, false, 18).Width + 6;
        if (Dropdown) width += 16;
        return new Size(Math.Max(MinimumSize.Width, width), Math.Max(32, textSize.Height + 12));
    }

    protected override void OnClick(EventArgs e)
    {
        if (blocked is not null)
        {
            Theme.Tips.Show(blocked, this, 0, Height + 4, 2600);
            Theme.BlockedNotice?.Invoke(blocked);
            return;
        }
        base.OnClick(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true;
        AnimateHover();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        pressed = false;
        AnimateHover();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    private void AnimateHover()
    {
        if (!NativeAppearance.MotionEnabled)
        {
            hoverAmount = hover ? 1 : 0;
            Invalidate();
            return;
        }

        if (transition is null)
        {
            transition = new System.Windows.Forms.Timer { Interval = 16 };
            transition.Tick += (_, _) =>
            {
                hoverAmount = Math.Clamp(hoverAmount + (hover ? 0.14f : -0.14f), 0, 1);
                Invalidate();
                if (hoverAmount is 0 or 1) transition.Stop();
            };
        }
        transition.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) transition?.Dispose();
        base.Dispose(disposing);
    }

    private (Color Bg, Color Fg, Color Border) Palette(Color parent, bool off)
    {
        bool flat = Kind == ButtonKind.Ghost || NavStyle;

        if (off)
        {
            Color background = flat ? parent : Theme.Bar;
            Color border = flat ? parent : Theme.Border;
            return (background, Theme.Blend(Theme.Muted, parent, 0.70f), border);
        }

        if (Selected) return (Theme.Selection, Theme.AccentText, NavStyle ? Theme.Selection : Theme.Accent);
        if (pressed) return (Theme.Selection, Theme.Text, Theme.Selection);

        Color Mix(Color rest, Color hot) => Theme.Blend(hot, rest, hoverAmount);

        switch (Kind)
        {
            case ButtonKind.Primary:
            {
                var background = Mix(Theme.Accent, Theme.AccentHover);
                return (background, Color.White, background);
            }
            case ButtonKind.Danger:
            case ButtonKind.Success:
            case ButtonKind.Warning:
            {
                Tone tone;
                if (Kind == ButtonKind.Danger) tone = Tone.Danger;
                else if (Kind == ButtonKind.Success) tone = Tone.Success;
                else tone = Tone.Warning;

                var color = Theme.ToneText(tone);
                var rest = Theme.Blend(color, Theme.Raised, Theme.Light ? 0.10f : 0.15f);
                var hot = Theme.Blend(color, Theme.Raised, Theme.Light ? 0.20f : 0.28f);
                return (Mix(rest, hot), color, Theme.Blend(color, Theme.Border, 0.45f));
            }
            case ButtonKind.Ghost:
            {
                var background = Mix(parent, Theme.NeutralHover);
                return (background, Theme.Text, background);
            }
            default:
                return (Mix(Theme.Raised, Theme.NeutralHover), Theme.Text, Theme.Border);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var parent = Theme.OpaqueParent(this);
        g.Clear(parent);

        bool off = !Enabled || blocked is not null;
        var (background, foreground, border) = Palette(parent, off);
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f);

        using (var path = Theme.Round(rect, 6))
        {
            using (var brush = new SolidBrush(background)) g.FillPath(brush, path);
            if (border != background)
            {
                using var pen = new Pen(border);
                g.DrawPath(pen, path);
            }
            if (Focused && ShowFocusCues)
            {
                using var ring = new Pen(Theme.AccentText, 2);
                g.DrawPath(ring, path);
            }
        }

        if (NavStyle && Selected)
        {
            using var marker = new SolidBrush(Theme.AccentText);
            g.FillRectangle(marker, 1, 8, 3, Math.Max(4, Height - 16));
        }

        int x = IconOnly ? (Width - 18) / 2 : 12;
        if (AvatarId is not null && !IconOnly)
        {
            Theme.DrawAvatar(g, new Rectangle(x - 1, (Height - 20) / 2, 20, 20), Text, AvatarId);
            x += 25;
        }
        else if (IconKey.Length > 0)
        {
            Glyph.Draw(g, IconKey, new Rectangle(x, (Height - 18) / 2, 18, 18), foreground);
            x += 24;
        }

        if (IconOnly)
        {
            if (Badge is { Length: > 0 } || Dot is not null)
            {
                using var dotBrush = new SolidBrush(Theme.ToneText(Dot ?? BadgeTone));
                g.FillEllipse(dotBrush, Width - 11, 5, 7, 7);
            }
            return;
        }

        int right = Width - 8;
        if (Dropdown)
        {
            Glyph.Draw(g, "chevron-down", new Rectangle(right - 14, (Height - 14) / 2, 14, 14), foreground);
            right -= 18;
        }
        if (Dot is { } presence)
        {
            using var dotBrush = new SolidBrush(Theme.ToneText(presence));
            g.FillEllipse(dotBrush, right - 9, (Height - 8) / 2f, 8, 8);
            right -= 16;
        }
        if (Badge is { Length: > 0 })
        {
            var size = Theme.MeasurePill(Badge, null, false, 18);
            Theme.DrawPill(g, new Rectangle(right - size.Width, (Height - 18) / 2, size.Width, 18), Badge, BadgeTone, null, false, background);
            right -= size.Width + 6;
        }

        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Math.Max(1, right - x), Height), foreground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Vector icon set drawn on a 20×20 grid. Crisp at any DPI; no image assets.</summary>
internal static class Glyph
{
    internal static void Draw(Graphics g, string key, Rectangle rect, Color color)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(rect.X, rect.Y);
        g.ScaleTransform(rect.Width / 20f, rect.Height / 20f);

        using var pen = new Pen(color, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var fill = new SolidBrush(color);

        void Line(params Point[] points) => g.DrawLines(pen, points);
        void Box(int x, int y, int width, int height) => g.DrawRectangle(pen, x, y, width, height);
        void Circle(float x, float y, float width, float height) => g.DrawEllipse(pen, x, y, width, height);
        void Arc(float x, float y, float width, float height, float start, float sweep) => g.DrawArc(pen, x, y, width, height, start, sweep);
        void Dot(float x, float y, float radius = 1.2f) => g.FillEllipse(fill, x - radius, y - radius, radius * 2, radius * 2);

        void File()
        {
            Line(At(5, 2), At(12, 2), At(16, 6), At(16, 18), At(5, 18), At(5, 2));
            Line(At(12, 2), At(12, 6), At(16, 6));
        }

        static Point At(int x, int y) => new(x, y);

        switch (key)
        {
            case "home":
                Line(At(3, 10), At(10, 3), At(17, 10));
                Line(At(5, 8), At(5, 17), At(15, 17), At(15, 8));
                Line(At(8, 17), At(8, 12), At(12, 12), At(12, 17));
                break;
            case "chat":
                Line(At(3, 4), At(17, 4), At(17, 14), At(8, 14), At(4, 17), At(4, 14), At(3, 14), At(3, 4));
                break;
            case "folder":
                Line(At(2, 5), At(8, 5), At(10, 7), At(18, 7), At(18, 16), At(2, 16), At(2, 5));
                break;
            case "changes":
                Line(At(4, 6), At(16, 6));
                Line(At(4, 10), At(12, 10));
                Line(At(4, 14), At(16, 14));
                break;
            case "diff":
                File();
                Line(At(8, 8), At(12, 8));
                Line(At(10, 6), At(10, 10));
                Line(At(8, 14), At(12, 14));
                break;
            case "tasks":
                for (int y = 5; y <= 15; y += 5)
                {
                    Line(At(3, y), At(5, y + 2), At(7, y - 1));
                    Line(At(10, y), At(17, y));
                }
                break;
            case "board":
                Box(2, 3, 16, 14);
                Line(At(7, 3), At(7, 17));
                Line(At(12, 3), At(12, 17));
                break;
            case "branch":
                Line(At(5, 3), At(5, 17));
                Line(At(5, 7), At(11, 7), At(15, 11), At(15, 15));
                Circle(3, 1, 4, 4);
                Circle(13, 13, 4, 4);
                break;
            case "merge":
                Circle(3, 1, 4, 4);
                Circle(3, 15, 4, 4);
                Circle(13, 8, 4, 4);
                Line(At(5, 5), At(5, 15));
                Line(At(5, 6), At(9, 10), At(13, 10));
                break;
            case "activity":
                Line(At(2, 10), At(6, 10), At(8, 5), At(11, 15), At(13, 10), At(18, 10));
                break;
            case "team":
                Circle(4, 3, 6, 6);
                Arc(1, 10, 12, 10, 180, 180);
                Circle(12, 4, 5, 5);
                Arc(11, 10, 8, 9, 180, 180);
                break;
            case "user":
                Circle(6, 2, 8, 8);
                Arc(3, 11, 14, 12, 180, 180);
                break;
            case "invite":
                Circle(3, 3, 7, 7);
                Arc(1, 11, 11, 10, 180, 180);
                Line(At(15, 6), At(15, 12));
                Line(At(12, 9), At(18, 9));
                break;
            case "settings":
                Circle(6, 6, 8, 8);
                for (int angle = 0; angle < 360; angle += 45)
                {
                    var radians = angle * Math.PI / 180;
                    float cos = (float)Math.Cos(radians);
                    float sin = (float)Math.Sin(radians);
                    g.DrawLine(pen, 10 + cos * 5.6f, 10 + sin * 5.6f, 10 + cos * 8.4f, 10 + sin * 8.4f);
                }
                break;
            case "connect":
                Line(At(7, 3), At(7, 7));
                Line(At(13, 3), At(13, 7));
                Line(At(5, 7), At(15, 7), At(15, 11), At(10, 15), At(5, 11), At(5, 7));
                Line(At(10, 15), At(10, 18));
                break;
            case "link":
                Circle(2, 7, 10, 6);
                Circle(8, 7, 10, 6);
                break;
            case "pause":
                Line(At(7, 4), At(7, 16));
                Line(At(13, 4), At(13, 16));
                break;
            case "play":
                Line(At(6, 4), At(15, 10), At(6, 16), At(6, 4));
                break;
            case "stop":
                Box(5, 5, 10, 10);
                break;
            case "send":
                Line(At(2, 3), At(18, 10), At(2, 17), At(5, 10), At(2, 3));
                Line(At(5, 10), At(18, 10));
                break;
            case "split":
                Box(3, 4, 14, 12);
                Line(At(10, 4), At(10, 16));
                break;
            case "copy":
                Box(6, 6, 10, 11);
                Line(At(4, 14), At(3, 14), At(3, 3), At(13, 3));
                break;
            case "undo":
                Line(At(3, 8), At(8, 3));
                Line(At(3, 8), At(8, 13));
                Arc(3, 7, 14, 11, 270, 180);
                break;
            case "plus":
                Line(At(10, 3), At(10, 17));
                Line(At(3, 10), At(17, 10));
                break;
            case "check":
                Line(At(4, 10), At(8, 14), At(16, 5));
                break;
            case "close":
                Line(At(5, 5), At(15, 15));
                Line(At(5, 15), At(15, 5));
                break;
            case "terminal":
                Box(2, 3, 16, 14);
                Line(At(5, 8), At(8, 10), At(5, 12));
                Line(At(10, 13), At(14, 13));
                break;
            case "refresh":
                Arc(3, 3, 14, 14, 20, 290);
                Line(At(16, 1), At(15, 5), At(11, 4));
                break;
            case "search":
                Circle(3, 3, 10, 10);
                Line(At(11, 11), At(17, 17));
                break;
            case "filter":
                Line(At(3, 4), At(17, 4), At(12, 10), At(12, 16), At(8, 14), At(8, 10), At(3, 4));
                break;
            case "pin":
                Line(At(7, 3), At(13, 3));
                Line(At(8, 3), At(8, 8), At(5, 11), At(15, 11), At(12, 8), At(12, 3));
                Line(At(10, 11), At(10, 17));
                break;
            case "shield":
                Line(At(10, 2), At(17, 5), At(16, 11), At(10, 18), At(4, 11), At(3, 5), At(10, 2));
                break;
            case "crown":
                Line(At(3, 15), At(3, 6), At(7, 10), At(10, 4), At(13, 10), At(17, 6), At(17, 15), At(3, 15));
                break;
            case "key":
                Circle(2, 7, 7, 7);
                Line(At(9, 10), At(18, 10));
                Line(At(15, 10), At(15, 13));
                Line(At(17, 10), At(17, 13));
                break;
            case "archive":
                Box(3, 4, 14, 4);
                Line(At(4, 8), At(4, 17), At(16, 17), At(16, 8));
                Line(At(8, 11), At(12, 11));
                break;
            case "trash":
                Line(At(4, 5), At(16, 5));
                Line(At(8, 5), At(8, 3), At(12, 3), At(12, 5));
                Line(At(5, 5), At(6, 17), At(14, 17), At(15, 5));
                break;
            case "warning":
                Line(At(10, 3), At(18, 17), At(2, 17), At(10, 3));
                Line(At(10, 8), At(10, 12));
                Dot(10, 14.6f);
                break;
            case "info":
                Circle(2, 2, 16, 16);
                Line(At(10, 9), At(10, 14));
                Dot(10, 6.2f);
                break;
            case "error":
                Circle(2, 2, 16, 16);
                Line(At(7, 7), At(13, 13));
                Line(At(13, 7), At(7, 13));
                break;
            case "success":
                Circle(2, 2, 16, 16);
                Line(At(6, 10), At(9, 13), At(14, 7));
                break;
            case "help":
                Circle(2, 2, 16, 16);
                Arc(7, 5, 6, 6, 190, 240);
                Line(At(10, 11), At(10, 12));
                Dot(10, 14.8f);
                break;
            case "bell":
                Arc(5, 3, 10, 10, 180, 180);
                Line(At(5, 8), At(5, 14));
                Line(At(15, 8), At(15, 14));
                Line(At(3, 14), At(17, 14));
                Line(At(9, 17), At(11, 17));
                break;
            case "clock":
                Circle(2, 2, 16, 16);
                Line(At(10, 5), At(10, 10), At(13, 12));
                break;
            case "file":
                File();
                break;
            case "file-plus":
                File();
                Line(At(8, 12), At(12, 12));
                Line(At(10, 10), At(10, 14));
                break;
            case "file-minus":
                File();
                Line(At(8, 12), At(13, 12));
                break;
            case "file-edit":
                File();
                Line(At(8, 14), At(13, 9));
                break;
            case "rename":
                Line(At(3, 10), At(16, 10));
                Line(At(12, 6), At(16, 10), At(12, 14));
                break;
            case "commit":
                Circle(7, 7, 6, 6);
                Line(At(2, 10), At(7, 10));
                Line(At(13, 10), At(18, 10));
                break;
            case "log":
                for (int y = 5; y <= 15; y += 5)
                {
                    Dot(4, y);
                    Line(At(7, y), At(17, y));
                }
                break;
            case "chevron-down":
                Line(At(5, 8), At(10, 13), At(15, 8));
                break;
            case "chevron-right":
                Line(At(8, 5), At(13, 10), At(8, 15));
                break;
            case "chevron-up":
                Line(At(5, 12), At(10, 7), At(15, 12));
                break;
            case "more":
                Dot(4, 10, 1.6f);
                Dot(10, 10, 1.6f);
                Dot(16, 10, 1.6f);
                break;
            case "external":
                Line(At(11, 3), At(17, 3), At(17, 9));
                Line(At(17, 3), At(9, 11));
                Line(At(14, 12), At(14, 17), At(3, 17), At(3, 6), At(8, 6));
                break;
            case "lock":
                Box(4, 9, 12, 9);
                Arc(6, 3, 8, 10, 180, 180);
                break;
            case "eye":
                Circle(2, 5, 16, 10);
                Circle(7.5f, 7.5f, 5, 5);
                break;
            case "logo":
                Line(At(10, 2), At(18, 10), At(10, 18), At(2, 10), At(10, 2));
                Line(At(10, 6), At(14, 10), At(10, 14), At(6, 10), At(10, 6));
                break;
            case "sidebar":
                Box(2, 3, 16, 14);
                Line(At(7, 3), At(7, 17));
                break;
            case "dot":
                g.FillEllipse(fill, 5, 5, 10, 10);
                break;
            default:
                Circle(4, 4, 12, 12);
                break;
        }
        g.Restore(state);
    }
}

/// <summary>Per-cell decoration for <see cref="DataList{T}"/>.</summary>
internal readonly record struct CellStyle(Tone? Tone = null, string? Icon = null, Tone? IconTone = null, bool Pill = false, bool Bold = false,
    bool Avatar = false, string? AvatarId = null, bool Dot = false, bool Diff = false);

// Owner-drawn virtual rows: no one-control-per-event allocation. Adds hover,
// selection marker, icons, pills, avatars, coloured diffs and an empty state.
internal sealed class DataList<T> : ListView
{
    private IReadOnlyList<T> rows = [];
    private readonly Func<T, string[]> fields;
    private int hot = -1;
    internal IReadOnlyList<T> Rows => rows;
    internal T? Current => SelectedIndices.Count > 0 && SelectedIndices[0] < rows.Count ? rows[SelectedIndices[0]] : default;
    internal Func<T, int, CellStyle>? Style;
    internal string EmptyText = "Nothing here yet";
    internal string? EmptyHint;

    internal DataList(Func<T, string[]> fields, params (string Header, int Width)[] columns)
    {
        this.fields = fields;
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        View = View.Details;
        VirtualMode = true;
        FullRowSelect = true;
        MultiSelect = false;
        HideSelection = false;
        OwnerDraw = true;
        BorderStyle = BorderStyle.None;
        ShowItemToolTips = true;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        SmallImageList = new ImageList { ImageSize = new Size(1, Math.Max(24, Theme.Dpi(30))) };

        foreach (var column in columns) Columns.Add(column.Header, column.Width);

        if (columns.Length > 0)
        {
            int minimum = columns[^1].Width;
            void FitLast()
            {
                var available = ClientSize.Width - Columns.Cast<ColumnHeader>().Take(Columns.Count - 1).Sum(c => c.Width);
                var width = Math.Max(minimum, available - 2);
                if (Columns[^1].Width != width) Columns[^1].Width = width;
            }
            SizeChanged += (_, _) => FitLast();
            HandleCreated += (_, _) => FitLast();
        }

        RetrieveVirtualItem += (_, e) =>
        {
            var values = this.fields(rows[e.ItemIndex]);
            e.Item = new ListViewItem(values)
            {
                ToolTipText = string.Join("  ·  ", values.Where(v => v.Length > 0))
            };
        };

        NativeAppearance.DarkControl(this);

        DrawColumnHeader += (_, e) =>
        {
            using (var brush = new SolidBrush(Theme.Panel)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var line = new Pen(Theme.Border))
                e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var rect = Rectangle.Inflate(e.Bounds, -8, 0);
            if (e.ColumnIndex == 0) rect.X += 2;
            TextRenderer.DrawText(e.Graphics, (e.Header?.Text ?? "").ToUpperInvariant(), Theme.Caption, rect, Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        };

        DrawSubItem += (_, e) => DrawCell(e);
        MouseMove += (_, e) => SetHot(GetItemAt(e.X, e.Y)?.Index ?? -1);
        MouseLeave += (_, _) => SetHot(-1);
    }

    private void SetHot(int index)
    {
        if (index == hot) return;
        var previous = hot;
        hot = index;
        if (previous >= 0 && previous < rows.Count) Invalidate(GetItemRect(previous));
        if (hot >= 0 && hot < rows.Count) Invalidate(GetItemRect(hot));
    }

    private void DrawCell(DrawListViewSubItemEventArgs e)
    {
        if (e.Item is null || e.ItemIndex < 0 || e.ItemIndex >= rows.Count) return;

        var g = e.Graphics;
        var bounds = e.Bounds;
        bool selected = e.Item.Selected;
        Color background;
        if (selected) background = Theme.Selection;
        else if (e.ItemIndex == hot) background = Theme.Blend(Theme.NeutralHover, Theme.Panel, 0.75f);
        else background = Theme.Panel;

        using (var brush = new SolidBrush(background)) g.FillRectangle(brush, bounds);

        if (selected && e.ColumnIndex == 0)
        {
            using var marker = new SolidBrush(Theme.AccentText);
            g.FillRectangle(marker, bounds.X, bounds.Y + 6, 3, Math.Max(2, bounds.Height - 12));
        }

        var text = e.SubItem?.Text ?? "";
        var style = Style?.Invoke(rows[e.ItemIndex], e.ColumnIndex) ?? default;
        int x = bounds.X + (e.ColumnIndex == 0 ? 12 : 7);
        Color foreground;
        if (style.Tone is { } tone) foreground = Theme.ToneText(tone);
        else if (selected) foreground = Theme.AccentText;
        else foreground = Theme.Text;

        if (style.Avatar && text.Length > 0)
        {
            Theme.DrawAvatar(g, new Rectangle(x, bounds.Y + (bounds.Height - 20) / 2, 20, 20), text, style.AvatarId);
            x += 26;
        }
        else if (style.Icon is { Length: > 0 } icon)
        {
            var iconColor = style.IconTone is { } iconTone ? Theme.ToneText(iconTone) : Theme.Muted;
            Glyph.Draw(g, icon, new Rectangle(x, bounds.Y + (bounds.Height - 16) / 2, 16, 16), iconColor);
            x += 23;
        }

        if (style.Pill && text.Length > 0)
        {
            Theme.DrawPill(g, new Rectangle(x, bounds.Y + (bounds.Height - 20) / 2, Math.Max(12, bounds.Right - x - 4), 20),
                text, style.Tone ?? Tone.Neutral, null, style.Dot, background);
            return;
        }

        if (style.Dot)
        {
            var smoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var dot = new SolidBrush(foreground))
                g.FillEllipse(dot, x, bounds.Y + bounds.Height / 2f - 4, 8, 8);
            g.SmoothingMode = smoothing;
            x += 14;
        }

        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        const TextFormatFlags measureFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        if (style.Diff && text.Contains("  "))
        {
            var parts = text.Split("  ", 2, StringSplitOptions.RemoveEmptyEntries);
            var first = parts[0];
            var size = TextRenderer.MeasureText(g, first, Theme.SmallBold, Size.Empty, measureFlags);
            TextRenderer.DrawText(g, first, Theme.SmallBold,
                new Rectangle(x, bounds.Y, Math.Max(1, bounds.Right - x), bounds.Height), Theme.AddedText, flags);
            if (parts.Length > 1)
                TextRenderer.DrawText(g, parts[1], Theme.SmallBold,
                    new Rectangle(x + size.Width + 8, bounds.Y, Math.Max(1, bounds.Right - x - size.Width - 8), bounds.Height),
                    Theme.RemovedText, flags);
            return;
        }

        TextRenderer.DrawText(g, text, style.Bold ? Theme.Bold : Theme.Body,
            new Rectangle(x, bounds.Y, Math.Max(1, bounds.Right - x - 4), bounds.Height), foreground, flags);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F || rows.Count != 0 || !IsHandleCreated || EmptyText.Length == 0) return;

        using var g = Graphics.FromHwnd(Handle);
        int top = Theme.Dpi(30) + Theme.Dpi(26);
        var width = Math.Max(10, ClientSize.Width - 40);
        TextRenderer.DrawText(g, EmptyText, Theme.Title, new Rectangle(20, top, width, Theme.Dpi(26)), Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        if (EmptyHint is { Length: > 0 })
            TextRenderer.DrawText(g, EmptyHint, Theme.Small, new Rectangle(20, top + Theme.Dpi(28), width, Theme.Dpi(70)), Theme.Faint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    internal void SetRows(IReadOnlyList<T> next, Func<T, string> key)
    {
        if (rows.SequenceEqual(next)) return;

        var current = Current;
        var previousKey = current is null ? null : key(current);
        int oldIndex = SelectedIndices.Count > 0 ? SelectedIndices[0] : -1;
        int newIndex = previousKey is null ? -1 : Enumerable.Range(0, next.Count).FirstOrDefault(i => key(next[i]) == previousKey, -1);
        BeginUpdate();
        try
        {
            rows = next;
            if (VirtualListSize != rows.Count) VirtualListSize = rows.Count;
            if (oldIndex != newIndex || (newIndex >= 0 && !SelectedIndices.Contains(newIndex)))
            {
                SelectedIndices.Clear();
                if (newIndex >= 0) SelectedIndices.Add(newIndex);
            }
            hot = -1;
            Invalidate();
        }
        finally
        {
            EndUpdate();
        }
    }

    /// <summary>Selects and reveals the first matching row (used by Home deep links).</summary>
    internal bool SelectWhere(Func<T, bool> match)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (!match(rows[i])) continue;
            SelectedIndices.Clear();
            SelectedIndices.Add(i);
            EnsureVisible(i);
            return true;
        }
        return false;
    }
}
