using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalIdeBridge.Core;

namespace LocalIdeBridge.Execution;

/// <summary>Account-free, portable Quick Tunnel, independent of the private ChatGPT
/// tunnel. It may only expose the dedicated universal API's loopback listener.</summary>
public sealed partial class UniversalQuickTunnel(PortablePaths paths, ChildProcessSupervisor supervisor) : IDisposable
{
    private Process? _process;
    private string? _endpoint;
    public event Action? UnexpectedExit;
    private static readonly HttpClient Downloads = new() { Timeout = TimeSpan.FromMinutes(2) };
    private const long MaxBinaryBytes = 128L * 1024 * 1024;

    [GeneratedRegex(@"https://[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.trycloudflare\.com(?=$|[\s|""'])", RegexOptions.IgnoreCase)]
    private static partial Regex EndpointRegex();

    public bool IsRunning
    {
        get { try { return _process is { HasExited: false }; } catch (InvalidOperationException) { return false; } }
    }

    public static string? ParseEndpoint(string output)
    {
        var match = EndpointRegex().Match(output);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    private static string AssetName()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.Arm64 => "arm64",
            _ => throw new PlatformNotSupportedException("Universal connections require x64 or ARM64.")
        };
        return OperatingSystem.IsWindows() ? $"cloudflared-windows-{arch}.exe" :
            OperatingSystem.IsLinux() ? $"cloudflared-linux-{arch}" :
            throw new PlatformNotSupportedException("Universal connections support Windows and Linux.");
    }

    private async Task<string> EnsureBinaryAsync(CancellationToken ct)
    {
        var folder = Path.Combine(paths.ToolsDir, "universal-cloudflared");
        Directory.CreateDirectory(folder);
        string name = AssetName();
        string exe = Path.Combine(folder, name), checksum = exe + ".sha256";
        if (File.Exists(exe) && File.Exists(checksum))
        {
            var expected = (await File.ReadAllTextAsync(checksum, ct)).Trim();
            if (expected.Length == 64 && new FileInfo(exe).Length is > 0 and <= MaxBinaryBytes)
            {
                await using var existing = File.OpenRead(exe);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(existing, ct));
                if (actual == expected) return exe;
            }
        }

        // Use only the official release API and its independently published asset digest.
        using var metadata = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/cloudflare/cloudflared/releases/latest");
        metadata.Headers.UserAgent.ParseAdd("RAMCA-Universal/1.0");
        metadata.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Downloads.SendAsync(metadata, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(item => item.GetProperty("name").GetString() == name);
        if (asset.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Official cloudflared release has no executable for this architecture.");
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidOperationException("Official cloudflared release has no SHA-256 asset digest; refusing an unverified executable.");
        var size = asset.GetProperty("size").GetInt64();
        var uri = new Uri(asset.GetProperty("browser_download_url").GetString()!);
        if (size is <= 0 or > MaxBinaryBytes || uri.Scheme != "https" || uri.Host != "github.com" ||
            !uri.AbsolutePath.StartsWith("/cloudflare/cloudflared/releases/download/", StringComparison.Ordinal) ||
            !uri.AbsolutePath.EndsWith("/" + name, StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected official cloudflared asset metadata.");

        var temporary = exe + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var download = await Downloads.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            download.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await download.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += read;
                    if (total > size) throw new IOException("cloudflared download exceeds the official asset size.");
                    hash.AppendData(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                if (total != size || !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                    throw new IOException("cloudflared size or SHA-256 verification failed.");
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Move(temporary, exe, overwrite: true);
            PortablePaths.AtomicWriteAllText(checksum, digest[7..].ToLowerInvariant());
            return exe;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<string> StartAsync(string loopbackOrigin, CancellationToken ct, bool preferHttp2 = false)
    {
        if (!Uri.TryCreate(loopbackOrigin, UriKind.Absolute, out var origin) || origin.Scheme != "http" ||
            origin.Host != "127.0.0.1" || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new InvalidOperationException("Universal tunnel requires its dedicated local HTTP listener.");
        if (IsRunning && _endpoint is not null) return _endpoint;
        Stop();

        using var setupDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        setupDeadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = setupDeadline.Token;
        var exe = await EnsureBinaryAsync(token);
        // Do not let existing named-tunnel configuration or inherited credentials
        // change the destination of this account-free connection.
        var home = Path.Combine(paths.ToolsDir, "universal-cloudflared", "home");
        Directory.CreateDirectory(home);
        var psi = new ProcessStartInfo
        {
            FileName = exe, WorkingDirectory = home, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("TUNNEL_", StringComparison.OrdinalIgnoreCase) ||
                     k.StartsWith("CLOUDFLARED_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CF_", StringComparison.OrdinalIgnoreCase)).ToArray())
            psi.Environment.Remove(name);
        psi.Environment["HOME"] = home;
        psi.Environment["USERPROFILE"] = home;
        psi.Environment["XDG_CONFIG_HOME"] = home;
        foreach (var arg in new[] { "tunnel", "--no-autoupdate", "--url", loopbackOrigin, "--metrics", "127.0.0.1:0" })
            psi.ArgumentList.Add(arg);
        if (preferHttp2)
        {
            psi.ArgumentList.Add("--protocol");
            psi.ArgumentList.Add("http2");
        }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            if (!proc.Start()) throw new InvalidOperationException("cloudflared could not be started.");
            supervisor.Register(proc);
            _process = proc;
            proc.Exited += (_, _) =>
            {
                if (ReferenceEquals(Volatile.Read(ref _process), proc))
                    UnexpectedExit?.Invoke();
            };
            proc.StandardInput.Close();
            var endpoint = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = DrainAsync(proc.StandardOutput, endpoint);
            _ = DrainAsync(proc.StandardError, endpoint);
            using var readyDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            readyDeadline.CancelAfter(TimeSpan.FromSeconds(45));
            var exit = proc.WaitForExitAsync(readyDeadline.Token);
            var completed = await Task.WhenAny(endpoint.Task, exit).WaitAsync(readyDeadline.Token);
            if (completed != endpoint.Task)
                throw new InvalidOperationException("cloudflared exited before announcing a Quick Tunnel URL.");
            _endpoint = await endpoint.Task;
            if (!IsRunning) throw new InvalidOperationException("Quick Tunnel exited during startup.");
            return _endpoint;
        }
        catch
        {
            if (ReferenceEquals(_process, proc)) Stop();
            else { ChildProcessSupervisor.TryKillTree(proc); proc.Dispose(); }
            throw;
        }
    }

    private static async Task DrainAsync(StreamReader reader, TaskCompletionSource<string> endpoint)
    {
        // Never log child output: provider diagnostics may contain credentials.
        var buffer = new char[2048];
        var line = new StringBuilder(4096);
        bool overflow = false;
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory())) > 0)
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] == '\n')
                    {
                        if (!overflow && ParseEndpoint(line.ToString()) is { } url) endpoint.TrySetResult(url);
                        line.Clear();
                        overflow = false;
                    }
                    else if (!overflow)
                    {
                        if (line.Length >= 4096) overflow = true;
                        else line.Append(buffer[i]);
                    }
                }
            if (!overflow && ParseEndpoint(line.ToString()) is { } last) endpoint.TrySetResult(last);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Stop()
    {
        var proc = _process;
        _process = null;
        _endpoint = null;
        if (proc is null) return;
        try { ChildProcessSupervisor.TryKillTree(proc); }
        finally
        {
            try { supervisor.Unregister(proc.Id); } catch (InvalidOperationException) { }
            proc.Dispose();
        }
    }

    public void Dispose() => Stop();
}
