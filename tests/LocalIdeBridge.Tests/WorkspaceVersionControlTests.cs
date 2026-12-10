using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class WorkspaceVersionControlTests
{
    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "unity_version_control")]
    public async Task WorkspaceAndResumeNeverReportUnknownChangesAsClean(bool plastic, string provider)
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        if (plastic)
            Directory.CreateDirectory(Path.Combine(sandbox.WorkspaceDir, ".plastic"));

        var workspace = await sandbox.Host.Registry.InvokeAsync("workspace_status", new JsonObject());
        Assert.True(workspace.Success, workspace.ErrorMessage);
        Assert.Contains("pending=unknown", workspace.Summary);
        var workspaceData = JsonSerializer.SerializeToElement(workspace.Data, AppConfig.JsonOptions);
        AssertUnknownVersionControl(workspaceData, provider, "modifiedOrUntrackedCount");

        var resume = await sandbox.Host.Registry.InvokeAsync("project_context", new JsonObject
        {
            ["resumeOnly"] = true
        });
        Assert.True(resume.Success, resume.ErrorMessage);
        Assert.Contains("unknown pending", resume.Summary);
        var resumeData = JsonSerializer.SerializeToElement(resume.Data, AppConfig.JsonOptions);
        AssertUnknownVersionControl(resumeData, provider, "dirtyFileCount");
    }

    [Fact]
    public async Task GitStatusCountsIndividualUntrackedFiles()
    {
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var git = await sandbox.Host.Registry.InvokeAsync("git_branch", new JsonObject { ["action"] = "init" });
        Assert.True(git.Success, git.ErrorMessage);

        var directory = Path.Combine(sandbox.WorkspaceDir, "new folder");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "one.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(directory, "two.txt"), "two");

        var result = await sandbox.Host.Registry.InvokeAsync("workspace_status", new JsonObject());
        Assert.True(result.Success, result.ErrorMessage);
        var data = JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        var versionControl = data.GetProperty("versionControl");
        Assert.Equal("git", versionControl.GetProperty("provider").GetString());
        Assert.Equal("known", versionControl.GetProperty("status").GetString());
        Assert.Equal(2, versionControl.GetProperty("pendingCount").GetInt32());
        Assert.Equal(2, data.GetProperty("modifiedOrUntrackedCount").GetInt32());
    }

    private static void AssertUnknownVersionControl(JsonElement data, string provider, string legacyCount)
    {
        Assert.False(data.GetProperty("isGitRepository").GetBoolean());
        var versionControl = data.GetProperty("versionControl");
        Assert.Equal(provider, versionControl.GetProperty("provider").GetString());
        Assert.Equal("unknown", versionControl.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(versionControl.GetProperty("reason").GetString()));
        Assert.True(!versionControl.TryGetProperty("pendingCount", out var pending) ||
            pending.ValueKind == JsonValueKind.Null);
        Assert.True(!data.TryGetProperty(legacyCount, out var legacy) ||
            legacy.ValueKind == JsonValueKind.Null);
    }
}
