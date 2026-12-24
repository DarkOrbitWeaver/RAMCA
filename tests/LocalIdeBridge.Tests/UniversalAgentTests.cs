using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Protocols;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class UniversalAgentTests
{
    private static HttpClient Client(string url, string? key = null)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(45)
        };
        if (key is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonNode Body)> Call(HttpClient client, string tool, object args)
    {
        using var response = await client.PostAsync("api/v1/tools/" + tool + "/invoke", TestSandbox.JsonBody(args));
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    [Fact]
    public void QuickTunnelEndpointParserDoesNotAcceptDocumentationOrSpoofedHosts()
    {
        Assert.Equal("https://my-test-agent.trycloudflare.com", UniversalQuickTunnel.ParseEndpoint(
            "| https://my-test-agent.trycloudflare.com |"));
        foreach (string line in new[]
        {
            "https://developers.cloudflare.com/tunnel/",
            "https://agent.trycloudflare.com.evil.example",
            "https://agent.trycloudflare.com@evil.example",
            "https://agent.trycloudflare.com:9999",
            "http://agent.trycloudflare.com"
        })
            Assert.Null(UniversalQuickTunnel.ParseEndpoint(line));
    }

    [Fact]
    public void TemporaryKeysAreIndependentRevocableAndRedacted()
    {
        var (one, key1) = UniversalAgentAccess.Create(Path.GetTempPath(), TimeSpan.FromMinutes(5));
        var (two, key2) = UniversalAgentAccess.Create(Path.GetTempPath(), TimeSpan.FromMinutes(5));
        Assert.NotEqual(key1, key2);
        Assert.True(one.Verify(key1));
        Assert.False(one.Verify(key2));
        one.Revoke();
        Assert.False(one.Verify(key1));
        Assert.True(two.Verify(key2));
        two.Revoke();
        var (expired, key3) = UniversalAgentAccess.Create(Path.GetTempPath(), TimeSpan.Zero);
        Assert.False(expired.Verify(key3));
        var text = ConnectionInstructions.BuildUniversalInstructions("https://example.trycloudflare.com", "fixture", key1, one.ExpiresUtc);
        Assert.Contains(key1, text);
        Assert.Contains("https://example.trycloudflare.com/api/v1/tools/project_context/invoke", text);
        Assert.Contains("No MCP", text);
        Assert.DoesNotContain("OpenAI private tunnel", text);
    }

    [Fact]
    public async Task UniversalHttpUsesOnlyTemporaryKeysAndPinsWorkspaceAcrossNestedCalls()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        sandbox.Host.Guard.RegisterLiveWorkspace(sandbox.OutsideDir, "other");
        File.WriteAllText(Path.Combine(sandbox.WorkspaceDir, "fixture.txt"), "workspace-A");
        string url = await sandbox.Host.Universal.StartLocalAsync(default);
        var (access, key) = sandbox.Host.Universal.Issue("disposable");
        var (second, otherKey) = sandbox.Host.Universal.Issue("other");
        using var owner = sandbox.CreateClient();
        using var unauthenticated = Client(url);
        using var permanent = Client(url, sandbox.Host.Credentials.GetSecretForExplicitCopy());
        using var agent = Client(url, key);
        using var other = Client(url, otherKey);
        Assert.Equal(HttpStatusCode.OK, (await unauthenticated.GetAsync("health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthenticated.GetAsync("api/v1/tools")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await permanent.GetAsync("api/v1/tools")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await sandbox.CreateClient(overrideKey: key).GetAsync("api/v1/tools")).StatusCode);
        var info = JsonNode.Parse(await agent.GetStringAsync("api/v1/info"))!;
        Assert.Equal(access.Id, info["sessionId"]!.GetValue<string>());
        Assert.Equal(sandbox.WorkspaceDir, info["workspace"]!.GetValue<string>());
        var catalog = await agent.GetStringAsync("api/v1/tools");
        Assert.Contains("\"project_context\"", catalog);
        Assert.DoesNotContain("\"workspace_request_add\"", catalog);
        Assert.DoesNotContain("\"session_switch\"", catalog);
        var openapi = await agent.GetStringAsync("openapi.json");
        Assert.Contains("/api/v1/tools/project_context/invoke", openapi);
        Assert.DoesNotContain("/api/v1/tools/workspace_select/invoke", openapi);
        Assert.DoesNotContain("\"/mcp\"", openapi);
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsync("mcp", TestSandbox.JsonBody(new { }))).StatusCode);

        // The supervisor can change the viewed workspace without reassigning either key.
        sandbox.Host.Guard.SelectWorkspace("other");
        var read = await Call(agent, "read_file", new { path = "fixture.txt" });
        Assert.True(read.Body["success"]!.GetValue<bool>(), read.Body.ToJsonString());
        Assert.Contains("workspace-A", read.Body.ToJsonString());
        var readOther = await Call(other, "read_file", new { path = "private.txt" });
        Assert.True(readOther.Body["success"]!.GetValue<bool>(), readOther.Body.ToJsonString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(agent, "read_file", new { path = "private.txt", workspace = "other" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(agent, "workspace_select", new { workspace = "other" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(agent, "execute_once", new
        {
            operationId = "blocked-session-switch", tool = "session_switch", arguments = new { action = "new" }
        })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(agent, "execute_once", new
        {
            operationId = "blocked-workspace-request", tool = "workspace_request_add", arguments = new { path = sandbox.OutsideDir }
        })).Status);

        var project = await Call(agent, "project_context", new { });
        Assert.True(project.Body["success"]!.GetValue<bool>(), project.Body.ToJsonString());
        var started = await Call(agent, "job_start", new { tool = "read_file", arguments = new { path = "fixture.txt" } });
        Assert.True(started.Body["success"]!.GetValue<bool>(), started.Body.ToJsonString());
        string jobId = started.Body["data"]!["jobId"]!.GetValue<string>();
        var job = await Call(agent, "job_events", new { jobId, waitMs = 25000, waitForTerminal = true, includeResult = true });
        Assert.True(job.Body["success"]!.GetValue<bool>(), job.Body.ToJsonString());
        Assert.Contains("workspace-A", job.Body.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, (await Call(other, "job_status", new { jobId })).Status);

        var nested = await Call(agent, "job_start", new
        {
            tool = "execute_once", arguments = new { operationId = "nested-blocked", tool = "workspace_request_add", arguments = new { path = sandbox.OutsideDir } }
        });
        Assert.True(nested.Body["success"]!.GetValue<bool>(), nested.Body.ToJsonString());
        var nestedId = nested.Body["data"]!["jobId"]!.GetValue<string>();
        var rejected = await Call(agent, "job_events", new { jobId = nestedId, waitMs = 25000, waitForTerminal = true, includeResult = true });
        Assert.Contains("authorization_required", rejected.Body.ToJsonString());
        Assert.Null(sandbox.Host.WorkspaceApprovals.Pending);

        var workflow = await Call(agent, "workflow_run", new
        {
            steps = new[] { new { id = "read", tool = "read_file", arguments = new { path = "fixture.txt", workspace = "other" } } }
        });
        Assert.False(workflow.Body["success"]!.GetValue<bool>());
        Assert.Contains("workspace_conflict", workflow.Body.ToJsonString());
        Assert.DoesNotContain("SENSITIVE_OUTSIDE_DATA", workflow.Body.ToJsonString());

        // Replay-safe mutations are still usable and never escape the pinned workspace.
        var mutation = new { operationId = "write-fixture-once", tool = "create_file", arguments = new { path = "new.txt", content = "written" } };
        Assert.True((await Call(agent, "execute_once", mutation)).Body["success"]!.GetValue<bool>());
        Assert.True((await Call(agent, "execute_once", mutation)).Body["success"]!.GetValue<bool>());
        Assert.Equal("written", File.ReadAllText(Path.Combine(sandbox.WorkspaceDir, "new.txt")));
        Assert.False(File.Exists(Path.Combine(sandbox.OutsideDir, "new.txt")));
        Assert.Equal(HttpStatusCode.NotFound, (await Call(other, "operation_status", new { operationId = "write-fixture-once" })).Status);

        access.Revoke();
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("api/v1/tools")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("api/v1/tools")).StatusCode);
        await sandbox.Host.Universal.StopSharingAsync();
        Assert.False(second.IsActive);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("api/v1/tools")).StatusCode);
        Assert.False(File.Exists(Path.Combine(sandbox.Paths.DataDir, "connection-instructions.md")));
    }

    [Fact]
    public async Task OwnerCanInspectAndRevokeIndividualKeysAndPersistPublicLockdown()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        var gateway = sandbox.Host.Universal;
        var url = await gateway.StartLocalAsync(default);
        var (first, key1) = gateway.Issue("disposable");
        var (second, key2) = gateway.Issue("disposable", collaborative:true);
        using var owner = sandbox.CreateClient();
        using var one = Client(url,key1);
        using var two = Client(url,key2);
        Assert.Equal(HttpStatusCode.OK,(await one.GetAsync("api/v1/info")).StatusCode);
        var keys = gateway.ListActiveInvitations();
        Assert.Equal(2,keys.Length);
        Assert.NotNull(keys.Single(x=>x.Id==first.Id).LastRequestUtc);
        var metadata = System.Text.Json.JsonSerializer.Serialize(keys);
        Assert.DoesNotContain(key1,metadata);
        Assert.DoesNotContain(key2,metadata);
        Assert.True(gateway.RevokeInvitation(first.Id));
        Assert.False(gateway.RevokeInvitation(first.Id));
        Assert.True(first.Cancellation.IsCancellationRequested);
        Assert.Equal(HttpStatusCode.Unauthorized,(await one.GetAsync("api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await two.GetAsync("api/v1/info")).StatusCode);

        await gateway.SetPublicEnabledAsync(false);
        Assert.False(gateway.PublicEnabled);
        Assert.Empty(gateway.ListActiveInvitations());
        Assert.True(second.Cancellation.IsCancellationRequested);
        Assert.False(AppConfig.Load(sandbox.Paths).Integrations.PublicInvitationsEnabled);
        Assert.Throws<InvalidOperationException>(()=>gateway.Issue("disposable"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>gateway.ShareAsync("disposable"));
        Assert.Equal(HttpStatusCode.OK,(await owner.GetAsync("api/v1/tools")).StatusCode);
        // Even if a local listener is started, revoked keys must not authenticate.
        var lockedUrl = await gateway.StartLocalAsync(default);
        using var locked = Client(lockedUrl,key2);
        Assert.Equal(HttpStatusCode.Unauthorized,(await locked.GetAsync("api/v1/info")).StatusCode);
        await gateway.SetPublicEnabledAsync(true);
        Assert.True(AppConfig.Load(sandbox.Paths).Integrations.PublicInvitationsEnabled);
        Assert.Equal(HttpStatusCode.Unauthorized,(await locked.GetAsync("api/v1/info")).StatusCode);
        var (_,freshKey)=gateway.Issue("disposable");
        using var fresh=Client(lockedUrl,freshKey);
        Assert.Equal(HttpStatusCode.OK,(await fresh.GetAsync("api/v1/info")).StatusCode);
    }

    private sealed class QuickTunnelFactAttribute : FactAttribute
    {
        public QuickTunnelFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("RAMCA_QA_QUICK_TUNNEL") != "1")
                Skip = "Opt in to real external Quick Tunnel against disposable test data only.";
        }
    }

    [QuickTunnelFact]
    public async Task RealQuickTunnelPublishesAnAuthenticatedDisposableWorkspace()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        File.WriteAllText(Path.Combine(sandbox.WorkspaceDir, "qa.txt"), "ramca-quick-tunnel-test");
        // Cloudflare can take up to about 15 minutes to publish a new Quick Tunnel hostname.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var share = await sandbox.Host.Universal.ShareAsync("disposable", timeout.Token, collaborative:true);
        // The secret is generated by this isolated test and never printed or persisted.
        var lines = share.Instructions.Split('\n');
        string url = lines.Single(l => l.StartsWith("Base URL: "))[10..].Trim();
        string key = lines.Single(l => l.StartsWith("Temporary access key")).Split(": ", 2)[1].Trim();
        using var client = Client(url, key);
        var joined = await Call(client, "agent_join", new { username = "TUNNELQA" });
        Assert.True(joined.Body["success"]!.GetValue<bool>());
        var read = await Call(client, "read_file", new { path = "qa.txt" });
        Assert.True(read.Body["success"]!.GetValue<bool>(), "External HTTP read was rejected.");
        Assert.Contains("ramca-quick-tunnel-test", read.Body.ToJsonString());
        using var unauthorized = Client(url);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync("api/v1/tools")).StatusCode);
        share.Access.Revoke();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/tools")).StatusCode);
        await sandbox.Host.Universal.StopSharingAsync();
    }

    [Fact]
    public async Task RecoveryEvidenceIsPrivateToNamedAgentAcrossConcurrentConnections()
    {
        await using var sb = await TestSandbox.CreateAsync();
        Directory.CreateDirectory(Path.Combine(sb.WorkspaceDir, "Docs"));
        File.WriteAllText(Path.Combine(sb.WorkspaceDir, "Docs", "TODO.md"), "Shared durable task ledger");
        var url = await sb.Host.Universal.StartLocalAsync(default);
        var (_, ak) = sb.Host.Universal.Issue("disposable", collaborative: true);
        var (_, bk) = sb.Host.Universal.Issue("disposable", collaborative: true);
        using var a = Client(url, ak);
        using var b = Client(url, bk);
        var (_, aj) = await Call(a, "agent_join", new { username = "LEAD" });
        var (_, bj) = await Call(b, "agent_join", new { username = "WORKER" });
        Assert.True(aj["success"]!.GetValue<bool>(), aj.ToJsonString());
        Assert.True(bj["success"]!.GetValue<bool>(), bj.ToJsonString());
        var aid = aj["data"]!["agent"]!["id"]!.GetValue<string>();
        var bid = bj["data"]!["agent"]!["id"]!.GetValue<string>();
        sb.Host.Database.RecordToolCall("dotnet_test", "test", sb.WorkspaceDir, true, 1, "LEAD_PRIVATE_TEST", sessionId: aid);
        sb.Host.Database.RecordToolCall("dotnet_test", "test", sb.WorkspaceDir, false, 1, "WORKER_PRIVATE_TEST", "test_failed", bid);
        var responses = await Task.WhenAll(
            Call(a, "project_context", new { resumeOnly = true }),
            Call(b, "project_context", new { resumeOnly = true }));
        var lead = responses[0].Body;
        var worker = responses[1].Body;
        Assert.True(lead["success"]!.GetValue<bool>(), lead.ToJsonString());
        Assert.True(worker["success"]!.GetValue<bool>(), worker.ToJsonString());
        Assert.Contains("LEAD_PRIVATE_TEST", lead.ToJsonString());
        Assert.DoesNotContain("WORKER_PRIVATE_TEST", lead.ToJsonString());
        Assert.Contains("WORKER_PRIVATE_TEST", worker.ToJsonString());
        Assert.DoesNotContain("LEAD_PRIVATE_TEST", worker.ToJsonString());
        Assert.Contains("Shared durable task ledger", lead.ToJsonString());
        Assert.Contains("Shared durable task ledger", worker.ToJsonString());
    }

    [Fact]
    public async Task TeamEnrollmentIsIsolatedRetryableResumableAndRevocable()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var gateway = sb.Host.Universal;
        var url = await gateway.StartLocalAsync(default);
        var (team, inviteKey) = gateway.Issue("disposable", collaborative:true, teamSeats:2);
        using var invite = Client(url, inviteKey);
        static string Nonce() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        static JsonNode Data(JsonNode body)
        {
            Assert.True(body["success"]!.GetValue<bool>(), body["errorCode"]?.ToString());
            return body["data"]!;
        }
        var catalog = JsonNode.Parse(await invite.GetStringAsync("api/v1/tools?profile=full"))!;
        Assert.Single(catalog["tools"]!.AsArray());
        Assert.Equal("agent_join", catalog["tools"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(invite, "project_context", new {})).Status);
        string na=Nonce(), nb=Nonce();
        var claims=await Task.WhenAll(Call(invite,"agent_join",new {username="LEAD",enrollmentNonce=na}),
            Call(invite,"agent_join",new {username="LEAD",enrollmentNonce=nb}));
        var a=Data(claims[0].Body); var b=Data(claims[1].Body);
        string ak=a["accessKey"]!.GetValue<string>(), bk=b["accessKey"]!.GetValue<string>();
        string aid=a["agent"]!["id"]!.GetValue<string>(), bid=b["agent"]!["id"]!.GetValue<string>();
        Assert.NotEqual(ak,bk); Assert.NotEqual(aid,bid);
        Assert.NotEqual(a["agent"]!["name"]!.GetValue<string>(),b["agent"]!["name"]!.GetValue<string>());
        Assert.Equal(2,team.EnrolledCount);
        using var ac=Client(url,ak); using var bc=Client(url,bk);
        Assert.Equal(aid,JsonNode.Parse(await ac.GetStringAsync("api/v1/info"))!["agentId"]!.GetValue<string>());
        Assert.Equal(bid,JsonNode.Parse(await bc.GetStringAsync("api/v1/info"))!["agentId"]!.GetValue<string>());
        var replay=Data((await Call(invite,"agent_join",new {username="LEAD",enrollmentNonce=na})).Body);
        Assert.Equal(ak,replay["accessKey"]!.GetValue<string>());
        Assert.Equal(aid,replay["agent"]!["id"]!.GetValue<string>());
        Assert.False((await Call(invite,"agent_join",new {username="IMPOSTOR",enrollmentNonce=na})).Body["success"]!.GetValue<bool>());
        Assert.False((await Call(invite,"agent_join",new {username="LEAD",enrollmentNonce=Nonce(),agentId=aid,resumeCredential="invalid"})).Body["success"]!.GetValue<bool>());
        Assert.Equal("team_full",(await Call(invite,"agent_join",new {username="THIRD",enrollmentNonce=Nonce()})).Body["errorCode"]!.GetValue<string>());
        var resumed=Data((await Call(invite,"agent_join",new {username="LEAD",enrollmentNonce=Nonce(),agentId=aid,
            resumeCredential=a["resumeCredential"]!.GetValue<string>()})).Body);
        Assert.Equal(aid,resumed["agent"]!["id"]!.GetValue<string>());
        var newKey=resumed["accessKey"]!.GetValue<string>();
        Assert.NotEqual(ak,newKey);
        Assert.Equal(HttpStatusCode.Unauthorized,(await ac.GetAsync("api/v1/info")).StatusCode);
        using var resumedClient=Client(url,newKey);
        Assert.Equal(HttpStatusCode.OK,(await resumedClient.GetAsync("api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await bc.GetAsync("api/v1/info")).StatusCode);
        team.Revoke();
        Assert.Equal(HttpStatusCode.Unauthorized,(await resumedClient.GetAsync("api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await bc.GetAsync("api/v1/info")).StatusCode);
    }

    [Fact]
    public async Task TeamResumeRotatesInsteadOfConsumingAnExtraGlobalSlot()
    {
        await using var sb=await TestSandbox.CreateAsync();
        var gateway=sb.Host.Universal;
        var url=await gateway.StartLocalAsync(default);
        var (_,key)=gateway.Issue("disposable",collaborative:true,teamSeats:15);
        using var invite=Client(url,key);
        static string Nonce()=>Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var first=(await Call(invite,"agent_join",new {username="AGENT",enrollmentNonce=Nonce()})).Body;
        Assert.True(first["success"]!.GetValue<bool>());
        var data=first["data"]!;
        using var old=Client(url,data["accessKey"]!.GetValue<string>());
        for(int i=0;i<14;i++) gateway.Issue("disposable");
        Assert.Equal(16,gateway.ActiveSessionCount);
        var resumed=(await Call(invite,"agent_join",new{username="AGENT",enrollmentNonce=Nonce(),
            agentId=data["agent"]!["id"]!.GetValue<string>(),resumeCredential=data["resumeCredential"]!.GetValue<string>()})).Body;
        Assert.True(resumed["success"]!.GetValue<bool>(),resumed["errorCode"]?.ToString());
        Assert.Equal(16,gateway.ActiveSessionCount);
        Assert.Equal(HttpStatusCode.Unauthorized,(await old.GetAsync("api/v1/info")).StatusCode);
        using var current=Client(url,resumed["data"]!["accessKey"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK,(await current.GetAsync("api/v1/info")).StatusCode);
    }

    [Fact]
    public void CollaborativeInvitationsRequireBoardDiscoveryAndEvidenceBasedDisagreement()
    {
        var url="https://fixture.trycloudflare.com";
        var team=ConnectionInstructions.BuildUniversalInstructions(url,"fixture","fixture-key",DateTimeOffset.UtcNow,collaborative:true,teamSeats:4);
        var personal=ConnectionInstructions.BuildUniversalInstructions(url,"fixture","fixture-key",DateTimeOffset.UtcNow,collaborative:true);
        foreach(var prompt in new[]{team,personal})
        {
            Assert.Contains("BEFORE project_context or engineering work, call board_sync with includeSnapshot=true",prompt);
            Assert.Contains("Introduce yourself using board_post",prompt);
            Assert.Contains("Director is a coordination role, not proof of superior judgment",prompt);
            Assert.Contains("Never bypass enforced restrictions",prompt);
            Assert.Contains("request owner review",prompt);
            Assert.Contains("short paragraphs/bullets",prompt);
        }
        var solo=ConnectionInstructions.BuildUniversalInstructions(url,"fixture","fixture-key",DateTimeOffset.UtcNow);
        Assert.DoesNotContain("Director is a coordination role",solo);
    }

    [Fact]
    public async Task PortableClientScriptIsServedForBootstrapOnBothListeners()
    {
        await using var sandbox = await TestSandbox.CreateAsync();
        string url = await sandbox.Host.Universal.StartLocalAsync(default);
        var (_, key) = sandbox.Host.Universal.Issue("disposable");
        using var agent = Client(url, key);
        using var script = await agent.GetAsync("api/v1/client/ramca.py");
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Equal("text/x-python", script.Content.Headers.ContentType?.MediaType);
        var text = await script.Content.ReadAsStringAsync();
        Assert.StartsWith("#!/usr/bin/env python3", text);
        Assert.Contains("def main", text);
        Assert.True(script.Headers.TryGetValues("X-RAMCA-Client-Sha256", out var sha));
        Assert.Equal(64, sha!.Single().Length);
        // Anonymous and permanent keys are rejected, like every other gateway route.
        using var anon = Client(url);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("api/v1/client/ramca.py")).StatusCode);
        using var permanent = Client(url, sandbox.Host.Credentials.GetSecretForExplicitCopy());
        Assert.Equal(HttpStatusCode.Unauthorized, (await permanent.GetAsync("api/v1/client/ramca.py")).StatusCode);
        // The host's own listener serves it too (Shift+I local agents).
        using var owner = sandbox.CreateClient();
        using var local = await owner.GetAsync("api/v1/client/ramca.py");
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        Assert.StartsWith("#!/usr/bin/env python3", await local.Content.ReadAsStringAsync());
    }

    [Fact]
    public void InvitationsPointShellAgentsAtThePortableClient()
    {
        var text = ConnectionInstructions.BuildUniversalInstructions(
            "https://example.trycloudflare.com", "fixture", "fixture-key", DateTimeOffset.UtcNow);
        Assert.Contains("/api/v1/client/ramca.py", text);
        Assert.Contains("raw.githubusercontent.com/DarkOrbitWeaver/RAMCA/main/scripts/ramca.py", text);
        Assert.Contains("ramca.py configure", text);
        Assert.Contains("auto-configures the CLI token", text);
        Assert.Contains("Do NOT re-download", text);
        Assert.Contains("Shell out to this client", text);
        Assert.Contains("Exit codes: 0 ok, 2 usage, 3 auth, 4 tool error, 5 network, 6 timeout", text);
        Assert.Contains("Base64 never enters your context", text);
    }
}
