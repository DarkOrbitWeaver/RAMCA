using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

/// <summary>Owner restriction layer for one named agent. Checked means allowed; grouped by intent with plain-language descriptions.</summary>
internal sealed class PolicyDialog:Form
{
    private static readonly string[] GroupOrder = ["Read", "Write", "Run", "Git & candidates", "Coordination", "Other"];

    private static readonly Dictionary<string, (string Label, string Description, string Group)> Info = new()
    {
        ["source_read"] = ("Read source", "Read files, search and code intelligence.", "Read"),
        ["git_read"] = ("Git status & history", "Inspect branches, diffs and history.", "Read"),
        ["source_edit"] = ("Edit source", "Create and change files through the journal (undoable).", "Write"),
        ["delete_rename"] = ("Delete & rename files", "Remove or move files.", "Write"),
        ["unassigned_edits"] = ("Edit outside claimed tasks", "When off, edits need a current claimed task whose work area covers the file.", "Write"),
        ["shell"] = ("Shell commands", "Run PowerShell or developer executables (run_command). Subagents need the Director's approval; command side effects are not journaled — prefer a private candidate for risky work.", "Run"),
        ["build_test"] = ("Build & test", "dotnet build/test, MSBuild, jobs and compiler diagnostics.", "Run"),
        ["git_commit"] = ("Git commits", "Commit and checkpoint inside private candidates.", "Git & candidates"),
        ["candidate"] = ("Private candidates", "Create, work in and submit isolated worktrees.", "Git & candidates"),
        ["integration"] = ("Request integration", "Ask to fast-forward main. Your local approval is still required.", "Git & candidates"),
        ["review_approve"] = ("Approve reviews", "Record exact-commit review decisions.", "Git & candidates"),
        ["task_admin"] = ("Manage tasks", "Create, assign, complete and block tasks.", "Coordination"),
        ["pin_admin"] = ("Manage pins", "Create and change pinned decisions.", "Coordination"),
        ["invite"] = ("Invite agents", "Create board invitations for other agents.", "Coordination"),
        ["role_admin"] = ("Change roles", "Change other members' roles (Director only).", "Coordination"),
    };

    internal static string Label(string group)
    {
        if (Info.TryGetValue(group, out var info))
        {
            return info.Label;
        }
        return Fmt.Humanize(group);
    }

    private readonly List<(string Group, CheckBox Allow)> items = [];
    internal string[] Denied => items.Where(item => !item.Allow.Checked).Select(item => item.Group).ToArray();

    internal PolicyDialog(BoardAgent agent, AgentPolicy policy)
    {
        Text = "Permissions · " + agent.Name;
        Size = new Size(740, 740);
        MinimumSize = new Size(580, 540);
        BackColor = Theme.Base;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Shown += (_, _) => NativeAppearance.Apply(this);

        var rows = Theme.Rows(68, 46, -1, 60, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        Controls.Add(rows);

        var head = Theme.Flow();
        head.Controls.Add(new IconView("shield", Tone.Accent, 34));
        var titles = Theme.Flow(true);
        titles.Controls.Add(Theme.Label(agent.Name + "  ·  " + Fmt.Role(agent.Role), false, Theme.Heading));
        titles.Controls.Add(Theme.Label("Owner restrictions · revision " + policy.Revision + " · checked = allowed", true, Theme.Small));
        head.Controls.Add(titles);
        rows.Controls.Add(head, 0, 0);

        var presets = Theme.Flow();
        presets.Controls.Add(Theme.Button("Allow all", () => Set(_ => true), "check", ButtonKind.Ghost, "Remove every owner restriction (host autonomy still applies)"));
        presets.Controls.Add(Theme.Button("Read-only", () => Set(group => group is "source_read" or "git_read"), "eye", ButtonKind.Ghost, "Only reading source and Git history"));
        presets.Controls.Add(Theme.Button("No shell", () =>
        {
            foreach (var (group, box) in items)
            {
                if (group == "shell")
                {
                    box.Checked = false;
                }
            }
        }, "terminal", ButtonKind.Ghost, "Keep everything else, but block shell commands"));
        rows.Controls.Add(presets, 0, 1);

        var stack = new StackPanel { BackColor = Theme.Base };
        string? currentGroup = null;
        foreach (var capability in AgentBoardStore.CapabilityGroups.OrderBy(Order))
        {
            if (!Info.TryGetValue(capability, out var info))
            {
                info = (Fmt.Humanize(capability), "", "Other");
            }
            if (info.Group != currentGroup)
            {
                currentGroup = info.Group;
                stack.Controls.Add(Theme.Section(currentGroup));
            }

            var row = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Height = Theme.Dpi(60),
                BackColor = Theme.Panel,
                Margin = new Padding(0, 0, 0, 6),
                Padding = new Padding(12, 8, 12, 6),
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var box = new CheckBox
            {
                Text = info.Label,
                Checked = !policy.OwnerDenied.Contains(capability),
                AutoSize = true,
                ForeColor = Theme.Text,
                Font = Theme.Bold,
                BackColor = Theme.Panel,
                Margin = new Padding(0, 0, 0, 2),
            };
            var text = Theme.Flow(true);
            text.Controls.Add(box);
            var description = Theme.Label(info.Description, true, Theme.Small);
            description.Margin = new Padding(18, 0, 0, 0);
            description.MaximumSize = new Size(Theme.Dpi(500), 0);
            text.Controls.Add(description);
            row.Controls.Add(text, 0, 0);

            if (policy.DirectorDenied.Contains(capability))
            {
                var pill = new Pill("Director restricts", Tone.Warning, true);
                Theme.Tip(pill, "The Director also restricts this. Owner settings cannot lift a Director restriction; ask the Director or appoint another.");
                row.Controls.Add(pill, 1, 0);
            }
            else if (capability == "shell" && agent.Role != "coordinator" && !policy.ShellGranted)
            {
                var pill = new Pill("Director approval required", Tone.Warning, true);
                Theme.Tip(pill, "Only the Director can approve shell commands for this agent. The owner can still block shell here.");
                row.Controls.Add(pill, 1, 0);
            }

            stack.Controls.Add(row);
            items.Add((capability, box));
        }
        rows.Controls.Add(stack, 0, 2);

        var warning = Theme.Label("Restrictions apply to this agent's named tool calls. They cannot expand host autonomy or sandbox trusted build code. Running operations may finish.", true, Theme.Small);
        warning.MaximumSize = new Size(Theme.Dpi(680), 0);
        warning.Margin = new Padding(0, 10, 0, 0);
        rows.Controls.Add(warning, 0, 3);

        var buttons = Theme.Flow();
        buttons.Dock = DockStyle.Fill;
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Padding = new Padding(0, 12, 0, 0);
        var save = Theme.Button("Save permissions", () =>
        {
            DialogResult = DialogResult.OK;
            Close();
        }, "check", ButtonKind.Primary);
        var cancel = Theme.Button("Cancel", () =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }, "", ButtonKind.Ghost);
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        rows.Controls.Add(buttons, 0, 4);
        CancelButton = cancel;
    }

    private static int Order(string group)
    {
        string target = Info.TryGetValue(group, out var info) ? info.Group : "Other";
        return Array.IndexOf(GroupOrder, target);
    }

    private void Set(Func<string, bool> allow)
    {
        foreach (var (group, box) in items)
        {
            box.Checked = allow(group);
        }
    }
}
