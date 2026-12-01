using System.Security.Cryptography;
using LocalIdeBridge.Core;

namespace LocalIdeBridge.Execution;

internal static class CloudflarePortableInstaller
{
    // Pin the official Linux asset; never run a downloaded program before verification.
    private const string Asset = "https://github.com/cloudflare/cloudflared/releases/download/2026.11.2/cloudflared-linux-amd64";
    private const string Sha256 = "56f13335143ec0e22772963290683a84a04114a35ec64cbc794a4d39ff9bb8cf";

    public static async Task<string> InstallLinuxX64Async(PortablePaths paths, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
            System.Runtime.InteropServices.Architecture.X64)
            throw new PlatformNotSupportedException("Install cloudflared for this platform manually in RAMCA/tools/.");
        paths.EnsureDirectories();
        var target = Path.Combine(paths.ToolsDir, "cloudflared");
        if (LinuxFileSafety.VerifyOrdinaryEntry(target))
            throw new IOException("cloudflared already exists; inspect its permissions before retrying.");
        var staging = Path.Combine(paths.ToolsDir, $".cloudflared-{Guid.NewGuid():N}.tmp");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        try
        {
            using var http = new HttpClient();
            using var response = await http.GetAsync(Asset, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long bytes = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    bytes += read;
                    if (bytes > 64L * 1024 * 1024)
                        throw new InvalidDataException("cloudflared download exceeds the size limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            await using (var input = File.OpenRead(staging))
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                if (!actual.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("cloudflared SHA-256 mismatch. Download rejected.");
            }
            File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Move(staging, target, overwrite: false);
            return target;
        }
        finally
        {
            try { File.Delete(staging); } catch (IOException) { }
        }
    }
}
