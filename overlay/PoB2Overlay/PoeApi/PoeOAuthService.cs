using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace PoB2Overlay.PoeApi;

/// <summary>
/// Signs in to a Path of Exile account with the OAuth 2.1 authorization code flow for public
/// clients (PKCE, S256), as described at https://www.pathofexile.com/developer/docs/authorization.
/// The browser returns to a loopback redirect URI that this app listens on once per sign-in.
/// </summary>
public sealed class PoeOAuthService
{
    public const string AuthorizeEndpoint = "https://www.pathofexile.com/oauth/authorize";
    public const string TokenEndpoint = "https://www.pathofexile.com/oauth/token";

    private readonly PoeApiConfig _config;
    private readonly PoeTokenStore _store;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public PoeOAuthService(PoeApiConfig config, PoeTokenStore store, HttpClient http)
    {
        _config = config;
        _store = store;
        _http = http;
    }

    public PoeApiConfig Config => _config;

    public PoeTokens? CurrentTokens
    {
        get
        {
            var tokens = _store.Load();
            return tokens is not null && tokens.ClientId == _config.ClientId ? tokens : null;
        }
    }

    public bool IsSignedIn
    {
        get
        {
            var t = CurrentTokens;
            if (t is null)
            {
                return false;
            }
            var now = DateTime.UtcNow;
            return t.AccessTokenExpiresUtc > now
                || (t.RefreshToken is not null && (t.RefreshTokenExpiresUtc is null || t.RefreshTokenExpiresUtc > now));
        }
    }

    public string? Username => CurrentTokens?.Username;

    public void SignOut() => _store.Clear();

    public static string CreateCodeVerifier()
        => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string CreateCodeChallenge(string verifier)
        => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public Uri BuildAuthorizeUri(string state, string codeChallenge)
    {
        var q = HttpUtility.ParseQueryString(string.Empty);
        q["client_id"] = _config.ClientId;
        q["response_type"] = "code";
        q["scope"] = PoeApiConfig.Scope;
        q["state"] = state;
        q["redirect_uri"] = _config.RedirectUri.ToString();
        q["code_challenge"] = codeChallenge;
        q["code_challenge_method"] = "S256";
        return new Uri($"{AuthorizeEndpoint}?{q}");
    }

    /// <summary>Opens the PoE sign-in page in the default browser and waits for the redirect.</summary>
    public async Task<PoeTokens> SignInAsync(CancellationToken ct = default)
    {
        if (!_config.IsConfigured)
        {
            throw new InvalidOperationException("No Path of Exile API client id is configured for this build.");
        }

        string verifier = CreateCodeVerifier();
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));

        var listener = new TcpListener(IPAddress.Loopback, _config.RedirectUri.Port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"Could not listen on {_config.RedirectUri} for the sign-in reply (is another app using port {_config.RedirectUri.Port}?).", ex);
        }

        try
        {
            Process.Start(new ProcessStartInfo(BuildAuthorizeUri(state, CreateCodeChallenge(verifier)).ToString()) { UseShellExecute = true });
            string code = await WaitForAuthorizationCodeAsync(listener, state, timeout.Token).ConfigureAwait(false);
            return await ExchangeAsync(new Dictionary<string, string>
            {
                ["client_id"] = _config.ClientId!,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = _config.RedirectUri.ToString(),
                ["scope"] = PoeApiConfig.Scope,
                ["code_verifier"] = verifier,
            }, previousUsername: null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("Sign-in timed out. Please try again.");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Returns a valid access token, refreshing it when it has expired.</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        var tokens = CurrentTokens ?? throw new PoeNotSignedInException();
        if (tokens.AccessTokenExpiresUtc > DateTime.UtcNow.AddMinutes(1))
        {
            return tokens.AccessToken;
        }

        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            tokens = CurrentTokens ?? throw new PoeNotSignedInException();
            if (tokens.AccessTokenExpiresUtc > DateTime.UtcNow.AddMinutes(1))
            {
                return tokens.AccessToken;
            }
            if (tokens.RefreshToken is null || tokens.RefreshTokenExpiresUtc <= DateTime.UtcNow)
            {
                _store.Clear();
                throw new PoeNotSignedInException();
            }

            try
            {
                var refreshed = await ExchangeAsync(new Dictionary<string, string>
                {
                    ["client_id"] = _config.ClientId!,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = tokens.RefreshToken,
                }, tokens.Username, ct).ConfigureAwait(false);
                return refreshed.AccessToken;
            }
            catch (HttpRequestException)
            {
                // Refresh tokens are single use; a rejected one means the user must sign in again.
                _store.Clear();
                throw new PoeNotSignedInException();
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public void InvalidateAccessToken()
    {
        var t = CurrentTokens;
        if (t is not null)
        {
            _store.Save(t with { AccessTokenExpiresUtc = DateTime.MinValue });
        }
    }

    private async Task<PoeTokens> ExchangeAsync(Dictionary<string, string> form, string? previousUsername, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        req.Headers.UserAgent.ParseAdd(_config.UserAgent);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Path of Exile sign-in failed ({(int)resp.StatusCode}).", null, resp.StatusCode);
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string access = root.GetProperty("access_token").GetString() ?? throw new InvalidDataException("No access token returned.");
        int expiresIn = root.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 36000;
        string? refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        string? username = root.TryGetProperty("username", out var u) ? u.GetString() : previousUsername;

        var now = DateTime.UtcNow;
        var previous = CurrentTokens;
        // Public client refresh tokens last 7 days and can't be extended by refreshing.
        DateTime? refreshExpiry = form["grant_type"] == "refresh_token" && previous?.RefreshTokenExpiresUtc is { } prevExpiry
            ? prevExpiry
            : now.AddDays(7);

        var tokens = new PoeTokens(access, now.AddSeconds(expiresIn), refresh, refresh is null ? null : refreshExpiry, username, _config.ClientId!);
        _store.Save(tokens);
        return tokens;
    }

    private static async Task<string> WaitForAuthorizationCodeAsync(TcpListener listener, string expectedState, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using var stream = client.GetStream();
            string? requestLine = await ReadRequestLineAsync(stream, ct).ConfigureAwait(false);
            var (code, error, state) = ParseCallback(requestLine);

            if (code is null && error is null)
            {
                // Not the OAuth redirect (e.g. a favicon request); keep waiting.
                await WriteResponseAsync(stream, 404, "Not found", ct).ConfigureAwait(false);
                continue;
            }

            if (!string.Equals(state, expectedState, StringComparison.Ordinal))
            {
                await WriteResponseAsync(stream, 400, "Sign-in could not be verified. Close this tab and try again from the overlay.", ct).ConfigureAwait(false);
                throw new InvalidOperationException("Sign-in reply did not match this request.");
            }

            if (error is not null)
            {
                await WriteResponseAsync(stream, 200, "Sign-in was cancelled. You can close this tab.", ct).ConfigureAwait(false);
                throw new InvalidOperationException(error == "access_denied" ? "Sign-in was cancelled." : $"Sign-in failed: {error}");
            }

            await WriteResponseAsync(stream, 200, "Signed in to Path of Exile. You can close this tab and return to the overlay.", ct).ConfigureAwait(false);
            return code!;
        }
    }

    public static (string? Code, string? Error, string? State) ParseCallback(string? requestLine)
    {
        // "GET /callback?code=...&state=... HTTP/1.1"
        if (string.IsNullOrWhiteSpace(requestLine))
        {
            return (null, null, null);
        }
        string[] parts = requestLine.Split(' ');
        if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            return (null, null, null);
        }
        int q = parts[1].IndexOf('?');
        if (q < 0)
        {
            return (null, null, null);
        }
        var query = HttpUtility.ParseQueryString(parts[1][(q + 1)..]);
        return (NullIfEmpty(query["code"]), NullIfEmpty(query["error"]), NullIfEmpty(query["state"]));
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static async Task<string?> ReadRequestLineAsync(Stream stream, CancellationToken ct)
    {
        // Read the whole request head (up to the blank line) so closing the socket doesn't reset
        // the browser's connection, then hand back only the request line.
        var buffer = new byte[16384];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            total += read;
            if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }
        }
        if (total == 0)
        {
            return null;
        }
        string head = Encoding.ASCII.GetString(buffer, 0, total);
        int nl = head.IndexOf('\n');
        return (nl >= 0 ? head[..nl] : head).TrimEnd('\r');
    }

    private static async Task WriteResponseAsync(Stream stream, int status, string message, CancellationToken ct)
    {
        string html = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>PoB2 Overlay</title></head>"
            + $"<body style=\"font-family:sans-serif;background:#12141A;color:#E6E3DC;padding:40px\"><p>{WebUtility.HtmlEncode(message)}</p></body></html>";
        byte[] body = Encoding.UTF8.GetBytes(html);
        string reason = status switch { 200 => "OK", 400 => "Bad Request", _ => "Not Found" };
        byte[] head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}

public sealed class PoeNotSignedInException : Exception
{
    public PoeNotSignedInException()
        : base("Not signed in to Path of Exile. Use \"Log in to Path of Exile\" first.")
    {
    }
}
