using System.IO;
using PoB2Overlay.Engine;
using PoB2Overlay.Models;

namespace PoB2Overlay.Builds;

public sealed record DiscoveredBuildFile(string FullPath, string DisplayName, DateTime LastWriteTimeUtc);

public sealed class BuildLibraryService : IDisposable
{
    private readonly ILuaEngineWorker _worker;
    private readonly SettingsStore _settingsStore;
    private readonly BuildImporter _importer;
    private readonly Func<string> _documentsDirProvider;
    private readonly object _watcherGate = new();

    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounceCts;
    private string? _activeXmlPath;

    public BuildLibraryService(
        ILuaEngineWorker worker,
        SettingsStore settingsStore,
        BuildImporter importer,
        Func<string>? documentsDirProvider = null)
    {
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _importer = importer ?? throw new ArgumentNullException(nameof(importer));
        _documentsDirProvider = documentsDirProvider ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
    }

    public event Action<LoadBuildResponse>? BuildReloaded;

    public string? ActiveBuildKey { get; private set; }

    public string GetBuildsDirectory()
    {
        var settings = _settingsStore.Load();
        if (!string.IsNullOrWhiteSpace(settings.CustomBuildsFolderPath))
        {
            return Path.GetFullPath(settings.CustomBuildsFolderPath);
        }

        string docs = _documentsDirProvider();
        return Path.Combine(docs, "Path of Building (PoE2)", "Builds");
    }

    public IReadOnlyList<DiscoveredBuildFile> DiscoverLocalBuilds()
    {
        string buildsDir = GetBuildsDirectory();
        if (!Directory.Exists(buildsDir))
        {
            return Array.Empty<DiscoveredBuildFile>();
        }

        return Directory.EnumerateFiles(buildsDir, "*.xml", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .Select(fi => new DiscoveredBuildFile(
                fi.FullName,
                Path.GetFileNameWithoutExtension(fi.Name),
                fi.LastWriteTimeUtc))
            .ToList();
    }

    public async Task<LoadBuildResponse?> LoadInitialOrMostRecentBuildAsync(CancellationToken ct = default)
    {
        var settings = _settingsStore.Load();
        if (string.Equals(settings.ActiveBuildSourceKind, "XmlFile", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(settings.ActiveBuildPath)
            && File.Exists(settings.ActiveBuildPath))
        {
            return await ActivateXmlFileAsync(settings.ActiveBuildPath, ct).ConfigureAwait(false);
        }

        if (string.Equals(settings.ActiveBuildSourceKind, "ImportedCache", StringComparison.OrdinalIgnoreCase))
        {
            string? cached = _settingsStore.LoadCachedBuildXml();
            if (!string.IsNullOrWhiteSpace(cached))
            {
                string buildKey = SettingsStore.ComputeXmlBuildKey(cached);
                ActiveBuildKey = buildKey;
                int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);
                string name = settings.ActiveBuildDisplayName ?? "Cached Build";
                return await _worker.LoadBuildXmlAsync(cached, name, savedLoadout, ct).ConfigureAwait(false);
            }
        }

        var local = DiscoverLocalBuilds();
        if (local.Count > 0)
        {
            return await ActivateXmlFileAsync(local[0].FullPath, ct).ConfigureAwait(false);
        }

        return null;
    }

    public async Task<LoadBuildResponse> ActivateXmlFileAsync(string xmlPath, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(xmlPath);
        string xml = await ReadFileWithRetryAsync(fullPath, ct).ConfigureAwait(false);
        BuildImporter.ValidatePob2Xml(xml);

        string buildName = Path.GetFileNameWithoutExtension(fullPath);
        string buildKey = SettingsStore.ComputeFileBuildKey(fullPath);
        ActiveBuildKey = buildKey;

        int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);
        var response = await _worker.LoadBuildXmlAsync(xml, buildName, savedLoadout, ct).ConfigureAwait(false);

        var settings = _settingsStore.Load();
        settings.ActiveBuildSourceKind = "XmlFile";
        settings.ActiveBuildPath = fullPath;
        settings.ActiveBuildDisplayName = buildName;
        _settingsStore.Save(settings);
        _settingsStore.SaveCachedBuildXml(xml);

        StartWatching(fullPath);
        return response;
    }

    public async Task<LoadBuildResponse> ActivateImportedCodeOrUrlAsync(string codeOrUrl, CancellationToken ct = default)
    {
        var imported = await _importer.ImportFromCodeOrUrlAsync(codeOrUrl, ct).ConfigureAwait(false);
        StopWatching();

        string buildKey = SettingsStore.ComputeXmlBuildKey(imported.Xml);
        ActiveBuildKey = buildKey;
        int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);

        var response = await _worker.LoadBuildXmlAsync(imported.Xml, imported.BuildName, savedLoadout, ct).ConfigureAwait(false);

        var settings = _settingsStore.Load();
        settings.ActiveBuildSourceKind = "ImportedCache";
        settings.ActiveBuildPath = imported.SourceLabel;
        settings.ActiveBuildDisplayName = imported.BuildName;
        _settingsStore.Save(settings);
        _settingsStore.SaveCachedBuildXml(imported.Xml);

        return response;
    }

    private void StartWatching(string fullPath)
    {
        lock (_watcherGate)
        {
            StopWatchingUnsafe();
            _activeXmlPath = fullPath;
            string? dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                return;
            }

            _watcher = new FileSystemWatcher(dir)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _watcher.Changed += OnWatcherEvent;
            _watcher.Created += OnWatcherEvent;
            _watcher.Renamed += OnWatcherRenamed;
        }
    }

    private void StopWatching()
    {
        lock (_watcherGate)
        {
            StopWatchingUnsafe();
        }
    }

    private void StopWatchingUnsafe()
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        _activeXmlPath = null;
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (string.Equals(e.FullPath, _activeXmlPath, StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload(e.FullPath);
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.FullPath, _activeXmlPath, StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload(e.FullPath);
        }
    }

    private void ScheduleDebouncedReload(string path)
    {
        CancellationToken token;
        lock (_watcherGate)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, token).ConfigureAwait(false);
                string xml = await ReadFileWithRetryAsync(path, token).ConfigureAwait(false);
                BuildImporter.ValidatePob2Xml(xml);
                string buildName = Path.GetFileNameWithoutExtension(path);
                string buildKey = SettingsStore.ComputeFileBuildKey(path);
                int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);
                var reloaded = await _worker.LoadBuildXmlAsync(xml, buildName, savedLoadout, token).ConfigureAwait(false);
                _settingsStore.SaveCachedBuildXml(xml);
                BuildReloaded?.Invoke(reloaded);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Ignore transient partial file writes during PoB2 save
            }
        }, token);
    }

    private static async Task<string> ReadFileWithRetryAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                return await sr.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 2)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        using var lastFs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var lastSr = new StreamReader(lastFs);
        return await lastSr.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        StopWatching();
    }
}
