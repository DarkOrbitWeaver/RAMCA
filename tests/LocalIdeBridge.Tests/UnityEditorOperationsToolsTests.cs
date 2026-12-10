using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class UnityEditorOperationsToolsTests
{
    [Fact]
    public async Task ConsoleReturnsCompactErrorsAndEditorCounts()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(_ => Execution(
            """
            {"entries":[{"level":"error","message":"fixture-token failed","stackTrace":"do not return"}],"groundTruth":{"compilationFailed":true,"consoleErrors":4}}
            """));

        var result = await fixture.Invoke("unity_console");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["console", "get", "--", "--tail", "5", "--level", "error"], Assert.Single(fixture.Calls));
        var json = Data(result);
        var entry = json.GetProperty("entries")[0];
        Assert.Equal("[redacted] failed", entry.GetProperty("message").GetString());
        Assert.False(entry.TryGetProperty("stackTrace", out _));
        Assert.True(json.GetProperty("compilationFailed").GetBoolean());
        Assert.Equal(4, json.GetProperty("consoleErrors").GetInt32());
    }

    [Fact]
    public async Task ConsoleReturnsInconclusiveForUnexpectedShape()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(_ => Execution("[]"));

        var result = await fixture.Invoke("unity_console");

        Assert.False(result.Success);
        Assert.Equal("unity_outcome_unknown", result.ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScenesProjectOnlyTheOpenSceneMetadata(bool array)
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        const string scene = """
          {"name":"Fixture","path":"Assets/Fixture.unity","isActive":true,"isDirty":true,"isLoaded":true,"rootCount":27,"roots":[{"huge":true}]}
          """;
        fixture.Replies.Enqueue(_ => Execution(array ? $"[{scene}]" : scene));

        var result = await fixture.Invoke("unity_scenes");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["scene", "list_open"], Assert.Single(fixture.Calls));
        var item = Data(result).GetProperty("scenes")[0];
        Assert.Equal(27, item.GetProperty("rootCount").GetInt32());
        Assert.True(item.GetProperty("isDirty").GetBoolean());
        Assert.False(item.TryGetProperty("roots", out _));
    }

    [Fact]
    public async Task PlayModeStateChecksDoNotTargetOtherProjects()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(_ => fixture.Status("ready", sandbox.WorkspaceDir + "-other"));

        var result = await fixture.Invoke("unity_play_mode", new() { ["action"] = "start" });

        Assert.Equal("unity_editor_not_ready", result.ErrorCode);
        Assert.Equal(["editor", "status"], Assert.Single(fixture.Calls));
    }

    [Theory]
    [InlineData("ready", "start", "playing", true)]
    [InlineData("playing", "stop", "ready", true)]
    [InlineData("ready", "start", "reloading", false)]
    public async Task PlayModeRequiresObservedStateAfterSubmission(string before, string action, string after, bool success)
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(_ => fixture.Status(before));
        fixture.Replies.Enqueue(_ => Execution(null));
        fixture.Replies.Enqueue(_ => fixture.Status(after));

        var result = await fixture.Invoke("unity_play_mode", new() { ["action"] = action });

        Assert.Equal(success, result.Success);
        Assert.Equal(3, fixture.Calls.Count);
        Assert.Equal(action, fixture.Calls[1][1]);
        if (action == "start") Assert.Equal(["--run-in-background", "false"], fixture.Calls[1].TakeLast(2));
        if (!success) Assert.Equal("unity_outcome_unknown", result.ErrorCode);
    }

    [Fact]
    public async Task CaptureVerifiesTheFileAndDoesNotReturnInlineBytes()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(args =>
        {
            Assert.Equal(["capture", "game_view", "--", "--output-path"], args.Take(4));
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2PIYAAAAASUVORK5CYII=");
            File.WriteAllBytes(args[4], png);
            return Execution(JsonSerializer.Serialize(new { encoding = "png", bytes = png.Length, source = "camera:Fixture", width = 1, height = 1, base64 = "do not return" }));
        });

        var result = await fixture.Invoke("unity_capture", new() { ["view"] = "game" });

        Assert.True(result.Success, result.ErrorMessage);
        var json = Data(result);
        Assert.StartsWith("Temp/RAMCA/Captures/game-", json.GetProperty("path").GetString());
        Assert.Equal("camera:Fixture", json.GetProperty("source").GetString());
        Assert.True(json.GetProperty("canPreviewInline").GetBoolean());
        Assert.False(json.TryGetProperty("base64", out _));
    }

    [Fact]
    public async Task CaptureReceiptAloneDoesNotProveAFileExists()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Replies.Enqueue(_ => Execution("""{"encoding":"png","bytes":108}"""));

        var result = await fixture.Invoke("unity_capture", new() { ["view"] = "scene" });

        Assert.False(result.Success);
        Assert.Equal("unity_outcome_unknown", result.ErrorCode);
    }

    [Fact]
    public async Task CaptureHonorsWorkspaceWritePolicyBeforeCallingUnity()
    {
        await using var sandbox = await TestSandbox.CreateAsync(cfg => cfg.Autonomy.AllowFileWrites = false, startListener: false);
        var fixture = new Fixture(sandbox);

        await Assert.ThrowsAsync<WorkspaceViolationException>(() => fixture.Invoke("unity_capture", new() { ["view"] = "scene" }));

        Assert.Empty(fixture.Calls);
        Assert.False(Directory.Exists(Path.Combine(sandbox.WorkspaceDir, "Temp")));
    }

    private static JsonElement Data(ToolResult result) => JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);

    private static CommandExecutionResult Execution(string? stdout) =>
        new("exec_fixture", "unity", "unity", "fixture", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 10,
            0, false, false, "", 1, 10, false, [], stdout, false);

    private sealed class Fixture
    {
        private readonly string _workspace;
        private readonly Dictionary<string, ToolDefinition> _tools;
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public Queue<Func<IReadOnlyList<string>, CommandExecutionResult>> Replies { get; } = [];

        public Fixture(TestSandbox sandbox)
        {
            _workspace = sandbox.WorkspaceDir;
            Directory.CreateDirectory(Path.Combine(_workspace, "ProjectSettings"));
            File.WriteAllText(Path.Combine(_workspace, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: fixture");
            _tools = UnityEditorOperationsTools.Create(sandbox.Host.Guard, (_, args, _, _) =>
            {
                Calls.Add(args);
                return Task.FromResult(Replies.Dequeue()(args));
            }, value => (value ?? "").Replace("fixture-token", "[redacted]", StringComparison.Ordinal))
                .ToDictionary(tool => tool.Name);
        }

        public Task<ToolResult> Invoke(string name, JsonObject? args = null) =>
            _tools[name].Handler(args ?? [], new ToolExecutionContext("fixture", WorkspaceRoot: _workspace), CancellationToken.None);

        public CommandExecutionResult Status(string status, string? projectPath = null) =>
            Execution(JsonSerializer.Serialize(new { status, projectPath = projectPath ?? _workspace, role = "main" }));
    }
}
