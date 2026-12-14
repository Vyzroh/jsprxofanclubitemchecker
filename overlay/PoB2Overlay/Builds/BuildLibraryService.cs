using System.IO;
using System.Xml;
using PoB2Overlay.Engine;
using PoB2Overlay.Models;
using PoB2Overlay.PoeApi;

namespace PoB2Overlay.Builds;

public sealed record DiscoveredBuildFile(string FullPath, string DisplayName, DateTime LastWriteTimeUtc);

public sealed class BuildLibraryService : IDisposable
{
    private readonly ILuaEngineWorker _worker;
    private readonly SettingsStore _settingsStore;
    private readonly BuildImporter _importer;
    private readonly Func<string> _documentsDirProvider;
    private readonly object _watcherGate = new();

    private readonly SemaphoreSlim _activationGate = new(1, 1);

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

    /// <summary>Set when the Path of Exile account import is available in this build.</summary>
    public PoeApiClient? PoeApi { get; set; }

    public string? ActiveBuildKey { get; private set; }

    public const string SourceXmlFile = "XmlFile";
    /// <summary>A local PoB2 build with items equipped in the overlay. The edits live in the cache, never in the PoB2 file.</summary>
    public const string SourceEditedXmlFile = "EditedXmlFile";
    public const string SourceImportedCache = "ImportedCache";
    public const string SourcePoeCharacter = "PoeCharacter";

    public string GetBuildsDirectory()
    {
        var settings = _settingsStore.Load();
        if (!string.IsNullOrWhiteSpace(settings.CustomBuildsFolderPath))
        {
            return Path.GetFullPath(settings.CustomBuildsFolderPath);
        }

        string pobUserDir = Path.Combine(_documentsDirProvider(), "Path of Building (PoE2)");
        string? fromPob = ReadPob2BuildPath(Path.Combine(pobUserDir, "Settings.xml"));
        if (fromPob is not null)
        {
            return fromPob;
        }

        return Path.Combine(pobUserDir, "Builds");
    }

    /// <summary>
    /// PoB2 lets users move their build folder (Options → "Build save path"); it is stored as
    /// &lt;Misc buildPath="..."/&gt; in Settings.xml.
    /// </summary>
    public static string? ReadPob2BuildPath(string settingsXmlPath)
    {
        try
        {
            if (!File.Exists(settingsXmlPath))
            {
                return null;
            }
            var doc = new XmlDocument { XmlResolver = null };
            using (var fs = new FileStream(settingsXmlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = XmlReader.Create(fs, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            {
                doc.Load(reader);
            }
            string? path = (doc.SelectSingleNode("//Misc") as XmlElement)?.GetAttribute("buildPath");
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            path = Path.GetFullPath(path.Trim());
            return Directory.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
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
        bool isEditedXml = string.Equals(settings.ActiveBuildSourceKind, SourceEditedXmlFile, StringComparison.OrdinalIgnoreCase);
        bool isXmlSource = isEditedXml
            || string.Equals(settings.ActiveBuildSourceKind, SourceXmlFile, StringComparison.OrdinalIgnoreCase);

        if (isEditedXml && !string.IsNullOrWhiteSpace(settings.ActiveBuildPath) && !HasLocalBuildNewerThanCache(settings))
        {
            string? edited = _settingsStore.LoadCachedBuildXml();
            if (!string.IsNullOrWhiteSpace(edited))
            {
                string fileKey = SettingsStore.ComputeFileBuildKey(settings.ActiveBuildPath);
                ActiveBuildKey = fileKey;
                string editedName = settings.ActiveBuildDisplayName ?? Path.GetFileNameWithoutExtension(settings.ActiveBuildPath);
                var loaded = await _worker.LoadBuildXmlAsync(edited, editedName, _settingsStore.GetSavedLoadout(fileKey), ct).ConfigureAwait(false);
                StartWatching(settings.ActiveBuildPath);
                return loaded;
            }
        }

        if (isXmlSource && !settings.FollowLatestLocalBuild
            && !string.IsNullOrWhiteSpace(settings.ActiveBuildPath)
            && File.Exists(settings.ActiveBuildPath))
        {
            return await ActivateXmlFileAsync(settings.ActiveBuildPath, ct).ConfigureAwait(false);
        }

        if (string.Equals(settings.ActiveBuildSourceKind, SourceImportedCache, StringComparison.OrdinalIgnoreCase)
            || string.Equals(settings.ActiveBuildSourceKind, SourcePoeCharacter, StringComparison.OrdinalIgnoreCase))
        {
            string? cached = _settingsStore.LoadCachedBuildXml();
            if (!string.IsNullOrWhiteSpace(cached))
            {
                string buildKey = SettingsStore.ComputeXmlBuildKey(cached);
                ActiveBuildKey = buildKey;
                int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);
                string name = settings.ActiveBuildDisplayName ?? "Cached Build";
                StopWatching();
                return await _worker.LoadBuildXmlAsync(cached, name, savedLoadout, ct).ConfigureAwait(false);
            }
        }

        // Newest PoB2 build in the folder; skip files that aren't PoE2 builds or can't be read.
        foreach (var candidate in DiscoverLocalBuilds())
        {
            try
            {
                return await ActivateXmlFileAsync(candidate.FullPath, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
            }
        }

        // Nothing usable yet: watch the folder so the first build saved in PoB2 is picked up.
        StartWatching(null);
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
        settings.ActiveBuildSourceKind = SourceXmlFile;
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
        settings.ActiveBuildSourceKind = SourceImportedCache;
        settings.ActiveBuildPath = imported.SourceLabel;
        settings.ActiveBuildDisplayName = imported.BuildName;
        _settingsStore.Save(settings);
        _settingsStore.SaveCachedBuildXml(imported.Xml);

        return response;
    }

    private bool HasLocalBuildNewerThanCache(OverlaySettings settings)
    {
        if (_settingsStore.CachedBuildWriteTimeUtc is not { } cachedAt)
        {
            return true;
        }
        if (File.Exists(settings.ActiveBuildPath) && File.GetLastWriteTimeUtc(settings.ActiveBuildPath) > cachedAt)
        {
            return true;
        }
        return settings.FollowLatestLocalBuild
            && DiscoverLocalBuilds().FirstOrDefault() is { } newest
            && newest.LastWriteTimeUtc > cachedAt;
    }

    /// <summary>
    /// Equips an item in the overlay's copy of the active build and remembers it. The user's PoB2 file is not
    /// modified; saving the build in PoB2 again replaces the overlay's copy.
    /// </summary>
    public async Task<EquipItemResponse> EquipItemAsync(string rawItemText, string slotName, CancellationToken ct = default)
    {
        await _activationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _worker.EquipItemAsync(rawItemText, slotName, ct).ConfigureAwait(false);
            if (!result.Ok || string.IsNullOrWhiteSpace(result.Xml))
            {
                return result;
            }

            _settingsStore.SaveCachedBuildXml(result.Xml);
            var settings = _settingsStore.Load();
            if (string.Equals(settings.ActiveBuildSourceKind, SourceXmlFile, StringComparison.OrdinalIgnoreCase))
            {
                settings.ActiveBuildSourceKind = SourceEditedXmlFile;
                _settingsStore.Save(settings);
            }
            else if (string.Equals(settings.ActiveBuildSourceKind, SourceImportedCache, StringComparison.OrdinalIgnoreCase))
            {
                // Imported builds are keyed by content, so carry the chosen loadout over to the new key.
                int? loadout = ActiveBuildKey is null ? null : _settingsStore.GetSavedLoadout(ActiveBuildKey);
                ActiveBuildKey = SettingsStore.ComputeXmlBuildKey(result.Xml);
                if (loadout is int index)
                {
                    _settingsStore.SetSavedLoadout(ActiveBuildKey, index);
                }
            }
            return result;
        }
        finally
        {
            _activationGate.Release();
        }
    }

    public bool IsPoeCharacterActive
        => string.Equals(_settingsStore.Load().ActiveBuildSourceKind, SourcePoeCharacter, StringComparison.OrdinalIgnoreCase);

    /// <summary>Downloads a PoE2 character from the official API and loads it as the active build.</summary>
    public async Task<LoadBuildResponse> ActivatePoeCharacterAsync(string characterName, CancellationToken ct = default)
    {
        var api = PoeApi ?? throw new InvalidOperationException("Path of Exile account import is not available in this build.");
        string json = await api.GetCharacterJsonAsync(characterName, ct).ConfigureAwait(false);

        await _activationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var imported = await _worker.ImportCharacterJsonAsync(json, characterName, ct).ConfigureAwait(false);
            if (!imported.Ok || string.IsNullOrWhiteSpace(imported.Xml))
            {
                throw new InvalidDataException(imported.Error ?? "PoB2 could not import this character.");
            }

            StopWatching();
            ActiveBuildKey = "poe:" + characterName.ToLowerInvariant();

            var settings = _settingsStore.Load();
            settings.ActiveBuildSourceKind = SourcePoeCharacter;
            settings.ActiveBuildPath = null;
            settings.ActiveBuildDisplayName = characterName;
            settings.PoeCharacterName = characterName;
            settings.PoeCharacterLastSyncUtc = DateTime.UtcNow;
            _settingsStore.Save(settings);
            _settingsStore.SaveCachedBuildXml(imported.Xml);

            return new LoadBuildResponse(true, imported.BuildMeta, imported.BaseStats, imported.Error);
        }
        finally
        {
            _activationGate.Release();
        }
    }

    /// <summary>
    /// Re-downloads the active PoE character if it was last synced more than <paramref name="minAge"/> ago.
    /// Returns null when nothing was done.
    /// </summary>
    public async Task<LoadBuildResponse?> SyncActivePoeCharacterAsync(TimeSpan minAge, CancellationToken ct = default)
    {
        var settings = _settingsStore.Load();
        if (PoeApi is null
            || !string.Equals(settings.ActiveBuildSourceKind, SourcePoeCharacter, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(settings.PoeCharacterName))
        {
            return null;
        }
        if (settings.PoeCharacterLastSyncUtc is { } last && DateTime.UtcNow - last < minAge)
        {
            return null;
        }

        var reloaded = await ActivatePoeCharacterAsync(settings.PoeCharacterName, ct).ConfigureAwait(false);
        BuildReloaded?.Invoke(reloaded);
        return reloaded;
    }

    /// <summary>
    /// Watches the whole PoB2 builds folder. Saves to the active file reload it; when
    /// <see cref="OverlaySettings.FollowLatestLocalBuild"/> is on, saving any other PoB2 build
    /// switches the overlay to it.
    /// </summary>
    private void StartWatching(string? activeFullPath)
    {
        lock (_watcherGate)
        {
            StopWatchingUnsafe();
            _activeXmlPath = activeFullPath;
            string dir = GetBuildsDirectory();
            if (!Directory.Exists(dir))
            {
                return;
            }

            _watcher = new FileSystemWatcher(dir, "*.xml")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = true,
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

    private void OnWatcherRenamed(object sender, RenamedEventArgs e) => OnBuildFileTouched(e.FullPath);

    private void OnWatcherEvent(object sender, FileSystemEventArgs e) => OnBuildFileTouched(e.FullPath);

    private void OnBuildFileTouched(string path)
    {
        if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool isActive = string.Equals(path, _activeXmlPath, StringComparison.OrdinalIgnoreCase);
        if (!isActive)
        {
            var settings = _settingsStore.Load();
            bool nothingLoaded = _activeXmlPath is null;
            if (!settings.FollowLatestLocalBuild && !nothingLoaded)
            {
                return;
            }
        }

        ScheduleDebouncedReload(path);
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
                if (!File.Exists(path))
                {
                    return;
                }
                LoadBuildResponse reloaded;
                if (string.Equals(path, _activeXmlPath, StringComparison.OrdinalIgnoreCase))
                {
                    string xml = await ReadFileWithRetryAsync(path, token).ConfigureAwait(false);
                    BuildImporter.ValidatePob2Xml(xml);
                    string buildName = Path.GetFileNameWithoutExtension(path);
                    string buildKey = SettingsStore.ComputeFileBuildKey(path);
                    int? savedLoadout = _settingsStore.GetSavedLoadout(buildKey);
                    reloaded = await _worker.LoadBuildXmlAsync(xml, buildName, savedLoadout, token).ConfigureAwait(false);
                    _settingsStore.SaveCachedBuildXml(xml);
                    var settings = _settingsStore.Load();
                    if (string.Equals(settings.ActiveBuildSourceKind, SourceEditedXmlFile, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.ActiveBuildSourceKind = SourceXmlFile;
                        _settingsStore.Save(settings);
                    }
                }
                else
                {
                    // A different build was saved in PoB2: switch the overlay to it.
                    reloaded = await ActivateXmlFileAsync(path, CancellationToken.None).ConfigureAwait(false);
                }
                BuildReloaded?.Invoke(reloaded);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Ignore transient partial file writes during PoB2 save and non-PoE2 files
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
        _activationGate.Dispose();
    }
}
