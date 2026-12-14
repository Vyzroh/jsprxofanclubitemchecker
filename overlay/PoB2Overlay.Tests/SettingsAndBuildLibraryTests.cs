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

    [Fact]
    public void RestoreClipboard_DefaultsToOff()
        => Assert.False(new OverlaySettings().RestoreClipboard);

    [Fact]
    public void OverlaySettings_SavesColorsAndHotkey_AndRepairsBadColors()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pob2_set_" + Guid.NewGuid().ToString("N"));
        try
        {
            var defaults = new OverlaySettings();
            Assert.Equal("#33FF77", defaults.PositiveColor);
            Assert.Equal("#DD0022", defaults.NegativeColor);
            Assert.Equal("Ctrl+D", defaults.ItemCheckHotkey);

            var store = new SettingsStore(tempDir);
            var s = store.Load();
            s.PositiveColor = "#00AAFF";
            s.NegativeColor = "not a color";
            s.ItemCheckHotkey = "F5";
            store.Save(s);

            var reloaded = new SettingsStore(tempDir).Load();
            Assert.Equal("#00AAFF", reloaded.PositiveColor);
            Assert.Equal("#DD0022", reloaded.NegativeColor);
            Assert.Equal("F5", reloaded.ItemCheckHotkey);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("#33ff77", "#33FF77")]
    [InlineData("  aabbcc ", "#AABBCC")]
    [InlineData("#12345", null)]
    [InlineData("#GGGGGG", null)]
    [InlineData("", null)]
    public void NormalizeColor_AcceptsOnlySixDigitHex(string input, string? expected)
        => Assert.Equal(expected, OverlaySettings.NormalizeColor(input));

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
