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
        if (!OperatingSystem.IsLinux() || args.Count == 0)
        {
            PrintUsage();
            return 2;
        }
        bool reload = args.Count == 1 && args[0] == "reload-udev";
        bool editUsb = args.Count == 3 && args[0] == "edit-usb-rule" &&
            IsUsbId(args[1]) && IsUsbId(args[2]);
        if (!reload && !editUsb)
        {
            PrintUsage();
            return 2;
        }
        if (IsRoot || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Administrative actions require a normal local interactive terminal and ordinary user.");
            return 2;
        }
        if (editUsb)
        {
            // sudoedit uses an ordinary-user editor and the distribution's
            // authorization policy for the write. No caller-controlled path or
            // automatic permission grant is accepted.
            var vendor = args[1].ToLowerInvariant();
            var product = args[2].ToLowerInvariant();
            var rule = $"/etc/udev/rules.d/70-ramca-{vendor}-{product}.rules";
            const string sudoedit = "/usr/bin/sudoedit";
            if (!File.Exists(sudoedit))
            {
                Console.Error.WriteLine("The distribution's sudoedit executable is unavailable. Use its supported local administrator workflow.");
                return 2;
            }
            Console.WriteLine($"Local action: review/edit {rule}");
            Console.WriteLine($"USB match: {vendor}:{product}. RAMCA will not generate or apply any permission rule.");
            Console.WriteLine("Do not grant broad HID access or permission to unrelated devices.");
            Console.Write($"Type {vendor}:{product} to approve editing this one file: ");
            if (!string.Equals(Console.ReadLine(), $"{vendor}:{product}", StringComparison.Ordinal))
                return 2;
            var editor = new ProcessStartInfo(sudoedit) { UseShellExecute = false, WorkingDirectory = "/" };
            editor.ArgumentList.Add("--");
            editor.ArgumentList.Add(rule);
            return await RunLocalAsync(editor, ct).ConfigureAwait(false);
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
        return await RunLocalAsync(psi, ct).ConfigureAwait(false);
    }

    private static bool IsUsbId(string value) =>
        value.Length == 4 && value.All(char.IsAsciiHexDigit);

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Local interactive Linux terminal only:");
        Console.Error.WriteLine("  LocalIdeBridge admin reload-udev");
        Console.Error.WriteLine("  LocalIdeBridge admin edit-usb-rule <4-hex-vendor> <4-hex-product>");
    }

    private static async Task<int> RunLocalAsync(ProcessStartInfo psi, CancellationToken ct)
    {
        using var process = Process.Start(psi) ?? throw new IOException("Could not start the local authorization program.");
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            // The local foreground program also receives terminal Ctrl+C.
            // Never automatically retry or assume the operation did not happen.
            Console.Error.WriteLine("Administrative operation interrupted. Check its outcome locally before retrying.");
            return 130;
        }
    }
}
