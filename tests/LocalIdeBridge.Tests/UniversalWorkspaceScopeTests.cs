using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class UniversalWorkspaceScopeTests
{
    private static HttpClient Client(string url, string key) => new()
    {
        BaseAddress = new Uri(url.TrimEnd('/') + "/"),
        Timeout = TimeSpan.FromSeconds(45),
        DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", key) }
    };

    private static async Task<(HttpStatusCode Status, JsonNode Body)> Call(HttpClient client, string tool, object args, string? header = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/tools/" + tool + "/invoke")
        {
            Content = TestSandbox.JsonBody(args)
        };
        if (header is not null) request.Headers.Add("X-RAMCA-Workspace", header);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    [Fact]
    public async Task SelectedSoloScopeIsExplicitConcurrentAndCannotExpand()
    {
        await using var sb = await TestSandbox.CreateAsync();
        sb.Host.Guard.RegisterLiveWorkspace(sb.OutsideDir, "other");
        var excluded = Directory.CreateDirectory(Path.Combine(sb.BaseDir, "ExcludedProject")).FullName;
        sb.Host.Guard.RegisterLiveWorkspace(excluded, "excluded");
        File.WriteAllText(Path.Combine(sb.WorkspaceDir, "fixture.txt"), "A");
        File.WriteAllText(Path.Combine(sb.OutsideDir, "fixture.txt"), "B");
        File.WriteAllText(Path.Combine(excluded, "fixture.txt"), "PRIVATE_EXCLUDED");
        var gateway = sb.Host.Universal;
        var url = await gateway.StartLocalAsync(default);
        var (access, key) = gateway.Issue("disposable", authorizedWorkspaces: ["disposable", "other"]);
        var (_, singleKey) = gateway.Issue("disposable");
        Assert.Throws<ArgumentException>(() => gateway.Issue("disposable", collaborative: true,
            authorizedWorkspaces: ["disposable", "other"]));
        var late = Directory.CreateDirectory(Path.Combine(sb.BaseDir, "LateProject")).FullName;
        sb.Host.Guard.RegisterLiveWorkspace(late, "late");
        sb.Host.Guard.SelectWorkspace("excluded");
        using var client = Client(url, key);
        using var single = Client(url, singleKey);

        var info = JsonNode.Parse(await client.GetStringAsync("api/v1/info"))!;
        Assert.True(info["requiresExplicitWorkspace"]!.GetValue<bool>());
        Assert.Equal(2, info["authorizedWorkspaces"]!.AsArray().Count);
        var discovery = await Call(client, "workspace_list", new { });
        var aliases = discovery.Body["data"]!["workspaces"]!.AsArray().Select(v => v!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(new[] { "disposable", "other" }, aliases.Order().ToArray());
        var singleList = await Call(single, "workspace_list", new { });
        Assert.Single(singleList.Body["data"]!["workspaces"]!.AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await Call(client, "read_file", new { path = "fixture.txt" })).Status);
        foreach (var target in new[] { "excluded", "late" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Call(client, "read_file", new { workspace = target, path = "fixture.txt" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(single, "read_file", new { workspace = "other", path = "fixture.txt" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(client, "read_file", new { workspace = "disposable", path = "fixture.txt" }, "other")).Status);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Call(client, "read_file",
            new { workspace = i % 2 == 0 ? "disposable" : "other", path = "fixture.txt" })));
        for (int i = 0; i < results.Length; i++)
        {
            Assert.True(results[i].Body["success"]!.GetValue<bool>(), results[i].Body.ToJsonString());
            Assert.Equal(i % 2 == 0 ? "A" : "B", results[i].Body["data"]!["content"]!.GetValue<string>().Trim());
        }
        var header = await Call(client, "read_file", new { path = "fixture.txt" }, "other");
        Assert.Equal("B", header.Body["data"]!["content"]!.GetValue<string>().Trim());
        Assert.Equal(excluded, sb.Host.Guard.ActiveWorkspace);

        var nested = await Call(client, "workflow_run", new
        {
            workspace = "disposable",
            steps = new[] { new { id = "read", tool = "read_file", arguments = new { path = "fixture.txt", workspace = "other" } } }
        });
        Assert.False(nested.Body["success"]!.GetValue<bool>());
        Assert.Contains("workspace_conflict", nested.Body.ToJsonString());
        var started = await Call(client, "job_start", new { workspace = "other", tool = "read_file", arguments = new { path = "fixture.txt" } });
        var jobId = started.Body["data"]!["jobId"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NotFound, (await Call(client, "job_status", new { workspace = "disposable", jobId })).Status);
        var job = await Call(client, "job_events", new { workspace = "other", jobId, waitMs = 25000, waitForTerminal = true, includeResult = true });
        Assert.True(job.Body["success"]!.GetValue<bool>(), job.Body.ToJsonString());
        Assert.Contains("\"B\"", job.Body.ToJsonString());

        var mutation = new { workspace = "other", operationId = "scoped-write", tool = "create_file", arguments = new { path = "new.txt", content = "written" } };
        Assert.True((await Call(client, "execute_once", mutation)).Body["success"]!.GetValue<bool>());
        Assert.True((await Call(client, "execute_once", mutation)).Body["success"]!.GetValue<bool>());
        Assert.Equal("written", File.ReadAllText(Path.Combine(sb.OutsideDir, "new.txt")));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "new.txt")));
        Assert.Equal(HttpStatusCode.NotFound, (await Call(client, "operation_status", new { workspace = "disposable", operationId = "scoped-write" })).Status);
        access.Revoke();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/info")).StatusCode);
    }

    [Fact]
    public async Task PublicCatalogIsCompactAndDiscoveryIsAuthorizationFiltered()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var url = await sb.Host.Universal.StartLocalAsync(default);
        var (_, key) = sb.Host.Universal.Issue("disposable");
        using var client = Client(url, key);
        var compact = JsonNode.Parse(await client.GetStringAsync("api/v1/tools"))!;
        var names = compact["tools"]!.AsArray().Select(v => v!["name"]!.GetValue<string>()).ToArray();
        Assert.Contains("tool_discover", names);
        Assert.Contains("workspace_list", names);
        Assert.DoesNotContain(names, n => n.StartsWith("unity_", StringComparison.Ordinal));
        var full = await client.GetStringAsync("api/v1/tools?profile=full");
        Assert.Contains("unity_script", full);
        var discovered = await Call(client, "tool_discover", new { query = "unity_script" });
        Assert.True(discovered.Body["success"]!.GetValue<bool>());
        Assert.Contains("inputSchema", discovered.Body.ToJsonString());
        Assert.Contains("unity_script", discovered.Body.ToJsonString());
        var forbidden = await Call(client, "tool_discover", new { query = "workspace_request_add" });
        Assert.Equal(0, forbidden.Body["data"]!["total"]!.GetValue<int>());
    }
}
