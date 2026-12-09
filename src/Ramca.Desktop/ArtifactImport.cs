using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Ramca.Desktop;

internal sealed partial class MainWindow
{
    // Owner-selected local files are not remotely readable. Only their chosen
    // bytes enter the same workspace-checked transfer and undo path.
    private async Task ImportDownloadedFiles()
    {
        if (host is null || closing || actionRunning) return;
        if (snapshot.Workspace is not { } workspace)
        {
            SetStatus("Select a trusted workspace first.", Tone.Warning);
            return;
        }
        using var picker = new OpenFileDialog
        {
            Title = "Import downloaded files into " + WorkspaceName(workspace),
            Filter = "All files (*.*)|*.*", Multiselect = true, CheckFileExists = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        string? folder = Dialogs.Ask(this, "Import files",
            "Destination folder relative to " + WorkspaceName(workspace) + ". Existing files will not be overwritten.",
            "Imports", 512, allowEmpty: true);
        if (folder is null) return;
        if (Path.IsPathRooted(folder)) { SetStatus("Choose a workspace-relative destination.", Tone.Warning); return; }
        await RunAction(async () =>
        {
            if (!Same(workspace, snapshot.Workspace))
                throw new InvalidOperationException("The selected workspace changed. Reopen Import files.");
            int completed = 0;
            foreach (string source in picker.FileNames)
            {
                string destination = Path.Combine(folder, Path.GetFileName(source)).Replace('\\', '/');
                SetStatus($"Importing {completed + 1}/{picker.FileNames.Length}: {Path.GetFileName(source)}", Tone.Accent);
                try { await ImportLocalArtifact(workspace, source, destination); }
                catch (Exception ex) { throw new IOException($"Imported {completed} file(s) before stopping at {Path.GetFileName(source)}: {ex.Message}", ex); }
                completed++;
            }
            Notify($"Imported {completed} checksum-verified file(s). Undo is available in Changes.");
        });
    }

    private async Task ImportLocalArtifact(string workspace, string source, string destination)
    {
        const int chunkSize = 1024 * 1024;
        await using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > 256L * 1024 * 1024)
            throw new InvalidOperationException("File exceeds the 256 MiB transfer limit.");
        long size = stream.Length;
        string sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, lifetime.Token));
        string id = Guid.NewGuid().ToString("N");
        JsonObject Args(string action) => new() { ["action"] = action, ["uploadId"] = id, ["path"] = destination };
        var begin = Args("begin");
        begin["sizeBytes"] = size;
        begin["sha256"] = sha;
        await Invoke(workspace, "artifact_upload", begin);
        stream.Position = 0;
        var buffer = new byte[chunkSize];
        long offset = 0;
        try
        {
            while (offset < size)
            {
                int count = (int)Math.Min(buffer.Length, size - offset);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, count), lifetime.Token);
                var chunk = Args("chunk");
                chunk["offset"] = offset;
                chunk["dataBase64"] = Convert.ToBase64String(buffer, 0, count);
                var receipt = Data(await Invoke(workspace, "artifact_upload", chunk))!;
                offset += count;
                if (receipt["nextOffset"]!.GetValue<long>() != offset)
                    throw new IOException("Unexpected transfer offset.");
            }
            var completed = Data(await Invoke(workspace, "artifact_upload", Args("finish")))!;
            if (completed["complete"]?.GetValue<bool>() != true)
                throw new IOException("Publication was not confirmed.");
        }
        catch
        {
            // Do not remove any published file: abort only discards staging.
            try { await Invoke(workspace, "artifact_upload", Args("abort")); } catch { }
            throw;
        }
    }

    internal Task SmokeImportArtifact(string source, string destination) =>
        ImportLocalArtifact(RequireWorkspace(), source, destination);
}
