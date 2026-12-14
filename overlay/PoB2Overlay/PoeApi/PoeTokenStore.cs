using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PoB2Overlay.PoeApi;

public sealed record PoeTokens(
    string AccessToken,
    DateTime AccessTokenExpiresUtc,
    string? RefreshToken,
    DateTime? RefreshTokenExpiresUtc,
    string? Username,
    string ClientId);

/// <summary>Keeps OAuth tokens on disk encrypted for the current Windows user (DPAPI).</summary>
public sealed class PoeTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PoB2Overlay.PoeApi.v1");
    private readonly object _gate = new();
    private readonly string _path;

    public PoeTokenStore(string storageDir)
    {
        _path = Path.Combine(storageDir, "poe_account.dat");
    }

    public PoeTokens? Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
                return JsonSerializer.Deserialize<PoeTokens>(plain);
            }
            catch
            {
                return null;
            }
        }
    }

    public void Save(PoeTokens tokens)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(tokens);
            byte[] sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            string tmp = _path + ".tmp";
            File.WriteAllBytes(tmp, sealedBytes);
            File.Move(tmp, _path, overwrite: true);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
    }
}
