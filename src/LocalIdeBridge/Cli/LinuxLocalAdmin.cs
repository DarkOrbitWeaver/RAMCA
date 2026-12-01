using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LocalIdeBridge.Cli;

/// <summary>Fixed local owner actions; deliberately not a ToolDefinition or network endpoint.</summary>
internal static class LinuxLocalAdmin
{
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    public static bool IsRoot => OperatingSystem.IsLinux() && GetEffectiveUserId() == 0;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || args.Count != 1 || args[0] != "reload-udev")
        {
            Console.Error.WriteLine("Usage (Linux local terminal only): LocalIdeBridge admin reload-udev");
            return 2;
        }
        if (IsRoot || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Administrative actions require a normal local interactive terminal and ordinary user.");
            return 2;
        }
        const string pkexec = "/usr/bin/pkexec";
        const string udevadm = "/usr/bin/udevadm";
        if (!File.Exists(pkexec) || !File.Exists(udevadm))
        {
            Console.Error.WriteLine("The distribution's polkit or udevadm executable is unavailable.");
            return 2;
        }
        Console.WriteLine("Local administrative action: reload existing udev rules.");
        Console.WriteLine("Command: /usr/bin/udevadm control --reload-rules");
        Console.WriteLine("No rules or hardware will be changed by RAMCA.");
        Console.Write("Type reload-udev to approve this operation: ");
        if (!string.Equals(Console.ReadLine(), "reload-udev", StringComparison.Ordinal))
            return 2;

        var psi = new ProcessStartInfo(pkexec) { UseShellExecute = false, WorkingDirectory = "/" };
        psi.ArgumentList.Add(udevadm);
        psi.ArgumentList.Add("control");
        psi.ArgumentList.Add("--reload-rules");
        using var process = Process.Start(psi) ?? throw new IOException("Could not start polkit.");
        // Do not replay an operation on cancellation or try to override polkit.
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return process.ExitCode;
    }
}
