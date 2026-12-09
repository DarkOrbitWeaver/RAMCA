using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class ArtifactTransferTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static JsonNode Data(ToolResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        return JsonSerializer.SerializeToNode(result.Data, AppConfig.JsonOptions)!;
    }
    private static JsonObject Upload(string action, string id, string path) =>
        new() { ["action"] = action, ["uploadId"] = id, ["path"] = path };
    private static JsonObject Begin(string id, string path, byte[] bytes, string? before = null)
    {
        var args = Upload("begin", id, path);
        args["sizeBytes"] = bytes.Length;
        args["sha256"] = Hash(bytes);
        if (before is not null) args["expectedSha256"] = before;
        return args;
    }
    private static JsonObject Chunk(string id, string path, int offset, byte[] bytes)
    {
        var args = Upload("chunk", id, path);
        args["offset"] = offset;
        args["dataBase64"] = Convert.ToBase64String(bytes);
        return args;
    }

    [Fact]
    public async Task ResumableUploadChecksOffsetsIntegrityAndJournal()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var registry = sb.Host.Registry;
        string id = Guid.NewGuid().ToString("N"), path = "art/reference.png";
        byte[] bytes = [0, 255, 13, 10, 128, 42, 0, 21];
        Task<ToolResult> Send(JsonObject args) => registry.InvokeAsync("artifact_upload", args);
        var begin = Data(await Send(Begin(id, path, bytes)));
        Assert.Equal(0, begin["nextOffset"]!.GetValue<long>());
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, path)));
        Assert.Equal("transfer_offset", (await Send(Chunk(id, path, 4, bytes[4..]))).ErrorCode);
        Assert.Equal(4, Data(await Send(Chunk(id, path, 0, bytes[..4])))["nextOffset"]!.GetValue<long>());
        Assert.Equal(4, Data(await Send(Chunk(id, path, 0, bytes[..4])))["nextOffset"]!.GetValue<long>());
        Assert.Equal("transfer_conflict", (await Send(Chunk(id, path, 0, [1, 2, 3, 4]))).ErrorCode);
        Assert.Equal("transfer_incomplete", (await Send(Upload("finish", id, path))).ErrorCode);
        Assert.Equal(4, Data(await Send(Upload("status", id, path)))["nextOffset"]!.GetValue<long>());
        Assert.Equal("not_found", (await Send(Upload("status", id, "another.png"))).ErrorCode);
        Assert.Equal("transfer_conflict", (await Send(Begin(id, path, [3, 2, 1]))).ErrorCode);
        Data(await Send(Chunk(id, path, 4, bytes[4..])));
        var complete = Data(await Send(Upload("finish", id, path)));
        Assert.True(complete["complete"]!.GetValue<bool>());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(sb.WorkspaceDir, path)));
        string edit = complete["editId"]!.GetValue<string>();
        Assert.Equal(edit, Data(await Send(Upload("finish", id, path)))["editId"]!.GetValue<string>());
        Assert.Single(sb.Host.Database.ListRecentEdits(limit: 20), e => e.Operation == "artifact_upload");
        Assert.Equal("artifact_upload", sb.Host.Database.GetEdit(edit)!.Operation);

        var info = Data(await registry.InvokeAsync("artifact_read", new JsonObject { ["path"] = path }));
        Assert.Equal(Hash(bytes), info["sha256"]!.GetValue<string>());
        var read = Data(await registry.InvokeAsync("artifact_read", new JsonObject
        {
            ["path"] = path, ["action"] = "chunk", ["offset"] = 2, ["count"] = 3,
            ["version"] = info["version"]!.GetValue<string>()
        }));
        Assert.Equal(bytes[2..5], Convert.FromBase64String(read["dataBase64"]!.GetValue<string>()));
        var undone = await registry.InvokeAsync("revert_edit", new JsonObject { ["editId"] = edit });
        Assert.True(undone.Success, undone.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, path)));
        Assert.True(Data(await Send(Upload("status", id, path)))["reverted"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ExactOverwriteCanBeUndoneAndStaleOrCorruptTransferCannotPublish()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var registry = sb.Host.Registry;
        string path = "model.fbx", full = Path.Combine(sb.WorkspaceDir, path);
        byte[] original = [0, 2, 255, 13], replacement = [1, 255, 0, 77, 42];
        File.WriteAllBytes(full, original);
        Task<ToolResult> Send(JsonObject args) => registry.InvokeAsync("artifact_upload", args);
        string id = Guid.NewGuid().ToString("N");
        Assert.Equal("stale_file", (await Send(Begin(id, path, replacement))).ErrorCode);
        Data(await Send(Begin(id, path, replacement, Hash(original))));
        Data(await Send(Chunk(id, path, 0, replacement)));
        File.WriteAllBytes(full, [7, 7]);
        Assert.Equal("stale_file", (await Send(Upload("finish", id, path))).ErrorCode);
        Assert.Equal(new byte[] { 7, 7 }, File.ReadAllBytes(full));
        File.WriteAllBytes(full, original);
        var complete = Data(await Send(Upload("finish", id, path)));
        Assert.Equal(replacement, File.ReadAllBytes(full));
        var undone = await registry.InvokeAsync("revert_edit", new JsonObject { ["editId"] = complete["editId"]!.GetValue<string>() });
        Assert.True(undone.Success, undone.ErrorMessage);
        Assert.Equal(original, File.ReadAllBytes(full));

        string corrupt = Guid.NewGuid().ToString("N"), missing = "corrupt.bin";
        Data(await Send(Begin(corrupt, missing, [1, 2, 3])));
        Data(await Send(Chunk(corrupt, missing, 0, [1, 2, 4])));
        Assert.Equal("artifact_checksum_mismatch", (await Send(Upload("finish", corrupt, missing))).ErrorCode);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, missing)));
        Data(await Send(Upload("abort", corrupt, missing)));
        Assert.Equal("not_found", (await Send(Upload("status", corrupt, missing))).ErrorCode);
    }

    [Fact]
    public async Task RawHttpUsesAuthenticatedRegistryAndTransfersExactBytes()
    {
        await using var sb = await TestSandbox.CreateAsync();
        using var client = sb.CreateClient();
        using var unauthorized = sb.CreateClient(omitAuth: true);
        string path = "art/one file.png", id = Guid.NewGuid().ToString("N");
        byte[] bytes = RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 39);
        const string endpoint = "api/v1/tools/artifact_upload/invoke";
        async Task<JsonNode> Send(JsonObject args)
        {
            using var response = await client.PostAsync(endpoint, TestSandbox.JsonBody(args));
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.True(response.IsSuccessStatusCode, json.ToJsonString());
            return json["data"]!;
        }
        await Send(Begin(id, path, bytes));
        string ChunkUrl(int offset) => endpoint + "?uploadId=" + id + "&path=" + Uri.EscapeDataString(path) + "&offset=" + offset;
        ByteArrayContent Raw(byte[] data)
        {
            var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return content;
        }
        using (var denied = await unauthorized.PostAsync(ChunkUrl(0), Raw(bytes[..1024])))
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        for (int offset = 0; offset < bytes.Length;)
        {
            int count = Math.Min(1024 * 1024, bytes.Length - offset);
            using var response = await client.PostAsync(ChunkUrl(offset), Raw(bytes[offset..(offset + count)]));
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.True(response.IsSuccessStatusCode, json.ToJsonString());
            offset += count;
            Assert.Equal(offset, json["data"]!["nextOffset"]!.GetValue<long>());
        }
        Assert.True((await Send(Upload("finish", id, path)))["complete"]!.GetValue<bool>());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(sb.WorkspaceDir, path)));
        using var infoResponse = await client.PostAsync("api/v1/tools/artifact_read/invoke", TestSandbox.JsonBody(new { path }));
        var info = JsonNode.Parse(await infoResponse.Content.ReadAsStringAsync())!["data"]!;
        using var read = new HttpRequestMessage(HttpMethod.Post, "api/v1/tools/artifact_read/invoke")
        {
            Content = TestSandbox.JsonBody(new { path, action = "chunk", version = info["version"]!.GetValue<string>(), offset = 7, count = 128 })
        };
        read.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var downloaded = await client.SendAsync(read);
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.Equal("application/octet-stream", downloaded.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes[7..135], await downloaded.Content.ReadAsByteArrayAsync());
        Assert.Equal(Hash(bytes[7..135]), downloaded.Headers.GetValues("X-RAMCA-Chunk-Sha256").Single());
    }

    [Fact]
    public async Task RawUniversalTransferIsInvitationBoundAndRechecksPermissions()
    {
        await using var sb = await TestSandbox.CreateAsync();
        string url = await sb.Host.Universal.StartLocalAsync(default);
        var (access, key) = sb.Host.Universal.Issue("disposable");
        var (_, otherKey) = sb.Host.Universal.Issue("disposable");
        using var first = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/") };
        using var other = new HttpClient { BaseAddress = first.BaseAddress };
        first.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherKey);
        const string endpoint = "api/v1/tools/artifact_upload/invoke";
        string id = Guid.NewGuid().ToString("N"), path = "agent.bin";
        byte[] bytes = [0, 9, 255, 17];
        using (var begin = await first.PostAsync(endpoint, TestSandbox.JsonBody(Begin(id, path, bytes))))
            Assert.True(begin.IsSuccessStatusCode, await begin.Content.ReadAsStringAsync());
        using (var stolen = await other.PostAsync(endpoint, TestSandbox.JsonBody(Upload("status", id, path))))
            Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);
        string chunkUrl = endpoint + "?uploadId=" + id + "&path=" + path + "&offset=0";
        ByteArrayContent Raw()
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return content;
        }
        using (var chunk = await first.PostAsync(chunkUrl, Raw()))
            Assert.True(chunk.IsSuccessStatusCode, await chunk.Content.ReadAsStringAsync());
        sb.Config.Autonomy.AllowFileWrites = false;
        using (var blocked = await first.PostAsync(endpoint, TestSandbox.JsonBody(Upload("finish", id, path))))
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, path)));
        sb.Config.Autonomy.AllowFileWrites = true;
        using (var finish = await first.PostAsync(endpoint, TestSandbox.JsonBody(Upload("finish", id, path))))
            Assert.True(finish.IsSuccessStatusCode, await finish.Content.ReadAsStringAsync());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(sb.WorkspaceDir, path)));
        access.Revoke();
        using (var revoked = await first.PostAsync(chunkUrl, Raw()))
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task UploadRespectsWorkspaceAndWritePolicy()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var registry = sb.Host.Registry;
        string id = Guid.NewGuid().ToString("N");
        Assert.False((await registry.InvokeAsync("artifact_upload", Begin(id, "../escape.bin", [1]))).Success);
        Assert.False((await registry.InvokeAsync("artifact_upload", Begin(id, ".git/config", [1]))).Success);
        sb.Config.Autonomy.AllowFileWrites = false;
        Assert.False((await registry.InvokeAsync("artifact_upload", Begin(id, "blocked.bin", [1]))).Success);
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "blocked.bin")));
    }
}
