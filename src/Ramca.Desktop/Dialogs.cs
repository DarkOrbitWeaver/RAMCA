using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Execution;

namespace Ramca.Desktop;

internal static class Dialogs
{
    internal static Form Window(string title, Size size)
    {
        var form = new Form
        {
            Text = title,
            Size = size,
            MinimumSize = new Size(420, 260),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Base,
            ForeColor = Theme.Text,
            Font = Theme.Body,
            AutoScaleMode = AutoScaleMode.Dpi,
            ShowInTaskbar = false,
            MinimizeBox = false,
            MaximizeBox = false,
            KeyPreview = true,
        };
        form.Shown += (_, _) => NativeAppearance.Apply(form);
        return form;
    }

    /// <summary>Confirmation with an intent icon. Danger confirmations never accept on Enter.</summary>
    internal static bool Confirm(IWin32Window owner, string title, string message, string accept, Tone tone = Tone.Accent)
    {
        using var form = Window(title, new Size(600, Math.Clamp(250 + message.Length / 3, 300, 580)));
        var rows = Theme.Rows(58, -1, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        form.Controls.Add(rows);

        string icon = tone switch
        {
            Tone.Danger => "warning",
            Tone.Warning => "shield",
            _ => "info",
        };
        var head = Theme.Flow();
        head.Controls.Add(new IconView(icon, tone, 32));
        var heading = Theme.Label(title, false, Theme.Heading);
        heading.Margin = new Padding(0, 3, 0, 0);
        head.Controls.Add(heading);
        rows.Controls.Add(head, 0, 0);

        var text = Theme.Reader();
        text.Text = message;
        rows.Controls.Add(Theme.Wrap(text, 12), 0, 1);

        var buttons = Theme.Flow();
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Dock = DockStyle.Fill;
        buttons.Padding = new Padding(0, 12, 0, 0);

        var kind = tone switch
        {
            Tone.Danger => ButtonKind.Danger,
            Tone.Warning => ButtonKind.Warning,
            Tone.Success => ButtonKind.Success,
            _ => ButtonKind.Primary,
        };
        var yes = Theme.Button(accept, () =>
        {
            form.DialogResult = DialogResult.OK;
            form.Close();
        }, tone == Tone.Danger ? "close" : "check", kind);
        var no = Theme.Button("Cancel", () =>
        {
            form.DialogResult = DialogResult.Cancel;
            form.Close();
        }, "", ButtonKind.Ghost, "Close without changing anything (Esc)");
        buttons.Controls.Add(yes);
        buttons.Controls.Add(no);
        rows.Controls.Add(buttons, 0, 2);

        form.CancelButton = no;
        if (tone == Tone.Danger)
        {
            form.Shown += (_, _) => no.Focus();
        }
        else
        {
            form.AcceptButton = yes;
        }
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    internal static string[]? ChoosePublicWorkspaceScope(IWin32Window owner, WorkbenchHost host, string primary)
    {
        var entries = host.Config.TrustedWorkspaces.Where(w => Directory.Exists(w.Path)).ToArray();
        using var form = Window("Solo invitation · workspace access", new Size(740, 460));
        var rows = Theme.Rows(64, -1, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        form.Controls.Add(rows);
        var heading = Theme.Flow(true);
        heading.Controls.Add(Theme.Label("Authorize workspaces", false, Theme.Heading));
        heading.Controls.Add(Theme.Label("This temporary key can read and modify each checked project. Select only what this agent needs.", true));
        rows.Controls.Add(heading, 0, 0);

        var list = new CheckedListBox
        {
            Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Theme.Base,
            ForeColor = Theme.Text, Font = Theme.Body, IntegralHeight = false, HorizontalScrollbar = true
        };
        foreach (var entry in entries)
            list.Items.Add(entry.Name + "  —  " + entry.Path,
                string.Equals(WorkspaceGuard.NormalizeRoot(entry.Path), primary, StringComparison.OrdinalIgnoreCase));
        rows.Controls.Add(list, 0, 1);

        var actions = Theme.Flow();
        actions.Dock = DockStyle.Fill;
        actions.Controls.Add(Theme.Button("Select all", () =>
        {
            for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, true);
        }, "", ButtonKind.Secondary));
        string[]? selected = null;
        actions.Controls.Add(Theme.Button("Copy invitation", () =>
        {
            var paths = list.CheckedIndices.Cast<int>().Select(i => entries[i].Path).ToArray();
            if (paths.Length == 0) return;
            selected = paths;
            form.DialogResult = DialogResult.OK;
        }, "check", ButtonKind.Warning));
        var cancel = Theme.Button("Cancel", () => { form.DialogResult = DialogResult.Cancel; }, "", ButtonKind.Ghost);
        actions.Controls.Add(cancel);
        form.CancelButton = cancel;
        rows.Controls.Add(actions, 0, 2);
        return form.ShowDialog(owner) == DialogResult.OK ? selected : null;
    }

    internal static int? ChooseTeamSeats(IWin32Window owner)
    {
        var input=Ask(owner,"Team invitation","Maximum participants (2–15; allow for late agents)","4",2);
        if(input is null)return null;
        if(int.TryParse(input,out int count)&&count is >=2 and <=15)return count;
        MessageBox.Show(owner,"Enter a number from 2 to 15.","Team invitation",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        return null;
    }

    internal static string? Ask(IWin32Window owner, string title, string label, string initial, int max, bool multiline = false, bool allowEmpty = false)
    {
        var values = FieldsCore(owner, title, !allowEmpty, [(label, initial, max, multiline)]);
        return values?.FirstOrDefault();
    }

    internal static string[]? Fields(IWin32Window owner, string title, params (string Label, string Initial, int Max, bool Multi)[] fields)
    {
        return FieldsCore(owner, title, true, fields);
    }

    /// <summary>Form dialog. Required fields are marked and Save explains what is missing.</summary>
    private static string[]? FieldsCore(IWin32Window owner, string title, bool required, (string Label, string Initial, int Max, bool Multi)[] fields)
    {
        int height = 176 + fields.Sum(field => field.Multi ? 178 : 76);
        using var form = Window(title, new Size(620, Math.Min(800, height)));

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(18, 14, 18, 12),
            AutoScroll = true,
            RowCount = fields.Length * 2 + 2,
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        stack.Controls.Add(Theme.Label(title, false, Theme.Heading), 0, 0);

        var inputs = new List<(TextBox Box, string Label, bool Required)>();
        int row = 1;
        foreach (var field in fields)
        {
            bool needValue = required && !field.Label.Contains("optional", StringComparison.OrdinalIgnoreCase);
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            stack.Controls.Add(Theme.Label(field.Label + (needValue ? "  *" : ""), true), 0, row++);

            var input = Theme.Input(field.Multi);
            input.Text = field.Initial;
            input.MaxLength = field.Max;
            input.Dock = DockStyle.Fill;
            input.AcceptsReturn = field.Multi;
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, field.Multi ? 132 : 36));
            stack.Controls.Add(input, 0, row++);
            inputs.Add((input, field.Label, needValue));
        }

        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        var actions = Theme.Flow();
        actions.Dock = DockStyle.Fill;
        actions.FlowDirection = FlowDirection.RightToLeft;
        actions.Padding = new Padding(0, 12, 0, 0);

        var save = Theme.Button("Save", () =>
        {
            form.DialogResult = DialogResult.OK;
            form.Close();
        }, "check", ButtonKind.Primary, "Save (Enter)");
        var cancel = Theme.Button("Cancel", () =>
        {
            form.DialogResult = DialogResult.Cancel;
            form.Close();
        }, "", ButtonKind.Ghost, "Close without saving (Esc)");
        actions.Controls.Add(save);
        actions.Controls.Add(cancel);
        stack.Controls.Add(actions, 0, row);

        void Validate()
        {
            var missing = inputs.FirstOrDefault(input => input.Required && string.IsNullOrWhiteSpace(input.Box.Text));
            if (missing.Box is null)
            {
                save.BlockedReason = null;
                return;
            }
            save.BlockedReason = "Enter " + missing.Label.ToLowerInvariant().TrimEnd(':') + " first.";
        }

        foreach (var input in inputs)
        {
            input.Box.TextChanged += (_, _) => Validate();
        }
        Validate();

        form.Controls.Add(stack);
        form.CancelButton = cancel;
        form.AcceptButton = save;

        if (form.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }
        return inputs.Select(input => input.Box.Text.Trim()).ToArray();
    }

    /// <summary>Pick one of a few clearly described options (e.g. role presets).</summary>
    internal static string? Choose(IWin32Window owner, string title, string prompt, (string Value, string Label, string Description)[] options, string? current)
    {
        using var form = Window(title, new Size(600, 220 + options.Length * 58));
        var rows = Theme.Rows(46, 32, -1, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        form.Controls.Add(rows);
        rows.Controls.Add(Theme.Label(title, false, Theme.Heading), 0, 0);
        rows.Controls.Add(Theme.Label(prompt, true, Theme.Small), 0, 1);

        var stack = new StackPanel { BackColor = Theme.Base };
        string? chosen = current;
        var buttons = new List<(RamcaButton Button, string Value)>();
        RamcaButton? apply = null;

        void Refresh()
        {
            foreach (var (button, value) in buttons)
            {
                button.Selected = value == chosen;
                button.Invalidate();
            }
            if (apply is not null)
            {
                apply.BlockedReason = chosen is null || chosen == current ? "Choose a different option first." : null;
            }
        }

        foreach (var option in options)
        {
            string value = option.Value;
            var button = Theme.Button(option.Label + "   —   " + option.Description, () =>
            {
                chosen = value;
                Refresh();
            }, value == current ? "check" : "", ButtonKind.Secondary, option.Description);
            button.AutoSize = false;
            button.Height = 46;
            button.Margin = new Padding(0, 0, 0, 8);
            buttons.Add((button, value));
            stack.Controls.Add(button);
        }
        rows.Controls.Add(stack, 0, 2);

        var actions = Theme.Flow();
        actions.Dock = DockStyle.Fill;
        actions.FlowDirection = FlowDirection.RightToLeft;
        actions.Padding = new Padding(0, 12, 0, 0);
        apply = Theme.Button("Apply", () =>
        {
            form.DialogResult = DialogResult.OK;
            form.Close();
        }, "check", ButtonKind.Primary);
        var cancel = Theme.Button("Cancel", () =>
        {
            form.DialogResult = DialogResult.Cancel;
            form.Close();
        }, "", ButtonKind.Ghost);
        actions.Controls.Add(apply);
        actions.Controls.Add(cancel);
        rows.Controls.Add(actions, 0, 3);

        form.CancelButton = cancel;
        Refresh();

        return form.ShowDialog(owner) == DialogResult.OK ? chosen : null;
    }
}

internal sealed class PinsDialog:Form
{
    private readonly WorkbenchHost host;
    private readonly BoardRoom room;
    private readonly DataList<BoardPin> list = new(
        pin => [pin.Key, pin.Title, "rev " + pin.Revision, Fmt.Ago(pin.UpdatedAt)],
        ("Key", 110),
        ("Title", 250),
        ("Revision", 70),
        ("Updated", 90));
    private readonly RichTextBox detail = Theme.Reader();
    private readonly RamcaButton edit;
    private readonly RamcaButton remove;

    internal PinsDialog(WorkbenchHost host, BoardRoom room)
    {
        this.host = host;
        this.room = room;

        Text = "Pinned decisions · " + room.Name;
        Size = new Size(980, 600);
        MinimumSize = new Size(720, 440);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Base;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        ShowInTaskbar = false;
        KeyPreview = true;
        Shown += (_, _) => NativeAppearance.Apply(this);

        var rows = Theme.Rows(60, -1, 56);
        rows.Padding = new Padding(16, 12, 16, 12);
        Controls.Add(rows);

        var head = Theme.Flow();
        head.Controls.Add(new IconView("pin", Tone.Accent, 32));
        var titles = Theme.Flow(true);
        titles.Controls.Add(Theme.Label("Pinned decisions", false, Theme.Heading));
        titles.Controls.Add(Theme.Label("Rules and decisions every agent in " + room.Name + " reads before working.", true, Theme.Small));
        head.Controls.Add(titles);
        rows.Controls.Add(head, 0, 0);

        list.Style = (pin, column) => column switch
        {
            0 => new CellStyle(Icon: "pin", IconTone: Tone.Accent, Bold: true),
            1 => default,
            _ => new CellStyle(Tone: Tone.Muted),
        };
        list.EmptyText = "No pins yet";
        list.EmptyHint = "Pin decisions, conventions and rules so every agent follows them.";

        var split = Theme.Split(first: 520);
        split.Panel1.Controls.Add(Theme.Wrap(list, 6));
        split.Panel2.Controls.Add(Theme.Wrap(detail));
        rows.Controls.Add(split, 0, 1);

        var actions = Theme.Flow();
        actions.Padding = new Padding(0, 12, 0, 0);
        edit = Theme.Button("Edit", () =>
        {
            if (list.Current is { } pin)
            {
                Edit(pin);
            }
        }, "file-edit", ButtonKind.Secondary, "Edit the selected pin (double-click)");
        remove = Theme.Button("Remove", Remove, "trash", ButtonKind.Danger, "Remove the selected pin (Delete)");
        actions.Controls.Add(Theme.Button("New pin", () => Edit(null), "plus", ButtonKind.Primary, "Pin a new decision or rule"));
        actions.Controls.Add(edit);
        actions.Controls.Add(remove);
        actions.Controls.Add(Theme.Button("Close", Close, "", ButtonKind.Ghost));
        rows.Controls.Add(actions, 0, 2);

        list.SelectedIndexChanged += (_, _) => ShowPin();
        list.ItemActivate += (_, _) =>
        {
            if (list.Current is { } pin)
            {
                Edit(pin);
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && list.Focused)
            {
                e.Handled = true;
                Remove();
            }
        };

        Reload();
    }

    private void ShowPin()
    {
        var pin = list.Current;
        string? blocked = pin is null ? "Select a pin first." : null;
        edit.BlockedReason = blocked;
        remove.BlockedReason = blocked;

        if (pin is null)
        {
            RichWriter.Show(detail, "none", writer => writer
                .Title("No pin selected")
                .Note("Select a pin to read it, or create a new one."));
            return;
        }

        RichWriter.Show(detail, pin.Id + pin.Revision, writer => writer
            .Title(pin.Title)
            .Subtitle(pin.Key + "  ·  revision " + pin.Revision + "  ·  updated " + Fmt.Ago(pin.UpdatedAt))
            .Gap()
            .Line(pin.Body));
    }

    private void Reload()
    {
        list.SetRows(host.Board.ListPins(room, 100).ToArray(), pin => pin.Id);
        ShowPin();
    }

    private void Edit(BoardPin? pin)
    {
        var values = Dialogs.Fields(
            this,
            pin is null ? "New pinned decision" : "Edit pinned decision",
            ("Key", pin?.Key ?? "", 64, false),
            ("Title", pin?.Title ?? "", 120, false),
            ("Content", pin?.Body ?? "", 4000, true));
        if (values is null)
        {
            return;
        }

        try
        {
            host.Board.SaveSupervisorPin(room, values[0], values[1], values[2]);
            Reload();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, host.Credentials.Redact(ex.Message), "Pin not saved");
        }
    }

    private void Remove()
    {
        if (list.Current is not { } pin)
        {
            return;
        }
        string message = pin.Title + "\n\nAgents will no longer see this pin.";
        if (!Dialogs.Confirm(this, "Remove pinned decision?", message, "Remove pin", Tone.Danger))
        {
            return;
        }

        try
        {
            host.Board.DeleteSupervisorPin(room, pin.Key);
            Reload();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, host.Credentials.Redact(ex.Message), "Pin not removed");
        }
    }
}

/// <summary>Connection hub: invitations first, local/private options next, security tucked away.</summary>
internal sealed class ConnectionDialog:Form
{
    private readonly WorkbenchHost host;
    private readonly string? workspace;
    private readonly string roomName;
    private readonly Label state = Theme.Label("Choose how an agent should connect.", true);
    private readonly IconView stateIcon = new("info", Tone.Muted, 18) { Soft = false };
    private readonly StackPanel options = new() { BackColor = Theme.Base };
    private readonly List<Control> security = [];
    private readonly List<(RamcaButton Button, Func<string?> Blocked)> blockers = [];
    private readonly CancellationTokenSource cancel = new();
    private readonly RamcaButton securityToggle;
    private bool busy;
    private bool closing;
    private bool securityOpen;

    internal ConnectionDialog(Form owner, WorkbenchHost host, string? workspace, string roomName = "Engineering")
    {
        this.host = host;
        this.workspace = workspace;
        this.roomName = roomName;

        Text = "Connect an agent";
        Size = new Size(780, 720);
        MinimumSize = new Size(620, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Base;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        ShowInTaskbar = false;
        Shown += (_, _) => NativeAppearance.Apply(this);

        var rows = Theme.Rows(72, -1, 54);
        rows.Padding = new Padding(18, 14, 18, 10);
        Controls.Add(rows);

        var head = Theme.Flow();
        head.Controls.Add(new IconView("invite", Tone.Accent, 36));
        var titles = Theme.Flow(true);
        titles.Controls.Add(Theme.Label("Connect an agent", false, Theme.Heading));
        string where;
        if (workspace is null)
        {
            where = "No workspace selected — invitations need one.";
        }
        else
        {
            string workspaceName = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar));
            where = "Workspace " + workspaceName + "   ·   room " + roomName;
        }
        titles.Controls.Add(Theme.Label(where, true, Theme.Small));
        head.Controls.Add(titles);
        rows.Controls.Add(head, 0, 0);
        rows.Controls.Add(options, 0, 1);

        string? NeedWorkspace()
        {
            return !host.Universal.PublicEnabled ? "Public access is off. Enable it in Manage public keys." : workspace is null ? "Select a trusted workspace first." : null;
        }

        options.Controls.Add(Theme.Section("ChatGPT"));
        bool configured = ChatGptTunnelSetup.IsConfigured(host.Paths);
        string tunnelDescription;
        if (!configured)
        {
            tunnelDescription = "Optional — use an existing OpenAI tunnel ID and runtime key.";
        }
        else if (host.Tunnel.IsRunning)
        {
            tunnelDescription = "Tunnel process running. Test your assistant to confirm connectivity.";
        }
        else
        {
            tunnelDescription = "Configured · not running.";
        }
        Option("lock", Tone.Neutral, "Private ChatGPT tunnel", tunnelDescription,
            configured && host.Tunnel.IsRunning ? "Connection details" : configured ? "Start" : "Set up…", StartPrivate, ButtonKind.Secondary,
            "Private MCP connection using an OpenAI tunnel.");
        if(configured) Option("settings",Tone.Neutral,"Change tunnel credentials","Use a new tunnel ID or runtime key. This restarts the private connection.","Edit…",ChangePrivate,ButtonKind.Secondary,"Replace saved tunnel configuration");

        options.Controls.Add(Theme.Section("Public access · temporary invitations"));
        Option("shield",Tone.Warning,"Manage public keys","See active invitations, expiry and last request; revoke individually or disable public access.","Manage…",ManagePublicKeys,ButtonKind.Secondary,"Does not affect the private ChatGPT tunnel");
        Option("team", Tone.Accent, "Collaborative team",
            "Multiple assistants with names, tasks, messages and change review.",
            "Copy invite", () => Share(true), ButtonKind.Primary,
            "Verified HTTPS invitation with a temporary key (Ctrl+I in the main window)", NeedWorkspace);
        Option("user", Tone.Info, "One assistant",
            "Give one assistant the approved development tools without managing a team.",
            "Copy invite", () => Share(false), ButtonKind.Secondary,
            "Verified HTTPS invitation with a temporary key (Ctrl+Shift+I)", NeedWorkspace);
        Option("team", Tone.Warning, "Multi-workspace solo",
            "Choose exactly which trusted projects the temporary key may access.",
            "Choose…", ShareScoped, ButtonKind.Secondary, "The selected scope is fixed until revocation or expiry.", NeedWorkspace);

        options.Controls.Add(Theme.Section("Local clients"));
        Option("file", Tone.Neutral, "Local setup instructions",
            "Secret-free MCP / HTTP configuration and tool discovery for local clients.",
            "Copy", CopyLocal, ButtonKind.Secondary, "Contains no credentials");
        Option("link", Tone.Neutral, "Local MCP endpoint",
            host.BoundLocalUrl.TrimEnd('/') + "/mcp",
            "Copy", CopyEndpoint, ButtonKind.Secondary, "The actual bound endpoint");

        securityToggle = Theme.Button("Advanced credentials", ToggleSecurity, "chevron-right", ButtonKind.Ghost, "Owner key, rotation and revocation");
        securityToggle.Margin = new Padding(0, 16, 0, 6);
        options.Controls.Add(securityToggle);

        security.Add(Option("key", Tone.Warning, "Copy permanent owner key",
            "Privileged credential — for trusted local clients only.",
            "Copy…", CopyOwnerKey, ButtonKind.Warning, "Never share it with an untrusted agent"));
        security.Add(Option("refresh", Tone.Danger, "Rotate owner key",
            "Invalidates existing owner keys and restarts the configured private tunnel.",
            "Rotate…", RotateOwnerKey, ButtonKind.Danger, "Clients must reconnect with the new key"));
        security.Add(Option("stop", Tone.Danger, "Disable private tunnel",
            "Stops the tunnel and forgets its saved runtime key.",
            "Disable…", DisablePrivate, ButtonKind.Danger, "Public invitations are unaffected",
            () => ChatGptTunnelSetup.IsConfigured(host.Paths) ? null : "The private tunnel is not configured."));

        foreach (var control in security)
        {
            control.Visible = false;
        }

        var footer = Theme.Cols(Theme.Auto, -1, Theme.Auto);
        stateIcon.Margin = new Padding(0, 16, 8, 0);
        state.Margin = new Padding(0, 15, 0, 0);
        state.AutoSize = false;
        state.AutoEllipsis = true;
        state.Dock = DockStyle.Fill;
        footer.Controls.Add(stateIcon, 0, 0);
        footer.Controls.Add(state, 1, 0);
        var close = Theme.Button("Close", Close, "", ButtonKind.Ghost);
        close.Margin = new Padding(0, 12, 0, 0);
        footer.Controls.Add(close, 2, 0);
        rows.Controls.Add(footer, 0, 2);

        FormClosing += (_, e) =>
        {
            if (!busy)
            {
                return;
            }
            e.Cancel = true;
            closing = true;
            cancel.Cancel();
            SetState("Cancelling setup…", Tone.Warning);
        };
    }

    private Control Option(string icon, Tone tone, string title, string description, string action, Action run, ButtonKind kind, string tip, Func<string?>? blocked = null)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Height = Theme.Dpi(72),
            Margin = new Padding(0, 0, 0, 8),
            BackColor = Theme.Panel,
            Padding = new Padding(12, 10, 12, 8),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var iconView = new IconView(icon, tone, 34) { Margin = new Padding(0, 2, 12, 0) };
        row.Controls.Add(iconView, 0, 0);

        var text = Theme.Flow(true);
        var titleLabel = Theme.Label(title, false, Theme.Bold);
        titleLabel.Margin = new Padding(0, 0, 0, 2);
        text.Controls.Add(titleLabel);
        var descriptionLabel = Theme.Label(description, true, Theme.Small);
        descriptionLabel.Margin = Padding.Empty;
        descriptionLabel.MaximumSize = new Size(Theme.Dpi(470), 0);
        text.Controls.Add(descriptionLabel);
        row.Controls.Add(text, 1, 0);

        var button = Theme.Button(action, run, "", kind, tip);
        button.Anchor = AnchorStyles.Right;
        button.Margin = new Padding(8, 6, 0, 0);
        if (blocked is not null)
        {
            blockers.Add((button, blocked));
            button.BlockedReason = blocked();
        }
        row.Controls.Add(button, 2, 0);

        options.Controls.Add(row);
        return row;
    }

    private void ToggleSecurity()
    {
        securityOpen = !securityOpen;
        foreach (var control in security)
        {
            control.Visible = securityOpen;
        }
        securityToggle.IconKey = securityOpen ? "chevron-down" : "chevron-right";
        securityToggle.Invalidate();
        options.Fit();
    }

    private void SetState(string text, Tone tone)
    {
        state.Text = text;
        if (tone is Tone.Muted or Tone.Neutral)
        {
            state.ForeColor = Theme.Muted;
        }
        else
        {
            state.ForeColor = Theme.ToneText(tone);
        }
        stateIcon.Set(Theme.ToneIcon(tone), tone);
    }

    private void ShareScoped()
    {
        if (workspace is null || busy) return;
        if (Dialogs.ChoosePublicWorkspaceScope(this, host, workspace) is { Length: > 0 } selected)
            Share(false, selected);
    }

    private async void Share(bool collaborative, string[]? selected = null)
    {
        if (workspace is null || busy)
        {
            return;
        }

        int seats=collaborative ? Dialogs.ChooseTeamSeats(this) ?? 0 : 0;
        if(collaborative && seats==0)return;
        await Run(async () =>
        {
            SetState("Preparing the public HTTPS endpoint…", Tone.Accent);
            void ShowProgress(string message)
            {
                if (IsDisposed) return;
                try { BeginInvoke(() => { if (!IsDisposed) SetState(message, Tone.Accent); }); }
                catch (InvalidOperationException) { }
            }
            var primary = selected?.First() ?? workspace;
            var connection = await host.Universal.ShareAsync(primary, cancel.Token, collaborative, roomName, ShowProgress, selected, teamSeats: seats);
            try
            {
                cancel.Token.ThrowIfCancellationRequested();
                Clipboard.SetText(connection.Instructions);
            }
            catch
            {
                connection.Access.Revoke();
                throw;
            }
            string kind = collaborative ? "Team" : "Solo";
            SetState(kind + " invitation copied and verified. Paste it privately into the AI chat.", Tone.Success);
        });
    }

    private void CopyLocal()
    {
        try
        {
            Clipboard.SetText(host.Instructions.BuildAgentInstructions());
            SetState("Secret-free connection instructions copied.", Tone.Success);
        }
        catch (Exception ex)
        {
            SetState(ex.Message, Tone.Danger);
        }
    }

    private void CopyOwnerKey()
    {
        if (!Dialogs.Confirm(this, "Copy the privileged owner key?",
            "This is the permanent RAMCA credential. It can authorize powerful operations and must never be shared with an untrusted agent.",
            "Copy key", Tone.Warning))
        {
            return;
        }

        try
        {
            Clipboard.SetText(host.Credentials.GetSecretForExplicitCopy());
            SetState("Owner key copied. Keep it private.", Tone.Warning);
        }
        catch (Exception ex)
        {
            SetState(ex.Message, Tone.Danger);
        }
    }

    private void CopyEndpoint()
    {
        try
        {
            Clipboard.SetText(host.BoundLocalUrl.TrimEnd('/') + "/mcp");
            SetState("Local MCP endpoint copied.", Tone.Success);
        }
        catch (Exception ex)
        {
            SetState(host.Credentials.Redact(ex.Message), Tone.Danger);
        }
    }

    private async void RotateOwnerKey()
    {
        if (busy)
        {
            return;
        }
        if (!Dialogs.Confirm(this, "Rotate the owner key?",
            "This invalidates old owner credentials and revokes all public invitations. Existing commands may finish. Reconnect clients with the new key.",
            "Rotate key", Tone.Danger))
        {
            return;
        }

        await Run(async () =>
        {
            await host.Universal.StopSharingAsync();
            await Task.Run(() =>
            {
                host.Tunnel.Stop();
                host.Credentials.Rotate();
            });
            SetState("Owner key rotated. Old credentials are invalid.", Tone.Success);

            if (ChatGptTunnelSetup.IsConfigured(host.Paths))
            {
                bool started = await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl, cancel.Token);
                if (started)
                {
                    SetState("Key rotated; private tunnel started again.", Tone.Success);
                }
                else
                {
                    SetState("Key rotated; the private tunnel needs reconnecting.", Tone.Warning);
                }
            }
        });
    }

    private async void DisablePrivate()
    {
        if (busy)
        {
            return;
        }
        if (!ChatGptTunnelSetup.IsConfigured(host.Paths))
        {
            return;
        }
        if (!Dialogs.Confirm(this, "Disable the private tunnel?",
            "Stops the configured private tunnel and removes its saved runtime key. Public invitations are unaffected.",
            "Disable tunnel", Tone.Danger))
        {
            return;
        }

        await Run(async () =>
        {
            await Task.Run(() =>
            {
                host.Tunnel.Stop();
                ChatGptTunnelSetup.Disable(host.Paths);
            });
            SetState("Private tunnel configuration removed.", Tone.Success);
        });
    }

    private async void ChangePrivate()
    {
        if(busy)return;
        using var dialog=new PrivateTunnelDialog(ChatGptTunnelSetup.Load(host.Paths)?.TunnelId);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var id=dialog.TunnelId;var key=dialog.RuntimeKey;dialog.ClearKey();
        if(!Dialogs.Confirm(this,"Replace private connection?","The private ChatGPT tunnel will restart. Existing public invitations are unaffected.","Save and reconnect",Tone.Warning))return;
        await Run(async()=>
        {
            await ChatGptTunnelSetup.ConfigureAsync(host.Paths,id,key,cancel.Token);
            await Task.Run(()=>host.Tunnel.Stop());
            var started=await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token);
            SetState(started?"Tunnel process started. Test a ChatGPT tool call to confirm.":"Credentials saved; process did not start.",started?Tone.Success:Tone.Warning);
        });
    }

    private async void StartPrivate()
    {
        if (busy)
        {
            return;
        }

        if (host.Tunnel.IsRunning && ChatGptTunnelSetup.IsConfigured(host.Paths))
        {
            using var details=Dialogs.Window("Private ChatGPT connection",new Size(620,400));
            var text=Theme.Reader();text.Text="The private tunnel process is running. This does not prove ChatGPT is connected.\n\nIn ChatGPT, add or select your custom MCP plugin, choose Tunnel, and select the configured tunnel ID. Use No authentication for RAMCA’s private endpoint. Test with workspace_list.\n\nTunnel: "+ChatGptTunnelSetup.Load(host.Paths)?.TunnelId;
            details.Controls.Add(Theme.Wrap(text,16));details.ShowDialog(this);return;
        }
        if (!ChatGptTunnelSetup.IsConfigured(host.Paths))
        {
            using var dialog = new PrivateTunnelDialog();
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string tunnelId = dialog.TunnelId;
            string runtimeKey = dialog.RuntimeKey;
            dialog.ClearKey();

            await Run(async () =>
            {
                SetState("Installing the verified client and saving the private configuration…", Tone.Accent);
                await ChatGptTunnelSetup.ConfigureAsync(host.Paths, tunnelId, runtimeKey, cancel.Token);
                bool started = await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl, cancel.Token);
                if (started)
                {
                    SetState("Tunnel process started. Select the tunnel in ChatGPT and test a tool call.", Tone.Success);
                }
                else
                {
                    SetState("Configuration saved, but the tunnel could not start.", Tone.Warning);
                }
            });
            return;
        }

        await Run(async () =>
        {
            bool started = await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl, cancel.Token);
            if (started)
            {
                SetState("Tunnel process started. Test a tool call to confirm connectivity.", Tone.Success);
            }
            else
            {
                SetState("The private tunnel is not configured or could not start.", Tone.Warning);
            }
        });
    }

    private void ManagePublicKeys()
    {
        using var dialog=new PublicKeysDialog(host);dialog.ShowDialog(this);
        foreach(var (button,blocked) in blockers)button.BlockedReason=blocked();
    }

    private async Task Run(Func<Task> action)
    {
        if (busy)
        {
            return;
        }
        busy = true;
        options.Enabled = false;
        UseWaitCursor = true;

        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            SetState("Cancelled.", Tone.Warning);
        }
        catch (Exception ex)
        {
            SetState(host.Credentials.Redact(ex.Message), Tone.Danger);
        }
        finally
        {
            busy = false;
            options.Enabled = true;
            UseWaitCursor = false;
            foreach (var (button, blocked) in blockers)
            {
                button.BlockedReason = blocked();
            }
            if (closing)
            {
                Close();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cancel.Dispose();
        }
        base.Dispose(disposing);
    }
}
