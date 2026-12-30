using System.Windows;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>The dotted outline is the exact region playback will inspect at this client size.
/// Convert outward twice so even a one-pixel cue at the far edge stays inside.</summary>
internal readonly record struct FrameSearchArea(Int32Rect Stored, Int32Rect Visible)
{
    internal static FrameSearchArea Around(FrameSelection selection, int margin, int width, int height, WindowTarget target)
    {
        if (margin < 0 || margin > 4096) throw new ArgumentOutOfRangeException(nameof(margin));
        GamePointer.ValidateBounds(selection.Start.X, selection.Start.Y, width, height);
        GamePointer.ValidateBounds(selection.End.X, selection.End.Y, width, height);
        var box = selection.Bounds;
        var left = Math.Max(0, box.X - margin);
        var top = Math.Max(0, box.Y - margin);
        var right = (int)Math.Min(width, (long)box.X + box.Width + margin);
        var bottom = (int)Math.Min(height, (long)box.Y + box.Height + margin);
        var live = new Int32Rect(left, top, right - left, bottom - top);
        if (!target.ScaleToClient) return new(live, live);
        var stored = Remap(live, width, height, target.ReferenceClientWidth, target.ReferenceClientHeight);
        return new(stored, Remap(stored, target.ReferenceClientWidth, target.ReferenceClientHeight, width, height));
    }

    private static Int32Rect Remap(Int32Rect box, int width, int height, int toWidth, int toHeight)
    {
        var (x, w) = ClientGeometry.ScaleRange(box.X, box.Width, width, toWidth);
        var (y, h) = ClientGeometry.ScaleRange(box.Y, box.Height, height, toHeight);
        return new Int32Rect(x, y, w, h);
    }
}
