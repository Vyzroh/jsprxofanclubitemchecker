using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PoB2Overlay.Builds;

public sealed class OverlaySettings
{
    public string? Pob2RootPath { get; set; }
    public string? CustomBuildsFolderPath { get; set; }
    public string ActiveBuildSourceKind { get; set; } = "None";
    public string? ActiveBuildPath { get; set; }
    public string? ActiveBuildDisplayName { get; set; }
    public string QualityMode { get; set; } = "actual";
    public string EquippedQualityMode { get; set; } = "actual";
    public bool RestoreClipboard { get; set; }
    public bool ShowChangedStatsOnly { get; set; }
    public bool FollowLatestLocalBuild { get; set; } = true;

    // Overlay settings window (cog in the overlay header).
    public const string DefaultPositiveColor = "#33FF77";
    public const string DefaultNegativeColor = "#DD0022";
    public string PositiveColor { get; set; } = DefaultPositiveColor;
    public string NegativeColor { get; set; } = DefaultNegativeColor;
    public string ItemCheckHotkey { get; set; } = "Ctrl+D";

    // Updates from the GitHub releases page. Every release so far is a pre-release, so they're included by default.
    public bool CheckForUpdates { get; set; } = true;
    public bool IncludePrereleaseUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>Returns the color as "#RRGGBB", or null when it isn't a 6-digit hex color.</summary>
    public static string? NormalizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        string hex = value.Trim().TrimStart('#');
        return hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "#" + hex.ToUpperInvariant() : null;
    }

    // Path of Exile account import (official API, public OAuth client with PKCE).
    // Client id / redirect URI / contact override the values baked into the release build.
    public string? PoeApiClientId { get; set; }
    public string? PoeApiRedirectUri { get; set; }
    public string? PoeApiContact { get; set; }
    public string? PoeAccountName { get; set; }
    public string? PoeCharacterName { get; set; }
    public DateTime? PoeCharacterLastSyncUtc { get; set; }
    public List<string> AllowlistedProcesses { get; set; } = new()
    {
        "PathOfExileSteam.exe",
        "PathOfExile.exe",
        "PathOfExile_x64.exe",
        "PathOfExile2.exe",
        "PathOfExile_x64Steam.exe"
    };
    public Dictionary<string, int> LoadoutIndexByBuildKey { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _settingsPath;
    private readonly string _cachedBuildPath;

    public SettingsStore(string? storageDir = null)
    {
        StorageDir = string.IsNullOrWhiteSpace(storageDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PoB2Overlay")
            : Path.GetFullPath(storageDir);

        _settingsPath = Path.Combine(StorageDir, "settings.json");
        _cachedBuildPath = Path.Combine(StorageDir, "last_build.xml");
    }

    public string StorageDir { get; }

    public OverlaySettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_settingsPath))
            {
                return new OverlaySettings();
            }

            try
            {
                string json = File.ReadAllText(_settingsPath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<OverlaySettings>(json, JsonOptions) ?? new OverlaySettings();
                loaded.LoadoutIndexByBuildKey = new Dictionary<string, int>(
                    loaded.LoadoutIndexByBuildKey ?? new Dictionary<string, int>(),
                    StringComparer.OrdinalIgnoreCase);
                loaded.PositiveColor = OverlaySettings.NormalizeColor(loaded.PositiveColor) ?? OverlaySettings.DefaultPositiveColor;
                loaded.NegativeColor = OverlaySettings.NormalizeColor(loaded.NegativeColor) ?? OverlaySettings.DefaultNegativeColor;
                if (string.IsNullOrWhiteSpace(loaded.ItemCheckHotkey))
                {
                    loaded.ItemCheckHotkey = "Ctrl+D";
                }
                if (loaded.AllowlistedProcesses is null || loaded.AllowlistedProcesses.Count == 0)
                {
                    loaded.AllowlistedProcesses = new OverlaySettings().AllowlistedProcesses;
                }
                return loaded;
            }
            catch
            {
                return new OverlaySettings();
            }
        }
    }

    public void Save(OverlaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            Directory.CreateDirectory(StorageDir);
            string tempPath = _settingsPath + ".tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
    }

    public void SaveCachedBuildXml(string xml)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(StorageDir);
            string tempPath = _cachedBuildPath + ".tmp";
            File.WriteAllText(tempPath, xml, Encoding.UTF8);
            File.Move(tempPath, _cachedBuildPath, overwrite: true);
        }
    }

    public string? LoadCachedBuildXml()
    {
        lock (_gate)
        {
            return File.Exists(_cachedBuildPath) ? File.ReadAllText(_cachedBuildPath, Encoding.UTF8) : null;
        }
    }

    /// <summary>When the cached build was last written, or null when there is none.</summary>
    public DateTime? CachedBuildWriteTimeUtc
        => File.Exists(_cachedBuildPath) ? File.GetLastWriteTimeUtc(_cachedBuildPath) : null;

    public static string ComputeFileBuildKey(string xmlPath)
        => "file:" + Path.GetFullPath(xmlPath).ToLowerInvariant();

    public static string ComputeXmlBuildKey(string xmlContent)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(xmlContent));
        return "sha256:" + Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    public int? GetSavedLoadout(string buildKey)
    {
        var settings = Load();
        return settings.LoadoutIndexByBuildKey.TryGetValue(buildKey, out int idx) ? idx : null;
    }

    public void SetSavedLoadout(string buildKey, int loadoutIndex)
    {
        lock (_gate)
        {
            var settings = Load();
            settings.LoadoutIndexByBuildKey[buildKey] = loadoutIndex;
            Save(settings);
        }
    }
}
