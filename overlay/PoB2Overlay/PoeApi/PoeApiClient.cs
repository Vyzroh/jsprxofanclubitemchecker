using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PoB2Overlay.PoeApi;

public sealed record PoeCharacterSummary(string Name, string Class, int Level, string League);

/// <summary>Reads the signed-in account's PoE2 characters from https://api.pathofexile.com.</summary>
public sealed class PoeApiClient
{
    public const string ApiBase = "https://api.pathofexile.com";

    private readonly PoeOAuthService _auth;
    private readonly HttpClient _http;
    private readonly PoeRateLimiter _rateLimiter;

    public PoeApiClient(PoeOAuthService auth, HttpClient http, PoeRateLimiter? rateLimiter = null)
    {
        _auth = auth;
        _http = http;
        _rateLimiter = rateLimiter ?? new PoeRateLimiter();
    }

    public async Task<IReadOnlyList<PoeCharacterSummary>> ListCharactersAsync(CancellationToken ct = default)
    {
        string body = await GetAsync($"/character/{PoeApiConfig.Realm}", ct).ConfigureAwait(false);
        return ParseCharacterList(body);
    }

    /// <summary>Returns the raw JSON from GET /character/poe2/&lt;name&gt;.</summary>
    public Task<string> GetCharacterJsonAsync(string name, CancellationToken ct = default)
        => GetAsync($"/character/{PoeApiConfig.Realm}/{Uri.EscapeDataString(name)}", ct);

    public static IReadOnlyList<PoeCharacterSummary> ParseCharacterList(string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("characters", out var chars) || chars.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<PoeCharacterSummary>();
        }

        var list = new List<PoeCharacterSummary>();
        foreach (var c in chars.EnumerateArray())
        {
            string? name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }
            if (c.TryGetProperty("deleted", out var del) && del.ValueKind == JsonValueKind.True)
            {
                continue;
            }
            list.Add(new PoeCharacterSummary(
                name,
                c.TryGetProperty("class", out var cls) ? cls.GetString() ?? "?" : "?",
                c.TryGetProperty("level", out var lvl) && lvl.ValueKind == JsonValueKind.Number ? lvl.GetInt32() : 0,
                c.TryGetProperty("league", out var lg) ? lg.GetString() ?? "" : ""));
        }

        // Most recently played first (the API flags it as "current"), then highest level.
        var current = chars.EnumerateArray()
            .Where(c => c.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.True)
            .Select(c => c.GetProperty("name").GetString())
            .FirstOrDefault();
        return list
            .OrderByDescending(c => c.Name == current)
            .ThenByDescending(c => c.Level)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<string> GetAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            _rateLimiter.ThrowIfBlocked();
            string token = await _auth.GetAccessTokenAsync(ct).ConfigureAwait(false);

            using var req = new HttpRequestMessage(HttpMethod.Get, ApiBase + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.UserAgent.ParseAdd(_auth.Config.UserAgent);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            _rateLimiter.Observe(resp.StatusCode, resp.Headers);

            switch (resp.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                case HttpStatusCode.Unauthorized when attempt == 0:
                    _auth.InvalidateAccessToken();
                    continue;
                case HttpStatusCode.Unauthorized:
                    _auth.SignOut();
                    throw new PoeNotSignedInException();
                case HttpStatusCode.Forbidden:
                    throw new InvalidOperationException("Path of Exile refused access to this account's characters. Sign in again and allow character access.");
                case HttpStatusCode.NotFound:
                    throw new FileNotFoundException("That character was not found on your Path of Exile 2 account.");
                case HttpStatusCode.TooManyRequests:
                    throw new PoeRateLimitedException(PoeRateLimiter.ComputeWait(resp.StatusCode,
                        h => resp.Headers.TryGetValues(h, out var v) ? string.Join(",", v) : null));
                default:
                    throw new HttpRequestException($"Path of Exile API returned {(int)resp.StatusCode}.", null, resp.StatusCode);
            }
        }
        throw new PoeNotSignedInException();
    }
}
