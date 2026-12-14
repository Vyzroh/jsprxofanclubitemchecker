using PoB2Overlay.Builds;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class EquipItemTests : IDisposable
{
    private const string BuildXml = "<PathOfBuilding2><Build level=\"70\" className=\"Monk\"/></PathOfBuilding2>";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pob2_equip_" + Guid.NewGuid().ToString("N"));
    private readonly string _docs;
    private readonly string _builds;
    private readonly SettingsStore _store;

    public EquipItemTests()
    {
        _docs = Path.Combine(_root, "Documents");
        _builds = Path.Combine(_docs, "Path of Building (PoE2)", "Builds");
        Directory.CreateDirectory(_builds);
        _store = new SettingsStore(Path.Combine(_root, "storage"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private BuildLibraryService NewService(FakeLuaWorker worker)
        => new(worker, _store, new BuildImporter(), () => _docs);

    private string WriteLocalBuild(DateTime writtenUtc)
    {
        string path = Path.Combine(_builds, "monk.xml");
        File.WriteAllText(path, BuildXml);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        return path;
    }

    private async Task<string?> XmlLoadedAfterRestart()
    {
        var worker = new FakeLuaWorker();
        using var service = NewService(worker);
        await service.LoadInitialOrMostRecentBuildAsync();
        return worker.LastXml;
    }

    [Fact]
    public async Task ImportedBuild_KeepsEquippedItemAndLoadoutAfterRestart()
    {
        using (var service = NewService(new FakeLuaWorker()))
        {
            await service.ActivateImportedCodeOrUrlAsync(BuildXml);
            _store.SetSavedLoadout(service.ActiveBuildKey!, 2);
            Assert.True((await service.EquipItemAsync("item", "Weapon 1")).Ok);
            Assert.Equal(2, _store.GetSavedLoadout(service.ActiveBuildKey!));
        }

        Assert.Equal(FakeLuaWorker.EquippedXml, await XmlLoadedAfterRestart());
    }

    [Fact]
    public async Task LocalBuild_KeepsEquippedItemAfterRestart_WithoutTouchingThePob2File()
    {
        string path = WriteLocalBuild(DateTime.UtcNow.AddMinutes(-5));
        using (var service = NewService(new FakeLuaWorker()))
        {
            await service.ActivateXmlFileAsync(path);
            await service.EquipItemAsync("item", "Weapon 1");
        }

        Assert.Equal(BuildXml, File.ReadAllText(path));
        Assert.Equal(FakeLuaWorker.EquippedXml, await XmlLoadedAfterRestart());
    }

    [Fact]
    public async Task LocalBuild_SavedAgainInPob2_ReplacesTheEditedCopy()
    {
        string path = WriteLocalBuild(DateTime.UtcNow.AddMinutes(-5));
        using (var service = NewService(new FakeLuaWorker()))
        {
            await service.ActivateXmlFileAsync(path);
            await service.EquipItemAsync("item", "Weapon 1");
        }
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        Assert.Equal(BuildXml, await XmlLoadedAfterRestart());
        Assert.Equal(BuildLibraryService.SourceXmlFile, _store.Load().ActiveBuildSourceKind);
    }

    [Fact]
    public async Task FailedEquip_LeavesTheSavedBuildAlone()
    {
        using (var service = NewService(new FakeLuaWorker { FailEquip = true }))
        {
            await service.ActivateImportedCodeOrUrlAsync(BuildXml);
            Assert.False((await service.EquipItemAsync("item", "Helmet")).Ok);
        }

        Assert.Equal(BuildXml, _store.LoadCachedBuildXml());
    }
}
