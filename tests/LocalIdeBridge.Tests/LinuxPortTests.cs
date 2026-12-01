using System.Diagnostics;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class LinuxPortTests
{
    [Fact]
    public async Task AncestorSymlinkCannotAliasPortableState()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var alias = Path.Combine(sandbox.BaseDir, "alias");
        Directory.CreateSymbolicLink(alias, sandbox.PortableDir);
        Assert.Throws<WorkspaceViolationException>(() =>
            sandbox.Host.Guard.ValidateTrustableDirectory(Path.Combine(alias, "data")));
        Assert.Throws<WorkspaceViolationException>(() =>
            sandbox.Host.Guard.ValidateTrustableDirectory(Path.Combine(alias, "missing")));
    }

    [Fact]
    public async Task HomeStyleAncestorAliasRemainsUsable()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var alias = Path.Combine(sandbox.BaseDir, "home-alias");
        Directory.CreateSymbolicLink(alias, sandbox.OutsideDir);
        var project = Path.Combine(alias, "project");
        Directory.CreateDirectory(project);
        sandbox.Host.Guard.ValidateTrustableDirectory(project);
        var full = sandbox.Host.Guard.ResolvePath("note.txt", forWrite: true, explicitWorkspace: project);
        File.WriteAllText(full, "ok");
        Assert.Equal("ok", File.ReadAllText(Path.Combine(sandbox.OutsideDir, "project", "note.txt")));
    }

    [Fact]
    public void AtomicReplacementPreservesExecutableMode()
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateTempSubdirectory("ramca-mode-");
        try
        {
            var file = Path.Combine(dir.FullName, "script");
            File.WriteAllText(file, "old");
            const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.SetUnixFileMode(file, mode);
            PortablePaths.AtomicWriteAllText(file, "new");
            Assert.Equal(mode, File.GetUnixFileMode(file));
            Assert.Equal("new", File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task TrustedAncestorCannotRetargetWorkspace()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var alias = Path.Combine(sandbox.BaseDir, "home");
        var first = Path.Combine(sandbox.OutsideDir, "first");
        var second = Path.Combine(sandbox.OutsideDir, "second");
        Directory.CreateDirectory(Path.Combine(first, "project"));
        Directory.CreateDirectory(Path.Combine(second, "project"));
        Directory.CreateSymbolicLink(alias, first);
        var project = Path.Combine(alias, "project");
        sandbox.Config.AddTrustedWorkspace(project, "aliased");
        sandbox.Host.Guard.ValidateTrustableDirectory(project);
        Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, second);
        Assert.Throws<WorkspaceViolationException>(() => sandbox.Host.Guard.ValidateTrustableDirectory(project));
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MakeFifo(string path, uint mode);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int MakeHardLink(string source, string destination);

    [Fact]
    public async Task SpecialFilesAndHardLinksAreRejectedBeforeOpening()
    {
        if (!OperatingSystem.IsLinux()) return;
        await using var sandbox = await TestSandbox.CreateAsync(startListener: false);
        var fifo = Path.Combine(sandbox.WorkspaceDir, "pipe");
        var link = Path.Combine(sandbox.WorkspaceDir, "linked.txt");
        Assert.Equal(0, MakeFifo(fifo, 384));
        Assert.Equal(0, MakeHardLink(Path.Combine(sandbox.OutsideDir, "private.txt"), link));
        Assert.Throws<WorkspaceViolationException>(() => sandbox.Host.Guard.ResolvePath("pipe"));
        Assert.Throws<WorkspaceViolationException>(() => sandbox.Host.Guard.ResolvePath("linked.txt"));
        Assert.False(sandbox.Host.Guard.IsSafeEntryInsideWorkspace(sandbox.WorkspaceDir, fifo));
        Assert.False(sandbox.Host.Guard.IsSafeEntryInsideWorkspace(sandbox.WorkspaceDir, link));
    }

    [Fact]
    public async Task MissingExecutableDoesNotFallBackToAmbientPath()
    {
        if (!OperatingSystem.IsLinux()) return;
        const string name = "ramca-missing-tool-78ea9b31";
        await using var sandbox = await TestSandbox.CreateAsync(c => c.Autonomy.AllowedExecutables.Add(name), startListener: false);
        await Assert.ThrowsAsync<FileNotFoundException>(() => sandbox.Host.Runner.RunAsync("test", name, []));
    }

    [Fact]
    public async Task NativeSupervisorPreservesArgumentsAndExitCode()
    {
        if (!OperatingSystem.IsLinux()) return;
        var psi = new ProcessStartInfo("/bin/bash") { UseShellExecute = false, RedirectStandardOutput = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("printf '%s' \"$1\"; exit 17");
        psi.ArgumentList.Add("_");
        psi.ArgumentList.Add("a b; $c");
        ChildProcessSupervisor.PrepareStart(psi);
        using var process = Process.Start(psi)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("a b; $c", output);
        Assert.Equal(17, process.ExitCode);
    }
}
