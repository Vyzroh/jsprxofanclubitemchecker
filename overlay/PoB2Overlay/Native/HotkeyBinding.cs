namespace PoB2Overlay.Native;

public enum HotkeyCheckLevel
{
    Ok,
    Warning,
    Error
}

public sealed record HotkeyCheck(HotkeyCheckLevel Level, string Message);

/// <summary>
/// The key the player presses to check an item: one key, optionally with Ctrl.
/// Alt, Shift and Win are never part of a binding, because the overlay sends Ctrl+C
/// right after the press and a held Alt or Shift would turn that into a different game shortcut.
/// </summary>
public readonly record struct HotkeyBinding(bool Ctrl, int VirtualKey)
{
    public const string DefaultText = "Ctrl+D";
    public static readonly HotkeyBinding Default = new(true, 0x44);

    private static readonly Dictionary<int, string> NamedKeys = BuildNamedKeys();

    public string Label => Ctrl ? "Ctrl+" + KeyName(VirtualKey) : KeyName(VirtualKey);

    public override string ToString() => Label;

    public bool Matches(int vk, bool ctrlDown, bool altDown, bool shiftDown, bool winDown)
        => vk == VirtualKey && ctrlDown == Ctrl && !altDown && !shiftDown && !winDown;

    /// <summary>Parses text such as "Ctrl+D", "F5" or "Ctrl+NumPad1".</summary>
    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string rest = text.Trim();
        bool ctrl = false;
        if (rest.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase))
        {
            ctrl = true;
            rest = rest[5..].Trim();
        }

        if (!TryGetVirtualKey(rest, out int vk))
        {
            return false;
        }

        binding = new HotkeyBinding(ctrl, vk);
        return true;
    }

    /// <summary>The saved binding, or Ctrl+D when the saved text is missing, unreadable or not allowed.</summary>
    public static HotkeyBinding FromSettingOrDefault(string? text)
        => TryParse(text, out var parsed) && HotkeyRules.Check(parsed).Level != HotkeyCheckLevel.Error
            ? parsed
            : Default;

    public static bool IsKnownKey(int vk) => NamedKeys.ContainsKey(vk);

    public static string KeyName(int vk)
        => NamedKeys.TryGetValue(vk, out string? name) ? name : $"Key 0x{vk:X2}";

    public static bool TryGetVirtualKey(string name, out int vk)
    {
        foreach (var pair in NamedKeys)
        {
            if (string.Equals(pair.Value, name, StringComparison.OrdinalIgnoreCase))
            {
                vk = pair.Key;
                return true;
            }
        }
        vk = 0;
        return false;
    }

    private static Dictionary<int, string> BuildNamedKeys()
    {
        var keys = new Dictionary<int, string>();
        for (int vk = 0x41; vk <= 0x5A; vk++)
        {
            keys[vk] = ((char)vk).ToString();
        }
        for (int vk = 0x30; vk <= 0x39; vk++)
        {
            keys[vk] = ((char)vk).ToString();
        }
        for (int i = 0; i < 24; i++)
        {
            keys[0x70 + i] = "F" + (i + 1);
        }
        for (int i = 0; i < 10; i++)
        {
            keys[0x60 + i] = "NumPad" + i;
        }

        keys[0x08] = "Backspace";
        keys[0x09] = "Tab";
        keys[0x0D] = "Enter";
        keys[0x13] = "Pause";
        keys[0x1B] = "Esc";
        keys[0x20] = "Space";
        keys[0x21] = "PageUp";
        keys[0x22] = "PageDown";
        keys[0x23] = "End";
        keys[0x24] = "Home";
        keys[0x25] = "Left";
        keys[0x26] = "Up";
        keys[0x27] = "Right";
        keys[0x28] = "Down";
        keys[0x2D] = "Insert";
        keys[0x2E] = "Delete";
        keys[0x6A] = "NumPad*";
        keys[0x6B] = "NumPad+";
        keys[0x6D] = "NumPad-";
        keys[0x6E] = "NumPad.";
        keys[0x6F] = "NumPad/";
        keys[0x91] = "ScrollLock";
        keys[0xBA] = ";";
        keys[0xBB] = "=";
        keys[0xBC] = ",";
        keys[0xBD] = "-";
        keys[0xBE] = ".";
        keys[0xBF] = "/";
        keys[0xC0] = "`";
        keys[0xDB] = "[";
        keys[0xDC] = "\\";
        keys[0xDD] = "]";
        keys[0xDE] = "'";
        return keys;
    }
}

/// <summary>Decides which bindings are refused or worth a warning because PoE2 or the overlay already uses them.</summary>
public static class HotkeyRules
{
    private const int VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_SPACE = 0x20;

    // Keys that work on their own without typing into chat.
    private static readonly HashSet<int> StandaloneKeys = new(
        Enumerable.Range(0x70, 24).Concat(new[] { 0x13, 0x21, 0x22, 0x23, 0x24, 0x2D, 0x2E, 0x91 }));

    private static readonly Dictionary<char, string> ReservedCtrlLetters = new()
    {
        ['C'] = "Ctrl+C is the game's copy key, which the overlay sends itself to read the item.",
        ['V'] = "Ctrl+V pastes in chat and in the stash and trade search boxes.",
        ['X'] = "Ctrl+X cuts text in chat and in the search boxes.",
        ['A'] = "Ctrl+A selects all text in chat and in the search boxes.",
        ['F'] = "Ctrl+F opens the stash and inventory search.",
        ['Q'] = "Ctrl+Q uses a skill on your secondary skill bar.",
        ['W'] = "Ctrl+W uses a skill on your secondary skill bar.",
        ['E'] = "Ctrl+E uses a skill on your secondary skill bar.",
        ['R'] = "Ctrl+R uses a skill on your secondary skill bar.",
        ['T'] = "Ctrl+T uses a skill on your secondary skill bar.",
    };

    public static HotkeyCheck Check(HotkeyBinding binding)
    {
        int vk = binding.VirtualKey;
        string label = binding.Label;

        if (!HotkeyBinding.IsKnownKey(vk))
        {
            return new(HotkeyCheckLevel.Error, "That key can't be used for the item check.");
        }
        if (vk is VK_ESCAPE or VK_TAB)
        {
            return new(HotkeyCheckLevel.Error, "Esc and Tab already close the overlay and switch its slot.");
        }
        if (vk is VK_RETURN or VK_SPACE or VK_BACK || vk is >= 0x25 and <= 0x28)
        {
            return new(HotkeyCheckLevel.Error, $"{HotkeyBinding.KeyName(vk)} is used by the game for chat, dodge roll or movement.");
        }

        if (!binding.Ctrl)
        {
            if (!StandaloneKeys.Contains(vk))
            {
                return new(HotkeyCheckLevel.Error,
                    "Letters, numbers and symbols on their own are game keys and type into chat. Add Ctrl, or use F1–F12, Insert, Delete, Home, End, Page Up, Page Down, Pause or Scroll Lock.");
            }
            return new(HotkeyCheckLevel.Warning,
                $"{label} works while chat is open too. Check it isn't bound under Options > Input in PoE2.");
        }

        if (vk is >= 0x41 and <= 0x5A && ReservedCtrlLetters.TryGetValue((char)vk, out string? reason))
        {
            return new(HotkeyCheckLevel.Error, reason);
        }
        if (vk is >= 0x31 and <= 0x35)
        {
            return new(HotkeyCheckLevel.Warning,
                $"{label} can clash with flasks and charms if you press them while holding Ctrl for your secondary skills.");
        }
        if (vk == 0x53)
        {
            return new(HotkeyCheckLevel.Warning, "Ctrl+S can clash with WASD movement while you hold Ctrl for secondary skills.");
        }

        return new(HotkeyCheckLevel.Ok, binding == HotkeyBinding.Default ? "Default hotkey." : $"{label} is free in PoE2's default controls.");
    }
}
