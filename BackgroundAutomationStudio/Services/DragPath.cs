using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>One interpolation rule for the editor, foreground input and background messages.</summary>
public static class DragPath
{
    public const int MaximumWaypoints = 4096;

    internal static void Validate(DragAction drag, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (drag.Waypoints == null) return;
        if (drag.Waypoints.Count > MaximumWaypoints)
            throw Invalid($"A drag supports up to {MaximumWaypoints} intermediate points.",
                $"Mỗi lần kéo hỗ trợ tối đa {MaximumWaypoints} điểm trung gian.");
        var prior = 0;
        foreach (var point in drag.Waypoints)
        {
            token.ThrowIfCancellationRequested();
            if (point == null || point.AtMilliseconds <= prior || point.AtMilliseconds >= drag.Milliseconds)
                throw Invalid("Drag point times must increase between button down and button up.",
                    "Mốc thời gian của đường kéo phải tăng dần, sau khi nhấn và trước khi thả chuột.");
            if (point.ClientX < 0 || point.ClientY < 0)
                throw Invalid("Drag point coordinates must be nonnegative.", "Tọa độ điểm trên đường kéo không được âm.");
            prior = point.AtMilliseconds;
        }
    }

    /// <summary>For a validated row, interpolate in client pixels. Offsets outside the drag clamp to its endpoints.</summary>
    public static (int X, int Y) PositionAt(DragAction drag, int elapsed)
    {
        if (elapsed <= 0) return (drag.StartX, drag.StartY);
        if (elapsed >= drag.Milliseconds) return (drag.EndX, drag.EndY);
        var points = drag.Waypoints;
        var low = 0;
        var high = points?.Count ?? 0;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (points![middle].AtMilliseconds < elapsed) low = middle + 1;
            else high = middle;
        }
        var previous = low == 0 ? null : points![low - 1];
        var next = points != null && low < points.Count ? points[low] : null;
        if (next?.AtMilliseconds == elapsed) return (next.ClientX, next.ClientY);
        var start = previous?.AtMilliseconds ?? 0;
        var end = next?.AtMilliseconds ?? drag.Milliseconds;
        var progress = (double)(elapsed - start) / (end - start);
        return (Interpolate(previous?.ClientX ?? drag.StartX, next?.ClientX ?? drag.EndX),
            Interpolate(previous?.ClientY ?? drag.StartY, next?.ClientY ?? drag.EndY));

        int Interpolate(int a, int b) => (int)Math.Round(a + ((double)b - a) * progress);
    }

    private static InvalidOperationException Invalid(string en, string vi) =>
        new(LocalizationService.Language == "vi" ? vi : en);
}

/// <summary>
/// Both tracks are strictly increasing. At the same offset, arrive at the point first
/// and then change the key set. Timer jitter never skips a corner, dwell or key event.
/// </summary>
internal sealed class DragPlayback(DragAction drag)
{
    private int _point;
    private int _key;
    private int _time;
    private (int X, int Y) _position = (drag.StartX, drag.StartY);

    private int NextPoint => drag.Waypoints is { } points && _point < points.Count
        ? points[_point].AtMilliseconds : drag.Milliseconds;
    private int NextKey => drag.KeyChanges is { } keys && _key < keys.Count
        ? keys[_key].AtMilliseconds : drag.Milliseconds;
    internal int Due => Math.Min(NextPoint, NextKey);
    internal bool Complete => _time == drag.Milliseconds;

    internal void Advance(int elapsed, Action<int, int> move, Action<ushort[]> updateKeys, Action requireReady)
    {
        elapsed = Math.Min(elapsed, drag.Milliseconds);
        while (_time < elapsed)
        {
            requireReady();
            var at = Math.Min(elapsed, Due);
            if (at <= _time) throw new InvalidOperationException("Invalid drag event order.");
            var point = DragPath.PositionAt(drag, at);
            // Keep a dwell physically stationary. Legacy straight drags retain their existing cadence.
            if ((!drag.HasWaypoints && !drag.IsStationary) || point != _position)
            {
                move(point.X, point.Y);
                _position = point;
                requireReady();
            }
            _time = at;
            if (Complete) return;
            if (at == NextPoint) _point++;
            if (at == NextKey)
            {
                requireReady();
                updateKeys(PointerKeyRules.Resolve(drag.KeyChanges![_key++].Keys));
                requireReady();
            }
        }
    }
}
