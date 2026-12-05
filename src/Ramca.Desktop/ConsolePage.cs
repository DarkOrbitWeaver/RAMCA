using System.Text.Json.Nodes;

namespace Ramca.Desktop;

// Owner shell. Commands go through the same supervised run_command tool agents use:
// executable allow-list, host autonomy, timeouts, Job-Object cleanup and logs.
internal sealed partial class MainWindow
{
    private RichTextBox? consoleOutput;
    private TextBox? consoleInput;
    private RamcaButton? consoleRun;
    private RamcaButton? consoleStop;
    private RamcaButton? consoleLog;
    private Label? consoleWhere;
    private Pill? consolePolicy;
    private Pill? consolePaused;
    private readonly List<string> consoleHistory = [];
    private int consoleHistoryIndex;
    private CancellationTokenSource? consoleCancel;
    private Task? consoleTask;
    private string? consoleLastExec;
    private static readonly Font MonoBold = new(Theme.Mono, FontStyle.Bold);
    private static readonly (string Label, string Command, string Tip)[] ConsolePresets =
    [
        ("git status", "git status -sb", "Branch and changed files"),
        ("git log", "git log --oneline -15", "Last 15 commits"),
        ("git diff", "git diff --stat", "Summary of uncommitted changes"),
        ("dotnet build", "dotnet build", "Build the solution or project in the workspace root"),
        ("dotnet test", "dotnet test", "Run .NET tests"),
        ("npm install", "npm install", "Install Node dependencies"),
        ("npm test", "npm test", "Run the Node test script"),
        ("files", "Get-ChildItem -Name", "List the workspace root"),
    ];

    private Control CreateConsole()
    {
        var output = Theme.Reader(true);
        consoleOutput = output;
        output.BackColor = Theme.Base;
        output.WordWrap = true;

        var input = Theme.Input(false, "Type a command (PowerShell) — Enter to run · ↑/↓ history · Esc to stop · Ctrl+L to clear");
        consoleInput = input;
        input.Font = Theme.Mono;
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 7, 8, 0);

        consoleRun = Theme.Button("Run", RunConsole, "play", ButtonKind.Primary, "Run in the selected workspace (Enter)");
        consoleStop = Theme.Button("Stop", StopConsole, "stop", ButtonKind.Danger, "Cancel the running command (Esc)");
        consoleLog = Theme.Button("Full log", () => _ = ShowConsoleLog(), "log", ButtonKind.Ghost, "Load the complete output log of the last command");
        var clear = Theme.Button("Clear", ClearConsole, "trash", ButtonKind.Ghost, "Clear the output (Ctrl+L)");
        var copy = Theme.Button("Copy output", () =>
        {
            if (output.TextLength > 0)
            {
                Clipboard.SetText(output.Text);
                Notify("Console output copied.", Tone.Success);
            }
        }, "copy", ButtonKind.Ghost, "Copy all output");
        input.KeyDown += ConsoleKey;

        var rows = Theme.Rows(36, 42, -1, 50);

        var where = Theme.Flow();
        consoleWhere = Theme.Label("", true, Theme.Small);
        consoleWhere.Margin = new Padding(0, 9, 12, 0);
        consolePolicy = new Pill("", Tone.Success, true);
        consolePaused = new Pill("Writes paused", Tone.Warning, true) { Visible = false };
        where.Controls.Add(consoleWhere);
        where.Controls.Add(consolePolicy);
        where.Controls.Add(consolePaused);
        rows.Controls.Add(where, 0, 0);

        var presets = Theme.Flow();
        foreach (var preset in ConsolePresets)
        {
            string command = preset.Command;
            presets.Controls.Add(Theme.Button(preset.Label, () =>
            {
                input.Text = command;
                input.Focus();
                input.SelectionStart = command.Length;
            }, "terminal", ButtonKind.Ghost, preset.Tip + "\nInserts: " + command));
        }
        var presetHost = Theme.Surface(Theme.Base);
        presetHost.AutoScroll = true;
        presets.Dock = DockStyle.Top;
        presetHost.Controls.Add(presets);
        rows.Controls.Add(presetHost, 0, 1);

        var outputHost = Theme.Wrap(output, 12);
        outputHost.BackColor = Theme.Base;
        rows.Controls.Add(outputHost, 0, 2);

        var line = Theme.Cols(Theme.Auto, -1, Theme.Auto, Theme.Auto);
        var prompt = Theme.Toned("›", Tone.Accent, Theme.Heading);
        prompt.Margin = new Padding(2, 4, 8, 0);
        consoleRun.Margin = new Padding(0, 7, 6, 0);
        consoleStop.Margin = new Padding(0, 7, 0, 0);
        line.Controls.Add(prompt, 0, 0);
        line.Controls.Add(input, 1, 0);
        line.Controls.Add(consoleRun, 2, 0);
        line.Controls.Add(consoleStop, 3, 0);
        rows.Controls.Add(line, 0, 3);

        WriteConsoleBanner();
        SetConsoleRunning(false);
        return Page("Console", "Run shell commands in the selected workspace through RAMCA's supervised runner — the same allow-list, timeouts and logs agents use.", rows, clear, copy, consoleLog);
    }

    private void ConsoleKey(object? sender, KeyEventArgs e)
    {
        if (consoleInput is null) return;

        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            RunConsole();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            StopConsole();
        }
        else if (e.KeyCode == Keys.L && e.Control)
        {
            e.SuppressKeyPress = true;
            ClearConsole();
        }
        else if ((e.KeyCode is Keys.Up or Keys.Down) && consoleHistory.Count > 0)
        {
            e.SuppressKeyPress = true;
            int direction = e.KeyCode == Keys.Up ? -1 : 1;
            consoleHistoryIndex = Math.Clamp(consoleHistoryIndex + direction, 0, consoleHistory.Count);
            consoleInput.Text = consoleHistoryIndex < consoleHistory.Count ? consoleHistory[consoleHistoryIndex] : "";
            consoleInput.SelectionStart = consoleInput.TextLength;
        }
    }

    private void WriteConsoleBanner()
    {
        AppendConsole("RAMCA console\n", Theme.AccentText, true);
        AppendConsole("Commands run with PowerShell in the workspace root (or as a direct executable such as git, dotnet or npm when shell scripts are disabled).\n" +
            "Host autonomy, the executable allow-list and timeouts apply. Output is logged and appears in Activity.\n\n", Theme.Muted);
    }

    private void AppendConsole(string text, Color color, bool bold = false)
    {
        if (consoleOutput is null || consoleOutput.IsDisposed) return;

        consoleOutput.SelectionStart = consoleOutput.TextLength;
        consoleOutput.SelectionLength = 0;
        consoleOutput.SelectionColor = color;
        consoleOutput.SelectionFont = bold ? MonoBold : Theme.Mono;
        consoleOutput.AppendText(text);

        // keep the box from growing forever; drop the oldest chunk once it gets big
        if (consoleOutput.TextLength > 400_000)
        {
            consoleOutput.ReadOnly = false;
            consoleOutput.Select(0, consoleOutput.TextLength - 300_000);
            consoleOutput.SelectedText = "";
            consoleOutput.ReadOnly = true;
            consoleOutput.SelectionStart = consoleOutput.TextLength;
        }

        consoleOutput.ScrollToCaret();
    }

    private void ClearConsole()
    {
        consoleOutput?.Clear();
        WriteConsoleBanner();
    }

    private void SetConsoleRunning(bool running)
    {
        if (consoleRun is null || consoleStop is null || consoleLog is null) return;

        consoleRun.BlockedReason = running ? "A command is already running. Stop it or wait for it to finish." : null;
        consoleStop.BlockedReason = running ? null : "No command is running.";
        consoleLog.BlockedReason = consoleLastExec is null ? "Run a command first." : null;
        if (host is not null) UpdateNavBadges(snapshot);
    }

    private void UpdateConsole()
    {
        if (consoleWhere is null || consolePolicy is null || consolePaused is null) return;

        consoleWhere.Text = snapshot.Workspace is null ? "No workspace selected" : "Workspace  " + snapshot.Workspace;

        var autonomy = Host.Config.Autonomy;
        string text;
        Tone tone;
        string tip;
        if (!autonomy.AllowCommands)
        {
            text = "Commands blocked by host autonomy";
            tone = Tone.Danger;
            tip = "Settings › Host autonomy › Allow commands is off.";
        }
        else if (!autonomy.AllowShellScripts)
        {
            text = "Executables only";
            tone = Tone.Warning;
            tip = "Shell scripts are disabled in host autonomy; commands run as a direct executable (git, dotnet, npm…).";
        }
        else
        {
            text = "Commands allowed";
            tone = Tone.Success;
            tip = "Host autonomy allows commands and PowerShell scripts.";
        }
        consolePolicy.Set(text, tone, tip);
        consolePaused.Visible = Host.Registry.IsPaused;
    }

    private static (string Exe, List<string> Args) SplitCommand(string command)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char ch in command)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0) parts.Add(current.ToString());
        return (parts.Count > 0 ? parts[0] : command, parts.Skip(1).ToList());
    }

    private void RunConsole()
    {
        if (host is null || closing || consoleInput is null) return;

        string command = consoleInput.Text.Trim();
        if (command.Length == 0) return;
        if (consoleTask is { IsCompleted: false })
        {
            SetStatus("A command is already running. Stop it first.", Tone.Warning);
            return;
        }

        string? workspace = snapshot.Workspace;
        if (workspace is null)
        {
            SetStatus("Select a trusted workspace first.", Tone.Warning);
            return;
        }

        consoleHistory.Remove(command);
        consoleHistory.Add(command);
        if (consoleHistory.Count > 100) consoleHistory.RemoveAt(0);
        consoleHistoryIndex = consoleHistory.Count;
        consoleInput.Clear();
        consoleTask = RunConsoleAsync(workspace, command);
    }

    private async Task RunConsoleAsync(string ws, string command)
    {
        consoleCancel?.Dispose();
        consoleCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationToken token = consoleCancel.Token;

        AppendConsole("PS " + WorkspaceName(ws) + "> ", Theme.AccentText, true);
        AppendConsole(command + "\n", Theme.Text, true);
        SetConsoleRunning(true);
        try
        {
            var args = new JsonObject { ["command"] = command, ["useShell"] = true };
            if (!Host.Config.Autonomy.AllowShellScripts)
            {
                var (exe, rest) = SplitCommand(command);
                args = new JsonObject
                {
                    ["command"] = exe,
                    ["useShell"] = false,
                    ["arguments"] = new JsonArray(rest.Select(arg => (JsonNode?)JsonValue.Create(arg)).ToArray())
                };
            }

            var result = await Task.Run(() => Host.Registry.InvokeClientAsync("run_command", args, ws, "desktop_" + Guid.NewGuid().ToString("N"), token), token);
            JsonNode? data = Data(result);
            var excerpt = data?["outputExcerpt"];
            string? output = excerpt is JsonValue value && value.TryGetValue<string>(out var text) ? text : excerpt?.ToJsonString();
            if (!string.IsNullOrWhiteSpace(output))
            {
                Color outputColor = result.Success ? Theme.Text : Theme.Blend(Theme.ErrorText, Theme.Text, 0.65f);
                AppendConsole(output.TrimEnd() + "\n", outputColor);
            }

            consoleLastExec = result.ExecutionId ?? consoleLastExec;
            long.TryParse(data?["durationMs"]?.ToString(), out long durationMs);
            if (result.Success)
            {
                AppendConsole($"✓ exit {data?["exitCode"]?.ToString() ?? "0"} · {Fmt.Duration(durationMs)}\n\n", Theme.SuccessText);
            }
            else
            {
                AppendConsole($"✗ {result.ErrorCode}: {Host.Credentials.Redact(result.Summary)}\n\n", Theme.ErrorText);
            }
        }
        catch (OperationCanceledException)
        {
            AppendConsole("■ Cancelled\n\n", Theme.WarningText);
        }
        catch (Exception ex)
        {
            AppendConsole("✗ " + (host is null ? ex.Message : Host.Credentials.Redact(ex.Message)) + "\n\n", Theme.ErrorText);
        }
        finally
        {
            if (!IsDisposed)
            {
                SetConsoleRunning(false);
                InvalidateSnapshot();
            }
        }
    }

    private void StopConsole()
    {
        if (consoleTask is not { IsCompleted: false })
        {
            SetStatus("No command is running.", Tone.Muted);
            return;
        }

        try
        {
            consoleCancel?.Cancel();
            SetStatus("Cancellation requested. The process tree is terminated by the runner.", Tone.Warning);
        }
        catch (ObjectDisposedException)
        {
            // the run already finished and cleaned up its token source
        }
    }

    private async Task ShowConsoleLog()
    {
        if (host is null || consoleLastExec is not { } id) return;

        try
        {
            var data = await Task.Run(() => Host.Logs.ReadRange(id, 1, 400));
            AppendConsole($"── Full log {id} · lines {data.StartLine}–{data.EndLine} of {data.TotalLines} ──\n", Theme.Muted, true);
            AppendConsole(data.Content.TrimEnd() + "\n" + (data.HasMore ? "… (open Activity for further pages)\n\n" : "\n"), Theme.Text);
        }
        catch (Exception ex)
        {
            SetStatus(Host.Credentials.Redact(ex.Message), true);
        }
    }
}
