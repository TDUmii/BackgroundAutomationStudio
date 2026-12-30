using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Delay keyboard commits while the left button is down. A valid drag consumes the
/// intervals once. An invalid/unfinished drag can still retain the completed key rows.
/// </summary>
internal sealed class RecorderPointerKeys
{
    private readonly List<(AutomationAction Row, long Start, long End)> _intervals = [];
    internal int Count => _intervals.Count;
    internal void Clear() => _intervals.Clear();

    internal void Buffer(AutomationAction row, long start, long end) => _intervals.Add((row, start, end));

    internal void Restore(Action<AutomationAction, long, long> commit)
    {
        foreach (var (row, start, end) in _intervals) commit(row, start, end);
        _intervals.Clear();
    }

    internal (string? Initial, IReadOnlyList<DragKeyChange>? Changes) Consume(string? initial, long start, long end)
    {
        var cursor = start;
        List<DragKeyChange>? changes = null;
        foreach (var (row, from, to) in _intervals)
        {
            if (to <= from) continue;
            if (from > cursor) Set(cursor, null);
            var keys = row switch
            {
                KeyHoldAction hold => hold.KeyName,
                KeyPressAction tap => tap.KeyName,
                _ => throw new InvalidOperationException("Unexpected buffered keyboard action.")
            };
            Set(from, keys);
            cursor = Math.Max(cursor, to);
        }
        if (cursor < end) Set(cursor, null);
        _intervals.Clear();
        return (initial, changes);

        void Set(long time, string? keys)
        {
            if (time >= end) return;
            if (time <= start) { initial = keys; return; }
            var offset = (int)Math.Min(time - start, int.MaxValue);
            if (offset >= int.MaxValue) return;
            if (changes is { Count: > 0 } && changes[^1].AtMilliseconds == offset) changes.RemoveAt(changes.Count - 1);
            var previous = changes is { Count: > 0 } ? changes[^1].Keys : initial;
            if (previous == keys || PointerKeyRules.Same(PointerKeyRules.Resolve(previous), PointerKeyRules.Resolve(keys))) return;
            (changes ??= []).Add(new DragKeyChange(offset, keys));
        }
    }
}
