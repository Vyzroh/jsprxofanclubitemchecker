using PoB2Overlay.Builds;
using PoB2Overlay.Models;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class AutoBuildDiscoveryTests : IDisposable
{
    private const string Pob2Xml = """<?xml version="1.0" encoding="UTF-8"?><PathOfBuilding2><Build level="70" className="Monk"/></PathOfBuilding2>""";
    private const string Pob1Xml = """<?xml version="1.0" encoding="UTF-8"?><PathOfBuilding><Build level="90" className="Witch"/></PathOfBuilding>""";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pob2_auto_" + Guid.NewGuid().ToString("N"));
    private readonly string _docs;
    private readonly string _builds;
    private readonly SettingsStore _store;

    public AutoBuildDiscoveryTests()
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

    private async Task<string> WriteBuild(string name, string xml, DateTime? when = null, string? dir = null)
    {
        string path = Path.Combine(dir ?? _builds, name + ".xml");
        await File.WriteAllTextAsync(path, xml);
        if (when is not null) File.SetLastWriteTimeUtc(path, when.Value);
        return path;
    }

    private static async Task<LoadBuildResponse> NextReload(BuildLibraryService service, Func<Task> trigger)
    {
        var tcs = new TaskCompletionSource<LoadBuildResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.BuildReloaded += r => tcs.TrySetResult(r);
        await trigger();
        return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Startup_SkipsNewestFileWhenItIsNotAPoe2Build()
    {
        await WriteBuild("older_monk", Pob2Xml, DateTime.UtcNow.AddHours(-1));
        await WriteBuild("newest_poe1", Pob1Xml, DateTime.UtcNow);
        var worker = new FakeLuaWorker();
        using var service = NewService(worker);

        var loaded = await service.LoadInitialOrMostRecentBuildAsync();

        Assert.Equal("older_monk", loaded?.BuildMeta?.BuildName);
    }

    [Fact]
    public async Task Startup_FollowsTheNewestSaveRatherThanTheLastActiveFile()
    {
        string old = await WriteBuild("old", Pob2Xml, DateTime.UtcNow.AddHours(-3));
        await WriteBuild("new", Pob2Xml, DateTime.UtcNow);
        var s = _store.Load();
        s.ActiveBuildSourceKind = BuildLibraryService.SourceXmlFile;
        s.ActiveBuildPath = old;
        _store.Save(s);
        using var service = NewService(new FakeLuaWorker());

        var loaded = await service.LoadInitialOrMostRecentBuildAsync();

        Assert.Equal("new", loaded?.BuildMeta?.BuildName);
    }

    [Fact]
    public async Task Startup_KeepsPinnedFileWhenFollowLatestIsOff()
    {
        string old = await WriteBuild("old", Pob2Xml, DateTime.UtcNow.AddHours(-3));
        await WriteBuild("new", Pob2Xml, DateTime.UtcNow);
        var s = _store.Load();
        s.ActiveBuildSourceKind = BuildLibraryService.SourceXmlFile;
        s.ActiveBuildPath = old;
        s.FollowLatestLocalBuild = false;
        _store.Save(s);
        using var service = NewService(new FakeLuaWorker());

        var loaded = await service.LoadInitialOrMostRecentBuildAsync();

        Assert.Equal("old", loaded?.BuildMeta?.BuildName);
    }

    [Fact]
    public async Task SavingAnotherBuildInPob2_SwitchesTheOverlayToIt()
    {
        string first = await WriteBuild("first", Pob2Xml);
        using var service = NewService(new FakeLuaWorker());
        await service.ActivateXmlFileAsync(first);

        var reloaded = await NextReload(service, () => WriteBuild("second", Pob2Xml));

        Assert.Equal("second", reloaded.BuildMeta?.BuildName);
        Assert.EndsWith("second.xml", _store.Load().ActiveBuildPath);
    }

    [Fact]
    public async Task FirstBuildSavedAfterStartup_IsPickedUp()
    {
        using var service = NewService(new FakeLuaWorker());
        Assert.Null(await service.LoadInitialOrMostRecentBuildAsync());

        var reloaded = await NextReload(service, () => WriteBuild("brand_new", Pob2Xml));

        Assert.Equal("brand_new", reloaded.BuildMeta?.BuildName);
    }

    [Fact]
    public async Task UsesCustomBuildFolderFromPob2Settings()
    {
        string custom = Path.Combine(_root, "MyBuilds");
        Directory.CreateDirectory(custom);
        await WriteBuild("custom_build", Pob2Xml, dir: custom);
        await File.WriteAllTextAsync(
            Path.Combine(_docs, "Path of Building (PoE2)", "Settings.xml"),
            $"""<?xml version="1.0" encoding="UTF-8"?><PathOfBuilding2><Misc buildPath="{custom}" /></PathOfBuilding2>""");
        using var service = NewService(new FakeLuaWorker());

        Assert.Equal(Path.GetFullPath(custom), service.GetBuildsDirectory());
        var loaded = await service.LoadInitialOrMostRecentBuildAsync();
        Assert.Equal("custom_build", loaded?.BuildMeta?.BuildName);
    }
}
