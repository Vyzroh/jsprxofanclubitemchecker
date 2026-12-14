using PoB2Overlay.Engine;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class PathResolverTests
{
    private static string CreateValidPob2Layout(string rootDir)
    {
        var srcDir = Path.Combine(rootDir, "src");
        var runtimeDir = Path.Combine(rootDir, "runtime");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(srcDir, "OverlayBridge.lua"), "-- stub");
        File.WriteAllBytes(Path.Combine(runtimeDir, "lua51.dll"), Array.Empty<byte>());
        return rootDir;
    }

    [Fact]
    public void PrefersExplicitOverride_WhenValid()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "pob2_pr_" + Guid.NewGuid().ToString("N"));
        try
        {
            var overrideDir = CreateValidPob2Layout(Path.Combine(tempRoot, "override"));
            var appBase = Path.Combine(tempRoot, "app");
            CreateValidPob2Layout(Path.Combine(appBase, "pob2"));

            var resolved = PathResolver.Resolve(overrideDir, appBase);

            Assert.Equal(Path.GetFullPath(overrideDir), resolved.RootDir);
            Assert.Equal(Path.Combine(Path.GetFullPath(overrideDir), "src", "OverlayBridge.lua"), resolved.BridgeScriptPath);
            Assert.Equal(Path.Combine(Path.GetFullPath(overrideDir), "runtime", "lua51.dll"), resolved.LuaDllPath);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void PrefersBundledPob2Dir_OverAncestorRepoDir()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "pob2_pr_" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateValidPob2Layout(tempRoot);
            var appBase = Path.Combine(tempRoot, "nested", "dist");
            var bundledPob2 = CreateValidPob2Layout(Path.Combine(appBase, "pob2"));

            var resolved = PathResolver.Resolve(null, appBase);

            Assert.Equal(Path.GetFullPath(bundledPob2), resolved.RootDir);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void WalksUpAncestors_InDevCheckoutMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "pob2_pr_" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateValidPob2Layout(tempRoot);
            var appBase = Path.Combine(tempRoot, "overlay", "PoB2Overlay", "bin", "Debug", "net7.0-windows");
            Directory.CreateDirectory(appBase);

            var resolved = PathResolver.Resolve(null, appBase);

            Assert.Equal(Path.GetFullPath(tempRoot), resolved.RootDir);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void ThrowsDirectoryNotFoundException_WithClearDiagnostic_WhenMissing()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "pob2_pr_missing_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var ex = Assert.Throws<DirectoryNotFoundException>(() => PathResolver.Resolve(null, tempRoot));
            Assert.Contains("OverlayBridge.lua", ex.Message);
            Assert.Contains("lua51.dll", ex.Message);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}
