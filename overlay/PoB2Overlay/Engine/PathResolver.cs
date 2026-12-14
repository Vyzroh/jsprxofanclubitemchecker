using System.IO;

namespace PoB2Overlay.Engine;

public sealed record Pob2Paths(
    string RootDir,
    string SrcDir,
    string RuntimeDir,
    string BridgeScriptPath,
    string LuaDllPath
);

public static class PathResolver
{
    private static bool TryBuildLayout(string candidateRoot, out Pob2Paths? paths)
    {
        paths = null;
        if (string.IsNullOrWhiteSpace(candidateRoot))
        {
            return false;
        }

        string fullRoot = Path.GetFullPath(candidateRoot);
        string srcDir = Path.Combine(fullRoot, "src");
        string runtimeDir = Path.Combine(fullRoot, "runtime");
        string bridgePath = Path.Combine(srcDir, "OverlayBridge.lua");
        string luaDllPath = Path.Combine(runtimeDir, "lua51.dll");

        if (File.Exists(bridgePath) && File.Exists(luaDllPath))
        {
            paths = new Pob2Paths(fullRoot, srcDir, runtimeDir, bridgePath, luaDllPath);
            return true;
        }

        return false;
    }

    public static Pob2Paths Resolve(string? configuredRoot, string appBaseDir)
    {
        if (!string.IsNullOrWhiteSpace(configuredRoot) && TryBuildLayout(configuredRoot, out var explicitPaths))
        {
            return explicitPaths!;
        }

        string normalizedBase = Path.GetFullPath(string.IsNullOrWhiteSpace(appBaseDir) ? AppContext.BaseDirectory : appBaseDir);

        string bundledCandidate = Path.Combine(normalizedBase, "pob2");
        if (TryBuildLayout(bundledCandidate, out var bundledPaths))
        {
            return bundledPaths!;
        }

        DirectoryInfo? dir = new DirectoryInfo(normalizedBase);
        for (int depth = 0; depth <= 6 && dir is not null; depth++)
        {
            if (TryBuildLayout(dir.FullName, out var devPaths))
            {
                return devPaths!;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate PoB2 engine files (expected src\\OverlayBridge.lua and runtime\\lua51.dll) from configuredRoot='{configuredRoot ?? "<none>"}', bundled='{bundledCandidate}', or ancestors of '{normalizedBase}'.");
    }
}
