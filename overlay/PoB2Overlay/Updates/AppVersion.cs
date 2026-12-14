using System.Reflection;

namespace PoB2Overlay.Updates;

/// <summary>
/// A release version such as "0.1.4" or "0.2.0-beta.1", parsed from a git tag ("v0.1.4") or the
/// assembly's informational version. Compares by semantic-versioning rules.
/// </summary>
public sealed record AppVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<AppVersion>
{
    public static AppVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }
        int plus = s.IndexOf('+');
        if (plus >= 0)
        {
            s = s[..plus];
        }

        string? pre = null;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
            if (pre.Length == 0)
            {
                return null;
            }
        }

        string[] parts = s.Split('.');
        if (parts.Length is < 2 or > 4)
        {
            return null;
        }
        var nums = new int[3];
        for (int i = 0; i < Math.Min(parts.Length, 3); i++)
        {
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out nums[i]))
            {
                return null;
            }
        }
        return new AppVersion(nums[0], nums[1], nums[2], pre);
    }

    /// <summary>The version this build was published as (set with -p:Version=... in the release script).</summary>
    public static AppVersion Current { get; } = FromAssembly(typeof(AppVersion).Assembly);

    public static AppVersion FromAssembly(Assembly asm)
    {
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return TryParse(info)
            ?? (asm.GetName().Version is { } v ? new AppVersion(v.Major, v.Minor, Math.Max(v.Build, 0), null) : new AppVersion(0, 0, 0, null));
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // A final release ranks above any pre-release of the same version.
        if (PreRelease is null) return other.PreRelease is null ? 0 : 1;
        if (other.PreRelease is null) return -1;

        string[] a = PreRelease.Split('.');
        string[] b = other.PreRelease.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool aNum = int.TryParse(a[i], out int an);
            bool bNum = int.TryParse(b[i], out int bn);
            c = (aNum, bNum) switch
            {
                (true, true) => an.CompareTo(bn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i])
            };
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;

    public override string ToString() => PreRelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}
