namespace Ramca.Desktop;

internal sealed record PaletteCommand(string Title, string Group, string Icon, string? Shortcut, Action Run, Func<string?>? Blocked = null);

/// <summary>Ctrl+K: type to jump to any page or run any action. Keeps the chrome minimal without hiding power.</summary>
internal sealed class CommandPalette : Form
{
    private readonly TextBox search = Theme.Input(false, "Type a page, action, agent or workspace…");
    private readonly ListBox list = new() { DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None, IntegralHeight = false, Dock = DockStyle.Fill };
    private readonly IReadOnlyList<PaletteCommand> allCommands;
    private List<PaletteCommand> shown = [];
    private bool finished;
    private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    private const TextFormatFlags MeasureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
    internal PaletteCommand? Chosen { get; private set; }

    private CommandPalette(IReadOnlyList<PaletteCommand> commands)
    {
        allCommands = commands;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = Theme.Border;
        Padding = new Padding(1);
        Size = new Size(Theme.Dpi(660), Theme.Dpi(450));
        Font = Theme.Body;

        var inner = Theme.Rows(Theme.Dpi(54), -1, Theme.Dpi(30));
        inner.BackColor = Theme.Raised;
        inner.Padding = new Padding(12, 12, 12, 4);
        Controls.Add(inner);

        var top = Theme.Cols(Theme.Auto, -1);
        top.BackColor = Theme.Raised;
        top.Controls.Add(new IconView("search", Tone.Muted, 22) { Soft = false, Margin = new Padding(2, 6, 10, 0) }, 0, 0);
        search.Font = new Font("Segoe UI", 11f);
        search.Dock = DockStyle.Fill;
        search.BackColor = Theme.Raised;
        search.BorderStyle = BorderStyle.None;
        search.Margin = new Padding(0, 8, 0, 0);
        top.Controls.Add(search, 1, 0);
        inner.Controls.Add(top, 0, 0);

        list.BackColor = Theme.Raised;
        list.ItemHeight = Math.Min(255, Theme.Dpi(36));
        list.DrawItem += DrawCommand;
        NativeAppearance.DarkControl(list);
        inner.Controls.Add(list, 0, 1);

        var hint = Theme.Label("↑ ↓ to move   ·   Enter to run   ·   Esc to close", true, Theme.Small);
        hint.Margin = new Padding(4, 6, 0, 0);
        inner.Controls.Add(hint, 0, 2);

        search.TextChanged += (_, _) => Filter();
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                Step(1);
            }
            else if (e.KeyCode == Keys.Up)
            {
                e.SuppressKeyPress = true;
                Step(-1);
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                RunSelected();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                Finish();
            }
        };
        list.MouseClick += (_, _) => RunSelected();
        Deactivate += (_, _) => Finish();
        Shown += (_, _) =>
        {
            NativeAppearance.Apply(this);
            search.Focus();
        };
        Filter();
    }

    internal static PaletteCommand? Pick(Form owner, IReadOnlyList<PaletteCommand> commands)
    {
        using var palette = new CommandPalette(commands);
        palette.Location = new Point(owner.Left + (owner.Width - palette.Width) / 2, owner.Top + Theme.Dpi(90));
        palette.ShowDialog(owner);
        return palette.Chosen;
    }

    private void Filter()
    {
        string[] tokens = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        shown = allCommands
            .Where(command => tokens.All(token => (command.Title + " " + command.Group).Contains(token, StringComparison.OrdinalIgnoreCase)))
            .Take(60)
            .ToList();

        list.BeginUpdate();
        list.Items.Clear();
        foreach (PaletteCommand command in shown)
        {
            list.Items.Add(command.Title);
        }
        if (shown.Count > 0) list.SelectedIndex = 0;
        list.EndUpdate();
    }

    private void Step(int delta)
    {
        if (shown.Count == 0) return;
        list.SelectedIndex = Math.Clamp(list.SelectedIndex + delta, 0, shown.Count - 1);
    }

    private void RunSelected()
    {
        if (list.SelectedIndex >= 0 && list.SelectedIndex < shown.Count) Chosen = shown[list.SelectedIndex];
        Finish();
    }

    private void Finish()
    {
        if (finished) return;
        finished = true;
        Close();
    }

    private void DrawCommand(object? sender, DrawItemEventArgs e)
    {
        Graphics g = e.Graphics;
        using (var background = new SolidBrush(Theme.Raised))
        {
            g.FillRectangle(background, e.Bounds);
        }

        if (e.Index < 0 || e.Index >= shown.Count) return;

        PaletteCommand command = shown[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var row = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 1, e.Bounds.Width - 4, e.Bounds.Height - 2);
        Color fill = selected ? Theme.Selection : Theme.Raised;
        if (selected) Theme.FillRound(g, row, 6, fill);

        string? blocked = command.Blocked?.Invoke();
        int iconSize = Theme.Dpi(16);
        Color iconColor;
        if (blocked is not null) iconColor = Theme.Faint;
        else if (selected) iconColor = Theme.AccentText;
        else iconColor = Theme.Muted;
        Glyph.Draw(g, command.Icon, new Rectangle(row.X + Theme.Dpi(10), row.Y + (row.Height - iconSize) / 2, iconSize, iconSize), iconColor);

        int x = row.X + Theme.Dpi(36);
        int right = row.Right - Theme.Dpi(10);
        if (command.Shortcut is { Length: > 0 } shortcut)
        {
            Size shortcutSize = Theme.MeasurePill(shortcut, null, false, Theme.Dpi(20));
            Theme.DrawPill(g,
                new Rectangle(right - shortcutSize.Width, row.Y + (row.Height - shortcutSize.Height) / 2, shortcutSize.Width, shortcutSize.Height),
                shortcut, Tone.Muted, null, false, fill);
            right -= shortcutSize.Width + Theme.Dpi(8);
        }

        int groupWidth = TextRenderer.MeasureText(g, command.Group, Theme.Small, Size.Empty, MeasureFlags).Width;
        TextRenderer.DrawText(g, command.Group, Theme.Small, new Rectangle(right - groupWidth, row.Y, groupWidth + 2, row.Height), Theme.Faint, TextFlags);
        right -= groupWidth + Theme.Dpi(10);

        string title = command.Title + (blocked is null ? "" : "  — " + blocked);
        Color titleColor = blocked is null ? Theme.Text : Theme.Muted;
        TextRenderer.DrawText(g, title, Theme.Body, new Rectangle(x, row.Y, Math.Max(1, right - x), row.Height), titleColor, TextFlags);
    }
}

internal static class ShortcutsDialog
{
    private static readonly (string Keys, string Action)[] Items =
    [
        ("Ctrl+K", "Command palette — search pages and actions"),
        ("Ctrl+1 … Ctrl+9", "Home, Chat, Tasks, Changes, Candidates, Console, Activity, Team, Workspaces"),
        ("Ctrl+,", "Settings"),
        ("Ctrl+I", "Copy a team invitation"),
        ("Ctrl+Shift+I", "Copy a solo invitation"),
        ("Ctrl+Shift+K", "All connection options"),
        ("Ctrl+N", "New task"),
        ("Ctrl+`", "Console"),
        ("Ctrl+Shift+P", "Pause or resume writes"),
        ("Ctrl+B / Esc", "Return to activity (Esc stops a running console command)"),
        ("Ctrl+R  /  F5", "Refresh now"),
        ("F1", "This list"),
        ("Enter  /  Shift+Enter", "Send  /  new line in chat"),
        ("↑ ↓  ·  Esc  ·  Ctrl+L", "Console history  ·  stop  ·  clear"),
        ("Click / Enter", "Inspect activity event; double-click in detailed lists"),
    ];

    internal static void Show(IWin32Window owner)
    {
        using var dialog = Dialogs.Window("Keyboard shortcuts", new Size(680, 620));
        var rows = Theme.Rows(54, -1, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        dialog.Controls.Add(rows);

        var head = Theme.Flow();
        head.Controls.Add(new IconView("help", Tone.Accent, 30));
        var title = Theme.Label("Keyboard shortcuts", false, Theme.Heading);
        title.Margin = new Padding(0, 2, 0, 0);
        head.Controls.Add(title);
        rows.Controls.Add(head, 0, 0);

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            BackColor = Theme.Base,
            Padding = new Padding(0, 6, 0, 0)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < Items.Length; i++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            table.Controls.Add(new Pill(Items[i].Keys, Tone.Accent), 0, i);
            var label = Theme.Label(Items[i].Action, false, Theme.Body);
            label.Margin = new Padding(0, 8, 0, 0);
            table.Controls.Add(label, 1, i);
        }
        rows.Controls.Add(table, 0, 1);

        var actions = Theme.Flow();
        actions.FlowDirection = FlowDirection.RightToLeft;
        actions.Dock = DockStyle.Fill;
        actions.Padding = new Padding(0, 12, 0, 0);
        var close = Theme.Button("Close", () => dialog.Close(), "", ButtonKind.Primary);
        actions.Controls.Add(close);
        rows.Controls.Add(actions, 0, 2);
        dialog.CancelButton = close;
        dialog.AcceptButton = close;
        dialog.ShowDialog(owner);
    }
}
