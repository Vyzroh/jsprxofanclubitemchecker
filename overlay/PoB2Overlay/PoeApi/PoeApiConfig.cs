using System.Reflection;
using PoB2Overlay.Builds;

namespace PoB2Overlay.PoeApi;

/// <summary>
/// Settings for the official Path of Exile API (https://www.pathofexile.com/developer/docs).
/// The client id must belong to an OAuth application registered with Grinding Gear Games as a
/// public client. It is baked into a release with <c>-p:PoeApiClientId=...</c> or set in settings.json.
/// </summary>
public sealed record PoeApiConfig(string? ClientId, Uri RedirectUri, string Contact, string AppVersion)
{
    public const string DefaultRedirectUri = "http://127.0.0.1:18732/callback";
    public const string DefaultContact = "https://github.com/Vyzroh/jsprxofanclubitemchecker";
    public const string Scope = "account:characters";
    public const string Realm = "poe2";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);

    /// <summary>User-Agent format required by GGG: "OAuth {clientId}/{version} (contact: {contact})".</summary>
    public string UserAgent => $"OAuth {ClientId}/{AppVersion} (contact: {Contact})";

    public static PoeApiConfig Resolve(OverlaySettings settings)
    {
        var asm = typeof(PoeApiConfig).Assembly;
        string? Meta(string key) => asm.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : null;

        string? clientId = FirstNonEmpty(settings.PoeApiClientId, Meta("PoeApiClientId"));
        string redirect = FirstNonEmpty(settings.PoeApiRedirectUri, Meta("PoeApiRedirectUri")) ?? DefaultRedirectUri;
        string contact = FirstNonEmpty(settings.PoeApiContact, Meta("PoeApiContact")) ?? DefaultContact;
        string version = asm.GetName().Version is { } ver ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.0.0";

        if (!Uri.TryCreate(redirect, UriKind.Absolute, out var redirectUri) || !redirectUri.IsLoopback || redirectUri.Scheme != Uri.UriSchemeHttp)
        {
            redirectUri = new Uri(DefaultRedirectUri);
        }

        return new PoeApiConfig(clientId?.Trim(), redirectUri, contact.Trim(), version);
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
