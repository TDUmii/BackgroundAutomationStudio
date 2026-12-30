using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// A bounded per-drag buffer. Only remove samples that can be reconstructed exactly
/// from their neighbors in both space and time. Direction reversals and dwells survive.
/// </summary>
internal sealed class RecorderDragPath(POINT start)
{
    private readonly DragWaypoint _start = new(0, start.X, start.Y);
    private readonly List<DragWaypoint> _points = [];
    private DragWaypoint? _pending;
    private int _lastMotion;

    // A low-level mouse event can arrive before GetCursorPos reflects it. Never
    // synthesize a movement or reversal from the clock. It can only confirm a dwell.
    internal bool CanSampleDwell(long offset, POINT point)
    {
        var last = _pending ?? _start;
        return offset - _lastMotion >= RecorderService.DragSampleIntervalMs * 2 &&
            offset > last.AtMilliseconds && last.ClientX == point.X && last.ClientY == point.Y;
    }
    internal bool BeyondClick { get; private set; }
    internal bool MergedTimes { get; private set; }
    internal int Count => _points.Count + (_pending == null ? 0 : 1);

    internal bool Sample(long offset, POINT point, bool beyondClick)
    {
        BeyondClick |= beyondClick;
        if (offset < 0 || offset >= int.MaxValue) return false;
        if (offset == 0 && point.X == _start.ClientX && point.Y == _start.ClientY) return true;
        var sample = new DragWaypoint((int)Math.Max(1, offset), point.X, point.Y);
        if (!SamePosition(_pending ?? _start, sample)) _lastMotion = sample.AtMilliseconds;
        if (_pending != null)
        {
            if (sample.AtMilliseconds < _pending.AtMilliseconds) return false;
            if (sample.AtMilliseconds == _pending.AtMilliseconds)
            {
                MergedTimes |= !SamePosition(_pending, sample);
                _pending = sample;
                return true;
            }
            if (!Append(_pending)) return false;
        }
        MergedTimes |= offset == 0;
        _pending = sample;
        return true;
    }

    internal bool Finish(long duration, POINT end, out IReadOnlyList<DragWaypoint>? waypoints)
    {
        waypoints = null;
        if (duration < 0 || duration > int.MaxValue || _pending?.AtMilliseconds > Math.Max(1, duration)) return false;
        var last = new DragWaypoint((int)Math.Max(1, duration), end.X, end.Y);
        if (_pending != null)
        {
            if (_pending.AtMilliseconds < last.AtMilliseconds)
            {
                if (!Append(_pending)) return false;
            }
            else MergedTimes |= !SamePosition(_pending, last);
            _pending = null;
        }
        Trim(last);
        if (_points.Count > 0) waypoints = _points.ToArray();
        return true;
    }

    private bool Append(DragWaypoint incoming)
    {
        Trim(incoming);
        if (_points.Count >= DragPath.MaximumWaypoints) return false;
        _points.Add(incoming);
        return true;
    }

    private void Trim(DragWaypoint next)
    {
        while (_points.Count > 0)
        {
            var first = _points.Count == 1 ? _start : _points[^2];
            var middle = _points[^1];
            var span = (long)next.AtMilliseconds - first.AtMilliseconds;
            var delta = (long)middle.AtMilliseconds - first.AtMilliseconds;
            if (((long)middle.ClientX - first.ClientX) * span != ((long)next.ClientX - first.ClientX) * delta ||
                ((long)middle.ClientY - first.ClientY) * span != ((long)next.ClientY - first.ClientY) * delta) break;
            _points.RemoveAt(_points.Count - 1);
        }
    }

    private static bool SamePosition(DragWaypoint a, DragWaypoint b) => a.ClientX == b.ClientX && a.ClientY == b.ClientY;
}
