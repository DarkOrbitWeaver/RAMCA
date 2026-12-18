using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class GitScopedCommitRegressionTests
{
    [Fact]
    public async Task ScopedGitCommitPreservesUnrelatedStagedOwnerChanges()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var init = await sb.Host.Registry.InvokeAsync("git_branch",
            new JsonObject { ["action"] = "init" });
        Assert.True(init.Success, init.ErrorMessage);
        var owner = Path.Combine(sb.WorkspaceDir, "owner.txt");
        var agent = Path.Combine(sb.WorkspaceDir, "agent.txt");
        await File.WriteAllTextAsync(owner, "owner-old\n");
        await File.WriteAllTextAsync(agent, "agent-old\n");

        var stage = await sb.Host.Registry.InvokeAsync("git_stage",
            new JsonObject { ["all"] = true });
        Assert.True(stage.Success, stage.ErrorMessage);
        var initialCommit = await sb.Host.Registry.InvokeAsync("git_commit", new JsonObject
        {
            ["message"] = "baseline", ["allowPreviouslyStaged"] = true,
            ["authorName"] = "Fixture", ["authorEmail"] = "fixture@local.invalid"
        });
        Assert.True(initialCommit.Success, initialCommit.ErrorMessage);

        await File.WriteAllTextAsync(owner, "owner-new\n");
        await File.WriteAllTextAsync(agent, "agent-new\n");
        stage = await sb.Host.Registry.InvokeAsync("git_stage",
            new JsonObject { ["paths"] = new JsonArray("owner.txt") });
        Assert.True(stage.Success, stage.ErrorMessage);

        var refused = await sb.Host.Registry.InvokeAsync("git_commit",
            new JsonObject { ["message"] = "unscoped" });
        Assert.False(refused.Success);
        Assert.Equal("commit_scope_required", refused.ErrorCode);

        var scoped = await sb.Host.Registry.InvokeAsync("git_commit", new JsonObject
        {
            ["message"] = "agent-only",
            ["paths"] = new JsonArray("agent.txt"),
            ["authorName"] = "Fixture", ["authorEmail"] = "fixture@local.invalid"
        });
        Assert.True(scoped.Success, scoped.ErrorMessage);

        var status = await sb.Host.Registry.InvokeAsync("git_status",
            new JsonObject { ["recentCommits"] = 1 });
        Assert.True(status.Success, status.ErrorMessage);
        var parsed = JsonSerializer.SerializeToElement(status.Data, AppConfig.JsonOptions);
        Assert.Equal("main", parsed.GetProperty("branch").GetString());
        var files = parsed.GetProperty("files").EnumerateArray().ToArray();
        var stagedOwner = Assert.Single(files);
        Assert.Equal("owner.txt", stagedOwner.GetProperty("path").GetString());
        Assert.Equal("M", stagedOwner.GetProperty("indexStatus").GetString());
        Assert.True(stagedOwner.GetProperty("staged").GetBoolean());
    }
    [Fact]
    public async Task CommitRequiresIdentityAndPreservesConfiguredName()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var init = await sb.Host.Registry.InvokeAsync("git_branch",
            new JsonObject { ["action"] = "init" });
        Assert.True(init.Success, init.ErrorMessage);

        async Task Git(params string[] args)
        {
            var result = await sb.Host.Registry.InvokeAsync("run_command", new JsonObject
            {
                ["command"] = "git",
                ["arguments"] = JsonSerializer.SerializeToNode(args)
            });
            Assert.True(result.Success, result.ErrorMessage);
        }

        await Git("config", "--local", "user.name", "Configured Owner");
        await Git("config", "--local", "user.email", "");
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir, "note.txt"), "hello");

        var refused = await sb.Host.Registry.InvokeAsync("git_commit", new JsonObject
        {
            ["message"] = "missing email", ["stageAll"] = true
        });
        Assert.False(refused.Success);
        Assert.Equal("git_identity_required", refused.ErrorCode);

        var status = await sb.Host.Registry.InvokeAsync("git_status", new JsonObject());
        Assert.True(status.Success, status.ErrorMessage);
        var files = JsonSerializer.SerializeToElement(status.Data, AppConfig.JsonOptions)
            .GetProperty("files").EnumerateArray().ToArray();
        Assert.False(Assert.Single(files).GetProperty("staged").GetBoolean());

        var commit = await sb.Host.Registry.InvokeAsync("git_commit", new JsonObject
        {
            ["message"] = "explicit email", ["stageAll"] = true,
            ["authorName"] = "Fallback", ["authorEmail"] = "fixture@local.invalid"
        });
        Assert.True(commit.Success, commit.ErrorMessage);
        var log = await sb.Host.Registry.InvokeAsync("git_status", new JsonObject { ["recentCommits"] = 1 });
        Assert.True(log.Success, log.ErrorMessage);
        var latest = JsonSerializer.SerializeToElement(log.Data, AppConfig.JsonOptions)
            .GetProperty("recentCommits")[0];
        Assert.Equal("Configured Owner", latest.GetProperty("author").GetString());
    }
}
