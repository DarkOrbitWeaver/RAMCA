using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;

namespace LocalIdeBridge.Tools;

public static class UnityPipelineTools
{
    private const int OutputLimit = 32_000;
    private const int ScriptByteLimit = 1_048_576;
    private const string HubCliPath = "Packages/UnityTechnologies.UnityHub_2vrhnee42bhxm/LocalCache/Local/Unity/bin/unity.exe";

    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard, ProcessRunner runner, CredentialStore credentials)
    {
        return Create(guard, RunAsync, credentials.Redact);

        Task<CommandExecutionResult> RunAsync(string workspace, IReadOnlyList<string> args, int timeout, CancellationToken ct)
        {
            if (OperatingSystem.IsWindows())
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var hubCli = Path.Combine(appData, HubCliPath);
                if (Path.IsPathFullyQualified(appData) && File.Exists(hubCli))
                {
                    // Hub may ship the CLI outside PATH. This fixed invocation inherits
                    // the runner's existing shell and command policy; no executable override.
                    var shell = runner.ResolvePreferredShell();
                    var name = Path.GetFileNameWithoutExtension(shell);
                    if (name.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
                    {
                        var command = "& " + QuotePowerShell(hubCli) + " " +
                            string.Join(' ', args.Select(QuotePowerShell)) + "; exit $LASTEXITCODE";
                        return runner.RunAsync("unity", shell, runner.BuildShellArguments(shell, command), workspace,
                            timeoutSeconds: timeout, ct: ct, stdoutCaptureLimit: OutputLimit);
                    }
                }
            }

            // Other installations use the ordinary approved-tool path and allowlist.
            return runner.RunAsync("unity", "unity", args, workspace, timeoutSeconds: timeout, ct: ct,
                stdoutCaptureLimit: OutputLimit);
        }
    }

    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>> run,
        Func<string?, string> redact)
    {
        yield return new ToolDefinition(
            Name: "unity_editor_status",
            Category: "execution",
            Description: "Reads actual Unity Pipeline state from the Editor for the trusted Unity project. Does not launch Unity or alter Editor state.",
            IsReadOnly: true,
            IsIdempotent: true,
            SideEffects: "Starts a supervised Unity CLI status request only.",
            Parameters: [],
            Handler: async (_, _, ct) =>
            {
                var workspace = guard.RequireActiveWorkspace();
                if (CheckProject(guard, workspace) is { } invalid) return invalid;
                return await ReadEditorAsync(workspace, ct).ConfigureAwait(false);
            });

        yield return new ToolDefinition(
            Name: "unity_script",
            Category: "execution",
            Description: "Compile or explicitly run a hash-pinned .cs probe outside Unity Assets. Uses the existing Editor and returns an Editor receipt. Keep .cs.txt for archives.",
            IsReadOnly: false,
            IsIdempotent: false,
            SideEffects: "Compile is a dry run. Run executes the file with the Editor's privileges; reviewed scripts must enforce scene-specific safety.",
            Parameters:
            [
                new("path", "string", "Workspace-relative .cs script outside Assets and Packages.", Required: true),
                new("expectedSha256", "string", "SHA-256 of the reviewed script from read_file or read_context.", Required: true),
                new("label", "string", "Short name for the probe, e.g. Check dungeon landing clearance.", Required: true),
                new("action", "string", "Compile only or explicitly run the reviewed script.", EnumValues: ["compile", "run"], Default: "compile"),
                new("editorState", "string", "Required live Editor state.", EnumValues: ["ready", "playing"], Default: "ready"),
                new("timeoutSeconds", "integer", "Unity command timeout in seconds (1–120).", Default: 30)
            ],
            Handler: async (args, _, ct) =>
            {
                var workspace = guard.RequireActiveWorkspace();
                if (CheckProject(guard, workspace) is { } invalid) return invalid;

                var requested = args.RequireRawString("path");
                if (!requested.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Fail("unity_script_extension",
                        "Unity executes files ending in .cs. Keep .cs.txt as evidence; give the reviewed runnable .cs file outside Assets.");
                if (Path.IsPathRooted(requested))
                    return ToolResult.Fail("invalid_arguments", "Use a workspace-relative Unity script path.");
                var script = guard.ResolvePath(requested, explicitWorkspace: workspace);
                var path = guard.GetRelativePathUnix(workspace, script);
                if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Fail("unity_script_location", "Keep Editor probes outside Assets and Packages to avoid normal Unity imports.");

                var expected = args.RequireString("expectedSha256");
                if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
                    return ToolResult.Fail("invalid_arguments", "expectedSha256 must be the reviewed script's 64-character hexadecimal hash.");
                var label = args.RequireString("label").Trim();
                if (label.Length > 100 || label.Any(char.IsControl))
                    return ToolResult.Fail("invalid_arguments", "Use a one-line label up to 100 characters.");
                var action = args.OptionalString("action", "compile");
                if (action is not ("compile" or "run"))
                    return ToolResult.Fail("invalid_arguments", "action must be compile or run.");
                var state = args.OptionalString("editorState", "ready");
                if (state is not ("ready" or "playing"))
                    return ToolResult.Fail("invalid_arguments", "editorState must be ready or playing.");
                var timeout = args.OptionalInt("timeoutSeconds", 30);
                if (timeout is < 1 or > 120)
                    return ToolResult.Fail("invalid_arguments", "timeoutSeconds must be between 1 and 120.");

                if (!File.Exists(script))
                    return ToolResult.Fail("not_found", $"Unity script does not exist: {path}");

                // Keep a read-sharing handle open while the Windows Editor opens the
                // same file, so a parallel writer cannot replace it mid-invocation.
                using var stream = new FileStream(script, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is 0 or > ScriptByteLimit)
                    return ToolResult.Fail("unity_script_size", "Unity script must be nonempty and no larger than 1 MiB.");
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
                if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Fail("unity_script_changed", "Script changed after review. Read the current file before running it.", new { path, sha256 = hash });

                var editor = await ReadEditorAsync(workspace, ct).ConfigureAwait(false);
                if (!editor.Success)
                    return ToolResult.Fail(editor.ErrorCode ?? "unity_editor_unavailable",
                        $"Not submitted: {editor.Summary}", editor.Data, editor.ExecutionId);
                var editorReceipt = (EditorReceipt)editor.Data!;
                if (editorReceipt.State != state)
                    return ToolResult.Fail("unity_editor_state_changed",
                        $"Not submitted: expected Editor state {state}; Unity reported {editorReceipt.State}.",
                        editorReceipt, editor.ExecutionId);

                var compileOnly = action == "compile";
                var seconds = timeout.ToString(CultureInfo.InvariantCulture);
                var arguments = CommandArgs(workspace, timeout).Concat(["script", "eval", "--", "--file", script, "--timeout", seconds]).ToList();
                if (compileOnly) arguments.Add("--dry-run");
                var execution = await run(workspace, arguments, timeout + 5, ct).ConfigureAwait(false);
                var response = ParseResponse(execution, redact);
                var answer = ClassifyResponse(execution, response, compileOnly);
                var receipt = new
                {
                    label, action, path, sha256 = hash, editorStateBefore = editorReceipt.State,
                    outcome = answer.Outcome, response, execution.ExitCode, execution.TimedOut, execution.Cancelled,
                    log = LogReference(execution)
                };

                return answer.Success
                    ? ToolResult.Ok($"Unity {answer.Outcome}: {label}.", receipt, execution.ExecutionId)
                    : ToolResult.Fail(answer.Outcome, $"{label}: {answer.Message}", receipt, execution.ExecutionId);
            });

        async Task<ToolResult> ReadEditorAsync(string workspace, CancellationToken ct)
        {
            const int timeout = 8;
            var arguments = CommandArgs(workspace, timeout).Concat(["editor", "status"]).ToArray();
            var execution = await run(workspace, arguments, timeout + 5, ct).ConfigureAwait(false);
            var response = ParseResponse(execution, redact);
            var status = response is { } json ? EditorState(json, workspace) : null;
            var receipt = new EditorReceipt(status ?? "unknown", response, execution.ExitCode, execution.TimedOut,
                execution.Cancelled, LogReference(execution));

            if (execution.ExitCode != 0 || execution.TimedOut || execution.Cancelled || status is null)
                return ToolResult.Fail("unity_editor_unconfirmed",
                    "Could not confirm the project Editor's live state. Check the Unity CLI log; it does not prove the Editor is closed.",
                    receipt, execution.ExecutionId);
            return ToolResult.Ok($"Unity Editor: {status}.", receipt, execution.ExecutionId);
        }
    }

    private static ToolResult? CheckProject(WorkspaceGuard guard, string workspace)
    {
        var marker = guard.ResolvePath("ProjectSettings/ProjectVersion.txt", explicitWorkspace: workspace);
        return File.Exists(marker) ? null : ToolResult.Fail("not_unity_project",
            "The selected workspace has no ProjectSettings/ProjectVersion.txt. Choose the root of a Unity project.");
    }

    private static string[] CommandArgs(string workspace, int timeout) =>
    [
        "command", "--project-path", workspace, "--caller", "plugin", "--skill", "unity-pipeline",
        "--json", "--no-banner", "--no-pager", "--non-interactive", "--timeout", timeout.ToString(CultureInfo.InvariantCulture)
    ];

    private static string QuotePowerShell(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static JsonElement? ParseResponse(CommandExecutionResult result, Func<string?, string> redact)
    {
        if (result.StdoutCaptureTruncated || string.IsNullOrWhiteSpace(result.StdoutCapture)) return null;
        try
        {
            using var document = JsonDocument.Parse(redact(result.StdoutCapture));
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Diagnostics remain in the supervised log. Do not invent a JSON receipt.
            return null;
        }
    }

    private static string? EditorState(JsonElement response, string workspace)
    {
        if (ReportsFailure(response)) return null;
        var payload = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("result", out var result)
            ? result : response;
        var project = ReadString(payload, "projectPath");
        var role = ReadString(payload, "role");
        if (project is null || !Path.IsPathFullyQualified(project) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(project), Path.TrimEndingDirectorySeparator(workspace),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            role is not (null or "main"))
            return null;

        var state = ReadString(payload, "status");
        return state is "ready" or "playing" or "reloading" or "compiling" or "busy" ? state : null;
    }

    private static (bool Success, string Outcome, string Message) ClassifyResponse(
        CommandExecutionResult execution, JsonElement? response, bool compileOnly)
    {
        if (execution.TimedOut || execution.Cancelled)
            return (false, "unity_outcome_unknown", "The CLI stopped before confirmation. The existing Editor may still be working; check it before retrying.");
        if (response is { } json && ReportsFailure(json))
            return (false, "unity_command_failed", "Unity rejected or failed the command. See the Editor response and execution log.");
        if (execution.ExitCode != 0)
            return (false, compileOnly ? "unity_compile_failed" : "unity_outcome_unknown",
                compileOnly ? "Unity CLI returned a nonzero exit; read diagnostics before retrying."
                    : "Unity CLI returned a nonzero exit without a confirmed Editor outcome; read the log before retrying.");
        if (execution.StdoutCaptureTruncated ||
            (response is null && (!compileOnly || !string.IsNullOrWhiteSpace(execution.StdoutCapture))))
            return (false, "unity_response_incomplete", "Unity CLI exited, but the result was incomplete or not machine-readable. Inspect the execution log.");
        // The installed Pipeline's dry run exits successfully without emitting
        // a result value. A run must supply readable JSON to get a confirmation.
        return (true, compileOnly ? "compiled (not run)" : "executed", "");
    }

    private static bool ReportsFailure(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object) return false;
        if (response.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False) return true;
        return ReadString(response, "status") is "rejected" or "failed" or "not_implemented";
    }

    private static string? ReadString(JsonElement response, string name) =>
        response.ValueKind == JsonValueKind.Object && response.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static UnityLogReference LogReference(CommandExecutionResult execution) =>
        new(execution.ExecutionId, execution.TotalLogLines, execution.TotalLogBytes, execution.LogTruncated);

    private sealed record UnityLogReference(string ExecId, int Lines, long Bytes, bool Truncated);
    private sealed record EditorReceipt(string State, JsonElement? Response, int ExitCode, bool TimedOut, bool Cancelled, UnityLogReference Log);
}
