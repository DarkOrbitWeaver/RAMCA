using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class ScopedSearchTests
{
    [Theory]
    [InlineData("filename_search", "pattern", "nested/*.cs", "path")]
    [InlineData("text_search", "query", "signal", "file")]
    [InlineData("regex_search", "pattern", @"sig\w+", "file")]
    public async Task DirectoryLimitsSearchAndPreservesWorkspaceRelativePaths(
        string tool, string parameter, string query, string pathProperty)
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        await WriteAsync(sandbox.WorkspaceDir, "source/nested/Inside.cs", "signal");
        await WriteAsync(sandbox.WorkspaceDir, "source/nested/Notes.txt", "signal");
        await WriteAsync(sandbox.WorkspaceDir, "outside/nested/Outside.cs", "signal");

        var args = new JsonObject { [parameter] = query, ["directory"] = "source" };
        if (tool != "filename_search") args["filePattern"] = "nested/*.cs";

        var scoped = await sandbox.Host.Registry.InvokeAsync(tool, args);
        Assert.True(scoped.Success, scoped.Summary);
        var data = JsonSerializer.SerializeToElement(scoped.Data);
        var match = Assert.Single(data.GetProperty("matches").EnumerateArray());
        Assert.Equal("source/nested/Inside.cs", match.GetProperty(pathProperty).GetString());
        if (tool != "filename_search") Assert.Equal(1, data.GetProperty("filesScanned").GetInt32());

        args.Remove("directory");
        if (tool == "filename_search") args["pattern"] = "*.cs";
        else args["filePattern"] = "*.cs";

        var unscoped = await sandbox.Host.Registry.InvokeAsync(tool, args);
        Assert.True(unscoped.Success, unscoped.Summary);
        Assert.Equal(2, JsonSerializer.SerializeToElement(unscoped.Data).GetProperty("count").GetInt32());
    }

    [Theory]
    [InlineData("filename_search", "pattern")]
    [InlineData("text_search", "query")]
    [InlineData("regex_search", "pattern")]
    public async Task InvalidDirectoryFailsInsteadOfSearchingWorkspaceRoot(string tool, string parameter)
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        await WriteAsync(sandbox.WorkspaceDir, "Root.cs", "signal");
        var query = tool == "filename_search" ? "*.cs" : "signal";

        foreach (var directory in new[] { "missing", "Root.cs", "..", sandbox.WorkspaceDir })
        {
            var result = await sandbox.Host.Registry.InvokeAsync(tool,
                new JsonObject { [parameter] = query, ["directory"] = directory });
            Assert.False(result.Success, result.Summary);
        }
    }

    [Fact]
    public async Task ExplicitScopeDoesNotBypassGeneratedDirectoryExclusions()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        await WriteAsync(sandbox.WorkspaceDir, "ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0");
        await WriteAsync(sandbox.WorkspaceDir, "Library/cache/Probe.cs", "signal");
        var args = new JsonObject { ["pattern"] = "*.cs", ["directory"] = "Library/cache" };

        var ignored = await sandbox.Host.Registry.InvokeAsync("filename_search", args);
        Assert.False(ignored.Success, ignored.Summary);
        Assert.Contains("ignored", ignored.Summary, StringComparison.OrdinalIgnoreCase);

        args["includeIgnored"] = true;
        var included = await sandbox.Host.Registry.InvokeAsync("filename_search", args);
        Assert.True(included.Success, included.Summary);
        var match = Assert.Single(JsonSerializer.SerializeToElement(included.Data).GetProperty("matches").EnumerateArray());
        Assert.Equal("Library/cache/Probe.cs", match.GetProperty("path").GetString());
    }

    private static async Task WriteAsync(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }
}
