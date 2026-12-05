using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class ProjectContextTests
{
    [Fact]
    public async Task OneCallOrientationIncludesSolutionAndTruthfulGitState()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir, "App.sln"), "solution\n");
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var init = await sb.Host.Registry.InvokeAsync("git_branch",
            new JsonObject { ["action"] = "init" });
        Assert.True(init.Success);
        var result = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject
        {
            ["maxProjects"] = 10,
            ["maxTreeEntries"] = 25
        });
        Assert.True(result.Success, result.ErrorMessage);
        var data = JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        Assert.Equal("main", data.GetProperty("gitBranch").GetString());
        Assert.True(data.GetProperty("dirtyFileCount").GetInt32() >= 2);
        Assert.Contains("App.sln", data.GetProperty("solutions").ToString());
        Assert.Contains("App.csproj", data.GetProperty("projects").ToString());
        Assert.Equal(0, data.GetProperty("errors").GetArrayLength());
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(result.Data, AppConfig.JsonOptions).Length <= 24000);
    }

    [Fact]
    public async Task OneCallContextIsAvailableWithoutGitRepository()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var r = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject());
        Assert.True(r.Success, r.ErrorMessage);
        var data = JsonSerializer.SerializeToElement(r.Data, AppConfig.JsonOptions);
        Assert.False(data.GetProperty("isGitRepository").GetBoolean());
        Assert.Equal(0, data.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task GameAndCrossLanguageContextFindsRecipesButSkipsGeneratedOutputs()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        foreach (var file in new[]
        {
            "ProjectSettings/ProjectVersion.txt", "Packages/manifest.json", "Library/cache.csproj",
            "publish/generated.csproj", "pyproject.toml", "Cargo.toml", "Game.uproject",
            "project.godot", ".ramca/recipes/unity.test.json"
        })
        {
            var full = Path.Combine(sb.WorkspaceDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, "{}");
        }
        var result = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject());
        Assert.True(result.Success, result.ErrorMessage);
        var data = JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        foreach (var kind in new[] { "Unity", "Unreal", "Godot", "Python", "Rust" })
            Assert.Contains(kind, data.GetProperty("projectKinds").ToString());
        Assert.Contains("Packages/manifest.json", data.GetProperty("manifests").ToString());
        Assert.Contains("unity.test", data.GetProperty("recipes").ToString());
        Assert.DoesNotContain("Library/cache.csproj", data.ToString());
        Assert.DoesNotContain("publish/generated.csproj", data.ToString());
    }

    [Fact]
    public async Task PerformanceDefaultsToInvokedTools()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        await sb.Host.Registry.InvokeAsync("workspace_list", new JsonObject());
        var result = await sb.Host.Registry.InvokeAsync("tool_performance", new JsonObject());
        var data = JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        Assert.Contains("workspace_list", data.GetProperty("timings").ToString());
        Assert.DoesNotContain("create_file", data.GetProperty("timings").ToString());
    }
}
