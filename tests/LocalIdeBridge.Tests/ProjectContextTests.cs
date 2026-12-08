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
            "project.godot", ".ramca/recipes/unity.test.json", "Assets/Scenes/World.unity",
            "Source/Game.Build.cs", "World.tscn"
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
        Assert.Contains("Assets/Scenes/World.unity", data.GetProperty("engineEntries").ToString());
        Assert.Contains("Source/Game.Build.cs", data.GetProperty("engineEntries").ToString());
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

    [Fact]
    public async Task CrossLanguageDeclarationFallbackHonorsKindAndLabelsHeuristics()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir,"agent.rs"),"pub struct Agent {}\npub fn update_agent() {}");
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir,"player.gd"),"class_name Player\nfunc update_player():\n    pass");
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir,"game.go"),"func (p *Player) update_game() {}");
        var result = await sb.Host.Registry.InvokeAsync("symbol_search",new JsonObject{["query"]="*",["kind"]="method"});
        Assert.True(result.Success,result.ErrorMessage);
        var json=JsonSerializer.SerializeToElement(result.Data,AppConfig.JsonOptions).ToString();
        Assert.Contains("update_agent",json);Assert.Contains("update_player",json);Assert.Contains("update_game",json);
        Assert.DoesNotContain("\"name\": \"Agent\"",json);
        Assert.Contains("text-fallback",json);
    }

    [Fact]
    public async Task ConditionalContextOmitsUnchangedMetadataAndReturnsChangedHandoff()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var folder = Path.Combine(sb.WorkspaceDir, ".ramca");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "handoff.md");
        await File.WriteAllTextAsync(path, "Next: test collision handling.");
        async Task<JsonElement> Context(string? version = null)
        {
            var result = await sb.Host.Registry.InvokeAsync("project_context",
                new JsonObject { ["includeHandoff"] = true, ["ifVersion"] = version });
            Assert.True(result.Success, result.ErrorMessage);
            return JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        }
        var first = await Context();
        Assert.Contains("test collision handling", first.GetProperty("handoff").ToString());
        var version = first.GetProperty("contextVersion").GetString();
        var second = await Context(version);
        Assert.True(second.GetProperty("unchanged").GetBoolean());
        Assert.False(second.TryGetProperty("tree", out _));
        await File.WriteAllTextAsync(path, "Next: verify the build.");
        var third = await Context(version);
        Assert.False(third.GetProperty("unchanged").GetBoolean());
        Assert.Contains("verify the build", third.GetProperty("handoff").ToString());
        Assert.NotEqual(version, third.GetProperty("contextVersion").GetString());
    }

    [Fact]
    public async Task CanonicalUnityLedgerTakesPrecedenceAndIsVersioned()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        foreach (var (relative, content) in new[] {
            ("Docs/TODO.md", "Next: verify Unity build."),
            (".ramca/handoff.md", "stale duplicate"),
            ("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0.0f1") })
        {
            var path = Path.Combine(sb.WorkspaceDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }
        var result = await sb.Host.Registry.InvokeAsync("project_context",
            new JsonObject { ["includeHandoff"] = true });
        Assert.True(result.Success, result.ErrorMessage);
        var data = JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
        Assert.Contains("verify Unity build", data.GetProperty("handoff").ToString());
        Assert.DoesNotContain("stale duplicate", data.GetProperty("handoff").ToString());
        Assert.Contains("Temp/", data.GetProperty("disposableDirectories").ToString());
        Assert.False(data.TryGetProperty("supervisorNote", out _));
        var next = await sb.Host.Registry.InvokeAsync("project_context",
            new JsonObject { ["includeHandoff"] = true, ["ifVersion"] = data.GetProperty("contextVersion").GetString() });
        Assert.True(JsonSerializer.SerializeToElement(next.Data, AppConfig.JsonOptions).GetProperty("unchanged").GetBoolean());
    }

}
