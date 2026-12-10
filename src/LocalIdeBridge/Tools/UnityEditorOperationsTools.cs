using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;

namespace LocalIdeBridge.Tools;

public static class UnityEditorOperationsTools
{
    private const int ReadTimeout = 12;
    private const int CaptureTimeout = 30;


    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>> run,
        Func<string?, string> redact)
    {
        yield return new ToolDefinition(
            Name: "unity_console", Category: "execution",
            Description: "Read a bounded tail of Unity Console messages, errors by default. Includes Editor error counts if available; never clears the Console.",
            IsReadOnly: true, IsIdempotent: true, SideEffects: "None.",
            Parameters:
            [
                new("limit", "integer", "Newest matching entries (1–20).", Default: 5),
                new("level", "string", "Minimum severity.", EnumValues: ["error", "warn", "log"], Default: "error")
            ],
            Handler: ConsoleAsync);

        yield return new ToolDefinition(
            Name: "unity_scenes", Category: "execution",
            Description: "List open Unity scenes, the active scene, unsaved changes and root counts. Does not read the full hierarchy or open scenes.",
            IsReadOnly: true, IsIdempotent: true, SideEffects: "None.",
            Parameters: [], Handler: ScenesAsync);

        yield return new ToolDefinition(
            Name: "unity_play_mode", Category: "execution",
            Description: "Explicitly start or stop Play Mode in the current project's Main Editor. Recheck status if the transition is not confirmed.",
            IsReadOnly: false, IsIdempotent: false, SideEffects: "Changes Play Mode in the live Main Editor. Starting can run game code.",
            Parameters: [new("action", "string", "Start or stop Play Mode.", Required: true, EnumValues: ["start", "stop"])],
            Handler: PlayAsync);

        yield return new ToolDefinition(
            Name: "unity_capture", Category: "execution",
            Description: "Capture Game or Scene view as a PNG in the workspace Temp directory. Use artifact_read on its relative path.",
            IsReadOnly: false, IsIdempotent: false, SideEffects: "Writes a new PNG outside Assets. Unity may open a Game view if needed.",
            Parameters: [new("view", "string", "Game view (includes the visible HUD) or Scene view.", Required: true, EnumValues: ["game", "scene"])],
            Handler: CaptureAsync);

        async Task<ToolResult> ConsoleAsync(JsonObject args, ToolExecutionContext _, CancellationToken ct)
        {
            var workspace = guard.RequireActiveWorkspace();
            if (CheckProject(workspace) is { } invalid) return invalid;
            var limit = args.OptionalInt("limit", 5);
            var level = args.OptionalString("level", "error");
            if (limit is < 1 or > 20 || level is not ("error" or "warn" or "log"))
                return ToolResult.Fail("invalid_arguments", "Use a Console limit from 1 to 20 and level error, warn or log.");

            var result = await run(workspace, ["console", "get", "--", "--tail", limit.ToString(CultureInfo.InvariantCulture), "--level", level], ReadTimeout, ct)
                .ConfigureAwait(false);
            if (result.StdoutCaptureTruncated)
                return ToolResult.Fail("unity_console_too_large", "Unity returned too much Console output. Retry with a smaller limit.",
                    new { log = Log(result) }, result.ExecutionId);
            if (Payload(result) is not { ValueKind: JsonValueKind.Object } payload ||
                !payload.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return Unconfirmed("Unity Console", result);

            var messages = entries.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object)
                .TakeLast(limit).Select(entry => new
                {
                    level = ReadString(entry, "level"),
                    message = Shorten(ReadString(entry, "message"), 500),
                    timestampUtc = ReadString(entry, "timestampUtc")
                }).ToArray();
            var ground = payload.TryGetProperty("groundTruth", out var groundTruth) ? groundTruth : default;
            return ToolResult.Ok($"Unity Console returned {messages.Length} matching entries.",
                new
                {
                    entries = messages, dropped = ReadBool(payload, "dropped"),
                    compilationFailed = ReadBool(ground, "compilationFailed"), consoleErrors = ReadInt(ground, "consoleErrors"),
                    log = Log(result)
                }, result.ExecutionId);
        }

        async Task<ToolResult> ScenesAsync(JsonObject _, ToolExecutionContext __, CancellationToken ct)
        {
            var workspace = guard.RequireActiveWorkspace();
            if (CheckProject(workspace) is { } invalid) return invalid;
            var result = await run(workspace, ["scene", "list_open"], ReadTimeout, ct).ConfigureAwait(false);
            if (Payload(result) is not { } payload)
                return Unconfirmed("Unity open scenes", result);

            // The installed CLI emits one scene as an object, multiple rows as an array.
            IEnumerable<JsonElement> items = payload.ValueKind == JsonValueKind.Array ? payload.EnumerateArray() : [payload];
            var scenes = items.Where(row => ReadBool(row, "isActive") is not null)
                .Select(row => new
                {
                    name = Shorten(ReadString(row, "name"), 200), path = Shorten(ReadString(row, "path"), 500),
                    isActive = ReadBool(row, "isActive"), isDirty = ReadBool(row, "isDirty"),
                    isLoaded = ReadBool(row, "isLoaded"), rootCount = ReadInt(row, "rootCount")
                }).ToArray();
            if (scenes.Length == 0 && (payload.ValueKind != JsonValueKind.Array || payload.GetArrayLength() > 0))
                return Unconfirmed("Unity open scenes", result);

            return ToolResult.Ok($"Unity reports {scenes.Length} open scenes.", new { scenes, log = Log(result) }, result.ExecutionId);
        }

        async Task<ToolResult> PlayAsync(JsonObject args, ToolExecutionContext _, CancellationToken ct)
        {
            var workspace = guard.RequireActiveWorkspace();
            if (CheckProject(workspace) is { } invalid) return invalid;
            var action = args.RequireString("action");
            if (action is not ("start" or "stop"))
                return ToolResult.Fail("invalid_arguments", "Use start or stop.");

            var before = await run(workspace, ["editor", "status"], ReadTimeout, ct).ConfigureAwait(false);
            var stateBefore = EditorState(Payload(before), workspace);
            var desired = action == "start" ? "playing" : "ready";
            var required = action == "start" ? "ready" : "playing";
            if (stateBefore == desired)
                return ToolResult.Ok($"Unity Editor is already {desired}.", new { state = desired, submitted = false, log = Log(before) }, before.ExecutionId);
            if (stateBefore != required)
                return ToolResult.Fail("unity_editor_not_ready", $"Not submitted: the Main Editor reported {stateBefore ?? "an unconfirmed state"}.",
                    new { state = stateBefore, submitted = false, log = Log(before) }, before.ExecutionId);

            var result = await run(workspace, action == "start"
                ? ["editor.playmode", "start", "--", "--run-in-background", "false"]
                : ["editor.playmode", "stop"], ReadTimeout, ct).ConfigureAwait(false);
            if (!Completed(result))
                return Unconfirmed("Unity Play Mode", result);

            // An acknowledged CLI command is not evidence that the Editor reached the requested state.
            var after = await run(workspace, ["editor", "status"], ReadTimeout, ct).ConfigureAwait(false);
            var state = EditorState(Payload(after), workspace);
            var receipt = new { state, requestedState = desired, submitted = true, log = Log(result), statusLog = Log(after) };
            return state == desired
                ? ToolResult.Ok($"Unity Editor is {desired}.", receipt, result.ExecutionId)
                : ToolResult.Fail("unity_outcome_unknown", "Play Mode command submitted, but the transition is not confirmed. Check Editor status before retrying.",
                    receipt, result.ExecutionId);
        }

        async Task<ToolResult> CaptureAsync(JsonObject args, ToolExecutionContext _, CancellationToken ct)
        {
            var workspace = guard.RequireActiveWorkspace();
            if (CheckProject(workspace) is { } invalid) return invalid;
            var view = args.RequireString("view");
            if (view is not ("game" or "scene"))
                return ToolResult.Fail("invalid_arguments", "Use game or scene.");

            var relativePath = $"Temp/RAMCA/Captures/{view}-{Guid.NewGuid():N}.png";
            var path = guard.ResolvePath(relativePath, forWrite: true, explicitWorkspace: workspace);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            path = guard.ResolvePath(relativePath, forWrite: true, explicitWorkspace: workspace);
            var result = await run(workspace, ["capture", view == "game" ? "game_view" : "scene_view", "--", "--output-path", path],
                CaptureTimeout, ct).ConfigureAwait(false);
            if (Payload(result) is not { } payload || ReadString(payload, "encoding") != "png" ||
                ReadInt(payload, "bytes") is not { } bytes ||
                !TryReadPngSize(guard.ResolvePath(relativePath, explicitWorkspace: workspace), bytes, out var width, out var height) ||
                ReadInt(payload, "width") is { } reportedWidth && reportedWidth != width ||
                ReadInt(payload, "height") is { } reportedHeight && reportedHeight != height)
                return Unconfirmed("Unity screenshot", result);

            return ToolResult.Ok($"Captured a Unity PNG (requested {view} view).",
                new
                {
                    path = relativePath, view, mimeType = "image/png", bytes,
                    source = Shorten(ReadString(payload, "source"), 200),
                    width, height, canPreviewInline = EditingTools.IsPreviewSize(width, height, bytes), log = Log(result)
                }, result.ExecutionId);
        }

        ToolResult? CheckProject(string workspace)
        {
            var marker = guard.ResolvePath("ProjectSettings/ProjectVersion.txt", explicitWorkspace: workspace);
            return File.Exists(marker) ? null : ToolResult.Fail("not_unity_project", "Select the root of a Unity project.");
        }

        JsonElement? Payload(CommandExecutionResult result)
        {
            if (!Completed(result) || result.StdoutCaptureTruncated || string.IsNullOrWhiteSpace(result.StdoutCapture))
                return null;
            try
            {
                using var document = JsonDocument.Parse(redact(result.StdoutCapture));
                var json = document.RootElement;
                if (ReadBool(json, "success") == false || ReadString(json, "status") is "failed" or "rejected" or "not_implemented")
                    return null;
                if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("result", out var value))
                    return value.Clone();
                return json.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    private static string? EditorState(JsonElement? payload, string workspace)
    {
        if (payload is not { } json || ReadString(json, "role") != "main")
            return null;
        var project = ReadString(json, "projectPath");
        return project is not null && string.Equals(Path.TrimEndingDirectorySeparator(project), Path.TrimEndingDirectorySeparator(workspace),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? ReadString(json, "status") : null;
    }

    private static bool TryReadPngSize(string path, int expectedBytes, out int width, out int height)
    {
        width = height = 0;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 33 || stream.Length != expectedBytes) return false;
            Span<byte> header = stackalloc byte[33];
            stream.ReadExactly(header);
            return EditingTools.TryImageHeader(header, out var mime, out width, out height) &&
                mime == "image/png" && width > 0 && height > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool Completed(CommandExecutionResult result) => result.ExitCode == 0 && !result.TimedOut && !result.Cancelled;

    private static ToolResult Unconfirmed(string operation, CommandExecutionResult result) =>
        ToolResult.Fail("unity_outcome_unknown", $"{operation} was not confirmed. Check the execution log before retrying.",
            new { log = Log(result), result.TimedOut, result.Cancelled }, result.ExecutionId);

    private static object Log(CommandExecutionResult result) =>
        new { execId = result.ExecutionId, totalLines = result.TotalLogLines, totalBytes = result.TotalLogBytes, wasCapTruncated = result.LogTruncated };

    private static string? Shorten(string? value, int limit) =>
        value?.Length > limit ? value[..limit] + "…" : value;

    private static string? ReadString(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool? ReadBool(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    private static int? ReadInt(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;
}
