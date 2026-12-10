using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;

namespace LocalIdeBridge.Tools;

internal sealed record UnityVersionControlStatus(int? PendingCount, string? Reason)
{
    internal static async Task<UnityVersionControlStatus> ReadAsync(
        string workspace, ProcessRunner runner, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return new(null, "client_not_supported");

        var executable = ProcessRunner.FindOnPath("cm.exe");
        if (executable is null)
            return new(null, "client_not_found");

        try
        {
            // Fixed read-only arguments. The runner still requires explicit approval for cm.
            const string prefix = "RAMCA_CHANGE:";
            var result = await runner.RunAsync("uvc", executable,
                ["status", "--all", "--noheader", "--nomergesinfo", "--format=" + prefix + "{status}"],
                workspace, timeoutSeconds: 5, ct: cancellationToken, stdoutCaptureLimit: 160_000);
            if (result.ExitCode != 0 || result.TimedOut || result.Cancelled ||
                result.StdoutCaptureTruncated || result.StdoutCapture is null)
                return new(null, "status_incomplete");

            var lines = result.StdoutCapture.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Any(line => !line.StartsWith(prefix, StringComparison.Ordinal) || line.Length == prefix.Length))
                return new(null, "unrecognized_status_output");

            return new(lines.Length, null);
        }
        catch (WorkspaceViolationException)
        {
            return new(null, "client_not_approved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new(null, "client_unavailable");
        }
    }
}
