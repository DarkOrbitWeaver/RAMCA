using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    internal static JsonObject CloudFileSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["download_url"] = new JsonObject { ["type"] = "string" },
            ["file_id"] = new JsonObject { ["type"] = "string" },
            ["mime_type"] = new JsonObject { ["type"] = "string" },
            ["file_name"] = new JsonObject { ["type"] = "string" }
        },
        ["required"] = new JsonArray("download_url", "file_id"),
        ["additionalProperties"] = false
    };

    // File providers can change regions or CDN hosts without a RAMCA release.
    // Validate the actual connected address, not a hardcoded provider name.
    internal static bool IsCloudFileUrl(string value, out Uri? uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443 &&
        uri.HostNameType == UriHostNameType.Dns &&
        uri.IdnHost.Contains('.') &&
        !uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && value.Length <= 16384;

    // Reject local, shared, reserved, documentation and transition addresses.
    // Restrict IPv6 to global unicast and exclude special-purpose allocations.
    internal static bool IsPublicFileAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is not (0 or 10 or 127) && b[0] < 224 &&
                !(b[0] == 100 && b[1] >= 64 && b[1] <= 127) &&
                !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] >= 16 && b[1] <= 31) &&
                !(b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99)) &&
                !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
                !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        return address.AddressFamily == AddressFamily.InterNetworkV6 &&
            (b[0] & 0xe0) == 0x20 &&
            !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8)) &&
            !(b[0] == 0x20 && b[1] == 0x02) &&
            !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
    }

    private sealed class NonPublicFileAddressException : IOException;

    // Connect directly to a checked DNS result; never resolve the name a second
    // time at connect (DNS rebinding). HttpClient retains normal TLS validation.
    private static async ValueTask<Stream> ConnectPublicFileAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (addresses.Length == 0 || addresses.Any(a => !IsPublicFileAddress(a)))
            throw new NonPublicFileAddressException();
        foreach (var address in addresses)
        {
            ct.ThrowIfCancellationRequested();
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new IOException("Unable to connect to public file server.");
    }

    private static bool IsNonPublicFileError(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
            if (current is NonPublicFileAddressException) return true;
        return false;
    }

    // Never log signed URLs, paths, query strings, IDs, or arbitrary object fields.
    private static ToolResult? ValidateCloudReference(JsonNode? reference, int index, out Uri? uri)
    {
        uri = null;
        if (reference is not JsonObject file)
            return ToolResult.Fail("file_reference_not_resolved",
                $"File {index}: ChatGPT did not supply a file object (received {reference?.GetValueKind().ToString() ?? "null"}). Select an authorized attachment; a plain file ID cannot be downloaded.");
        if (file["file_id"] is not JsonValue id || !id.TryGetValue<string>(out var fileId) ||
            string.IsNullOrWhiteSpace(fileId))
            return ToolResult.Fail("file_reference_missing_id", $"File {index}: host file object has no usable file_id.");
        if (file["download_url"] is not JsonValue link || !link.TryGetValue<string>(out var url) ||
            string.IsNullOrWhiteSpace(url))
            return ToolResult.Fail("file_reference_missing_url", $"File {index}: host file object has no usable download_url. Obtain a fresh authorized reference.");
        if (!IsCloudFileUrl(url, out uri))
            return ToolResult.Fail("file_reference_invalid_url", $"File {index}: expected a public HTTPS file URL on port 443.");
        return null;
    }

    public static IEnumerable<ToolDefinition> CloudArtifactTools(PortablePaths paths, WorkspaceGuard guard,
        StateDatabase db, Action<string>? onFileMutated, HttpMessageHandler? testHandler = null)
    {
        var gate = new SemaphoreSlim(1, 1);
        yield return new ToolDefinition("artifact_import", "editing",
            "Import up to ten ChatGPT file attachments or generated assets using host-authorized file references. Supply explicit destination paths in matching order. No Base64, no overwrite, no execution.",
            false, false, "Downloads authorized OpenAI file bytes, verifies and journals each new file.",
            [
                new("files", "array", "ChatGPT files selected from this conversation or library. Host supplies file references and temporary URLs; never invent URLs.", Required: true, ItemsSchema: CloudFileSchema()),
                new("paths", "array", "New workspace-relative destination filenames in the same order as files.", Required: true,
                    ItemsSchema: new JsonObject { ["type"] = "string" })
            ],
            async (args, ctx, ct) =>
            {
                if (args["files"] is not JsonArray files || args["paths"] is not JsonArray destinations ||
                    files.Count is < 1 or > 10 || files.Count != destinations.Count)
                    return ToolResult.Fail("invalid_arguments", "Provide 1–10 files and an equal number of explicit destination paths.");
                var workspace = guard.RequireActiveWorkspace();
                var targets = new List<(Uri Url, string Relative, string Target)>();
                var unique = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                for (int i = 0; i < files.Count; i++)
                {
                    if (ValidateCloudReference(files[i], i + 1, out var uri) is { } referenceError)
                        return referenceError;
                    if (destinations[i] is not JsonValue destination || !destination.TryGetValue<string>(out var rel) ||
                        string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel))
                        return ToolResult.Fail("invalid_arguments", "Destination paths must be explicit and workspace-relative.");
                    var target = guard.ResolvePath(rel, forWrite: true);
                    if (!unique.Add(target) || File.Exists(target) || Directory.Exists(target))
                        return ToolResult.Fail("already_exists", "A destination already exists or is duplicated. Choose new paths; no files imported.");
                    targets.Add((uri!, guard.GetRelativePathUnix(workspace, target), target));
                }
                if (!await gate.WaitAsync(0, ct))
                    return ToolResult.Fail("transfer_busy", "Another cloud import is running. Finish that batch before starting another.");

                var staged = new List<(string Stage, string Relative, long Size, string Sha)>();
                var published = new List<object>();
                var stageDirectory = Path.Combine(paths.TempDir, "cloud-import-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(stageDirectory);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromMinutes(3));
                    using var client = testHandler is null
                        ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(15), ConnectCallback = ConnectPublicFileAsync })
                        : new HttpClient(testHandler, disposeHandler: false);
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    long total = 0;
                    var buffer = new byte[81920];
                    foreach (var target in targets)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        using var response = await client.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                        if (response.StatusCode != HttpStatusCode.OK)
                            return ToolResult.Fail("file_download_failed", $"File {staged.Count + 1} returned HTTP {(int)response.StatusCode}. Obtain a fresh authorized file reference; no files published.");
                        var declared = response.Content.Headers.ContentLength;
                        if (declared > ArtifactLimitBytes || declared > MaxReservedBytes - total)
                            return ToolResult.Fail("artifact_limit", "File exceeds 256 MiB or batch exceeds 512 MiB. No files published.");
                        string stage = Path.Combine(stageDirectory, staged.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".part");
                        long length = 0;
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
                        await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous))
                        {
                            while (true)
                            {
                                int count = await input.ReadAsync(buffer, timeout.Token);
                                if (count == 0) break;
                                length += count;
                                total += count;
                                if (length > ArtifactLimitBytes || total > MaxReservedBytes)
                                    return ToolResult.Fail("artifact_limit", "File exceeds 256 MiB or batch exceeds 512 MiB. No files published.");
                                hash.AppendData(buffer.AsSpan(0, count));
                                await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                            }
                            await output.FlushAsync(timeout.Token);
                            output.Flush(flushToDisk: true);
                        }
                        if (declared.HasValue && declared.Value != length)
                            return ToolResult.Fail("file_download_failed", "Source byte count does not match Content-Length; no files published.");
                        staged.Add((stage, target.Relative, length, Convert.ToHexStringLower(hash.GetHashAndReset())));
                    }
                    // Preflight again after download; no files become visible until all source downloads succeeded.
                    foreach (var item in staged)
                    {
                        var target = guard.ResolvePath(item.Relative, forWrite: true);
                        if (File.Exists(target) || Directory.Exists(target))
                            return ToolResult.Fail("stale_file", "Destination appeared during download; no files published.");
                    }
                    foreach (var item in staged)
                    {
                        ct.ThrowIfCancellationRequested();
                        var target = guard.ResolvePath(item.Relative, forWrite: true);
                        var editId = NewEditId();
                        var failure = CommitSingleFileEdit(paths, guard, db, ctx.SessionId, workspace, item.Relative, target,
                            editId, "artifact_import", "none", item.Sha, null, false, 0, 0,
                            () => PortablePaths.AtomicRestoreBackupFile(item.Stage, target, "none"));
                        if (failure is not null)
                            return ToolResult.Fail(failure.ErrorCode ?? "import_failed",
                                "Import stopped during publication. Previously published files remain journaled; inspect the receipt before retrying.",
                                new { completed = published, failedPath = item.Relative });
                        published.Add(new { path = item.Relative, sizeBytes = item.Size, sha256 = item.Sha, editId });
                        try { onFileMutated?.Invoke(target); } catch { }
                    }
                    return ToolResult.Ok($"Imported {published.Count} checksum-verified file(s).", new { files = published, totalBytes = total });
                }
                catch (HttpRequestException ex) when (IsNonPublicFileError(ex))
                {
                    return ToolResult.Fail("file_reference_private_network", "File host resolves to a non-public network address. No download attempted.");
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
                {
                    // Signed URLs are credentials. Do not echo them or raw network exceptions in logs/results.
                    return ToolResult.Fail("file_import_interrupted",
                        "Import interrupted by download, cancellation or filesystem error. Use fresh references for unimported files; inspect completed receipts.",
                        new { completed = published });
                }
                finally
                {
                    try { if (Directory.Exists(stageDirectory)) Directory.Delete(stageDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    gate.Release();
                }
            });
    }
}
