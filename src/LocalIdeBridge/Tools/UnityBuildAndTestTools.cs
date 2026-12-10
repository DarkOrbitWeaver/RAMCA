using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;

namespace LocalIdeBridge.Tools;

public static class UnityBuildAndTestTools
{
    private static readonly ConcurrentDictionary<string, byte> ActiveRuns =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>> run,
        Func<string?, string> redact)
    {
        yield return new ToolDefinition(
            Name: "unity_test", Category: "execution",
            Description: "Read Unity test status, or run EditMode/PlayMode tests via job_start. Returns compact counts; no second Editor is launched.",
            IsReadOnly: false, IsIdempotent: false,
            SideEffects: "Run starts tests in the existing Editor; PlayMode tests can change its play state.",
            Parameters:
            [
                new("action", "string", "status or run.", EnumValues: ["status", "run"], Default: "status"),
                new("mode", "string", "EditMode (editor), playmode, or all.", EnumValues: ["editor", "playmode", "all"], Default: "editor"),
                new("filter", "string", "Optional partial test name."),
                new("timeoutSeconds", "integer", "Monitoring deadline, 10–3600 seconds.", Default: 600)
            ],
            Handler: (args, ctx, ct) => HandleAsync(false, args, ctx, ct));

        yield return new ToolDefinition(
            Name: "unity_build", Category: "execution",
            Description: "Read Unity player build status, preview a build, or explicitly run it via job_start. Does not switch build target.",
            IsReadOnly: false, IsIdempotent: false,
            SideEffects: "Run builds in the existing Editor and writes to a new folder under Builds; preview does not build.",
            Parameters:
            [
                new("action", "string", "status, preview, or run.", EnumValues: ["status", "preview", "run"], Default: "status"),
                new("outputPath", "string", "Required for preview/run: Builds/<new-folder>/<player-output>."),
                new("target", "string", "Optional installed Unity BuildTarget name; defaults to active target."),
                new("buildId", "string", "Optional build ID to check when reading status."),
                new("development", "boolean", "Create a development player.", Default: false),
                new("timeoutSeconds", "integer", "Monitoring deadline, 10–3600 seconds.", Default: 1800)
            ],
            Handler: (args, ctx, ct) => HandleAsync(true, args, ctx, ct));

        async Task<ToolResult> HandleAsync(bool build, JsonObject args, ToolExecutionContext ctx, CancellationToken ct)
        {
            var workspace = guard.RequireActiveWorkspace();
            if (!File.Exists(guard.ResolvePath("ProjectSettings/ProjectVersion.txt", explicitWorkspace: workspace)))
                return ToolResult.Fail("not_unity_project", "Select the root of a Unity project.");

            var kind = build ? "build" : "test";
            var action = args.OptionalString("action", "status");
            var requestedId = build ? args.OptionalString("buildId") : null;
            var statusArgs = build ? new[] { "build", "status" } : ["test", "status", "--", "--detail", "summary"];
            if (action == "status")
            {
                var status = await ReadStatus(workspace, statusArgs, build, ct).ConfigureAwait(false);
                return DescribeStatus(status, build, requestedId, final: false);
            }
            if (action != "run" && (!build || action != "preview"))
                return ToolResult.Fail("invalid_arguments", "Choose a supported action.");
            if (action == "run" && ctx.JobId is null)
                return ToolResult.Fail("unity_background_required", $"Start unity_{kind} with job_start to keep its receipt across reconnects.");

            var timeout = args.OptionalInt("timeoutSeconds", build ? 1800 : 600);
            if (timeout is < 10 or > 3600)
                return ToolResult.Fail("invalid_arguments", "timeoutSeconds must be between 10 and 3600.");

            var command = new List<string> { kind, "run", "--" };
            string? output = null;
            if (build)
            {
                var relative = args.RequireRawString("outputPath").Replace('\\', '/');
                var parts = relative.Split('/');
                if (parts.Length != 3 || !parts[0].Equals("Builds", StringComparison.OrdinalIgnoreCase)
                    || parts.Skip(1).Any(p => p.Length is 0 or > 96 || p is "." or ".."
                        || p.StartsWith('.') || p.EndsWith('.') || p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))))
                    return ToolResult.Fail("unity_build_output_path", "Use Builds/<new-folder>/<player-output> with letters, digits, dots, hyphens or underscores.");

                output = guard.ResolvePath(relative, forWrite: true, explicitWorkspace: workspace);
                var target = args.OptionalString("target");
                if (!string.IsNullOrEmpty(target))
                {
                    if (target.Length > 64 || target.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                        return ToolResult.Fail("invalid_arguments", "Give a Unity BuildTarget name, not command-line flags.");
                    command.AddRange(["--target", target]);
                }
                // The Pipeline defaults to DetailedBuildReport with no options. A blank
                // option is ignored, but keeps normal reports small (no packed assets).
                command.AddRange(["--output-path", output, "--options",
                    args.OptionalBool("development", false) ? "[\"Development\"]" : "[\"\\u0020\"]",
                    action == "preview" ? "--dry-run" : "--confirm", "true", "--timeout", "8"]);
                if (action == "preview")
                {
                    var preview = await run(workspace, command, 10, ct).ConfigureAwait(false);
                    var data = ReadJson(preview, redact);
                    return preview.ExitCode == 0 && !preview.TimedOut && !preview.Cancelled
                        && ReadText(data, "status") == "dry_run" && ReadBool(data, "valid") == true
                        ? ToolResult.Ok("Unity validated the build without building.",
                            new { outputPath = relative, target = ReadText(data, "target"), scenes = Field(data, "scenes"), log = Log(preview) }, preview.ExecutionId)
                        : ToolResult.Fail("unity_build_preview_failed", "Unity did not confirm the build preview. Read the execution log.",
                            new { log = Log(preview) }, preview.ExecutionId);
                }
            }
            else
            {
                var mode = args.OptionalString("mode", "editor");
                if (mode is not ("editor" or "playmode" or "all"))
                    return ToolResult.Fail("invalid_arguments", "Choose editor, playmode or all.");
                var filter = args.OptionalString("filter");
                if (!string.IsNullOrEmpty(filter))
                {
                    if (filter.Length > 200 || filter.StartsWith('-') || filter.Any(char.IsControl))
                        return ToolResult.Fail("invalid_arguments", "Use a one-line partial test name.");
                    command.AddRange(["--filter", filter]);
                }
                command.AddRange(["--mode", mode, "--async-tests", "true", "--timeout", timeout.ToString(CultureInfo.InvariantCulture)]);
            }

            if (!ActiveRuns.TryAdd(workspace, 0))
                return ToolResult.Fail("unity_job_active", "RAMCA is already monitoring another Unity test or build for this workspace.");

            string? buildId = null;
            CommandExecutionResult? launch = null;
            ReadResult? last = null;
            try
            {
                if (output is not null && Path.Exists(Path.GetDirectoryName(output)!))
                    return ToolResult.Fail("unity_build_output_exists", "Choose a new build folder; RAMCA will not replace an existing build.");

                var timer = Stopwatch.StartNew();
                launch = await run(workspace, command, 10, ct).ConfigureAwait(false);
                if (launch.TimedOut || launch.Cancelled)
                    return Unknown("Unity did not confirm queueing. Check its current status before retrying.");
                if (launch.ExitCode != 0)
                    return ToolResult.Fail($"unity_{kind}_start_failed", $"Unity did not confirm starting the {kind}. Read the execution log and check status before retrying.",
                        new { log = Log(launch) }, launch.ExecutionId);

                var accepted = ReadJson(launch, redact);
                if (build)
                {
                    buildId = ReadText(accepted, "buildId");
                    if (ReadText(accepted, "status") != "queued" || string.IsNullOrEmpty(buildId))
                        return Unknown("Unity did not return a build ID. Check build status before retrying.");
                }
                else if (launch.StdoutCaptureTruncated || (!string.IsNullOrWhiteSpace(launch.StdoutCapture)
                    && ReadText(accepted, "status") != "running" && ReadText(accepted, "result") != "running"))
                {
                    return Unknown("Unity did not return a readable test queue receipt. Check test status before retrying.");
                }

                while (timer.Elapsed < TimeSpan.FromSeconds(timeout))
                {
                    last = await ReadStatus(workspace, statusArgs, build, ct).ConfigureAwait(false);
                    var status = ReadText(last.Data, "status");
                    var observedId = ReadText(last.Data, "buildId");
                    if (build && observedId is not null && observedId != buildId)
                        return Unknown("Unity reported a different build ID. RAMCA cannot attribute that result to this job.");
                    if (status is "completed" or "error" or "cancelled")
                        return DescribeStatus(last, build, buildId, final: true);

                    // Poll inside RAMCA, not through the model. A brief loss of transport can
                    // happen during a PlayMode test's domain reload or while Unity is busy.
                    var remaining = TimeSpan.FromSeconds(timeout) - timer.Elapsed;
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, remaining.TotalSeconds)), ct).ConfigureAwait(false);
                }

                return Unknown($"RAMCA stopped waiting. Unity may still be running the {kind}. Check status before retrying.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return ToolResult.Fail("cancelled", $"Stopped monitoring. Unity may still be running the {kind}; check status before retrying.",
                    new { buildId, unityWasNotCancelled = true, log = last is not null ? Log(last.Execution) : launch is not null ? Log(launch) : null },
                    last?.Execution.ExecutionId ?? launch?.ExecutionId);
            }
            finally
            {
                ActiveRuns.TryRemove(workspace, out _);
            }

            ToolResult Unknown(string message) => ToolResult.Fail("unity_outcome_unknown", message,
                new { buildId, status = ReadText(last?.Data, "status"), log = last is not null ? Log(last.Execution) : launch is not null ? Log(launch) : null },
                last?.Execution.ExecutionId ?? launch?.ExecutionId);
        }

        async Task<ReadResult> ReadStatus(string workspace, string[] arguments, bool build, CancellationToken ct)
        {
            var result = await run(workspace, arguments, 8, ct).ConfigureAwait(false);
            var data = ReadJson(result, redact);
            // Detailed build reports can exceed the CLI output capture. Recover only the
            // bounded status file used by this Pipeline; a caller still verifies buildId.
            if (build && data is null && result.StdoutCaptureTruncated && result.ExitCode == 0 && !result.TimedOut && !result.Cancelled)
            {
                try
                {
                    var path = guard.ResolvePath("Temp/pipeline_build_status.json", explicitWorkspace: workspace);
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (stream.Length is > 0 and <= 8 * 1024 * 1024)
                    {
                        var buffer = new byte[checked((int)stream.Length) + 1];
                        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct).ConfigureAwait(false);
                        if (read < buffer.Length)
                            data = ParseJson(redact(Encoding.UTF8.GetString(buffer, 0, read).TrimStart('\uFEFF')));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return new ReadResult(result, data);
        }
    }

    private static ToolResult DescribeStatus(ReadResult status, bool build, string? expectedId, bool final)
    {
        var data = status.Data;
        var state = ReadText(data, "status");
        var id = ReadText(data, "buildId");
        var execution = status.Execution;
        var kind = build ? "build" : "test";
        var log = Log(execution);
        if (state is null || execution.TimedOut || execution.Cancelled)
            return ToolResult.Fail("unity_outcome_unknown", $"Unity did not return a readable {kind} status.", new { buildId = expectedId, log }, execution.ExecutionId);
        if (expectedId is not null && id != expectedId)
            return ToolResult.Fail("unity_build_id_mismatch", "The requested build is not the Editor's recorded build.",
                new { expectedId, observedId = id, status = state, log }, execution.ExecutionId);

        var detail = new
        {
            status = state,
            buildId = id,
            result = ReadText(data, "result"),
            platform = ReadText(data, "platform"),
            outputPath = ReadText(data, "outputPath"),
            errors = Field(data, "totalErrors"),
            warnings = Field(data, "totalWarnings"),
            elapsedMs = Field(data, "buildTimeMs") ?? Field(data, "elapsedMs"),
            tests = Field(data, "summary"),
            seconds = Field(data, "duration"),
            log
        };

        if (state == "completed")
        {
            var total = ReadInt(Field(data, "summary"), "total");
            var failed = ReadInt(Field(data, "summary"), "failed");
            var passed = ReadInt(Field(data, "summary"), "passed");
            var inconclusive = ReadInt(Field(data, "summary"), "inconclusive");
            if (!build && (total == 0 || passed == 0 && failed == 0))
                return ToolResult.Fail("unity_no_tests", "No Unity test passed. Nothing was verified.", detail, execution.ExecutionId);
            if (!build && inconclusive is > 0 && failed == 0)
                return ToolResult.Fail("unity_tests_inconclusive", "Some Unity tests were inconclusive.", detail, execution.ExecutionId);
            var success = build
                ? id is not null && ReadText(data, "result") == "Succeeded" && execution.ExitCode == 0
                : total is > 0 && passed is > 0 && failed == 0 && execution.ExitCode == 0;
            return success ? ToolResult.Ok($"Unity {kind} completed successfully.", detail, execution.ExecutionId)
                : ToolResult.Fail($"unity_{kind}_failed", $"Unity {kind} did not succeed. See the status and log.", detail, execution.ExecutionId);
        }
        if (final || state is "error" or "cancelled" || execution.ExitCode != 0)
            return ToolResult.Fail($"unity_{kind}_{(state == "cancelled" ? "cancelled" : "failed")}", $"Unity {kind}: {state}. See the status and log.", detail, execution.ExecutionId);
        if (state is not ("idle" or "no_tests" or "queued" or "building" or "running"))
            return ToolResult.Fail("unity_outcome_unknown", $"Unity returned an unrecognized {kind} state.", detail, execution.ExecutionId);
        return ToolResult.Ok($"Unity {kind}: {state}.", detail, execution.ExecutionId);
    }

    private static JsonElement? ReadJson(CommandExecutionResult result, Func<string?, string> redact) =>
        result.StdoutCaptureTruncated || string.IsNullOrWhiteSpace(result.StdoutCapture) ? null : ParseJson(redact(result.StdoutCapture));

    private static JsonElement? ParseJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (ReadBool(root, "success") == false)
                return null;
            return (Field(root, "result") is { ValueKind: JsonValueKind.Object } result ? result : root).Clone();
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Field(JsonElement? data, string key) =>
        data is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var value) ? value : null;
    private static string? ReadText(JsonElement? data, string key) =>
        Field(data, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static bool? ReadBool(JsonElement? data, string key) =>
        Field(data, key) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : null;
    private static int? ReadInt(JsonElement? data, string key) =>
        Field(data, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;
    private static object Log(CommandExecutionResult result) =>
        new { execId = result.ExecutionId, totalLines = result.TotalLogLines, totalBytes = result.TotalLogBytes, wasCapTruncated = result.LogTruncated };

    private sealed record ReadResult(CommandExecutionResult Execution, JsonElement? Data);
}
