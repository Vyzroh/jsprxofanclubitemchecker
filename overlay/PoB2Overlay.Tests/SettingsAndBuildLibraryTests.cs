using PoB2Overlay.Builds;
using PoB2Overlay.Engine;
using PoB2Overlay.Models;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class SettingsAndBuildLibraryTests
{
    private const string BuildXmlV1 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <PathOfBuilding2><Build level="70" className="Monk"/></PathOfBuilding2>
        """;

    private const string BuildXmlV2 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <PathOfBuilding2><Build level="88" className="Monk"/></PathOfBuilding2>
        """;

    private sealed class FakeLuaWorker : ILuaEngineWorker
    {
        public int LoadCount { get; private set; }
        public string? LastXml { get; private set; }
        public int? LastSavedLoadoutIndex { get; private set; }

        public Task<PingResponse> PingAsync(CancellationToken ct = default)
            => Task.FromResult(new PingResponse(true, "0.1", "0_1", true));

        public Task<LoadBuildResponse> LoadBuildXmlAsync(string xml, string buildName, int? savedLoadoutIndex = null, CancellationToken ct = default)
        {
            LoadCount++;
            LastXml = xml;
            LastSavedLoadoutIndex = savedLoadoutIndex;
            var meta = new BuildMetaDto(buildName, true, 88, "Monk", "Invoker", 1, 2, false, 1,
                Array.Empty<SkillOptionDto>(), Array.Empty<LoadoutDto>(), savedLoadoutIndex ?? 1, "actual");
            return Task.FromResult(new LoadBuildResponse(true, meta, Array.Empty<SidebarStatDto>()));
        }

        public Task<EvaluateItemResponse> EvaluateItemAsync(string rawItemText, string qualityMode = "actual", CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<SetContextResponse> SetContextAsync(SetContextRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void RestoreClipboard_DefaultsToOff()
        => Assert.False(new OverlaySettings().RestoreClipboard);

    [Fact]
    public void PersistsAndRestoresLoadoutIndexPerBuildKey()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pob2_set_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store1 = new SettingsStore(tempDir);
            string key = SettingsStore.ComputeFileBuildKey(@"C:\Builds\Invoker.xml");
            store1.SetSavedLoadout(key, 3);

            var store2 = new SettingsStore(tempDir);
            Assert.Equal(3, store2.GetSavedLoadout(key));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ResolvesBuildsDirFromInjectedDocumentsFolder_AndPicksMostRecentXml()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "pob2_lib_" + Guid.NewGuid().ToString("N"));
        try
        {
            string storageDir = Path.Combine(tempRoot, "storage");
            string oneDriveDocs = Path.Combine(tempRoot, "OneDrive", "Documents");
            string buildsDir = Path.Combine(oneDriveDocs, "Path of Building (PoE2)", "Builds");
            Directory.CreateDirectory(buildsDir);

            string olderPath = Path.Combine(buildsDir, "old_warrior.xml");
            string newerPath = Path.Combine(buildsDir, "monk.xml");
            await File.WriteAllTextAsync(olderPath, BuildXmlV1);
            await File.WriteAllTextAsync(newerPath, BuildXmlV2);
            File.SetLastWriteTimeUtc(olderPath, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(newerPath, DateTime.UtcNow);

            var worker = new FakeLuaWorker();
            var store = new SettingsStore(storageDir);
            using var service = new BuildLibraryService(worker, store, new BuildImporter(), () => oneDriveDocs);

            var initial = await service.LoadInitialOrMostRecentBuildAsync();

            Assert.NotNull(initial);
            Assert.True(initial!.Ok);
            Assert.Equal("monk", initial.BuildMeta!.BuildName);
            Assert.Contains("level=\"88\"", worker.LastXml);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task FileSystemWatcher_DebouncesRapidWrites_AndReloadsActiveXml()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "pob2_fsw_" + Guid.NewGuid().ToString("N"));
        try
        {
            string storageDir = Path.Combine(tempRoot, "storage");
            string docsDir = Path.Combine(tempRoot, "Documents");
            string buildsDir = Path.Combine(docsDir, "Path of Building (PoE2)", "Builds");
            Directory.CreateDirectory(buildsDir);

            string xmlPath = Path.Combine(buildsDir, "watched.xml");
            await File.WriteAllTextAsync(xmlPath, BuildXmlV1);

            var worker = new FakeLuaWorker();
            var store = new SettingsStore(storageDir);
            using var service = new BuildLibraryService(worker, store, new BuildImporter(), () => docsDir);

            var reloadedTcs = new TaskCompletionSource<LoadBuildResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            int reloadEvents = 0;
            service.BuildReloaded += resp =>
            {
                Interlocked.Increment(ref reloadEvents);
                reloadedTcs.TrySetResult(resp);
            };

            await service.ActivateXmlFileAsync(xmlPath);
            int countBefore = worker.LoadCount;

            await File.WriteAllTextAsync(xmlPath, BuildXmlV1);
            await Task.Delay(70);
            await File.WriteAllTextAsync(xmlPath, BuildXmlV2);

            var reloaded = await reloadedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(450);

            Assert.True(reloaded.Ok);
            Assert.Equal(1, reloadEvents);
            Assert.Equal(countBefore + 1, worker.LoadCount);
            Assert.Contains("level=\"88\"", worker.LastXml);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}
