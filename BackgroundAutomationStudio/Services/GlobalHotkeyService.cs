using System.Windows.Input;
using System.Windows.Interop;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    internal const uint NoRepeat = 0x4000;
    private readonly int _id;
    private IntPtr _hwnd;
    private HwndSource? _source;
    public event EventHandler? Pressed;

    public GlobalHotkeyService(int id = 0xB451) => _id = id;

    public bool Register(IntPtr hwnd, string hotkey)
    {
        Unregister();
        if (!HotkeyParser.TryParse(hotkey, out var modifiers, out var key)) return false;
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        if (_source is null) { _hwnd = IntPtr.Zero; return false; }
        _source.AddHook(WndProc);
        if (NativeMethods.RegisterHotKey(hwnd, _id, modifiers | NoRepeat, key)) return true;
        _source?.RemoveHook(WndProc); _source = null; _hwnd = IntPtr.Zero;
        return false;
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == _id) { handled = true; Pressed?.Invoke(this, EventArgs.Empty); }
        return IntPtr.Zero;
    }

    public void Unregister()
    {
        if (_hwnd != IntPtr.Zero) NativeMethods.UnregisterHotKey(_hwnd, _id);
        _source?.RemoveHook(WndProc); _source = null; _hwnd = IntPtr.Zero;
    }

    public void Dispose() => Unregister();
}

public static class HotkeyParser
{
    public static bool TryParse(string? text, out uint modifiers, out uint virtualKey)
    {
        modifiers = virtualKey = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 128) return false;
        foreach (var part in text.ToUpperInvariant().Split('+', StringSplitOptions.TrimEntries))
        {
            var flag = part switch
            {
                "ALT" => 1u, "CTRL" or "CONTROL" => 2u,
                "SHIFT" => 4u, "WIN" or "WINDOWS" => 8u, _ => 0u
            };
            if (flag != 0)
            {
                if ((modifiers & flag) != 0) return false;
                modifiers |= flag;
                continue;
            }
            if (virtualKey != 0 || !KeyNames.TryResolve(part, out var keys) || keys.Length != 1 ||
                KeyNames.IsModifier(keys[0])) return false;
            virtualKey = keys[0];
        }
        return modifiers != 0 && virtualKey != 0;
    }

    public static bool SameShortcut(string? first, string? second) =>
        TryParse(first, out var modifiers, out var key) &&
        TryParse(second, out var otherModifiers, out var otherKey) && modifiers == otherModifiers && key == otherKey;

    public static string FromKeyEvent(Key key, ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("CTRL");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("SHIFT");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("ALT");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("WIN");
        var name = key switch { >= Key.F1 and <= Key.F24 => key.ToString().ToUpperInvariant(), >= Key.A and <= Key.Z => key.ToString().ToUpperInvariant(), >= Key.D0 and <= Key.D9 => key.ToString()[1..], _ => string.Empty };
        if (string.IsNullOrEmpty(name)) return string.Empty;
        parts.Add(name);
        return parts.Count >= 2 ? string.Join('+', parts) : string.Empty;
    }
}
