using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PoB2Overlay.Builds;
using PoB2Overlay.Updates;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class UpdaterTests
{
    private static readonly AppVersion V014 = AppVersion.TryParse("0.1.4")!;

    [Theory]
    [InlineData("v0.1.4", 0, 1, 4, null)]
    [InlineData("0.2.0-beta.1", 0, 2, 0, "beta.1")]
    [InlineData("1.2", 1, 2, 0, null)]
    [InlineData("0.1.5+abc123", 0, 1, 5, null)]
    public void AppVersion_ParsesTags(string text, int major, int minor, int patch, string? pre)
        => Assert.Equal(new AppVersion(major, minor, patch, pre), AppVersion.TryParse(text));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1")]
    [InlineData("v1.x.0")]
    public void AppVersion_RejectsJunk(string text) => Assert.Null(AppVersion.TryParse(text));

    [Theory]
    [InlineData("0.1.5", "0.1.4")]
    [InlineData("0.1.10", "0.1.9")]
    [InlineData("1.0.0", "0.9.9")]
    [InlineData("0.2.0", "0.2.0-beta.2")]
    [InlineData("0.2.0-beta.10", "0.2.0-beta.2")]
    [InlineData("0.2.0-rc.1", "0.2.0-beta.1")]
    public void AppVersion_OrdersLikeSemver(string newer, string older)
        => Assert.True(AppVersion.TryParse(newer)! > AppVersion.TryParse(older)!);

    [Fact]
    public void AppVersion_Current_ComesFromTheProjectVersion()
        => Assert.True(AppVersion.Current > new AppVersion(0, 1, 0, null));

    [Fact]
    public void SelectUpdate_PicksNewestRelease_AndSkipsDraftsOlderAndUnverifiable()
    {
        string json = Releases(
            Release("v0.1.4", pre: true),
            Release("v0.1.7", draft: true),
            Release("v0.1.6", pre: true, withDigest: false, withChecksum: false),
            Release("v0.1.5", pre: true),
            Release("not-a-version", pre: true));

        var update = UpdateService.SelectUpdate(json, V014, includePrereleases: true);
        Assert.NotNull(update);
        Assert.Equal("0.1.5", update!.Version.ToString());
        Assert.True(update.IsPrerelease);
        Assert.NotNull(update.ChecksumUrl);
        Assert.Equal(new string('a', 64), update.GitHubSha256);
    }

    [Fact]
    public void SelectUpdate_HonorsPrereleaseSetting()
    {
        string json = Releases(Release("v0.1.6", pre: true), Release("v0.1.5", pre: false));
        Assert.Equal("0.1.6", UpdateService.SelectUpdate(json, V014, includePrereleases: true)!.Version.ToString());
        Assert.Equal("0.1.5", UpdateService.SelectUpdate(json, V014, includePrereleases: false)!.Version.ToString());
        Assert.Null(UpdateService.SelectUpdate(Releases(Release("v0.1.6", pre: true)), V014, includePrereleases: false));
    }

    [Fact]
    public void SelectUpdate_ReturnsNull_WhenUpToDate()
        => Assert.Null(UpdateService.SelectUpdate(Releases(Release("v0.1.4", pre: true)), V014, includePrereleases: true));

    [Theory]
    [InlineData("ABCDEF0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789  PoB2Overlay-win-x64.zip\n")]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("SHA256 (PoB2Overlay-win-x64.zip) = abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    public void ParseChecksumFile_ReadsCommonFormats(string text)
        => Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", UpdateService.ParseChecksumFile(text));

    [Fact]
    public void ParseChecksumFile_RejectsShortOrMissingHash()
    {
        Assert.Null(UpdateService.ParseChecksumFile("abc123  file.zip"));
        Assert.Null(UpdateService.ParseChecksumFile(""));
    }

    [Fact]
    public async Task DownloadAndVerify_UnpacksRelease_WhenChecksumMatches()
    {
        using var temp = new TempDir();
        byte[] zip = MakeReleaseZip();
        string sha = Sha(zip);
        var (service, _) = MakeService(temp.Path, zip, checksumText: $"{sha}  PoB2Overlay-win-x64.zip\n");

        var reports = new List<double>();
        string staged = await service.DownloadAndVerifyAsync(Update(zip.Length, sha), new SyncProgress(reports.Add));

        Assert.True(File.Exists(Path.Combine(staged, "PoB2Overlay.exe")));
        Assert.Equal("new src", File.ReadAllText(Path.Combine(staged, "pob2", "src", "Launch.lua")));
        Assert.Equal(1.0, reports.Last(), 3);
    }

    [Fact]
    public async Task DownloadAndVerify_RefusesTamperedDownload()
    {
        using var temp = new TempDir();
        byte[] zip = MakeReleaseZip();
        string wrong = new('0', 64);
        var (service, _) = MakeService(temp.Path, zip, checksumText: $"{wrong}  PoB2Overlay-win-x64.zip");

        var ex = await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAndVerifyAsync(Update(zip.Length, null)));
        Assert.Contains("checksum", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(service.UpdatesDir, "0.1.5", "staged")));
    }

    [Fact]
    public async Task DownloadAndVerify_RefusesWhenChecksumFileAndGitHubDigestDisagree()
    {
        using var temp = new TempDir();
        byte[] zip = MakeReleaseZip();
        var (service, _) = MakeService(temp.Path, zip, checksumText: Sha(zip));

        await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAndVerifyAsync(Update(zip.Length, new string('1', 64))));
    }

    [Fact]
    public async Task DownloadAndVerify_RefusesNonGitHubHosts()
    {
        using var temp = new TempDir();
        byte[] zip = MakeReleaseZip();
        var (service, _) = MakeService(temp.Path, zip, checksumText: null);
        var update = Update(zip.Length, Sha(zip), checksum: false) with { ZipUrl = new Uri("https://example.com/PoB2Overlay-win-x64.zip") };

        await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAndVerifyAsync(update));
    }

    [Fact]
    public async Task CheckAsync_SendsUserAgent_AndReadsReleases()
    {
        using var temp = new TempDir();
        var (service, handler) = MakeService(temp.Path, Array.Empty<byte>(), checksumText: null,
            releasesJson: Releases(Release("v0.1.5", pre: true)));

        var update = await service.CheckAsync(includePrereleases: true);

        Assert.Equal("0.1.5", update!.Version.ToString());
        var req = handler.Requests.Single();
        Assert.Equal("api.github.com", req.RequestUri!.Host);
        Assert.StartsWith("PoB2Overlay/0.1.4", req.Headers.UserAgent.ToString());
    }

    [Fact]
    public void ApplyFiles_ReplacesReleaseFiles_AndKeepsEverythingElse()
    {
        using var temp = new TempDir();
        string staged = Path.Combine(temp.Path, "staged");
        string install = Path.Combine(temp.Path, "install");
        Write(staged, "PoB2Overlay.exe", "new exe");
        Write(staged, "pob2/src/Launch.lua", "new src");
        Write(install, "PoB2Overlay.exe", "old exe");
        Write(install, "pob2/src/Launch.lua", "old src");
        Write(install, "pob2/src/Removed.lua", "stale");
        Write(install, "my notes.txt", "user file");

        UpdateInstaller.ApplyFiles(staged, install, Path.Combine(install, UpdateInstaller.BackupDirName));

        Assert.Equal("new exe", File.ReadAllText(Path.Combine(install, "PoB2Overlay.exe")));
        Assert.Equal("new src", File.ReadAllText(Path.Combine(install, "pob2", "src", "Launch.lua")));
        Assert.False(File.Exists(Path.Combine(install, "pob2", "src", "Removed.lua")));
        Assert.Equal("user file", File.ReadAllText(Path.Combine(install, "my notes.txt")));
    }

    [Fact]
    public void ApplyFiles_PutsOldVersionBack_WhenCopyFails()
    {
        using var temp = new TempDir();
        string staged = Path.Combine(temp.Path, "staged");
        string install = Path.Combine(temp.Path, "install");
        Write(staged, "a.dll", "new a");
        Write(staged, "b.dll", "new b");
        Write(install, "a.dll", "old a");
        Write(install, "b.dll", "old b");

        // Hold a staged file open without sharing so copying it fails part-way through the update.
        using (new FileStream(Path.Combine(staged, "b.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() =>
                UpdateInstaller.ApplyFiles(staged, install, Path.Combine(install, UpdateInstaller.BackupDirName)));
        }

        Assert.Equal("old a", File.ReadAllText(Path.Combine(install, "a.dll")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(install, "b.dll")));
    }

    [Fact]
    public void UpdateSettings_DefaultOn_AndRoundTrip()
    {
        using var temp = new TempDir();
        var defaults = new OverlaySettings();
        Assert.True(defaults.CheckForUpdates);
        Assert.True(defaults.IncludePrereleaseUpdates);

        var store = new SettingsStore(temp.Path);
        var s = store.Load();
        s.CheckForUpdates = false;
        s.IncludePrereleaseUpdates = false;
        s.SkippedUpdateVersion = "0.1.5";
        store.Save(s);

        var loaded = store.Load();
        Assert.False(loaded.CheckForUpdates);
        Assert.False(loaded.IncludePrereleaseUpdates);
        Assert.Equal("0.1.5", loaded.SkippedUpdateVersion);
    }

    // ---- helpers ----

    private static UpdateInfo Update(long size, string? ghSha, bool checksum = true) => new(
        AppVersion.TryParse("0.1.5")!, "v0.1.5", "v0.1.5", "notes", true,
        "https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/tag/v0.1.5",
        new Uri("https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/download/v0.1.5/PoB2Overlay-win-x64.zip"),
        size,
        checksum ? new Uri("https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/download/v0.1.5/PoB2Overlay-win-x64.zip.sha256") : null,
        ghSha);

    private static (UpdateService, FakeHandler) MakeService(string dir, byte[] zip, string? checksumText, string releasesJson = "[]")
    {
        var handler = new FakeHandler(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (req.RequestUri.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson) };
            if (path.EndsWith(".sha256") && checksumText is not null)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksumText) };
            if (path.EndsWith(".zip"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        return (new UpdateService(new HttpClient(handler), Path.Combine(dir, "updates"), V014), handler);
    }

    private static byte[] MakeReleaseZip()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(archive.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("PoB2Overlay.exe", "exe");
            Add("pob2/src/Launch.lua", "new src");
        }
        return ms.ToArray();
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string Releases(params object[] releases) => JsonSerializer.Serialize(releases);

    private static object Release(string tag, bool pre = false, bool draft = false, bool withDigest = true, bool withChecksum = true)
    {
        var assets = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["name"] = "PoB2Overlay-win-x64.zip",
                ["size"] = 1234,
                ["browser_download_url"] = $"https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/download/{tag}/PoB2Overlay-win-x64.zip",
                ["digest"] = withDigest ? "sha256:" + new string('a', 64) : null
            }
        };
        if (withChecksum)
        {
            assets.Add(new Dictionary<string, object?>
            {
                ["name"] = "PoB2Overlay-win-x64.zip.sha256",
                ["browser_download_url"] = $"https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/download/{tag}/PoB2Overlay-win-x64.zip.sha256"
            });
        }
        return new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["name"] = $"PoB2 Standalone Overlay {tag}",
            ["body"] = "notes",
            ["draft"] = draft,
            ["prerelease"] = pre,
            ["html_url"] = $"https://github.com/Vyzroh/jsprxofanclubitemchecker/releases/tag/{tag}",
            ["assets"] = assets
        };
    }

    private static void Write(string root, string rel, string text)
    {
        string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Encoding.UTF8);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var resp = _respond(request);
            resp.RequestMessage = request;
            return Task.FromResult(resp);
        }
    }

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public SyncProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pob2_upd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
