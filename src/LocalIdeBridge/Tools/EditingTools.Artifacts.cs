using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    private const long ArtifactLimitBytes = 256L * 1024 * 1024;
    private const string ArtifactManifestSuffix = ".ramca-recovery.json";

    private sealed record ArtifactManifest(int Version, string OriginalPath, string ArtifactPath,
        string Sha256, long SizeBytes, DateTimeOffset PreservedAtUtc);

    // Reuse the edit journal and pending transaction recovery; no independent task database.
    public static IEnumerable<ToolDefinition> ArtifactTools(PortablePaths paths, WorkspaceGuard guard,
        StateDatabase db, Action<string>? onFileMutated)
    {
        yield return new ToolDefinition(
            "artifact_recovery", "editing",
            "Explicitly preserve one important file (including binary) with a durable checksum manifest, or restore it to a new path. No overwrites. 256 MiB limit.",
            false, false, "Creates journaled workspace files; does not remove or change the source.",
            [
                new("action", "string", "preserve | restore", Required: true, EnumValues: ["preserve", "restore"]),
                new("sourcePath", "string", "File to preserve, or recovery manifest to restore from.", Required: true),
                new("destinationPath", "string", "New file path. Preserve must target durable storage, not generated directories.", Required: true),
                new("expectedSha256", "string", "Optional known source SHA-256 for preserve.")
            ],
            (args, ctx, ct) =>
            {
                if (UniversalAgentAccess.Current is { Collaborative: true } access && !access.AllowsCapability("source_read"))
                    return Task.FromResult(ToolResult.Fail("policy_denied", "Artifact recovery requires source read and edit permission."));
                var workspace = guard.RequireActiveWorkspace();
                var action = args.RequireString("action");
                if (action is not ("preserve" or "restore"))
                    return Task.FromResult(ToolResult.Fail("invalid_arguments", "Use preserve or restore."));
                var source = guard.ResolvePath(args.RequireString("sourcePath"));
                var target = guard.ResolvePath(args.RequireString("destinationPath"), forWrite: true);
                var targetRel = guard.GetRelativePathUnix(workspace, target);
                if (File.Exists(target) || Directory.Exists(target))
                    return Task.FromResult(ToolResult.Fail("already_exists", "Recovery never overwrites an existing path."));
                string? expected = args.OptionalString("expectedSha256");
                long? expectedLength = null;
                string? manifestTarget = null;
                if (action == "preserve")
                {
                    // Never preserve the only copy in another known disposable directory.
                    var parts = targetRel.Split('/');
                    if (parts.Take(parts.Length - 1).Any(p => WorkspaceTools.DefaultIgnoredDirs.Contains(p) ||
                        p.Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                        p.Equals("Library", StringComparison.OrdinalIgnoreCase) ||
                        p.Equals("Logs", StringComparison.OrdinalIgnoreCase) ||
                        p.Equals("UserSettings", StringComparison.OrdinalIgnoreCase)))
                        return Task.FromResult(ToolResult.Fail("disposable_destination", "Choose a durable project directory, e.g. Docs/Recovery or .ramca/recovery."));
                    manifestTarget = guard.ResolvePath(targetRel + ArtifactManifestSuffix, forWrite: true);
                    if (File.Exists(manifestTarget) || Directory.Exists(manifestTarget))
                        return Task.FromResult(ToolResult.Fail("already_exists", "Recovery manifest already exists."));
                }
                else
                {
                    if (!source.EndsWith(ArtifactManifestSuffix, StringComparison.OrdinalIgnoreCase))
                        return Task.FromResult(ToolResult.Fail("invalid_manifest", "Select the preserved .ramca-recovery.json file."));
                    using var manifestStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (manifestStream.Length > 8192)
                        return Task.FromResult(ToolResult.Fail("invalid_manifest", "Recovery manifest exceeds 8 KiB."));
                    var manifest = JsonSerializer.Deserialize<ArtifactManifest>(manifestStream, AppConfig.JsonOptions);
                    if (manifest is null || manifest.Version != 1 || string.IsNullOrWhiteSpace(manifest.ArtifactPath) ||
                        manifest.Sha256 is not { Length: 64 } || !manifest.Sha256.All(char.IsAsciiHexDigit) ||
                        manifest.SizeBytes < 0 || manifest.SizeBytes > ArtifactLimitBytes)
                        return Task.FromResult(ToolResult.Fail("invalid_manifest", "Invalid recovery manifest."));
                    var artifact = guard.ResolvePath(manifest.ArtifactPath);
                    if (!string.Equals(source, artifact + ArtifactManifestSuffix, OperatingSystem.IsWindows() ?
                        StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                        return Task.FromResult(ToolResult.Fail("invalid_manifest", "Manifest must accompany its own artifact."));
                    source = artifact;
                    expected = manifest.Sha256;
                    expectedLength = manifest.SizeBytes;
                }

                // Snapshot into bounded scratch first; hash the exact published bytes.
                Directory.CreateDirectory(paths.TempDir);
                var stage = Path.Combine(paths.TempDir, "artifact-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    long length = 0;
                    using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough))
                    {
                        if (input.Length > ArtifactLimitBytes)
                            return Task.FromResult(ToolResult.Fail("artifact_limit", "File exceeds 256 MiB; use deliberate external package storage."));
                        var buffer = new byte[81920];
                        int count;
                        while ((count = input.Read(buffer)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            length += count;
                            if (length > ArtifactLimitBytes)
                                return Task.FromResult(ToolResult.Fail("artifact_limit", "File grew beyond 256 MiB."));
                            output.Write(buffer, 0, count);
                        }
                        output.Flush(flushToDisk: true);
                    }
                    var hash = ComputeFileSha256(stage);
                    if (expectedLength is not null && expectedLength != length ||
                        expected is not null && !string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
                        return Task.FromResult(ToolResult.Fail("artifact_checksum_mismatch", "Source differs from expected length or SHA-256; nothing published."));
                    ct.ThrowIfCancellationRequested();
                    if (manifestTarget is null)
                    {
                        var editId = NewEditId();
                        var failure = CommitSingleFileEdit(paths, guard, db, ctx.SessionId, workspace, targetRel, target,
                            editId, "artifact_restore", "none", hash, null, false, 0, 0,
                            () => PortablePaths.AtomicRestoreBackupFile(stage, target, "none"));
                        if (failure is not null) return Task.FromResult(failure);
                        try { onFileMutated?.Invoke(target); } catch { }
                        return Task.FromResult(ToolResult.Ok("Restored checksum-verified artifact to a new path.",
                            new { path = targetRel, sha256 = hash, sizeBytes = length, editId }));
                    }

                    var manifestRel = guard.GetRelativePathUnix(workspace, manifestTarget);
                    var receipt = new ArtifactManifest(1, guard.GetRelativePathUnix(workspace, source),
                        targetRel, hash, length, DateTimeOffset.UtcNow);
                    var manifestText = JsonSerializer.Serialize(receipt, AppConfig.JsonOptions);
                    var encoding = new UTF8Encoding(false);
                    var manifestHash = Convert.ToHexStringLower(SHA256.HashData(encoding.GetBytes(manifestText)));
                    var tx = new PatchTransaction { Id = "patch_" + Guid.NewGuid().ToString("N"), Workspace = workspace, SessionId = ctx.SessionId,
                        Items = [
                            new() { RelativePath = targetRel, EditId = NewEditId(), BeforeHash = "none", AfterHash = hash },
                            new() { RelativePath = manifestRel, EditId = NewEditId(), BeforeHash = "none", AfterHash = manifestHash }
                        ] };
                    var txPath = GetTransactionPath(paths, tx.Id);
                    PortablePaths.AtomicWriteAllText(txPath, JsonSerializer.Serialize(tx, AppConfig.JsonOptions));
                    try
                    {
                        // Same verified no-overwrite publication and crash reconciliation as ordinary edits.
                        PortablePaths.AtomicRestoreBackupFile(stage, target, "none");
                        PortablePaths.AtomicWriteAllText(manifestTarget, manifestText, encoding, "none");
                        if (ComputeFileSha256(target) != hash || ComputeFileSha256(manifestTarget) != manifestHash)
                            throw new IOException("Published artifact or manifest checksum mismatch.");
                        db.RecordEditBatch(tx.Items.Select(i => new EditJournalRecord(i.EditId, ctx.SessionId, workspace,
                            i.RelativePath, "artifact_preserve", "none", i.AfterHash, false, null, 0, 0, false, DateTimeOffset.UtcNow)).ToList());
                        tx.Committed = true;
                        PortablePaths.AtomicWriteAllText(txPath, JsonSerializer.Serialize(tx, AppConfig.JsonOptions));
                        try { File.Delete(txPath); } catch (IOException) { }
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            RecoverTransaction(paths, guard, tx, db);
                            File.Delete(txPath);
                            return Task.FromResult(ToolResult.Fail("artifact_rolled_back", "Preservation aborted: " + error.Message));
                        }
                        catch (Exception recovery)
                        {
                            return Task.FromResult(ToolResult.Fail("artifact_recovery_required",
                                "Preservation needs reconciliation; do not replay: " + recovery.Message));
                        }
                    }
                    try { onFileMutated?.Invoke(target); onFileMutated?.Invoke(manifestTarget); } catch { }
                    return Task.FromResult(ToolResult.Ok("Preserved artifact and checksum manifest in durable project storage.",
                        new { path = targetRel, manifestPath = manifestRel, sha256 = hash, sizeBytes = length, transactionId = tx.Id, editIds = tx.Items.Select(i => i.EditId) }));
                }
                finally
                {
                    if (File.Exists(stage)) try { File.Delete(stage); } catch (IOException) { }
                }
            });
    }
}
