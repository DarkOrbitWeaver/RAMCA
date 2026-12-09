using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class CloudArtifactImportTests
{
    private sealed class FixtureSource(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static JsonObject Args(string[] urls, string[] paths) => new()
    {
        ["files"] = new JsonArray(urls.Select((url, i) => (JsonNode)new JsonObject
        {
            ["download_url"] = url, ["file_id"] = "fixture_" + i,
            ["file_name"] = "untrusted-name.bin", ["mime_type"] = "application/octet-stream"
        }).ToArray()),
        ["paths"] = new JsonArray(paths.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray())
    };

    [Fact]
    public async Task BatchStagesAllSourcesBeforePublishingAndReturnsChecksumReceipts()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        byte[] first = [0, 255, 13, 10, 128], second = [42, 0, 77, 255];
        using var source = new FixtureSource(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.AbsolutePath == "/a" ? first : second)
        });
        var tool = EditingTools.CloudArtifactTools(sb.Paths, sb.Host.Guard, sb.Host.Database, null, source).Single();
        var context = new ToolExecutionContext(sb.Host.Database.ActiveSessionId);
        var args = Args(["https://files.oaiusercontent.com/a?sig=fixture", "https://files.oaiusercontent.com/b?sig=fixture"],
            ["Art/a.png", "Audio/b.wav"]);
        var result = await tool.Handler(args, context, default);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, source.Calls);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(sb.WorkspaceDir, "Art/a.png")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(sb.WorkspaceDir, "Audio/b.wav")));
        var data = JsonSerializer.SerializeToNode(result.Data, AppConfig.JsonOptions)!;
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(first)), data["files"]![0]!["sha256"]!.GetValue<string>());
        Assert.DoesNotContain("sig=fixture", data.ToJsonString());
        Assert.Equal(2, sb.Host.Database.ListRecentEdits(limit: 10).Count(e => e.Operation == "artifact_import"));
        var repeated = await tool.Handler(args, context, default);
        Assert.Equal("already_exists", repeated.ErrorCode);
        Assert.Equal(2, source.Calls);
        var undone = await sb.Host.Registry.InvokeAsync("revert_edit", new JsonObject
        {
            ["editId"] = data["files"]![0]!["editId"]!.GetValue<string>()
        });
        Assert.True(undone.Success, undone.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "Art/a.png")));
    }

    [Fact]
    public async Task FailureAndRedirectDoNotPublishAnyBatchFiles()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        using var source = new FixtureSource(request => request.RequestUri!.AbsolutePath == "/a"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
            : new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("http://127.0.0.1/secret") }
            });
        var tool = EditingTools.CloudArtifactTools(sb.Paths, sb.Host.Guard, sb.Host.Database, null, source).Single();
        var result = await tool.Handler(Args(["https://files.oaiusercontent.com/a", "https://files.oaiusercontent.com/b"],
            ["a.bin", "b.bin"]), new ToolExecutionContext(sb.Host.Database.ActiveSessionId), default);
        Assert.Equal("file_download_failed", result.ErrorCode);
        Assert.Equal(2, source.Calls);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "a.bin")));
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "b.bin")));
    }

    [Theory]
    [InlineData("http://files.oaiusercontent.com/file")]
    [InlineData("https://localhost/file")]
    [InlineData("https://server.local/file")]
    [InlineData("https://files.oaiusercontent.com@127.0.0.1/file")]
    [InlineData("https://files.oaiusercontent.com:444/file")]
    [InlineData("https://127.0.0.1/file")]
    public async Task UntrustedHostsAreRejectedBeforeNetworkAccess(string url)
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        using var source = new FixtureSource(_ => throw new InvalidOperationException("Network should not be reached."));
        var tool = EditingTools.CloudArtifactTools(sb.Paths, sb.Host.Guard, sb.Host.Database, null, source).Single();
        var result = await tool.Handler(Args([url], ["new.bin"]),
            new ToolExecutionContext(sb.Host.Database.ActiveSessionId), default);
        Assert.Equal("file_reference_invalid_url", result.ErrorCode);
        Assert.Equal(0, source.Calls);
    }

    [Theory]
    [InlineData("https://files.oaiusercontent.com/a")]
    [InlineData("https://cdn.files.oaiusercontent.com/a")]
    [InlineData("https://files.openai.com/a")]
    [InlineData("https://oaisdmntprkoreacentral.blob.core.windows.net/a")]
    [InlineData("https://oaisdmntprdenmarkeast.blob.core.windows.net/a")]
    [InlineData("https://oaidalleapiprodscus.blob.core.windows.net/a")]
    [InlineData("https://new-region.blob.core.windows.net/a")]
    [InlineData("https://other-cdn.example/a")]
    public async Task ProviderIndependentFileHostsAreAccepted(string url)
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        using var source = new FixtureSource(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
        });
        var tool = EditingTools.CloudArtifactTools(sb.Paths, sb.Host.Guard, sb.Host.Database, null, source).Single();
        var result = await tool.Handler(Args([url], ["new.bin"]),
            new ToolExecutionContext(sb.Host.Database.ActiveSessionId), default);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task ReferenceErrorsDistinguishMissingResolutionAndUnsafeHostsWithoutSecrets()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        using var source = new FixtureSource(_ => throw new InvalidOperationException("Network should not be reached."));
        var tool = EditingTools.CloudArtifactTools(sb.Paths, sb.Host.Guard, sb.Host.Database, null, source).Single();
        var ctx = new ToolExecutionContext(sb.Host.Database.ActiveSessionId);
        var args = Args(["https://files.oaiusercontent.com/a"], ["new.bin"]);
        args["files"] = new JsonArray("file_fixture");
        Assert.Equal("file_reference_not_resolved", (await tool.Handler(args, ctx, default)).ErrorCode);
        args["files"] = new JsonArray(new JsonObject { ["file_id"] = "file_fixture" });
        Assert.Equal("file_reference_missing_url", (await tool.Handler(args, ctx, default)).ErrorCode);
        args["files"] = new JsonArray(new JsonObject { ["download_url"] = "https://files.oaiusercontent.com/a" });
        Assert.Equal("file_reference_missing_id", (await tool.Handler(args, ctx, default)).ErrorCode);
        var denied = await tool.Handler(Args(["http://unrelated.blob.core.windows.net/a?sig=secret"], ["new.bin"]), ctx, default);
        Assert.Equal("file_reference_invalid_url", denied.ErrorCode);
        Assert.DoesNotContain("sig=secret", denied.Summary);
        Assert.DoesNotContain("unrelated.blob.core.windows.net", denied.Summary);
        Assert.Equal(0, source.Calls);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("2002:7f00:1::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void DestinationAddressPolicyRejectsNonPublicAddresses(string address, bool expected)
    {
        var method = typeof(EditingTools).GetMethod("IsPublicFileAddress",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Assert.Equal(expected, (bool)method.Invoke(null, [IPAddress.Parse(address)])!);
    }

    [Fact]
    public async Task RegisteredToolChecksWorkspaceBeforeNetworkAccess()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var args = Args(["https://files.oaiusercontent.com/a"], ["../outside.bin"]);
        var result = await sb.Host.Registry.InvokeAsync("artifact_import", args);
        Assert.Equal("workspace_violation", result.ErrorCode);
        sb.Config.Autonomy.AllowFileWrites = false;
        result = await sb.Host.Registry.InvokeAsync("artifact_import",
            Args(["https://files.oaiusercontent.com/a"], ["blocked.bin"]));
        Assert.False(result.Success);
    }
}
