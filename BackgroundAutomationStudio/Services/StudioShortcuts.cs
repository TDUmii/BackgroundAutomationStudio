using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Immutable snapshot of the shortcuts this Studio window actually owns.</summary>
internal sealed class StudioShortcuts
{
    private readonly Dictionary<(uint Modifiers, uint Key), (string Text, string Label)> _bindings = [];
    internal static StudioShortcuts None { get; } = new();
    private StudioShortcuts() { }

    internal StudioShortcuts(AppSettings settings, bool run = true, bool pause = true, bool record = true)
    {
        Add(settings.RunHotkey, "RunStopShort", run);
        Add(settings.PauseHotkey, "PauseShort", pause);
        Add(settings.RecordHotkey, "RecordHotkey", record);

        void Add(string shortcut, string label, bool registered)
        {
            if (registered && HotkeyParser.TryParse(shortcut, out var modifiers, out var key))
                _bindings.TryAdd((modifiers, key), (shortcut, label));
        }
    }

    internal bool Contains(uint modifiers, uint key) => _bindings.ContainsKey((modifiers, key));
    internal static uint Modifier(ushort key) => KeyNames.MessageKey(key) switch
    {
        0x12 => 1u, 0x11 => 2u, 0x10 => 4u, _ => 0u
    };

    // Every hold row can also start a gesture (select, run from here, or resume).
    // A drag's timed changes retain existing keys, so adding a modifier alone
    // must not be mistaken for pressing a fresh shortcut key.
    internal void ValidateForeground(AutomationAction action, CancellationToken token)
    {
        if (_bindings.Count == 0) return;
        var initial = action switch
        {
            KeyPressAction press => press.KeyName,
            KeyHoldAction hold => hold.KeyName,
            GamePointerAction pointer => pointer.HeldKeys,
            IVisualKeyWait wait => wait.HoldKeys,
            _ => null
        };
        var previous = Validate(initial, []);
        if (action is not DragAction { KeyChanges: { } changes }) return;
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            previous = Validate(change.Keys, previous);
        }
    }

    private IReadOnlyList<ushort> Validate(string? chord, IReadOnlyList<ushort> previous)
    {
        if (chord == null) return [];
        var keys = GameInputDispatcher.ResolveChord(chord);
        uint modifiers = 0;
        foreach (var key in keys) modifiers |= Modifier(key);
        if (modifiers != 0)
            foreach (var key in keys)
            {
                if (KeyNames.IsModifier(key) || previous.Contains(key) ||
                    !_bindings.TryGetValue((modifiers, key), out var binding)) continue;
                var label = LocalizationService.Get(binding.Label);
                throw new InvalidOperationException(LocalizationService.Language == "vi"
                    ? $"{binding.Text} đang dùng cho {label}. Hãy đổi phím tắt trong Cài đặt hoặc sửa tổ hợp ở bước này."
                    : $"{binding.Text} is assigned to {label}. Change that shortcut in Settings or edit the keys in this step.");
            }
        return keys;
    }
}
