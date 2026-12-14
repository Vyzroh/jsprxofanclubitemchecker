using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace PoB2Overlay.Builds;

public sealed record ImportedBuildXml(string Xml, string BuildName, string SourceLabel);

public sealed class BuildImporter
{
    private static readonly Regex PobbinRegex = new(@"^https?://(?:www\.)?pobb\.in/([A-Za-z0-9_-]+)(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MaxrollRegex = new(@"^https?://(?:www\.)?maxroll\.gg/(?:poe2|poe)/pob/([A-Za-z0-9_-]+)(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PoeNinjaRegex = new(@"^https?://(?:www\.)?poe\.ninja/poe2/pob/([A-Za-z0-9_-]+)(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PobCodesRegex = new(@"^https?://(?:www\.)?pob\.codes/b/([A-Za-z0-9_-]+)(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _httpClient;

    public BuildImporter(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? CreateDefaultHttpClient();
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PoB2StandaloneOverlay/1.0");
        return client;
    }

    public static string DecodeShareCodeToXml(string rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            throw new InvalidDataException("Share code is empty.");
        }

        string trimmed = rawCode.Trim();
        if (trimmed.StartsWith("<", StringComparison.Ordinal))
        {
            return ValidatePob2Xml(trimmed);
        }

        string base64 = Regex.Replace(trimmed, @"\s+", "").Replace('-', '+').Replace('_', '/');
        int mod4 = base64.Length % 4;
        if (mod4 != 0)
        {
            base64 = base64.PadRight(base64.Length + (4 - mod4), '=');
        }

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("Share code is not valid Base64.", ex);
        }

        if (compressed.Length < 2)
        {
            throw new InvalidDataException("Compressed share code payload is too short.");
        }

        byte[] decompressed;
        using (var input = new MemoryStream(compressed))
        using (var output = new MemoryStream())
        {
            bool isGzip = compressed[0] == 0x1F && compressed[1] == 0x8B;
            using Stream decompressor = isGzip
                ? new GZipStream(input, CompressionMode.Decompress)
                : new ZLibStream(input, CompressionMode.Decompress);
            decompressor.CopyTo(output);
            decompressed = output.ToArray();
        }

        string xml = Encoding.UTF8.GetString(decompressed);
        return ValidatePob2Xml(xml);
    }

    public static string ValidatePob2Xml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new InvalidDataException("Decoded build XML is empty.");
        }

        if (xml.Contains("<PathOfBuilding2", StringComparison.Ordinal))
        {
            return xml;
        }

        if (xml.Contains("<PathOfBuilding", StringComparison.Ordinal))
        {
            throw new InvalidDataException("This appears to be a PoE1 <PathOfBuilding> build rather than a PoE2 <PathOfBuilding2> build.");
        }

        throw new InvalidDataException("Decoded payload does not contain a <PathOfBuilding2> root element.");
    }

    public static Uri? TryResolveBuildSiteRawUrl(string inputUrl)
    {
        if (string.IsNullOrWhiteSpace(inputUrl))
        {
            return null;
        }

        string trimmed = inputUrl.Trim();
        Match m;
        if ((m = PobbinRegex.Match(trimmed)).Success)
        {
            return new Uri($"https://pobb.in/pob/{m.Groups[1].Value}");
        }
        if ((m = MaxrollRegex.Match(trimmed)).Success)
        {
            return new Uri($"https://maxroll.gg/poe/api/pob/{m.Groups[1].Value}");
        }
        if ((m = PoeNinjaRegex.Match(trimmed)).Success)
        {
            return new Uri($"https://poe.ninja/poe2/pob/raw/{m.Groups[1].Value}");
        }
        if ((m = PobCodesRegex.Match(trimmed)).Success)
        {
            return new Uri($"https://api.pob.codes/{m.Groups[1].Value}/raw");
        }
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var direct) &&
            (direct.Scheme == Uri.UriSchemeHttp || direct.Scheme == Uri.UriSchemeHttps))
        {
            return direct;
        }

        return null;
    }

    public async Task<ImportedBuildXml> ImportFromCodeOrUrlAsync(string codeOrUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(codeOrUrl))
        {
            throw new ArgumentException("Please enter a PoB2 share code or build URL.", nameof(codeOrUrl));
        }

        string trimmed = codeOrUrl.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Uri rawUri = TryResolveBuildSiteRawUrl(trimmed)
                ?? throw new InvalidDataException($"Unsupported build URL: {trimmed}");
            using var resp = await _httpClient.GetAsync(rawUri, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string xml = DecodeShareCodeToXml(body);
            string label = $"{rawUri.Host}{rawUri.AbsolutePath}";
            return new ImportedBuildXml(xml, label, trimmed);
        }

        string decoded = DecodeShareCodeToXml(trimmed);
        return new ImportedBuildXml(decoded, "Imported Share Code", "ShareCode");
    }
}
