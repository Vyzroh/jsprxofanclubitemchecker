using System.Net;
using System.Net.Http;
using PoB2Overlay.Builds;
using PoB2Overlay.PoeApi;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class PoeApiTests
{
    [Fact]
    public void PkceChallenge_MatchesRfc7636Example()
        => Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            PoeOAuthService.CreateCodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void CodeVerifier_IsUrlSafeAndLongEnough()
    {
        string v = PoeOAuthService.CreateCodeVerifier();
        Assert.True(v.Length >= 43);
        Assert.DoesNotContain('+', v);
        Assert.DoesNotContain('/', v);
        Assert.DoesNotContain('=', v);
    }

    [Theory]
    [InlineData("GET /callback?code=abc&state=xyz HTTP/1.1", "abc", null, "xyz")]
    [InlineData("GET /callback?error=access_denied&state=xyz HTTP/1.1", null, "access_denied", "xyz")]
    [InlineData("GET /favicon.ico HTTP/1.1", null, null, null)]
    [InlineData("", null, null, null)]
    public void ParsesLoopbackCallback(string line, string? code, string? error, string? state)
        => Assert.Equal((code, error, state), PoeOAuthService.ParseCallback(line));

    [Fact]
    public void AuthorizeUri_UsesPkceAndConfiguredClient()
    {
        var config = new PoeApiConfig("myclient", new Uri("http://127.0.0.1:18732/callback"), "me@example.com", "1.2.3");
        var svc = new PoeOAuthService(config, new PoeTokenStore(Path.GetTempPath()), new HttpClient());

        string uri = svc.BuildAuthorizeUri("st", "ch").ToString();

        Assert.StartsWith(PoeOAuthService.AuthorizeEndpoint + "?", uri);
        Assert.Contains("client_id=myclient", uri);
        Assert.Contains("code_challenge_method=S256", uri);
        Assert.Contains("scope=account%3acharacters", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("redirect_uri=http%3a%2f%2f127.0.0.1%3a18732%2fcallback", uri, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("client_id=pob", uri);
    }

    [Fact]
    public void UserAgent_FollowsGggFormat()
        => Assert.Equal(
            "OAuth myclient/1.2.3 (contact: me@example.com)",
            new PoeApiConfig("myclient", new Uri(PoeApiConfig.DefaultRedirectUri), "me@example.com", "1.2.3").UserAgent);

    [Fact]
    public void Config_IsOffWithoutClientId_AndSettingsOverride()
    {
        Assert.False(PoeApiConfig.Resolve(new OverlaySettings()).IsConfigured);
        var cfg = PoeApiConfig.Resolve(new OverlaySettings { PoeApiClientId = " abc ", PoeApiRedirectUri = "https://evil.example/cb" });
        Assert.Equal("abc", cfg.ClientId);
        Assert.Equal(PoeApiConfig.DefaultRedirectUri, cfg.RedirectUri.ToString());
    }

    [Fact]
    public void RateLimit_HonoursRetryAfterOn429()
        => Assert.Equal(TimeSpan.FromSeconds(42), PoeRateLimiter.ComputeWait(HttpStatusCode.TooManyRequests,
            h => h == "Retry-After" ? "42" : null));

    [Fact]
    public void RateLimit_StopsBeforeTrippingARule()
    {
        var headers = new Dictionary<string, string>
        {
            ["X-Rate-Limit-Rules"] = "Account,Ip",
            ["X-Rate-Limit-Account"] = "5:10:60,30:300:600",
            ["X-Rate-Limit-Account-State"] = "5:10:0,6:300:0",
            ["X-Rate-Limit-Ip"] = "10:10:60",
            ["X-Rate-Limit-Ip-State"] = "1:10:0",
        };
        Assert.Equal(TimeSpan.FromSeconds(10), PoeRateLimiter.ComputeWait(HttpStatusCode.OK, h => headers.GetValueOrDefault(h)));
    }

    [Fact]
    public void RateLimit_ActiveRestrictionWins()
    {
        var headers = new Dictionary<string, string>
        {
            ["X-Rate-Limit-Rules"] = "Client",
            ["X-Rate-Limit-Client"] = "10:5:120",
            ["X-Rate-Limit-Client-State"] = "11:5:118",
        };
        Assert.Equal(TimeSpan.FromSeconds(118), PoeRateLimiter.ComputeWait(HttpStatusCode.TooManyRequests, h => headers.GetValueOrDefault(h)));
    }

    [Fact]
    public void RateLimiter_RefusesLocallyWhileBlocked()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var limiter = new PoeRateLimiter(() => now);
        using var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        resp.Headers.Add("Retry-After", "30");
        limiter.Observe(resp.StatusCode, resp.Headers);

        Assert.Throws<PoeRateLimitedException>(limiter.ThrowIfBlocked);
        now = now.AddSeconds(31);
        limiter.ThrowIfBlocked();
    }

    [Fact]
    public void CharacterList_PutsCurrentCharacterFirstAndSkipsDeleted()
    {
        const string body = """
            {"characters":[
              {"name":"Alt","class":"Sorceress","level":40,"league":"Standard"},
              {"name":"Main","class":"Invoker","level":92,"league":"Dawn","current":true},
              {"name":"Gone","class":"Warrior","level":99,"league":"Standard","deleted":true},
              {"name":"Big","class":"Titan","level":95,"league":"Dawn"}
            ]}
            """;
        var list = PoeApiClient.ParseCharacterList(body);
        Assert.Equal(new[] { "Main", "Big", "Alt" }, list.Select(c => c.Name));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Respond(request));
        }
    }

    [Fact]
    public async Task ImportingACharacter_LoadsItAndKeepsItAsTheActiveBuild()
    {
        string root = Path.Combine(Path.GetTempPath(), "pob2_poe_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(root, "storage"));
            var config = new PoeApiConfig("myclient", new Uri(PoeApiConfig.DefaultRedirectUri), "me@example.com", "1.0.0");
            var tokens = new PoeTokenStore(store.StorageDir);
            tokens.Save(new PoeTokens("tok", DateTime.UtcNow.AddHours(5), "ref", DateTime.UtcNow.AddDays(7), "Exile#1234", "myclient"));

            var handler = new StubHandler
            {
                Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"character":{"name":"Main","class":"Invoker","level":92,"equipment":[]}}""")
                }
            };
            var http = new HttpClient(handler);
            var auth = new PoeOAuthService(config, tokens, http);
            var worker = new FakeLuaWorker();
            using var service = new BuildLibraryService(worker, store, new BuildImporter(), () => Path.Combine(root, "Docs"))
            {
                PoeApi = new PoeApiClient(auth, http)
            };

            var loaded = await service.ActivatePoeCharacterAsync("Main");

            Assert.Equal("Main", loaded.BuildMeta?.BuildName);
            var req = Assert.Single(handler.Requests);
            Assert.Equal("https://api.pathofexile.com/character/poe2/Main", req.RequestUri!.ToString());
            Assert.Equal("Bearer tok", req.Headers.Authorization!.ToString());
            Assert.StartsWith("OAuth myclient/1.0.0 (contact: me@example.com)", req.Headers.UserAgent.ToString());
            Assert.Contains("\"Invoker\"", worker.LastCharacterJson);

            // Next start: the cached character loads without touching the network.
            using var restarted = new BuildLibraryService(new FakeLuaWorker(), store, new BuildImporter(), () => Path.Combine(root, "Docs"));
            var again = await restarted.LoadInitialOrMostRecentBuildAsync();
            Assert.Equal("Main", again?.BuildMeta?.BuildName);
            Assert.True(restarted.IsPoeCharacterActive);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
