using System.Text;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Builds a chord for each interval in which the set of held game keys stays constant.</summary>
internal sealed class RecorderKeyboard
{
    private readonly bool _game;
    private readonly Action<AutomationAction, long, long> _commit;
    private readonly HashSet<(uint Modifiers, uint Key)> _studioShortcuts = [];
    private readonly Dictionary<int, long> _modifiers = [];
    private readonly HashSet<int> _consumed = [];
    private readonly HashSet<int> _ignoredUntilUp = [];
    private readonly List<int> _active = [];
    private readonly StringBuilder _text = new();
    private long _segmentStart;
    private long _textStart;
    private long _textEnd;
    private bool _partOfChord;
    private bool _emittedSegment;
    private ushort[]? _previousHold;
    private bool _previousWasPointer;
    private int[]? _largestChord;

    public RecorderKeyboard(bool game, AppSettings settings, Action<AutomationAction, long, long> commit)
    {
        _game = game;
        _commit = commit;
        foreach (var shortcut in new[] { settings.RunHotkey, settings.PauseHotkey, settings.RecordHotkey })
            if (!string.IsNullOrWhiteSpace(shortcut) && HotkeyParser.TryParse(shortcut, out var flags, out var key))
                _studioShortcuts.Add((flags & 0xF, key));
    }

    public void IgnoreHeldKey(int key) => _ignoredUntilUp.Add(key);

    internal bool IsRepeat(int key) => _game && (_active.Contains(key) || _modifiers.ContainsKey(key) || _ignoredUntilUp.Contains(key));

    public void Handle(int key, bool down, long now, Func<bool, string>? translate)
    {
        if (_ignoredUntilUp.Contains(key))
        {
            if (!down) _ignoredUntilUp.Remove(key);
            return;
        }
        if (down && (key is 0x5B or 0x5C || _ignoredUntilUp.Contains(0x5B) || _ignoredUntilUp.Contains(0x5C)))
        {
            IgnoreShortcut(key, now);
            return;
        }
        if (key is < 1 or > 254) return;
        if (KeyNames.IsModifier((ushort)key))
        {
            // Defer modifier-only segments until we know whether they start a Studio shortcut.
            if (down) _modifiers.TryAdd(key, now);
            else if (_modifiers.ContainsKey(key))
            {
                if (_game)
                {
                    IncludePendingModifiers();
                    ChangeGameKey(key, false, now);
                }
                else if (!_consumed.Remove(key))
                {
                    FlushText();
                    _commit(new KeyPressAction { KeyName = KeyNames.FromVirtualKey(key)! }, now, now);
                }
                _modifiers.Remove(key);
            }
            return;
        }

        var flags = ModifierFlags();
        if (down && (_studioShortcuts.Contains((flags, (uint)key))
            || ((flags & 1) != 0 && key is 0x09 or 0x1B)
            || ((flags & 2) != 0 && key == 0x1B)))
        {
            // Alt+Tab / Alt+Esc / Ctrl+Esc switch away from the selected application.
            IgnoreShortcut(key, now);
            return;
        }

        var name = KeyNames.FromVirtualKey(key);
        if (_game)
        {
            if (name is null || _active.Contains(key) == down) return; // auto-repeat or unmatched release
            IncludePendingModifiers();
            ChangeGameKey(key, down, now);
            return;
        }

        if (!down) return;
        var shortcut = (flags & 3) != 0;
        var special = key is 0x08 or 0x09 or 0x0D or 0x1B or >= 0x21 and <= 0x28 or 0x2D or 0x2E or >= 0x70 and <= 0x87;
        if (shortcut || special)
        {
            if (name is null) return;
            FlushText();
            var chord = string.Join('+', _modifiers.Keys.Select(k => KeyNames.FromVirtualKey(k)).Append(name));
            if (KeyNames.IsSupported(chord)) _commit(new KeyPressAction { KeyName = chord }, now, now);
        }
        else
        {
            var text = translate?.Invoke((flags & 4) != 0);
            if (string.IsNullOrEmpty(text)) return;
            if (_text.Length == 0) _textStart = now;
            _text.Append(text);
            _textEnd = now;
            if (_text.Length >= 4096) FlushText();
        }
        _consumed.UnionWith(_modifiers.Keys);
    }

    private uint ModifierFlags()
    {
        uint flags = 0;
        foreach (var key in _modifiers.Keys)
            flags |= KeyNames.MessageKey((ushort)key) switch { 0x12 => 1u, 0x11 => 2u, 0x10 => 4u, _ => 0u };
        return flags;
    }

    private void IgnoreShortcut(int key, long now)
    {
        FlushText();
        var end = now;
        foreach (var (modifier, pressedAt) in _modifiers)
            if (!_active.Contains(modifier)) end = Math.Min(end, pressedAt);
        EndSegment(Math.Max(_segmentStart, end), false);
        _ignoredUntilUp.UnionWith(_active);
        _ignoredUntilUp.UnionWith(_modifiers.Keys);
        _ignoredUntilUp.Add(key);
        _active.Clear();
        _modifiers.Clear();
        _consumed.Clear();
        ResetGroup();
    }

    private void IncludePendingModifiers()
    {
        foreach (var (key, pressedAt) in _modifiers.OrderBy(pair => pair.Value))
        {
            if (_active.Contains(key)) continue;
            ChangeGameKey(key, true, Math.Max(_segmentStart, pressedAt));
        }
    }

    private void ChangeGameKey(int key, bool down, long now)
    {
        if (down && _active.Count != 0) _partOfChord = true;
        EndSegment(now, down || _active.Count > 1);
        if (down)
        {
            _active.Add(key);
            if (_active.Count > 1 && _active.Count > (_largestChord?.Length ?? 0)) _largestChord = _active.ToArray();
        }
        else _active.Remove(key);
        if (_active.Count == 0) ResetGroup();
        _segmentStart = now;
    }

    private void EndSegment(long now, bool continues)
    {
        if (_active.Count == 0) return;
        var length = now - _segmentStart;
        // Simultaneous low-level transitions can share one millisecond. Do not invent
        // extra single-key taps between two edges of a chord, or after the final edge.
        if (length <= 0 && (continues || _partOfChord))
        {
            if (!continues && !_emittedSegment && _largestChord is not null)
                _commit(new KeyPressAction { KeyName = NameOf(_largestChord) }, now, now);
            return;
        }
        var chord = NameOf(_active);
        AutomationAction action;
        if (_partOfChord || continues || length >= 150)
        {
            var keys = _active.Select(key => KeyNames.PhysicalKey((ushort)key)).ToArray();
            action = new KeyHoldAction
            {
                KeyName = chord, Milliseconds = (int)Math.Clamp(length, 1, int.MaxValue),
                ContinueKeys = _previousHold != null && (_previousWasPointer
                    ? PointerKeyRules.Share(_previousHold, keys)
                    : GameHoldSequence.SharesChangedKeys(_previousHold, keys))
            };
            _previousHold = keys;
            _previousWasPointer = false;
        }
        else action = new KeyPressAction { KeyName = chord };
        _commit(action, _segmentStart, now);
        _emittedSegment = true;
    }

    private static string NameOf(IEnumerable<int> keys) =>
        string.Join('+', keys.OrderByDescending(k => KeyNames.IsModifier((ushort)k)).Select(KeyNames.FromVirtualKey));

    private void ResetGroup()
    {
        _partOfChord = _emittedSegment = false;
        _previousHold = null;
        _previousWasPointer = false;
        _largestChord = null;
    }

    /// <summary>Close only the interval before the pointer edge, then preserve the actual chord across it.</summary>
    public (string? Keys, bool Continue) BeforePointer(long now, bool insideDoubleClick = false)
    {
        FlushText();
        if (!_game) return default;
        IncludePendingModifiers();
        if (_active.Count == 0) return default;
        if (!insideDoubleClick) EndSegment(now, true);
        var physical = _active.Select(key => KeyNames.PhysicalKey((ushort)key)).ToArray();
        var carry = _previousHold != null && PointerKeyRules.Share(_previousHold, physical);
        _previousHold = physical;
        _previousWasPointer = true;
        _segmentStart = now;
        _partOfChord = _emittedSegment = true;
        return (NameOf(_active), carry);
    }

    public void Finish(long now, bool lostFocus)
    {
        FlushText();
        if (_game && !lostFocus) IncludePendingModifiers();
        EndSegment(now, false);
        _active.Clear();
        _modifiers.Clear();
        _consumed.Clear();
        _ignoredUntilUp.Clear();
        ResetGroup();
        _segmentStart = now;
    }

    private void FlushText()
    {
        if (_text.Length == 0) return;
        var action = new TypeTextAction { Text = _text.ToString() };
        _text.Clear();
        _commit(action, _textStart, _textEnd);
    }
}
