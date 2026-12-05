using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class ReleaseLayoutTests
{
    [Fact]
    public void CheckoutReleaseUsesSeparateSharedStateWithoutChangingPortableDefaults()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "ramca-layout-" + Guid.NewGuid().ToString("N"));
        var checkout = Path.Combine(fixture, "checkout");
        var release = Path.Combine(checkout, "release");
        var appData = Path.Combine(fixture, "local");
        Directory.CreateDirectory(release);
        try
        {
            Assert.Equal(release, PortablePaths.ResolveDefaultRoot(release, appData));
            File.WriteAllText(Path.Combine(release, PortablePaths.LocalStateMarker), "");
            var state = PortablePaths.ResolveDefaultRoot(release, appData);
            Assert.StartsWith(Path.Combine(appData, "RAMCA", "instances"), state);
            Assert.Equal(state, PortablePaths.ResolveDefaultRoot(release + Path.DirectorySeparatorChar, appData));
            var paths = new PortablePaths(state);
            paths.EnsureDirectories();
            using var guard = new WorkspaceGuard(paths, new AppConfig());
            guard.ValidateTrustableDirectory(checkout);
            Assert.Throws<WorkspaceViolationException>(()=>guard.ValidateTrustableDirectory(state));
            Assert.Throws<WorkspaceViolationException>(()=>guard.ValidateTrustableDirectory(fixture));
            var template=ConnectionInstructions.BuildClientTemplateOffline("claude-desktop","http://localhost:43170",Path.Combine(release,"LocalIdeBridge.exe"),state);
            Assert.Contains(state.Replace("\\","\\\\"),template);
            Assert.Contains("LocalIdeBridge.exe",template);
        }
        finally { Directory.Delete(fixture,recursive:true); }
    }
}
