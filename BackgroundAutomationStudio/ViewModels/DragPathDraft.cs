using System.Globalization;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

/// <summary>Keep path edits separate from the selected action until the dialog validates.</summary>
internal sealed class DragPathDraft
{
    private readonly SortedList<int, DragWaypoint> _points = [];
    private readonly DragWaypoint[] _original;
    public int Count => _points.Count;
    public DragPathDraft(DragAction drag)
    {
        DragPath.Validate(drag, default);
        _original = drag.Waypoints?.ToArray() ?? [];
        Restore();
    }

    public void Restore()
    {
        _points.Clear();
        foreach (var point in _original) _points.Add(point.AtMilliseconds, point);
    }

    public bool CanRestore => !_points.Values.SequenceEqual(_original);
    public void Clear() => _points.Clear();
    public bool Contains(int time) => _points.ContainsKey(time);
    public bool Remove(int time) => _points.Remove(time);

    public void Set(int time, int x, int y, int duration)
    {
        if (time <= 0 || time >= duration)
            throw Error("Choose a time between button down and button up.", "Chọn mốc sau khi nhấn và trước khi thả chuột.");
        if (x < 0 || y < 0)
            throw Error("Use nonnegative coordinates.", "Tọa độ phải từ 0 trở lên.");
        if (Count == DragPath.MaximumWaypoints && !Contains(time))
            throw Error($"This drag already has {Count:N0} points. Remove one before adding another.",
                $"Đường kéo đã có {Count:N0} điểm. Hãy bỏ một điểm trước khi thêm.");
        _points[time] = new(time, x, y);
    }

    // Include the endpoints in navigation. Invalidated late points remain editable after a duration edit.
    public int Neighbor(int time, int duration, bool forward)
    {
        var i = _points.IndexOfKey(time);
        if (i < 0)
        {
            var lo = 0;
            var hi = Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (_points.Keys[mid] < time) lo = mid + 1;
                else hi = mid;
            }
            i = forward ? lo : lo - 1;
        }
        else i += forward ? 1 : -1;
        return i < 0 ? 0 : i >= Count ? duration : Math.Min(duration, _points.Keys[i]);
    }

    public void Apply(DragAction drag)
    {
        if (Count > 0 && _points.Keys[Count - 1] >= drag.Milliseconds)
        {
            var last = _points.Keys[Count - 1].ToString(CultureInfo.InvariantCulture);
            throw Error($"The last point is at {last} ms. Increase the duration or move that point earlier.",
                $"Điểm cuối nằm ở {last} ms. Hãy tăng thời lượng hoặc dời điểm đó về trước.");
        }
        drag.Waypoints = _points.Values.ToArray();
    }

    private static InvalidOperationException Error(string en, string vi) =>
        new(LocalizationService.Language == "vi" ? vi : en);
}
