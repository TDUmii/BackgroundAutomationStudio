using System.Windows;
using System.Windows.Media;
using BackgroundAutomationStudio.Services;
using StudioDrag = BackgroundAutomationStudio.Models.DragAction;

namespace BackgroundAutomationStudio.Controls;

/// <summary>The chart is in client pixels. Playback and the scrubber share the same time interpolation.</summary>
public sealed class DragPathPreview : FrameworkElement
{
    private static readonly Brush BaseLine = Solid(89, 110, 143);
    private static readonly Brush Completed = Solid(112, 215, 187);
    private static readonly Brush Dot = Solid(155, 182, 218);
    private static readonly Brush Playhead = Solid(255, 219, 137);
    private static readonly Brush Surface = Solid(19, 25, 35);
    private static readonly Pen GridLine = Stroke(Solid(32, 42, 57), 1);
    private static readonly Pen Ahead = Stroke(BaseLine, 2.2);
    private static readonly Pen Passed = Stroke(Completed, 2.6);
    private static readonly Pen Outline = Stroke(Surface, 1.5);
    private static readonly Pen Ring = Stroke(Dot, 1.8);
    private StudioDrag? _drag;
    private int _time;

    public void Show(StudioDrag? drag, int time)
    {
        _drag = drag;
        _time = time;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 28 || h < 28) return;
        dc.DrawRoundedRectangle(Surface, null, new Rect(0, 0, w, h), 6, 6);
        for (var x = w / 2 % 22; x < w - 6; x += 22)
            if (x > 6) dc.DrawLine(GridLine, new(x, 5), new(x, h - 5));
        for (var y = h / 2 % 22; y < h - 6; y += 22)
            if (y > 6) dc.DrawLine(GridLine, new(5, y), new(w - 5, y));
        if (_drag is not { } drag) return;
        double left = Math.Min(drag.StartX, drag.EndX), right = Math.Max(drag.StartX, drag.EndX);
        double top = Math.Min(drag.StartY, drag.EndY), bottom = Math.Max(drag.StartY, drag.EndY);
        var points = drag.Waypoints ?? [];
        foreach (var p in points)
        {
            left = Math.Min(left, p.ClientX); right = Math.Max(right, p.ClientX);
            top = Math.Min(top, p.ClientY); bottom = Math.Max(bottom, p.ClientY);
        }
        var zoom = Math.Min((w - 28) / Math.Max(1, right - left), (h - 24) / Math.Max(1, bottom - top));
        Point Map(int x, int y) => new(w / 2 + (x - (left + right) / 2) * zoom,
            h / 2 + (y - (top + bottom) / 2) * zoom);
        var start = Map(drag.StartX, drag.StartY);
        var end = Map(drag.EndX, drag.EndY);
        var (px, py) = DragPath.PositionAt(drag, _time);
        var cursor = Map(px, py);
        var path = new StreamGeometry();
        var progress = new StreamGeometry();
        using (var line = path.Open())
        using (var trail = progress.Open())
        {
            line.BeginFigure(start, false, false);
            trail.BeginFigure(start, false, false);
            foreach (var p in points)
            {
                var next = Map(p.ClientX, p.ClientY);
                line.LineTo(next, true, true);
                if (p.AtMilliseconds <= _time) trail.LineTo(next, true, true);
            }
            line.LineTo(end, true, true);
            trail.LineTo(cursor, true, true);
        }
        path.Freeze();
        progress.Freeze();
        dc.DrawGeometry(null, Ahead, path);
        dc.DrawGeometry(null, Passed, progress);
        var stride = Math.Max(1, (points.Count + 39) / 40);
        for (var i = 0; i < points.Count; i += stride)
        {
            var p = points[i];
            dc.DrawEllipse(p.AtMilliseconds <= _time ? Completed : Dot, Outline, Map(p.ClientX, p.ClientY), 3.3, 3.3);
        }
        dc.DrawEllipse(Completed, Outline, start, 4.2, 4.2);
        dc.DrawRectangle(Surface, Ring, new Rect(end.X - 3.5, end.Y - 3.5, 7, 7));
        dc.DrawEllipse(Playhead, Outline, cursor, 5.5, 5.5);
    }

    private static Brush Solid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen Stroke(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
