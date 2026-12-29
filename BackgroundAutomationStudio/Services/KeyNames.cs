namespace BackgroundAutomationStudio.Services;

/// <summary>One vocabulary for the recorder, action editor, DSL and both delivery paths.</summary>
public static class KeyNames
{
    private static readonly Dictionary<string, ushort> Keys = CreateKeys();
    private static readonly Dictionary<int, string> Names = Keys.ToDictionary(k => (int)k.Value, k => k.Key);

    private static Dictionary<string, ushort> CreateKeys()
    {
        var keys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["BACKSPACE"] = 0x08, ["TAB"] = 0x09, ["ENTER"] = 0x0D,
            ["SHIFT"] = 0x10, ["CTRL"] = 0x11, ["ALT"] = 0x12, ["ESCAPE"] = 0x1B,
            ["SPACE"] = 0x20, ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22, ["END"] = 0x23, ["HOME"] = 0x24,
            ["LEFT"] = 0x25, ["UP"] = 0x26, ["RIGHT"] = 0x27, ["DOWN"] = 0x28, ["INSERT"] = 0x2D, ["DELETE"] = 0x2E,
            ["MULTIPLY"] = 0x6A, ["ADD"] = 0x6B, ["SUBTRACT"] = 0x6D, ["DECIMAL"] = 0x6E, ["DIVIDE"] = 0x6F,
            ["LSHIFT"] = 0xA0, ["RSHIFT"] = 0xA1, ["LCTRL"] = 0xA2, ["RCTRL"] = 0xA3, ["LALT"] = 0xA4, ["RALT"] = 0xA5,
            ["SEMICOLON"] = 0xBA, ["PLUS"] = 0xBB, ["COMMA"] = 0xBC, ["MINUS"] = 0xBD,
            ["PERIOD"] = 0xBE, ["SLASH"] = 0xBF, ["BACKTICK"] = 0xC0, ["LBRACKET"] = 0xDB,
            ["BACKSLASH"] = 0xDC, ["RBRACKET"] = 0xDD, ["QUOTE"] = 0xDE
        };
        for (var letter = 'A'; letter <= 'Z'; letter++) keys.Add(letter.ToString(), letter);
        for (var digit = 0; digit < 10; digit++)
        {
            keys.Add(((char)('0' + digit)).ToString(), (ushort)('0' + digit));
            keys.Add($"NUMPAD{digit}", (ushort)(0x60 + digit));
        }
        for (var i = 1; i <= 24; i++) keys.Add($"F{i}", (ushort)(0x6F + i));
        return keys;
    }

    public static string? FromVirtualKey(int virtualKey) => Names.GetValueOrDefault(virtualKey);
    public static bool IsSupported(string? key) => TryResolve(key, out _);
    internal static string NormalizeChord(string chord) =>
        string.Join('+', chord.Split('+', StringSplitOptions.TrimEntries)).ToUpperInvariant();

    internal static ushort ToVirtualKey(string key) => Keys.TryGetValue(key, out var value) ? value
        : throw new InvalidOperationException($"Unsupported key \"{key}\".");

    internal static bool IsModifier(ushort key) => key is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5;
    // Windows maps an unsided modifier to the physical left scan code.
    internal static ushort PhysicalKey(ushort key) => key switch
    {
        0x10 => 0xA0, 0x11 => 0xA2, 0x12 => 0xA4, _ => key
    };
    internal static bool IsAlt(ushort key) => key is 0x12 or 0xA4 or 0xA5;
    internal static ushort MessageKey(ushort key) => key switch
    {
        0xA0 or 0xA1 => 0x10,
        0xA2 or 0xA3 => 0x11,
        0xA4 or 0xA5 => 0x12,
        _ => key
    };

    internal static bool TryResolve(string? chord, out ushort[] keys)
    {
        keys = [];
        if (string.IsNullOrWhiteSpace(chord)) return false;
        var parts = chord.Split('+', StringSplitOptions.TrimEntries);
        var resolved = new List<ushort>(parts.Length);
        var physicalKeys = new HashSet<ushort>();
        foreach (var part in parts)
        {
            if (!Keys.TryGetValue(part, out var key)) return false;
            if (!physicalKeys.Add(PhysicalKey(key))) return false;
            resolved.Add(key);
        }
        // Preserve order within each group so W+SHIFT is delivered as SHIFT down, W down.
        keys = resolved.OrderByDescending(IsModifier).ToArray();
        return true;
    }
}
