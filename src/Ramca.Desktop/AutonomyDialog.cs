using System.Text.Json;
using LocalIdeBridge.Core;

namespace Ramca.Desktop;

/// <summary>Host-wide owner ceiling, grouped by area with plain descriptions and high-impact markers.</summary>
internal sealed class AutonomyDialog : Form
{
    internal readonly AutonomySettings Result;

    internal AutonomyDialog(AutonomySettings original)
    {
        // Work on a copy so Cancel leaves the caller's settings untouched.
        Result = JsonSerializer.Deserialize<AutonomySettings>(
            JsonSerializer.Serialize(original, AppConfig.JsonOptions), AppConfig.JsonOptions)!;

        Text = "Host autonomy";
        Size = new Size(720, 760);
        MinimumSize = new Size(560, 540);
        BackColor = Theme.Base;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Shown += (_, _) => NativeAppearance.Apply(this);

        var rows = Theme.Rows(68, -1, 66, 56);
        rows.Padding = new Padding(18, 14, 18, 12);
        Controls.Add(rows);

        var head = Theme.Flow();
        head.Controls.Add(new IconView("shield", Tone.Warning, 34));

        var titles = Theme.Flow(true);
        titles.Controls.Add(Theme.Label("Host autonomy", false, Theme.Heading));
        titles.Controls.Add(Theme.Label("Owner ceiling for every agent and transport. Agent permissions can only narrow it.", true, Theme.Small));
        head.Controls.Add(titles);
        rows.Controls.Add(head, 0, 0);

        var stack = new StackPanel { BackColor = Theme.Base };

        void Section(string title)
        {
            stack.Controls.Add(Theme.Section(title));
        }

        void Add(string label, string description, bool risky, bool value, Action<bool> set)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Height = Theme.Dpi(58),
                BackColor = Theme.Panel,
                Margin = new Padding(0, 0, 0, 6),
                Padding = new Padding(12, 8, 12, 6)
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var check = new CheckBox
            {
                Text = label,
                Checked = value,
                AutoSize = true,
                ForeColor = Theme.Text,
                Font = Theme.Bold,
                BackColor = Theme.Panel
            };
            check.CheckedChanged += (_, _) => set(check.Checked);

            var content = Theme.Flow(true);
            content.Controls.Add(check);

            var descriptionLabel = Theme.Label(description, true, Theme.Small);
            descriptionLabel.Margin = new Padding(18, 0, 0, 0);
            descriptionLabel.MaximumSize = new Size(Theme.Dpi(500), 0);
            content.Controls.Add(descriptionLabel);

            row.Controls.Add(content, 0, 0);
            if (risky) row.Controls.Add(new Pill("High impact", Tone.Warning, true), 1, 0);
            stack.Controls.Add(row);
        }

        Section("Files");
        Add("Allow file writes", "Create and change files (journaled and undoable).", false,
            Result.AllowFileWrites, enabled => Result.AllowFileWrites = enabled);
        Add("Allow file deletions", "Delete files inside trusted workspaces.", true,
            Result.AllowFileDeletes, enabled => Result.AllowFileDeletes = enabled);

        Section("Execution");
        Add("Allow commands", "Run approved developer executables (git, dotnet, npm…).", true,
            Result.AllowCommands, enabled => Result.AllowCommands = enabled);
        Add("Allow shell scripts", "Run PowerShell scripts — used by the Console and by agents' shell commands.", true,
            Result.AllowShellScripts, enabled => Result.AllowShellScripts = enabled);
        Add("Allow dependency installation", "Install packages with package managers.", true,
            Result.AllowDependencyInstall, enabled => Result.AllowDependencyInstall = enabled);
        Add("Redirect child temporary files to the portable home", "Keeps temporary files of child processes inside RAMCA's folder.", false,
            Result.RedirectChildTempToPortable, enabled => Result.RedirectChildTempToPortable = enabled);

        Section("Git");
        Add("Allow Git commits", "Create commits.", false,
            Result.AllowGitCommits, enabled => Result.AllowGitCommits = enabled);
        Add("Allow Git pushes", "Push to remotes (repository restrictions still apply).", true,
            Result.GitPushPolicy == "allow", enabled => Result.GitPushPolicy = enabled ? "allow" : "deny");
        Add("Allow ordinary Git worktrees", "Create worktrees outside RAMCA's managed candidates.", false,
            Result.AllowGitWorktrees, enabled => Result.AllowGitWorktrees = enabled);
        Add("Allow branch changes", "Switch or create branches in the shared checkout.", true,
            Result.AllowGitBranchChanges, enabled => Result.AllowGitBranchChanges = enabled);

        rows.Controls.Add(stack, 0, 1);

        var note = Theme.Label("Changes affect new calls; existing operations may finish. Repository and named-agent restrictions still apply. Trusted executable code is not isolated by these settings.", true, Theme.Small);
        note.MaximumSize = new Size(Theme.Dpi(660), 0);
        note.Margin = new Padding(0, 10, 0, 0);
        rows.Controls.Add(note, 0, 2);

        var buttons = Theme.Flow();
        buttons.Dock = DockStyle.Fill;
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Padding = new Padding(0, 12, 0, 0);

        var save = Theme.Button("Save policy", () =>
        {
            if (!Dialogs.Confirm(this, "Apply host policy?", "The new owner ceiling applies to every client. Review any broadened permissions before saving.", "Apply policy", Tone.Warning)) return;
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
        rows.Controls.Add(buttons, 0, 3);
        CancelButton = cancel;
    }
}
