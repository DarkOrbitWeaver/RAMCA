using System.Runtime.InteropServices;

namespace LocalIdeBridge.Core;

/// <summary>Linux statx has a stable kernel ABI independent of libc stat layout.</summary>
internal static class LinuxFileSafety
{
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxResult
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint LinkCount;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out StatxResult result);

    // False means a missing entry only. Everything else fails closed, including
    // FIFOs, sockets, device nodes and hardlinks that could alias protected data.
    internal static bool VerifyOrdinaryEntry(string path)
    {
        const uint typeAndLinks = 0x1 | 0x4;
        if (Statx(-100, path, 0x100 | 0x800, typeAndLinks, out var result) != 0)
        {
            if (Marshal.GetLastPInvokeError() == 2) return false;
            throw new WorkspaceViolationException($"Cannot safely inspect Linux filesystem entry: {path}");
        }
        if ((result.Mask & typeAndLinks) != typeAndLinks)
            throw new WorkspaceViolationException($"Filesystem did not supply required entry metadata: {path}");
        int type = result.Mode & 0xf000;
        if (type == 0x4000) return true; // directory
        if (type == 0x8000 && result.LinkCount == 1) return true; // ordinary file
        throw new WorkspaceViolationException($"Symbolic links, multiply-linked files and special files cannot be accessed by file tools: '{path}'.");
    }
}
