using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class UnityPipelineToolsTests
{
    [Fact]
    public async Task ScriptRejectsArchivesAndChangedFilesBeforeCallingUnity()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        var args = fixture.ScriptArgs();
        args["path"] = "Docs/Probe.cs.txt";
        var archive = await fixture.Invoke("unity_script", args);
        Assert.Equal("unity_script_extension", archive.ErrorCode);
        Assert.Contains("outside Assets", archive.Summary);

        args["path"] = "Docs/Probe.cs";
        args["expectedSha256"] = new string('0', 64);
        var stale = await fixture.Invoke("unity_script", args);
        Assert.Equal("unity_script_changed", stale.ErrorCode);
        Assert.Empty(fixture.Calls);
    }

    [Fact]
    public async Task CompileOnlyUsesHashPinnedFileAndReportedEditorState()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Responses.Enqueue(fixture.Status("ready"));
        fixture.Responses.Enqueue(Execution(null));

        var result = await fixture.Invoke("unity_script", fixture.ScriptArgs());

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, fixture.Calls.Count);
        Assert.Equal(["editor", "status"], fixture.Calls[0].TakeLast(2));
        Assert.Contains("--dry-run", fixture.Calls[1]);
        Assert.Contains(Path.Combine(sandbox.WorkspaceDir, "Docs", "Probe.cs"), fixture.Calls[1]);
        Assert.Equal("compiled (not run)", Data(result).GetProperty("outcome").GetString());
        Assert.Equal("Docs/Probe.cs", Data(result).GetProperty("path").GetString());
        Assert.Equal("Check floor", Data(result).GetProperty("label").GetString());
    }

    [Fact]
    public async Task RefusesToRunAgainstWrongEditorStateOrProject()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Responses.Enqueue(fixture.Status("playing"));
        fixture.Responses.Enqueue(fixture.Status("ready", sandbox.WorkspaceDir + "-other"));

        var busy = await fixture.Invoke("unity_script", fixture.ScriptArgs("run"));
        Assert.Equal("unity_editor_state_changed", busy.ErrorCode);
        Assert.Single(fixture.Calls);

        var wrongProject = await fixture.Invoke("unity_editor_status", []);
        Assert.Equal("unity_editor_unconfirmed", wrongProject.ErrorCode);
        Assert.Equal("unknown", Data(wrongProject).GetProperty("state").GetString());
        Assert.Equal(2, fixture.Calls.Count);
    }

    [Theory]
    [InlineData(true, false, null, "unity_outcome_unknown")]
    [InlineData(false, true, "{\"ok\":true}", "unity_response_incomplete")]
    [InlineData(false, false, "{\"success\":false,\"errors\":[\"rejected\"]}", "unity_command_failed")]
    [InlineData(false, false, null, "unity_response_incomplete")]
    public async Task RunDoesNotClaimSuccessWithoutUsableEditorResponse(
        bool timedOut, bool truncated, string? stdout, string errorCode)
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Responses.Enqueue(fixture.Status("ready"));
        fixture.Responses.Enqueue(Execution(stdout, timedOut: timedOut, truncated: truncated));

        var result = await fixture.Invoke("unity_script", fixture.ScriptArgs("run"));

        Assert.Equal(errorCode, result.ErrorCode);
        Assert.False(result.Success);
        Assert.DoesNotContain("--dry-run", fixture.Calls[1]);
        Assert.Equal("exec_fixture", Data(result).GetProperty("log").GetProperty("execId").GetString());
    }

    [Fact]
    public async Task RunReturnsUnityPayloadAndRedactsReceipts()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fixture = new Fixture(sandbox);
        fixture.Responses.Enqueue(fixture.Status("ready"));
        fixture.Responses.Enqueue(Execution("{\"colliders\":12,\"private\":\"fixture-token\"}"));

        var result = await fixture.Invoke("unity_script", fixture.ScriptArgs("run"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("executed", Data(result).GetProperty("outcome").GetString());
        var response = Data(result).GetProperty("response");
        Assert.Equal(12, response.GetProperty("colliders").GetInt32());
        Assert.Equal("[redacted]", response.GetProperty("private").GetString());
    }

    private static JsonElement Data(ToolResult result) => JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);

    private static CommandExecutionResult Execution(string? stdout, bool timedOut = false, bool truncated = false) =>
        new("exec_fixture", "unity", "unity", "fixture", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 10,
            timedOut ? -124 : 0, timedOut, false, "", 1, 10, truncated, [], stdout, truncated);

    private sealed class Fixture
    {
        private const string Script = "return 1;";
        private readonly string _workspace;
        private readonly IReadOnlyDictionary<string, ToolDefinition> _tools;
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public Queue<CommandExecutionResult> Responses { get; } = [];

        public Fixture(TestSandbox sandbox)
        {
            _workspace = sandbox.WorkspaceDir;
            Directory.CreateDirectory(Path.Combine(_workspace, "ProjectSettings"));
            File.WriteAllText(Path.Combine(_workspace, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: fixture");
            Directory.CreateDirectory(Path.Combine(_workspace, "Docs"));
            File.WriteAllText(Path.Combine(_workspace, "Docs", "Probe.cs"), Script);
            _tools = UnityPipelineTools.Create(sandbox.Host.Guard, (_, args, _, _) =>
            {
                Calls.Add(args);
                return Task.FromResult(Responses.Dequeue());
            }, value => (value ?? "").Replace("fixture-token", "[redacted]", StringComparison.Ordinal))
                .ToDictionary(tool => tool.Name);
        }

        public Task<ToolResult> Invoke(string name, JsonObject arguments) =>
            _tools[name].Handler(arguments, new ToolExecutionContext("fixture", WorkspaceRoot: _workspace), CancellationToken.None);

        public JsonObject ScriptArgs(string? action = null) => new()
        {
            ["path"] = "Docs/Probe.cs",
            ["expectedSha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Script))),
            ["label"] = "Check floor",
            ["action"] = action
        };

        public CommandExecutionResult Status(string status, string? projectPath = null) =>
            Execution(JsonSerializer.Serialize(new { status, projectPath = projectPath ?? _workspace, role = "main" }));
    }
}
