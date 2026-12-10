using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using Xunit;

namespace LocalIdeBridge.Tests;

/// <summary>
/// Real loopback transport tests; no external tokens or valuable workspaces are used.
/// </summary>
public sealed class ModernMcpAndJobResilienceTests
{
    private static JsonObject Request(string method, JsonObject? parameters = null)
    {
        var args = parameters ?? new JsonObject();
        args["_meta"] = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject
            {
                ["name"] = "ramca-regression-test", ["version"] = "1.0"
            }
        };
        return new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = args
        };
    }

    private static HttpRequestMessage Post(JsonObject body, string? routeName = null, string? headerMethod = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "mcp")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        request.Headers.TryAddWithoutValidation("Mcp-Method", headerMethod ?? body["method"]!.GetValue<string>());
        if (routeName is not null) request.Headers.TryAddWithoutValidation("Mcp-Name", routeName);
        return request;
    }

    [Theory]
    [InlineData("auto", "png")]
    [InlineData("text", "png")]
    [InlineData("structured", "png")]
    [InlineData("auto", "webp")]
    public async Task NativeImagePreviewContainsPixelsOnlyInMcpImageBlock(string mode, string format)
    {
        await using var sb = await TestSandbox.CreateAsync(cfg => cfg.Integrations.McpResultMode = mode);
        using var client = sb.CreateClient();
        var fixture = format == "webp"
            ? "UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA"
            : "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jUukAAAAASUVORK5CYII=";
        var bytes = Convert.FromBase64String(fixture);
        var path = "preview." + format;
        var mime = "image/" + format;
        File.WriteAllBytes(Path.Combine(sb.WorkspaceDir, path), bytes);
        using var request = Post(Request("tools/call", new JsonObject
        {
            ["name"] = "artifact_read",
            ["arguments"] = new JsonObject { ["path"] = path, ["action"] = "image" }
        }), routeName: "artifact_read");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        Assert.False(result["isError"]!.GetValue<bool>());
        var content = result["content"]!.AsArray();
        var image = Assert.Single(content, c => c!["type"]!.GetValue<string>() == "image")!;
        Assert.Equal(mime, image["mimeType"]!.GetValue<string>());
        Assert.Equal(bytes, Convert.FromBase64String(image["data"]!.GetValue<string>()));
        Assert.DoesNotContain(fixture, Assert.Single(content, c => c!["type"]!.GetValue<string>() == "text")!.ToJsonString());
        if (mode != "text")
        {
            Assert.DoesNotContain(fixture, result["structuredContent"]!.ToJsonString());
            Assert.Equal(1, result["structuredContent"]!["data"]!["width"]!.GetValue<int>());
        }
        using var raw = new HttpRequestMessage(HttpMethod.Post, "api/v1/tools/artifact_read/invoke")
        {
            Content = TestSandbox.JsonBody(new { path, action = "image" })
        };
        raw.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mime));
        using var downloaded = await client.SendAsync(raw);
        Assert.Equal(mime, downloaded.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes, await downloaded.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task NativeImagePreviewRejectsOversizeHeadersAndNonImages()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jUukAAAAASUVORK5CYII=");
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), 50000);
        File.WriteAllBytes(Path.Combine(sb.WorkspaceDir, "large.png"), bytes);
        File.WriteAllBytes(Path.Combine(sb.WorkspaceDir, "fake.png"), new byte[64]);
        async Task<string?> Error(string path) => (await sb.Host.Registry.InvokeAsync("artifact_read",
            new JsonObject { ["path"] = path, ["action"] = "image" })).ErrorCode;
        Assert.Equal("image_dimensions", await Error("large.png"));
        Assert.Equal("unsupported_image", await Error("fake.png"));
        Assert.Equal("workspace_violation", await Error("../private.png"));
    }

    [Fact]
    public async Task ModernDiscoverWithoutInitialize_AdvertisesCapabilities()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        using var request = Post(Request("server/discover"));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parsed = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("complete", parsed["result"]!["resultType"]!.GetValue<string>());
        Assert.Equal("2026-07-28", parsed["result"]!["supportedVersions"]![0]!.GetValue<string>());
        Assert.Equal("LocalIdeBridge", parsed["result"]!["_meta"]!["io.modelcontextprotocol/serverInfo"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task ModernToolsListAndCallRequireMatchingRoutingHeaders()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        using (var list = Post(Request("tools/list")))
        using (var response = await client.SendAsync(list))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal("private", body["result"]!["cacheScope"]!.GetValue<string>());
            var tools = body["result"]!["tools"]!.AsArray();
            Assert.Contains(tools, t => t?["name"]?.GetValue<string>() == "execute_once");
            var command = Assert.Single(tools, t => t?["name"]?.GetValue<string>() == "run_command");
            Assert.True(command!["annotations"]!["destructiveHint"]!.GetValue<bool>());
        }

        using (var call = Post(Request("tools/call", new JsonObject
        {
            ["name"] = "workspace_status", ["arguments"] = new JsonObject()
        }), routeName: "workspace_status"))
        using (var response = await client.SendAsync(call))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal("complete", result["result"]!["resultType"]!.GetValue<string>());
            Assert.False(result["result"]!["isError"]!.GetValue<bool>());
        }

        using (var invalid = Post(Request("tools/call", new JsonObject
        {
            ["name"] = "workspace_status", ["arguments"] = new JsonObject()
        }), routeName: "different_tool"))
        using (var response = await client.SendAsync(invalid))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal(-32020, result["error"]!["code"]!.GetValue<int>());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentBoardDiscoveryIsOptIn(bool advertiseBoard)
    {
        await using var sb = await TestSandbox.CreateAsync(
            cfg => cfg.Integrations.AdvertiseAgentBoardTools = advertiseBoard);
        using var client = sb.CreateClient();
        using var request = Post(Request("tools/list"));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var tools = body["result"]!["tools"]!.AsArray();
        Assert.Equal(advertiseBoard, tools.Any(t =>
            t?["name"]?.GetValue<string>().StartsWith("board_", StringComparison.Ordinal) == true));
        Assert.NotNull(sb.Host.Registry.Find("board_join"));
        Assert.Contains(tools, t => t?["name"]?.GetValue<string>() == "read_context");
    }

    [Fact]
    public async Task CompactDiscoveryKeepsSpecialistsReachableWithoutAdvertisingTheirSchemas()
    {
        await using var sb = await TestSandbox.CreateAsync(
            cfg => cfg.Integrations.McpToolProfile = "compact");
        using var client = sb.CreateClient();
        using var request = Post(Request("tools/list"));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tools = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray();
        Assert.Equal(33, tools.Count);
        foreach (var name in new[] { "job_list", "tail_log", "unity_editor_status", "unity_script" })
            Assert.Contains(tools, t => t?["name"]?.GetValue<string>() == name);
        var import = Assert.Single(tools, t => t?["name"]?.GetValue<string>() == "artifact_import")!;
        Assert.Equal("files", import["_meta"]!["openai/fileParams"]![0]!.GetValue<string>());
        var fileSchema = import["inputSchema"]!["properties"]!["files"]!["items"]!;
        Assert.Equal(new[] { "download_url", "file_id" }, fileSchema["required"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal(4, fileSchema["properties"]!.AsObject().Count);
        Assert.True(import["annotations"]!["openWorldHint"]!.GetValue<bool>());
        foreach (var name in new[] { "run_command", "read_file", "read_log", "job_cancel", "create_file", "symbol_search", "git_commit", "artifact_upload", "artifact_read", "artifact_import" })
            Assert.Contains(tools, t => t?["name"]?.GetValue<string>() == name);
        Assert.DoesNotContain(tools, t => t?["name"]?.GetValue<string>() == "inspect_type");
        foreach (var name in new[] { "unity_console", "unity_scenes", "unity_play_mode", "unity_capture", "unity_test", "unity_build" })
        {
            Assert.DoesNotContain(tools, t => t?["name"]?.GetValue<string>() == name);
            Assert.NotNull(sb.Host.Registry.Find(name));
        }
        var unity = await sb.Host.Registry.InvokeAsync("tool_discover", new JsonObject { ["query"] = "unity_" });
        Assert.True(unity.Success, unity.ErrorMessage);
        Assert.Contains("unity_capture", JsonSerializer.Serialize(unity.Data));
        Assert.Contains("unity_build", JsonSerializer.Serialize(unity.Data));

        var schema = await sb.Host.Registry.InvokeAsync("tool_discover", new JsonObject { ["query"] = "inspect_type" });
        Assert.True(schema.Success, schema.ErrorMessage);
        Assert.Contains("inputSchema", JsonSerializer.Serialize(schema.Data));
        var read = await sb.Host.Registry.InvokeAsync("tool_read", new JsonObject { ["tool"] = "workspace_status" });
        Assert.True(read.Success, read.ErrorMessage);
        var refused = await sb.Host.Registry.InvokeAsync("tool_read", new JsonObject { ["tool"] = "delete_file" });
        Assert.Equal("read_only_required", refused.ErrorCode);
    }

    [Fact]
    public async Task DefaultCatalogIsCompactForModernAndFullForLegacy()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        using var modernRequest = Post(Request("tools/list"));
        using var modernResponse = await client.SendAsync(modernRequest);
        modernResponse.EnsureSuccessStatusCode();
        var modern = JsonNode.Parse(await modernResponse.Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray();

        using var init = await client.PostAsync("mcp", TestSandbox.JsonBody(new
        {
            jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { },
                clientInfo = new { name = "legacy-catalog-test", version = "1" } }
        }));
        init.EnsureSuccessStatusCode();
        using var legacyRequest = new HttpRequestMessage(HttpMethod.Post, "mcp")
        {
            Content = TestSandbox.JsonBody(new { jsonrpc = "2.0", id = 2, method = "tools/list" })
        };
        legacyRequest.Headers.Add("Mcp-Session-Id", init.Headers.GetValues("Mcp-Session-Id").Single());
        using var legacyResponse = await client.SendAsync(legacyRequest);
        legacyResponse.EnsureSuccessStatusCode();
        var legacy = JsonNode.Parse(await legacyResponse.Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray();

        Assert.Contains(modern, t => t?["name"]?.GetValue<string>() == "tool_discover");
        Assert.DoesNotContain(modern, t => t?["name"]?.GetValue<string>() == "inspect_type");
        Assert.Contains(legacy, t => t?["name"]?.GetValue<string>() == "inspect_type");
        Assert.True(modern.Count < legacy.Count);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("structured")]
    [InlineData("auto")]
    public async Task CompactResultModePreservesFullSourceExactlyOnce(string mode)
    {
        await using var sb = await TestSandbox.CreateAsync(cfg => cfg.Integrations.McpResultMode = mode);
        const string marker = "unique_source_payload_9382";
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir, "source.txt"), marker);
        using var client = sb.CreateClient();
        using var request = Post(Request("tools/call", new JsonObject
        {
            ["name"] = "read_file", ["arguments"] = new JsonObject { ["path"] = "source.txt" }
        }), routeName: "read_file");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(2, raw.Split(marker, StringSplitOptions.None).Length);
        var result = JsonNode.Parse(raw)!["result"]!;
        if (mode == "text")
        {
            Assert.Null(result["structuredContent"]);
            var data = JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;
            Assert.Equal(marker, data["data"]!["content"]!.GetValue<string>());
        }
        else
        {
            Assert.Equal(marker, result["structuredContent"]!["data"]!["content"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task LegacyMcpSharedOrSeparateConnectionsRequireExplicitWorkspaceWhenMultiple()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var other = Path.Combine(sb.BaseDir, "OtherProject");
        Directory.CreateDirectory(other);
        sb.Config.AddTrustedWorkspace(other, "other");
        using var client = sb.CreateClient();

        async Task<string> Connect()
        {
            using var response = await client.PostAsync("mcp", TestSandbox.JsonBody(new
            {
                jsonrpc = "2.0", id = 1, method = "initialize",
                @params = new { protocolVersion = "2025-06-18", capabilities = new { },
                    clientInfo = new { name = "scope-test", version = "1" } }
            }));
            response.EnsureSuccessStatusCode();
            return response.Headers.GetValues("Mcp-Session-Id").Single();
        }

        async Task<JsonNode> Call(string sid, string tool, object args)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "mcp")
            {
                Content = TestSandbox.JsonBody(new { jsonrpc = "2.0", id = 2, method = "tools/call",
                    @params = new { name = tool, arguments = args } })
            };
            request.Headers.Add("Mcp-Session-Id", sid);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        }

        var a = await Connect();
        var b = await Connect();
        Assert.False((await Call(b, "workspace_select", new { workspace = "other" }))["isError"]!.GetValue<bool>());
        Assert.Equal(sb.WorkspaceDir, sb.Host.Guard.ActiveWorkspace);
        Assert.True((await Call(a, "create_file", new { path = "unscoped.txt", content = "bad" }))["isError"]!.GetValue<bool>());
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "unscoped.txt")));
        Assert.False(File.Exists(Path.Combine(other, "unscoped.txt")));
        Assert.False((await Call(b, "workspace_select", new { workspace = "other" }))["isError"]!.GetValue<bool>());
        // Simulate two conversations reusing the very same connection.
        Assert.False((await Call(b, "create_file", new { workspace = "disposable", path = "a.txt", content = "A" }))["isError"]!.GetValue<bool>());
        Assert.False((await Call(b, "create_file", new { workspace = "other", path = "b.txt", content = "B" }))["isError"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Combine(sb.WorkspaceDir, "a.txt")));
        Assert.True(File.Exists(Path.Combine(other, "b.txt")));
        Assert.False(File.Exists(Path.Combine(other, "a.txt")));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "b.txt")));
        Directory.Delete(other, recursive: true);
        Assert.False((await Call(b, "workspace_select", new { workspace = "disposable" }))["isError"]!.GetValue<bool>());
        Assert.False((await Call(b, "read_file", new { workspace = "disposable", path = "a.txt" }))["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task HiddenWorkspaceRequestsRequireLocalApprovalAndCannotSpam()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var other = Path.Combine(sb.BaseDir, "ApprovalProject");
        Directory.CreateDirectory(other);
        var approvals = sb.Host.WorkspaceApprovals;
        Assert.DoesNotContain(sb.Host.Registry.All, t => t.Name == WorkspaceApprovals.ToolName);
        Assert.NotNull(sb.Host.Registry.Find(WorkspaceApprovals.ToolName));
        approvals.SetInteractive(true);
        Task<LocalIdeBridge.Tools.ToolResult> Call(string operationId) =>
            sb.Host.Registry.InvokeClientAsync("execute_once", new JsonObject
            {
                ["operationId"] = operationId, ["tool"] = WorkspaceApprovals.ToolName,
                ["arguments"] = new JsonObject { ["path"] = other, ["alias"] = "approval" }
            }, null, null);
        var first = Call("approval-denied");
        var request = Assert.IsType<WorkspaceApprovals.Request>(approvals.Pending);
        Assert.DoesNotContain(sb.Config.TrustedWorkspaces, w => w.Name == "approval");
        Assert.True(approvals.Decide(request.Id, false));
        Assert.Equal("workspace_approval_denied", (await first).ErrorCode);
        Assert.Equal("workspace_approval_denied", (await Call("approval-denied")).ErrorCode);
        Assert.Equal("workspace_approval_blocked", (await Call("approval-retry")).ErrorCode);
        Assert.Null(approvals.Pending);
        approvals.Rearm();
        var second = Call("approval-granted");
        var next = Assert.IsType<WorkspaceApprovals.Request>(approvals.Pending);
        Assert.False(approvals.Decide(request.Id, true));
        Assert.True(approvals.Decide(next.Id, true));
        Assert.True((await second).Success);
        Assert.Contains(AppConfig.Load(sb.Host.Paths).TrustedWorkspaces, w => w.Name == "approval" && w.Path == other);
        Assert.Equal(sb.WorkspaceDir, sb.Host.Guard.ActiveWorkspace);
    }

    [Fact]
    public async Task WorkspaceApprovalTimeoutFailsClosedAndPreventsLateApproval()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var other = Path.Combine(sb.BaseDir, "ExpiredProject");
        Directory.CreateDirectory(other);
        var approvals = new WorkspaceApprovals(sb.Host.Guard, TimeSpan.FromMilliseconds(50));
        approvals.SetInteractive(true);
        var pending = approvals.RequestAsync(other, "expired", CancellationToken.None);
        var request = Assert.IsType<WorkspaceApprovals.Request>(approvals.Pending);
        Assert.Equal("workspace_approval_timeout", (await pending).ErrorCode);
        Assert.False(approvals.Decide(request.Id, true));
        Assert.Equal("workspace_approval_blocked", (await approvals.RequestAsync(other, "expired", CancellationToken.None)).ErrorCode);
        Assert.DoesNotContain(sb.Config.TrustedWorkspaces, w => w.Name == "expired");
    }

    [Fact]
    public async Task LiveRegistrationAndConcurrentStatelessCallsDoNotCrossWorkspaces()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        var other = Path.Combine(sb.BaseDir, "OtherProject");
        Directory.CreateDirectory(other);
        Assert.Equal("other", sb.Host.Guard.RegisterLiveWorkspace(other, "other"));
        Assert.Contains(AppConfig.Load(sb.Host.Paths).TrustedWorkspaces, w => w.Name == "other" && w.Path == other);
        Assert.Equal(sb.WorkspaceDir, sb.Host.Guard.ActiveWorkspace);

        async Task<JsonNode> Call(string tool, JsonObject args)
        {
            using var request = Post(Request("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args }), routeName: tool);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        }

        Assert.False((await Call("workspace_select", new JsonObject { ["workspace"] = "other" }))["isError"]!.GetValue<bool>());
        Assert.Equal(sb.WorkspaceDir, sb.Host.Guard.ActiveWorkspace);
        var results = await Task.WhenAll(
            Call("create_file", new JsonObject { ["workspace"] = "disposable", ["path"] = "same.txt", ["content"] = "A" }),
            Call("create_file", new JsonObject { ["workspace"] = "other", ["path"] = "same.txt", ["content"] = "B" }));
        Assert.All(results, result => Assert.False(result["isError"]!.GetValue<bool>()));
        Assert.Equal("A", await File.ReadAllTextAsync(Path.Combine(sb.WorkspaceDir, "same.txt")));
        Assert.Equal("B", await File.ReadAllTextAsync(Path.Combine(other, "same.txt")));
        var missing = await Call("create_file", new JsonObject { ["path"] = "oops.txt", ["content"] = "bad" });
        Assert.True(missing["isError"]!.GetValue<bool>());
        Assert.Equal("workspace_required", missing["structuredContent"]!["errorCode"]!.GetValue<string>());
        var nested = await Call("execute_once", new JsonObject
        {
            ["workspace"] = "disposable", ["operationId"] = "cross-test", ["tool"] = "create_file",
            ["arguments"] = new JsonObject { ["workspace"] = "other", ["path"] = "oops.txt", ["content"] = "bad" }
        });
        Assert.True(nested["isError"]!.GetValue<bool>());
        Assert.Equal("workspace_conflict", nested["structuredContent"]!["errorCode"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "oops.txt")));
        Assert.False(File.Exists(Path.Combine(other, "oops.txt")));
        Assert.Throws<ArgumentException>(() => sb.Host.Guard.RegisterLiveWorkspace(other, "disposable"));
    }

    [Fact]
    public async Task RemoteOperationMetadataPinsWorkspaceAndReplaysWithoutRepeatingWrite()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var second = Path.Combine(sb.BaseDir, "OtherProject");
        Directory.CreateDirectory(second);
        sb.Config.AddTrustedWorkspace(second, "other");
        sb.Host.Guard.SelectWorkspace("other");
        using var client = sb.CreateClient();

        async Task<JsonNode> Write(string workspace, string content)
        {
            var body = Request("tools/call", new JsonObject
            {
                ["name"] = "create_file",
                ["arguments"] = new JsonObject { ["path"] = "one.txt", ["content"] = content }
            });
            var meta = body["params"]!["_meta"]!.AsObject();
            meta["ramca/workspace"] = workspace;
            meta["ramca/operationId"] = "remote-write-001";
            using var req = Post(body, routeName: "create_file");
            using var response = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        }

        var first = await Write("disposable", "original");
        Assert.False(first["isError"]!.GetValue<bool>());
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(sb.WorkspaceDir, "one.txt")));
        Assert.False(File.Exists(Path.Combine(second, "one.txt")));
        var replay = await Write("disposable", "original");
        Assert.False(replay["isError"]!.GetValue<bool>());
        var conflict = await Write("other", "original");
        Assert.True(conflict["isError"]!.GetValue<bool>());
        Assert.Equal("operation_id_conflict", conflict["structuredContent"]!["errorCode"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(second, "one.txt")));
    }

    [Fact]
    public async Task ModernRequestRejectsMissingCapabilityMetadataWithoutExecutingTools()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        var bad = Request("tools/call", new JsonObject
        {
            ["name"] = "workspace_status", ["arguments"] = new JsonObject()
        });
        bad["params"]!["_meta"]!.AsObject().Remove("io.modelcontextprotocol/clientCapabilities");
        using var request = Post(bad, routeName: "workspace_status");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BackgroundJobTimeout_IsRecordedAsTimedOut_NotUserCancelled()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        sb.Host.Registry.Register(new LocalIdeBridge.Tools.ToolDefinition(
            Name: "test_wait_for_timeout", Category: "execution", Description: "Disposable timeout test.",
            IsReadOnly: true, IsIdempotent: true, SideEffects: "None.", Parameters: [],
            Handler: async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return LocalIdeBridge.Tools.ToolResult.Ok("Unexpected completion.");
            }));

        var job = sb.Host.Jobs.StartToolJob("test_wait_for_timeout", null, timeoutSeconds: 1);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = sb.Host.Database.GetJob(job.Id)!.Status;
            if (status is "timed_out" or "failed" or "cancelled" or "succeeded") break;
            await Task.Delay(50);
        }
        Assert.Equal("timed_out", sb.Host.Database.GetJob(job.Id)!.Status);
    }

    [Fact]
    public async Task ExecuteOnceContinuesAfterCallerLosesConnection()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var target = Path.Combine(sb.WorkspaceDir, "detached-completion.txt");
        sb.Host.Registry.Register(new LocalIdeBridge.Tools.ToolDefinition(
            Name: "test_delayed_write", Category: "editing", Description: "Disposable delayed edit test.",
            IsReadOnly: false, IsIdempotent: false, SideEffects: "Test-only disposable file.", Parameters: [],
            Handler: async (_, _, ct) =>
            {
                await Task.Delay(300, ct);
                await File.WriteAllTextAsync(target, "completed", ct);
                return LocalIdeBridge.Tools.ToolResult.Ok("Test completed.");
            }));
        using var requestGone = new CancellationTokenSource();
        var id = "test_detached_" + Guid.NewGuid().ToString("N");
        var invocation = sb.Host.Registry.InvokeAsync("execute_once", new JsonObject
        {
            ["operationId"] = id, ["tool"] = "test_delayed_write", ["arguments"] = new JsonObject()
        }, ct: requestGone.Token);
        await Task.Delay(80);
        requestGone.Cancel(); // Equivalent to HTTP client disconnecting mid-call.
        var completed = await invocation;
        Assert.True(completed.Success, completed.ErrorMessage);
        Assert.Equal("completed", await File.ReadAllTextAsync(target));
        var status = await sb.Host.Registry.InvokeAsync("operation_status", new JsonObject { ["operationId"] = id });
        Assert.True(status.Success);
        Assert.Contains("succeeded", JsonSerializer.Serialize(status.Data));
        var replay = await sb.Host.Registry.InvokeAsync("execute_once", new JsonObject
        {
            ["operationId"] = id, ["tool"] = "test_delayed_write", ["arguments"] = new JsonObject()
        });
        Assert.True(replay.Success);
    }

    [Fact]
    public async Task UndoIsJournaledAndItsOwnUndoRestoresThePriorFile()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var target = Path.Combine(sb.WorkspaceDir, "journaled-undo.txt");
        await File.WriteAllTextAsync(target, "original\n");
        var write = await sb.Host.Registry.InvokeAsync("create_file", new JsonObject
        {
            ["path"] = "journaled-undo.txt", ["content"] = "modified\n", ["overwrite"] = true
        });
        Assert.True(write.Success, write.ErrorMessage);
        var changedId = JsonSerializer.SerializeToElement(write.Data).GetProperty("editId").GetString()!;
        var undo = await sb.Host.Registry.InvokeAsync("revert_edit", new JsonObject { ["editId"] = changedId });
        Assert.True(undo.Success, undo.ErrorMessage);
        Assert.Equal("original\n", await File.ReadAllTextAsync(target));
        var undoId = JsonSerializer.SerializeToElement(undo.Data).GetProperty("undoEditId").GetString()!;
        Assert.NotNull(sb.Host.Database.GetEdit(undoId));
        var redo = await sb.Host.Registry.InvokeAsync("revert_edit", new JsonObject { ["editId"] = undoId });
        Assert.True(redo.Success, redo.ErrorMessage);
        Assert.Equal("modified\n", await File.ReadAllTextAsync(target));
    }

    [Fact]
    public async Task PendingTransactionUsesPortableBackupAfterRootRelocation()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var full = Path.Combine(sb.WorkspaceDir, "portable-recover.txt");
        var before = "before\n";
        var after = "after\n";
        await File.WriteAllTextAsync(full, after);
        var sessionId = sb.Host.Database.ActiveSessionId;
        var editId = "edit_test_portable";
        var backup = Path.Combine(sb.Paths.GetSessionEditsDir(sessionId), editId + ".bak");
        await File.WriteAllTextAsync(backup, before);
        var directory = Path.Combine(sb.Paths.DataDir, "pending-patches");
        Directory.CreateDirectory(directory);
        var manifest = Path.Combine(directory, "patch_portable.json");
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
        {
            id = "patch_portable", workspace = sb.WorkspaceDir, sessionId, committed = false,
            items = new[] { new
            {
                relativePath = "portable-recover.txt", editId,
                backupPath = "/old/nonexistent/portable/install/path",
                beforeHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(before))),
                afterHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(after)))
            } }
        }, AppConfig.JsonOptions));
        LocalIdeBridge.Tools.EditingTools.RecoverPendingPatchTransactions(sb.Paths, sb.Host.Guard, sb.Host.Database);
        Assert.Equal(before, await File.ReadAllTextAsync(full));
        Assert.False(File.Exists(manifest));
    }

    [Fact]
    public async Task ModernRequestsRejectIncorrectVersionAndUnboundedBatch()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        using (var req = Post(Request("server/discover"), headerMethod: "tools/call"))
        using (var response = await client.SendAsync(req))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var batch = new HttpRequestMessage(HttpMethod.Post, "mcp")
        {
            Content = new StringContent(new JsonArray(Request("server/discover")).ToJsonString(), Encoding.UTF8, "application/json")
        };
        batch.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2026-07-28");
        batch.Headers.TryAddWithoutValidation("Mcp-Method", "server/discover");
        using var batchResponse = await client.SendAsync(batch);
        Assert.Equal(HttpStatusCode.BadRequest, batchResponse.StatusCode);
    }

    [Fact]
    public async Task LegacyCompletionReplayIsScopedToInitiatingSession()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        async Task<string> Initialize()
        {
            using var response = await client.PostAsync("mcp", TestSandbox.JsonBody(new {
                jsonrpc = "2.0", id = 1, method = "initialize",
                @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } }
            }));
            response.EnsureSuccessStatusCode();
            return response.Headers.GetValues("Mcp-Session-Id").Single();
        }
        async Task Call(string session, string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "mcp") {
                Content = TestSandbox.JsonBody(new { jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name, arguments = new { } } })
            };
            request.Headers.Add("Mcp-Session-Id", session);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
        }
        var a = await Initialize();
        var b = await Initialize();
        await Call(b, "workspace_list");
        await sb.Host.Registry.InvokeAsync("workspace_list", new JsonObject());
        await Call(a, "workspace_status");
        using var get = new HttpRequestMessage(HttpMethod.Get, "mcp");
        get.Headers.Add("Mcp-Session-Id", a);
        get.Headers.Add("Last-Event-ID", "0");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var replay = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        replay.EnsureSuccessStatusCode();
        using var stream = new StreamReader(await replay.Content.ReadAsStreamAsync(timeout.Token));
        string? line;
        do { line = await stream.ReadLineAsync(timeout.Token); }
        while (line is not null && !line.StartsWith("data: ", StringComparison.Ordinal));
        Assert.NotNull(line);
        Assert.Contains("workspace_status", line);
        Assert.DoesNotContain("workspace_list", line);
    }

}
