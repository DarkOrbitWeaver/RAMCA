using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    internal const int TransferChunkBytes = 1024 * 1024;
    private const int MaxTransfers = 16;
    private const long MaxReservedBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan TransferRetention = TimeSpan.FromHours(24);
    private sealed record UploadState(string Id, string Owner, string Session, string Workspace,
        string Path, long SizeBytes, string Sha256, string BeforeSha256, string EditId);
    internal sealed record ArtifactChunk(string Path, string Version, long Offset, long SizeBytes,
        string DataBase64, string ChunkSha256);

    public static IEnumerable<ToolDefinition> TransferTools(PortablePaths paths, WorkspaceGuard guard,
        StateDatabase db, Action<string>? onFileMutated)
    {
        var gate = new object();
        var lastPrune = DateTime.MinValue;
        var directory = Path.Combine(paths.DataDir, "artifact-uploads");
        yield return new ToolDefinition("artifact_upload", "editing",
            "Resumable binary file upload: begin, chunk, status, finish, abort. 1 MiB chunks, 256 MiB/file. Verify SHA-256; overwrite only with exact preimage. HTTP clients can send raw chunks.",
            false, false, "Stages bytes outside workspace; finish atomically publishes a journaled file.",
            [
                new("action", "string", "Transfer operation.", Required: true, EnumValues: ["begin", "chunk", "status", "finish", "abort"]),
                new("uploadId", "string", "Client-generated 32 hexadecimal UUID, stable across retries.", Required: true),
                new("path", "string", "Explicit destination within trusted workspace; repeat for every call.", Required: true),
                new("sizeBytes", "integer", "Total size at begin (0..256 MiB)."),
                new("sha256", "string", "SHA-256 of entire source, required at begin."),
                new("expectedSha256", "string", "Exact existing destination checksum to authorize replacement; omit for new file."),
                new("offset", "integer", "Byte offset for chunk."),
                new("dataBase64", "string", "At most 1 MiB decoded bytes for chunk; raw HTTP supported.")
            ],
            (args, ctx, ct) =>
            {
                lock (gate) return Task.FromResult(Upload(args, ctx, ct));
            });

        yield return new ToolDefinition("artifact_read", "editing",
            "Inspect binary metadata, read byte chunks, or preview a still image (action=image). Raw HTTP supports binary responses.",
            true, true, "None. Does not execute or unpack files.",
            [
                new("path", "string", "File inside trusted workspace.", Required: true),
                new("action", "string", "info, chunk or native preview (PNG/JPEG/still WebP, max 4 MiB).", Default: "info", EnumValues: ["info", "chunk", "image"]),
                new("offset", "integer", "Starting byte offset.", Default: 0),
                new("count", "integer", "Maximum bytes, up to 1 MiB.", Default: 65536),
                new("version", "string", "Version returned by info, required for chunk.")
            ],
            (args, _, ct) => Task.FromResult(args.OptionalString("action", "info") == "image" ? ReadImage(args, guard, ct) : ReadArtifact(args, guard, ct)));

        ToolResult Upload(JsonObject args, ToolExecutionContext ctx, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string action = args.RequireString("action");
            string id = args.RequireString("uploadId").ToLowerInvariant();
            if (!Guid.TryParseExact(id, "N", out _))
                return ToolResult.Fail("invalid_arguments", "uploadId must be a 32-character hexadecimal UUID.");
            string workspace = guard.RequireActiveWorkspace();
            string target = guard.ResolvePath(args.RequireString("path"), forWrite: true);
            string relative = guard.GetRelativePathUnix(workspace, target);
            if (Directory.Exists(target)) return ToolResult.Fail("invalid_arguments", "Destination must be a file.");
            string owner = UniversalAgentAccess.Current is { Collaborative: false } solo
                ? "invitation:" + solo.Id : "session:" + ctx.SessionId;
            Directory.CreateDirectory(directory);
            // Bound storage without deleting user files or scanning project directories.
            if (DateTime.UtcNow - lastPrune >= TimeSpan.FromMinutes(1))
            {
                PruneUploads(directory);
                lastPrune = DateTime.UtcNow;
            }
            string manifest = Path.Combine(directory, id + ".json");
            string stage = Path.Combine(directory, id + ".part");
            var state = File.Exists(manifest) ? LoadUpload(manifest) : null;
            if (state is not null && (state.Owner != owner || state.Session != ctx.SessionId ||
                !SameTransferPath(state.Workspace, workspace) || !SameTransferPath(state.Path, relative)))
                return ToolResult.Fail("not_found", "Transfer is not available to this identity and destination.");

            if (action == "begin")
            {
                long size = args.OptionalLong("sizeBytes", -1);
                string sha = args.RequireString("sha256").ToLowerInvariant();
                string before = args.OptionalString("expectedSha256")?.ToLowerInvariant() ?? "none";
                if (size < 0 || size > ArtifactLimitBytes || !IsTransferHash(sha) ||
                    before != "none" && !IsTransferHash(before))
                    return ToolResult.Fail("invalid_arguments", "Provide a valid size and 64-digit SHA-256 checksums.");
                if (state is not null)
                {
                    if (state.SizeBytes != size || state.Sha256 != sha || state.BeforeSha256 != before)
                        return ToolResult.Fail("transfer_conflict", "This upload ID already has different source metadata.");
                    return Receipt(state, stage);
                }
                if (File.Exists(target) && new FileInfo(target).Length > MaxReversibleDeleteBytes)
                    return ToolResult.Fail("artifact_limit", "Existing destination exceeds the reversible backup limit.");
                string actual = File.Exists(target) ? ComputeFileSha256(target) : "none";
                if (actual != before)
                    return ToolResult.Fail("stale_file", "Destination differs from expectedSha256. Inspect it before explicitly replacing.");
                var existing = Directory.EnumerateFiles(directory, "*.json").Select(LoadUpload).ToArray();
                var pending = existing.Where(x => db.GetEdit(x.EditId) is null).ToArray();
                if (existing.Length >= 1024 || pending.Length >= MaxTransfers ||
                    pending.Sum(x => x.SizeBytes) + size > MaxReservedBytes)
                    return ToolResult.Fail("transfer_capacity", "Transfer storage is full; finish or abort unused transfers. Receipts expire after 24 hours.");
                state = new(id, owner, ctx.SessionId, workspace, relative, size, sha, before, NewEditId());
                PortablePaths.AtomicWriteAllText(manifest, JsonSerializer.Serialize(state, AppConfig.JsonOptions), expectedBeforeSha256: "none");
                return Receipt(state, stage);
            }
            if (state is null) return ToolResult.Fail("not_found", "Unknown or expired upload. Begin a transfer first.");
            if (db.GetEdit(state.EditId) is not null)
                return Receipt(state, stage);
            switch (action)
            {
                case "status":
                    return Receipt(state, stage);
                case "abort":
                    // Only transfer-owned staging; no workspace deletion.
                    File.Delete(stage);
                    File.Delete(manifest);
                    return ToolResult.Ok("Upload staging discarded; destination untouched.", new { uploadId = id });
                case "chunk":
                    long offset = args.OptionalLong("offset", -1);
                    string encoded = args.RequireRawString("dataBase64");
                    if (encoded.Length > ((TransferChunkBytes + 2) / 3) * 4)
                        return ToolResult.Fail("artifact_limit", "Decoded chunk must not exceed 1 MiB.");
                    byte[] bytes;
                    try { bytes = Convert.FromBase64String(encoded); }
                    catch (FormatException) { return ToolResult.Fail("invalid_arguments", "Invalid Base64 chunk."); }
                    if (bytes.Length == 0 || bytes.Length > TransferChunkBytes || offset < 0 ||
                        offset > state.SizeBytes || bytes.Length > state.SizeBytes - offset)
                        return ToolResult.Fail("invalid_arguments", "Chunk range exceeds the declared file size.");
                    using (var stream = new FileStream(stage, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                        81920, FileOptions.WriteThrough))
                    {
                        long received = stream.Length;
                        if (offset > received || offset < received && bytes.Length > received - offset)
                            return ToolResult.Fail("transfer_offset", "Resume at the returned byte offset.", new { nextOffset = received });
                        if (offset < received)
                        {
                            stream.Position = offset;
                            var prior = new byte[bytes.Length];
                            stream.ReadExactly(prior);
                            if (!prior.AsSpan().SequenceEqual(bytes))
                                return ToolResult.Fail("transfer_conflict", "Repeated chunk differs from staged bytes.");
                        }
                        else
                        {
                            stream.Position = received;
                            try
                            {
                                ct.ThrowIfCancellationRequested();
                                stream.Write(bytes);
                                stream.Flush(flushToDisk: true);
                            }
                            catch
                            {
                                stream.SetLength(received);
                                stream.Flush(flushToDisk: true);
                                throw;
                            }
                        }
                    }
                    File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow);
                    return Receipt(state, stage);
                case "finish":
                    if (!File.Exists(stage) && state.SizeBytes == 0)
                    {
                        using var empty = File.Create(stage);
                        empty.Flush(flushToDisk: true);
                    }
                    if (!File.Exists(stage) || new FileInfo(stage).Length != state.SizeBytes)
                        return ToolResult.Fail("transfer_incomplete", "Upload has not received the declared bytes.", new { nextOffset = Received(stage) });
                    if (ComputeFileSha256(stage) != state.Sha256)
                        return ToolResult.Fail("artifact_checksum_mismatch", "Staged bytes do not match the source SHA-256; destination unchanged.");
                    if (File.Exists(target) && new FileInfo(target).Length > MaxReversibleDeleteBytes)
                        return ToolResult.Fail("artifact_limit", "Existing destination exceeds reversible backup limit.");
                    string current = File.Exists(target) ? ComputeFileSha256(target) : "none";
                    if (current != state.BeforeSha256)
                        return ToolResult.Fail("stale_file", "Destination changed during transfer; nothing overwritten.");
                    bool existed = current != "none";
                    string? backup = null;
                    if (existed)
                    {
                        if (new FileInfo(target).Length > MaxReversibleDeleteBytes)
                            return ToolResult.Fail("artifact_limit", "Existing destination exceeds reversible backup limit.");
                        var existingBackup = Path.Combine(paths.GetSessionEditsDir(ctx.SessionId), state.EditId + ".bak");
                        backup = File.Exists(existingBackup) ? existingBackup : SaveBackupBytes(paths, ctx.SessionId, state.EditId, target);
                        if (ComputeFileSha256(backup) != current)
                            return ToolResult.Fail("stale_file", "Destination changed while saving recovery bytes.");
                    }
                    ct.ThrowIfCancellationRequested();
                    target = guard.ResolvePath(relative, forWrite: true);
                    var failure = CommitSingleFileEdit(paths, guard, db, ctx.SessionId, workspace, relative, target,
                        state.EditId, "artifact_upload", current, state.Sha256, backup, existed, 0, 0,
                        () => PortablePaths.AtomicRestoreBackupFile(stage, target, current));
                    if (failure is not null) return failure;
                    try { File.Delete(stage); } catch (IOException) { }
                    try { File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow); } catch (IOException) { }
                    try { onFileMutated?.Invoke(target); } catch { }
                    return Receipt(state, stage);
                default:
                    return ToolResult.Fail("invalid_arguments", "Use begin, chunk, status, finish or abort.");
            }
        }

        ToolResult Receipt(UploadState state, string stage)
        {
            var journal = db.GetEdit(state.EditId);
            bool complete = journal is not null;
            if (complete) try { File.Delete(stage); } catch (IOException) { }
            return ToolResult.Ok(complete ? "Binary artifact publication recorded; inspect current file if it may have changed." : "Transfer staged.",
                new { uploadId = state.Id, path = state.Path, sizeBytes = state.SizeBytes,
                    sha256 = state.Sha256, nextOffset = complete ? state.SizeBytes : Received(stage),
                    complete, reverted = journal?.Reverted ?? false, editId = complete ? state.EditId : null, maxChunkBytes = TransferChunkBytes });
        }
    }

    private static bool IsTransferHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    private static bool SameTransferPath(string a, string b) => string.Equals(a, b,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static long Received(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
    private static UploadState LoadUpload(string path) =>
        JsonSerializer.Deserialize<UploadState>(File.ReadAllText(path), AppConfig.JsonOptions)
        ?? throw new IOException("Invalid upload manifest.");

    private static void PruneUploads(string directory)
    {
        var cutoff = DateTime.UtcNow - TransferRetention;
        foreach (var manifest in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (File.GetLastWriteTimeUtc(manifest) >= cutoff ||
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(manifest), "N", out _)) continue;
            try
            {
                File.Delete(Path.ChangeExtension(manifest, ".part"));
                File.Delete(manifest);
            }
            catch (IOException) { }
        }
        foreach (var stage in Directory.EnumerateFiles(directory, "*.part"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(stage), "N", out _) &&
                !File.Exists(Path.ChangeExtension(stage, ".json")) && File.GetLastWriteTimeUtc(stage) < cutoff)
                try { File.Delete(stage); } catch (IOException) { }
    }

    private static ToolResult ReadArtifact(JsonObject args, WorkspaceGuard guard, CancellationToken ct)
    {
        var path = guard.ResolvePath(args.RequireString("path"));
        var relative = guard.GetRelativePathUnix(guard.RequireActiveWorkspace(), path);
        var action = args.OptionalString("action", "info");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = stream.Length;
        if (size > ArtifactLimitBytes)
            return ToolResult.Fail("artifact_limit", "File exceeds the 256 MiB transfer limit.");
        string Version() => $"{stream.Length}:{File.GetLastWriteTimeUtc(path).Ticks}";
        string version = Version();
        if (action == "info")
        {
            ct.ThrowIfCancellationRequested();
            var sha = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (Version() != version) return ToolResult.Fail("stale_file", "File changed during inspection.");
            return ToolResult.Ok("Binary artifact inspected.", new { path = relative, sizeBytes = size, sha256 = sha, version, maxChunkBytes = TransferChunkBytes });
        }
        if (action != "chunk") return ToolResult.Fail("invalid_arguments", "Use info or chunk.");
        if (args.RequireString("version") != version) return ToolResult.Fail("stale_file", "File version changed; inspect it again.");
        long offset = args.OptionalLong("offset", 0);
        int count = args.OptionalInt("count", 65536);
        if (offset < 0 || offset > size || count < 1 || count > TransferChunkBytes)
            return ToolResult.Fail("invalid_arguments", "Invalid offset or chunk count.");
        var bytes = new byte[(int)Math.Min(count, size - offset)];
        stream.Position = offset;
        ct.ThrowIfCancellationRequested();
        stream.ReadExactly(bytes);
        if (Version() != version) return ToolResult.Fail("stale_file", "File changed during read.");
        return ToolResult.Ok("Binary chunk read.", new ArtifactChunk(relative, version, offset, size,
            Convert.ToBase64String(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }
}
