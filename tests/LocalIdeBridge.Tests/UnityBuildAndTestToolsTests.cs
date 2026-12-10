using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class UnityBuildAndTestToolsTests
{
    [Fact]
    public async Task EditAndPlayModeTestsReturnEditorCountsNotQueueReceipt()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Results.Enqueue(Execution(null));
        fixture.Results.Enqueue(Execution("""{"status":"completed","summary":{"total":3,"passed":3,"failed":0}}"""));
        var result = await fixture.Invoke("unity_test", new() { ["action"] = "run", ["mode"] = "all", ["filter"] = "Smoke" });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("--async-tests", fixture.Calls[0]);
        Assert.Contains("all", fixture.Calls[0]);
        Assert.Contains("Smoke", fixture.Calls[0]);
        Assert.Equal(["test", "status", "--", "--detail", "summary"], fixture.Calls[1]);
        Assert.Equal(3, Data(result).GetProperty("tests").GetProperty("passed").GetInt32());
    }

    [Theory]
    [InlineData(0, 0, 2, "unity_no_tests")]
    [InlineData(3, 1, 1, "unity_test_failed")]
    public async Task TestsNeverReportEmptyOrFailedRunsAsSuccessful(int total, int failed, int exitCode, string expected)
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Results.Enqueue(Execution(JsonSerializer.Serialize(new { status = "completed", summary = new { total, failed } }), exitCode));

        var result = await fixture.Invoke("unity_test", []);
        Assert.Equal(expected, result.ErrorCode);
    }

    [Fact]
    public async Task BuildPreviewDoesNotQueueAndRejectsEscapingPaths()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Results.Enqueue(Execution("""{"status":"dry_run","valid":true,"target":"StandaloneWindows64","scenes":["Assets/Main.unity"]}"""));
        var result = await fixture.Invoke("unity_build", BuildArgs("preview"));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("--dry-run", Assert.Single(fixture.Calls));
        Assert.DoesNotContain("--confirm", fixture.Calls[0]);
        Assert.False(Directory.Exists(Path.Combine(sandbox.WorkspaceDir, "Builds")));

        var rejected = await fixture.Invoke("unity_build", new() { ["action"] = "preview", ["outputPath"] = @"Builds\..\Player.exe" });
        Assert.Equal("unity_build_output_path", rejected.ErrorCode);
        Assert.Single(fixture.Calls);
    }

    [Fact]
    public async Task BuildCompletionMustMatchQueuedBuildId()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Results.Enqueue(Execution("""{"status":"queued","buildId":"build_123"}"""));
        fixture.Results.Enqueue(Execution("""{"status":"completed","buildId":"build_456","result":"Succeeded"}"""));

        var result = await fixture.Invoke("unity_build", BuildArgs("run"));

        Assert.Contains("--confirm", fixture.Calls[0]);
        Assert.Equal("unity_outcome_unknown", result.ErrorCode);
        Assert.Equal("build_123", Data(result).GetProperty("buildId").GetString());
    }

    [Fact]
    public async Task TruncatedBuildReportRecoversCompactStatusAndKeepsLogReference()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Results.Enqueue(Execution("""{"status":"queued","buildId":"build_123"}"""));
        fixture.Results.Enqueue(Execution("""{"status":"completed","buildId":""", truncated: true));
        Directory.CreateDirectory(Path.Combine(sandbox.WorkspaceDir, "Temp"));
        File.WriteAllText(Path.Combine(sandbox.WorkspaceDir, "Temp", "pipeline_build_status.json"),
            """{"status":"completed","buildId":"build_123","result":"Succeeded","totalErrors":0,"files":[{"path":"private-token"}]}""");

        var result = await fixture.Invoke("unity_build", BuildArgs("run"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("build_123", Data(result).GetProperty("buildId").GetString());
        Assert.Equal("exec_fixture", Data(result).GetProperty("log").GetProperty("execId").GetString());
        Assert.DoesNotContain("private-token", Data(result).GetRawText());
    }

    [Fact]
    public async Task BuildRefusesExistingDestinationAndRunRequiresJobStart()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        var direct = await fixture.Invoke("unity_build", BuildArgs("run"), jobId: null);
        Assert.Equal("unity_background_required", direct.ErrorCode);

        Directory.CreateDirectory(Path.Combine(sandbox.WorkspaceDir, "Builds", "Smoke"));
        var withoutOverwrite = await fixture.Invoke("unity_build", BuildArgs("run"));
        Assert.Equal("unity_build_output_exists", withoutOverwrite.ErrorCode);
        Assert.Empty(fixture.Calls);
    }

    [Fact]
    public async Task CancellingRamcaMonitoringDoesNotClaimUnityWasCancelled()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        using var cts = new CancellationTokenSource();
        var fixture = new Fixture(sandbox, onCall: calls =>
        {
            if (calls == 2) cts.Cancel();
        });
        fixture.Results.Enqueue(Execution("""{"status":"queued","buildId":"build_123"}"""));
        fixture.Results.Enqueue(Execution("""{"status":"building","buildId":"build_123"}"""));

        var result = await fixture.Invoke("unity_build", BuildArgs("run"), ct: cts.Token);

        Assert.Equal("cancelled", result.ErrorCode);
        Assert.Equal("build_123", Data(result).GetProperty("buildId").GetString());
        Assert.True(Data(result).GetProperty("unityWasNotCancelled").GetBoolean());
    }

    private static JsonObject BuildArgs(string action) =>
        new() { ["action"] = action, ["outputPath"] = "Builds/Smoke/Player.exe" };

    private static JsonElement Data(ToolResult result) => JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);

    private static CommandExecutionResult Execution(string? stdout, int exitCode = 0, bool truncated = false) =>
        new("exec_fixture", "unity", "unity", "fixture", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 10,
            exitCode, false, false, "", 1, 10, truncated, [], stdout, truncated);

    private sealed class Fixture
    {
        private readonly string _workspace;
        private readonly IReadOnlyDictionary<string, ToolDefinition> _tools;
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public Queue<CommandExecutionResult> Results { get; } = [];

        public Fixture(TestSandbox sandbox, Action<int>? onCall = null)
        {
            _workspace = sandbox.WorkspaceDir;
            Directory.CreateDirectory(Path.Combine(_workspace, "ProjectSettings"));
            File.WriteAllText(Path.Combine(_workspace, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: fixture");
            _tools = UnityBuildAndTestTools.Create(sandbox.Host.Guard, (_, args, _, _) =>
            {
                Calls.Add(args);
                onCall?.Invoke(Calls.Count);
                return Task.FromResult(Results.Dequeue());
            }, value => (value ?? "").Replace("private-token", "[redacted]", StringComparison.Ordinal))
                .ToDictionary(tool => tool.Name);
        }

        public Task<ToolResult> Invoke(string name, JsonObject arguments, string? jobId = "test_job", CancellationToken ct = default) =>
            _tools[name].Handler(arguments, new ToolExecutionContext("fixture", JobId: jobId, WorkspaceRoot: _workspace), ct);
    }
}
