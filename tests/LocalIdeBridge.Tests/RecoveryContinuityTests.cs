using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Tools;
using Xunit;
using Xunit.Abstractions;

namespace LocalIdeBridge.Tests;

public sealed class RecoveryContinuityTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ResumeOnlyUsesLedgerAndScopedEvidenceWithoutFullDiscovery()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var root = sb.WorkspaceDir;
        var other = Path.Combine(sb.BaseDir, "Other");
        Directory.CreateDirectory(other);
        Directory.CreateDirectory(Path.Combine(root, "Docs"));
        File.WriteAllText(Path.Combine(root, "Docs", "TODO.md"), "Next: verify game combat.");
        var created = await sb.Host.Registry.InvokeAsync("create_file",
            new JsonObject { ["path"] = "changed.txt", ["content"] = "verified edit" });
        Assert.True(created.Success, created.ErrorMessage);
        var session = sb.Host.Database.ActiveSessionId;
        sb.Host.Database.RecordToolCall("dotnet_test", "test", root, true, 10, "GAME_TEST_OK", sessionId: session);
        sb.Host.Database.RecordToolCall("dotnet_test", "test", other, false, 10, "OTHER_PROJECT_SECRET", "failure", session);
        sb.Host.Database.TryReserveOperation("resume_test", session, root, "create_file", "hash");
        var r = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject { ["resumeOnly"] = true });
        Assert.True(r.Success, r.ErrorMessage);
        var data = JsonSerializer.SerializeToNode(r.Data, AppConfig.JsonOptions)!;
        Assert.Contains("verify game combat", data["handoff"]!.ToJsonString());
        Assert.Contains("changed.txt", data["recovery"]!["edits"]!.ToJsonString());
        Assert.Contains("GAME_TEST_OK", data["recovery"]!["engineeringCalls"]!.ToJsonString());
        Assert.Contains("resume_test", data["recovery"]!["uncertainOperations"]!.ToJsonString());
        Assert.DoesNotContain("OTHER_PROJECT_SECRET", data.ToJsonString());
        Assert.Null(data["tree"]);
        Assert.Null(data["projects"]);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(r.Data, AppConfig.JsonOptions).Length <= 24000);
        var unchanged = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject {
            ["resumeOnly"] = true, ["ifVersion"] = data["contextVersion"]!.GetValue<string>() });
        Assert.True(unchanged.Success, unchanged.ErrorMessage);
        Assert.True(JsonSerializer.SerializeToNode(unchanged.Data, AppConfig.JsonOptions)!["unchanged"]!.GetValue<bool>());
        var ordinary = await sb.Host.Registry.InvokeAsync("project_context", new JsonObject());
        Assert.Null(JsonSerializer.SerializeToNode(ordinary.Data, AppConfig.JsonOptions)!["recovery"]);
    }

    [Fact]
    public async Task ArtifactPreservationSurvivesSourceLossAndRejectsTamperingAndOverwrite()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var root = sb.WorkspaceDir;
        Directory.CreateDirectory(Path.Combine(root, "Temp"));
        var bytes = new byte[] { 0, 255, 3, 0, 99, 128 };
        var original = Path.Combine(root, "Temp", "package.bin");
        File.WriteAllBytes(original, bytes);
        async Task<ToolResult> Call(string action, string source, string destination) =>
            await sb.Host.Registry.InvokeAsync("artifact_recovery", new JsonObject {
                ["action"] = action, ["sourcePath"] = source, ["destinationPath"] = destination });
        var refused = await Call("preserve", "Temp/package.bin", "Library/package.bin");
        Assert.Equal("disposable_destination", refused.ErrorCode);
        var saved = await Call("preserve", "Temp/package.bin", ".ramca/recovery/package.bin");
        Assert.True(saved.Success, saved.ErrorMessage);
        var data = JsonSerializer.SerializeToNode(saved.Data, AppConfig.JsonOptions)!;
        var manifest = data["manifestPath"]!.GetValue<string>();
        var artifact = Path.Combine(root, ".ramca", "recovery", "package.bin");
        Assert.Equal(bytes, File.ReadAllBytes(artifact));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Equal("already_exists", (await Call("preserve", "Temp/package.bin", ".ramca/recovery/package.bin")).ErrorCode);
        File.Delete(original);
        var restored = await Call("restore", manifest, "Temp/package.bin");
        Assert.True(restored.Success, restored.ErrorMessage);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Equal("already_exists", (await Call("restore", manifest, "Temp/package.bin")).ErrorCode);
        File.WriteAllBytes(artifact, [1, 2, 3]);
        Assert.Equal("artifact_checksum_mismatch", (await Call("restore", manifest, "Temp/other.bin")).ErrorCode);
        Assert.False(File.Exists(Path.Combine(root, "Temp", "other.bin")));
        var outside = await Call("preserve", "Temp/package.bin", "../outside.bin");
        Assert.False(outside.Success);
        Assert.Equal(3, sb.Host.Database.ListRecentEdits(limit: 10).Count(e => e.Operation.StartsWith("artifact_")));
    }

    [Fact]
    public async Task DiscoverySkipsIrrelevantAssetsBeforePathChecksWithoutChangingResults()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var root = sb.WorkspaceDir;
        var markers = new[] { "ProjectSettings/ProjectVersion.txt", "Packages/manifest.json",
            "Assets/Scenes/World.unity", "Assets/Game.asmdef", "Assets/AGENTS.md", ".ramca/recipes/build.json",
            "Library/hidden.csproj", "Temp/hidden.unity", "Game.csproj" };
        foreach (var rel in markers)
        {
            var file = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, rel.EndsWith(".csproj") ? "<Project />" : "{}");
        }
        // Synthetic Unity asset tree, not an actual game checkout.
        for (int folder = 0; folder < 20; folder++)
        {
            var dir = Path.Combine(root, "Assets", "Art" + folder);
            Directory.CreateDirectory(dir);
            for (int file = 0; file < 100; file++) File.WriteAllText(Path.Combine(dir, $"asset{file}.png.meta"), "");
        }
        bool Match(string file) => markers.Any(m => file.Replace('\\', '/').EndsWith("/" + m, StringComparison.Ordinal));
        string[] Measure(bool prefilter, out double ms)
        {
            var watch = Stopwatch.StartNew();
            var result = (prefilter
                ? WorkspaceTools.EnumerateWorkspaceFiles(root, sb.Host.Guard, false, default, Match)
                : WorkspaceTools.EnumerateWorkspaceFiles(root, sb.Host.Guard, false, default).Where(Match)).ToArray();
            ms = watch.Elapsed.TotalMilliseconds;
            return result;
        }
        Measure(false, out _);
        Measure(true, out _);
        var oldTimes = new List<double>();
        var newTimes = new List<double>();
        for (int i = 0; i < 3; i++)
        {
            var previous = Measure(false, out var oldMs);
            var next = Measure(true, out var newMs);
            Assert.Equal(previous, next);
            oldTimes.Add(oldMs); newTimes.Add(newMs);
        }
        output.WriteLine($"Unity-like fixture: 2000 irrelevant assets; traversal medians old={oldTimes.Order().ElementAt(1):F2} ms, filtered={newTimes.Order().ElementAt(1):F2} ms.");
        var discovery = await sb.Host.Registry.InvokeAsync("project_discover", new JsonObject());
        Assert.True(discovery.Success, discovery.ErrorMessage);
        var json = JsonSerializer.Serialize(discovery.Data, AppConfig.JsonOptions);
        Assert.Contains("World.unity", json);
        Assert.Contains("Game.asmdef", json);
        Assert.Contains("ProjectVersion.txt", json);
        Assert.DoesNotContain("hidden", json);
    }
}
