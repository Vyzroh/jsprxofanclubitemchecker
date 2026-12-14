using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoB2Overlay.Updates;

/// <summary>A newer release found on the GitHub releases page.</summary>
public sealed record UpdateInfo(
    AppVersion Version,
    string Tag,
    string Name,
    string Notes,
    bool IsPrerelease,
    string HtmlUrl,
    Uri ZipUrl,
    long ZipSize,
    Uri? ChecksumUrl,
    string? GitHubSha256);

/// <summary>
/// Checks https://github.com/Vyzroh/jsprxofanclubitemchecker/releases for a newer overlay build, downloads
/// its zip, checks it against the SHA-256 published with the release and unpacks it for <see cref="UpdateInstaller"/>.
/// </summary>
public sealed partial class UpdateService
{
    public const string RepoOwner = "Vyzroh";
    public const string RepoName = "jsprxofanclubitemchecker";
    public const string ZipAssetName = "PoB2Overlay-win-x64.zip";
    public const string ChecksumAssetName = ZipAssetName + ".sha256";
    public const string ExeName = "PoB2Overlay.exe";
    public static readonly string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private static readonly Uri ReleasesApiUrl = new($"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases?per_page=30");

    // Release downloads are served from github.com and redirected to GitHub's asset storage.
    private static readonly string[] AllowedDownloadHosts =
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    private readonly HttpClient _http;
    private readonly AppVersion _currentVersion;

    public UpdateService(HttpClient http, string updatesDir, AppVersion? currentVersion = null)
    {
        _http = http;
        UpdatesDir = updatesDir;
        _currentVersion = currentVersion ?? AppVersion.Current;
    }

    public string UpdatesDir { get; }

    public AppVersion CurrentVersion => _currentVersion;

    public string UserAgent => $"PoB2Overlay/{_currentVersion} (+https://github.com/{RepoOwner}/{RepoName})";

    /// <summary>Returns the newest release above the running version, or null when the overlay is up to date.</summary>
    public async Task<UpdateInfo?> CheckAsync(bool includePrereleases, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesApiUrl);
        AddHeaders(req);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new UpdateException(resp.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "GitHub is limiting update checks right now. Try again later."
                : $"GitHub answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        }
        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return SelectUpdate(json, _currentVersion, includePrereleases);
    }

    /// <summary>Picks the newest usable release from a GitHub "list releases" response.</summary>
    public static UpdateInfo? SelectUpdate(string releasesJson, AppVersion current, bool includePrereleases)
    {
        using var doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        UpdateInfo? best = null;
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (Bool(rel, "draft"))
            {
                continue;
            }
            bool pre = Bool(rel, "prerelease");
            if (pre && !includePrereleases)
            {
                continue;
            }
            string tag = Str(rel, "tag_name") ?? "";
            var version = AppVersion.TryParse(tag);
            if (version is null || !(version > current) || (best is not null && !(version > best.Version)))
            {
                continue;
            }

            JsonElement? zip = null;
            JsonElement? sum = null;
            if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string? name = Str(asset, "name");
                    if (string.Equals(name, ZipAssetName, StringComparison.OrdinalIgnoreCase)) zip = asset;
                    else if (string.Equals(name, ChecksumAssetName, StringComparison.OrdinalIgnoreCase)) sum = asset;
                }
            }
            if (zip is null || !Uri.TryCreate(Str(zip.Value, "browser_download_url"), UriKind.Absolute, out var zipUrl))
            {
                continue;
            }

            string? digest = Str(zip.Value, "digest");
            string? ghSha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? NormalizeSha256(digest["sha256:".Length..])
                : null;
            Uri? sumUrl = sum is not null && Uri.TryCreate(Str(sum.Value, "browser_download_url"), UriKind.Absolute, out var u) ? u : null;
            if (ghSha is null && sumUrl is null)
            {
                // Nothing to check the download against: don't offer it.
                continue;
            }

            best = new UpdateInfo(
                version,
                tag,
                Str(rel, "name") is { Length: > 0 } n ? n : tag,
                Str(rel, "body") ?? "",
                pre,
                Str(rel, "html_url") ?? ReleasesPageUrl,
                zipUrl,
                zip.Value.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long size) ? size : 0,
                sumUrl,
                ghSha);
        }
        return best;
    }

    /// <summary>
    /// Downloads the release zip, checks its SHA-256, and unpacks it. Returns the folder holding the new build.
    /// </summary>
    public async Task<string> DownloadAndVerifyAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string versionDir = Path.Combine(UpdatesDir, SafeDirName(update.Version.ToString()));
        if (Directory.Exists(versionDir))
        {
            Directory.Delete(versionDir, recursive: true);
        }
        Directory.CreateDirectory(versionDir);

        string? expected = null;
        if (update.ChecksumUrl is not null)
        {
            string sumText = await GetStringAsync(update.ChecksumUrl, ct).ConfigureAwait(false);
            expected = ParseChecksumFile(sumText)
                ?? throw new UpdateException("The checksum published with this release could not be read.");
        }
        if (update.GitHubSha256 is not null)
        {
            if (expected is not null && !string.Equals(expected, update.GitHubSha256, StringComparison.Ordinal))
            {
                throw new UpdateException("The checksum file does not match the checksum GitHub lists for the download.");
            }
            expected ??= update.GitHubSha256;
        }
        if (expected is null)
        {
            throw new UpdateException("This release has no checksum, so the download can't be checked.");
        }

        string zipPath = Path.Combine(versionDir, ZipAssetName);
        string actual = await DownloadFileAsync(update.ZipUrl, zipPath, update.ZipSize, progress, ct).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            TryDelete(zipPath);
            throw new UpdateException("The download is damaged or was changed: its checksum doesn't match the release. Nothing was installed.");
        }

        string stagedDir = Path.Combine(versionDir, "staged");
        ZipFile.ExtractToDirectory(zipPath, stagedDir);
        if (!File.Exists(Path.Combine(stagedDir, ExeName)))
        {
            throw new UpdateException($"The downloaded release has no {ExeName}. Nothing was installed.");
        }
        TryDelete(zipPath);
        return stagedDir;
    }

    /// <summary>Removes downloads left behind by earlier updates. Best effort.</summary>
    public void CleanUpOldDownloads()
    {
        try
        {
            if (Directory.Exists(UpdatesDir))
            {
                Directory.Delete(UpdatesDir, recursive: true);
            }
        }
        catch
        {
            // A file can still be in use right after an update; it's removed next time.
        }
    }

    /// <summary>Reads the hash from "&lt;sha256&gt;  &lt;file&gt;" (sha256sum / Get-FileHash style) text.</summary>
    public static string? ParseChecksumFile(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var m = Sha256Regex().Match(text);
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    public static async Task<string> ComputeSha256Async(Stream stream, CancellationToken ct = default)
    {
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task<string> DownloadFileAsync(Uri url, string path, long expectedSize, IProgress<double>? progress, CancellationToken ct)
    {
        EnsureAllowedHost(url);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddHeaders(req);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        EnsureAllowedHost(resp.RequestMessage?.RequestUri ?? url);
        if (!resp.IsSuccessStatusCode)
        {
            throw new UpdateException($"The download failed: GitHub answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        }

        long total = resp.Content.Headers.ContentLength ?? expectedSize;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total > 0)
                {
                    progress?.Report(Math.Min(1.0, (double)done / total));
                }
            }
            if (expectedSize > 0 && done != expectedSize)
            {
                throw new UpdateException("The download ended early. Try again.");
            }
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private async Task<string> GetStringAsync(Uri url, CancellationToken ct)
    {
        EnsureAllowedHost(url);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddHeaders(req);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        EnsureAllowedHost(resp.RequestMessage?.RequestUri ?? url);
        if (!resp.IsSuccessStatusCode)
        {
            throw new UpdateException($"Could not get the release checksum: GitHub answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        }
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private void AddHeaders(HttpRequestMessage req)
    {
        req.Headers.UserAgent.ParseAdd(UserAgent);
    }

    private static void EnsureAllowedHost(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !AllowedDownloadHosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase))
        {
            throw new UpdateException($"Refusing to download from {url.Host}: updates only come from GitHub over HTTPS.");
        }
    }

    private static string? NormalizeSha256(string value)
    {
        string v = value.Trim().ToLowerInvariant();
        return v.Length == 64 && v.All(Uri.IsHexDigit) ? v : null;
    }

    private static string SafeDirName(string name)
        => string.Concat(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_'));

    private static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    [GeneratedRegex(@"(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])")]
    private static partial Regex Sha256Regex();
}

public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
}
