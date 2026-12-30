using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>Maps project client pixels to live client pixels. Never uses outer window bounds or DPI units.</summary>
public static class ClientGeometry
{
    public static AutomationAction Adapt(AutomationAction action, WindowTarget target, IntPtr hwnd)
    {
        if (!NeedsMapping(action, target)) return action;
        var (width, height) = ReadSize(hwnd);
        return Adapt(action, target, width, height);
    }

    internal static AutomationAction Adapt(AutomationAction action, WindowTarget target, int width, int height)
    {
        if (!NeedsMapping(action, target)) return action;
        return Map(action, target.ReferenceClientWidth, target.ReferenceClientHeight, width, height);
    }

    internal static AutomationAction ToReference(AutomationAction action, WindowTarget target, int width, int height)
    {
        if (!NeedsMapping(action, target)) return action;
        return Map(action, width, height, target.ReferenceClientWidth, target.ReferenceClientHeight);
    }

    internal static POINT ToReference(POINT point, WindowTarget target, int width, int height)
    {
        if (!target.ScaleToClient) return point;
        return new POINT(ScalePixel(point.X, width, target.ReferenceClientWidth),
            ScalePixel(point.Y, height, target.ReferenceClientHeight));
    }

    internal static (int Width, int Height) ReadSize(IntPtr hwnd)
    {
        if (!NativeMethods.GetClientRect(hwnd, out var client) || client.Width <= 0 || client.Height <= 0)
            throw new InvalidOperationException(LocalizationService.Language == "vi"
                ? "Không đọc được kích thước vùng nội dung. Hãy hiện cửa sổ đích và thử lại."
                : "Cannot read the client area. Show the target window and try again.");
        return (client.Width, client.Height);
    }

    private static bool NeedsMapping(AutomationAction action, WindowTarget target) =>
        target.ScaleToClient && action is PointerAction or DragAction or ImageScanAction or ColorScanAction;

    private static AutomationAction Map(AutomationAction source, int fromWidth, int fromHeight, int width, int height)
    {
        if (fromWidth <= 0 || fromHeight <= 0 || width <= 0 || height <= 0) throw InvalidSize();
        if (fromWidth == width && fromHeight == height) return source;
        var copy = source.Clone();
        copy.Id = source.Id;
        switch (copy)
        {
            case PointerAction pointer:
                pointer.ClientX = ScalePixel(pointer.ClientX, fromWidth, width);
                pointer.ClientY = ScalePixel(pointer.ClientY, fromHeight, height);
                break;
            case DragAction drag:
                drag.StartX = ScalePixel(drag.StartX, fromWidth, width);
                drag.StartY = ScalePixel(drag.StartY, fromHeight, height);
                drag.EndX = ScalePixel(drag.EndX, fromWidth, width);
                drag.EndY = ScalePixel(drag.EndY, fromHeight, height);
                if (drag.Waypoints is { } points)
                    drag.Waypoints = points.Select(point => new DragWaypoint(point.AtMilliseconds,
                        ScalePixel(point.ClientX, fromWidth, width), ScalePixel(point.ClientY, fromHeight, height))).ToArray();
                break;
            case ImageScanAction image:
                image.TemplateScaleX = width / (double)fromWidth;
                image.TemplateScaleY = height / (double)fromHeight;
                if (!image.UsesFullClient)
                {
                    (image.RegionX, image.RegionWidth) = ScaleRange(image.RegionX, image.RegionWidth, fromWidth, width);
                    (image.RegionY, image.RegionHeight) = ScaleRange(image.RegionY, image.RegionHeight, fromHeight, height);
                }
                if (image is ClickImageAction imageClick)
                {
                    imageClick.OffsetX = ScaleOffset(imageClick.OffsetX, fromWidth, width);
                    imageClick.OffsetY = ScaleOffset(imageClick.OffsetY, fromHeight, height);
                }
                break;
            case ColorScanAction color:
                if (!color.UsesFullClient)
                {
                    (color.RegionX, color.RegionWidth) = ScaleRange(color.RegionX, color.RegionWidth, fromWidth, width);
                    (color.RegionY, color.RegionHeight) = ScaleRange(color.RegionY, color.RegionHeight, fromHeight, height);
                }
                var area = color.MinimumPixels * (double)width * height / fromWidth / fromHeight;
                if (area > 1_000_000) throw InvalidSize();
                color.MinimumPixels = Math.Max(1, (int)Math.Round(area, MidpointRounding.AwayFromZero));
                if (color is ClickColorAction colorClick)
                {
                    colorClick.OffsetX = ScaleOffset(colorClick.OffsetX, fromWidth, width);
                    colorClick.OffsetY = ScaleOffset(colorClick.OffsetY, fromHeight, height);
                }
                break;
        }
        return copy;
    }

    internal static int ScalePixel(int value, int from, int to)
    {
        if (from <= 0 || to <= 0) throw InvalidSize();
        if (value < 0 || value >= from) throw OutsideReference();
        if (value == from - 1 && from != 1) return to - 1;
        return (int)Math.Min(to - 1L, ((long)value * to + from / 2) / from);
    }

    // Scale half-open boundaries outwards so a one-pixel search never becomes the entire client.
    internal static (int Start, int Length) ScaleRange(int start, int length, int from, int to)
    {
        if (from <= 0 || to <= 0) throw InvalidSize();
        if (start < 0 || length <= 0 || (long)start + length > from) throw OutsideReference();
        var first = (int)((long)start * to / from);
        var end = (int)(((long)(start + length) * to + from - 1) / from);
        return (first, end - first);
    }

    private static int ScaleOffset(int value, int from, int to)
    {
        var result = Math.Round(value * (double)to / from, MidpointRounding.AwayFromZero);
        if (Math.Abs(result) > 10_000) throw InvalidSize();
        return (int)result;
    }

    private static InvalidOperationException OutsideReference() => new(LocalizationService.Language == "vi"
        ? "Điểm hoặc vùng tìm kiếm nằm ngoài kích thước gốc. Hãy kiểm tra tọa độ trước khi chạy."
        : "A point or search region falls outside the reference size. Check the coordinates before running.");

    private static InvalidOperationException InvalidSize() => new(LocalizationService.Language == "vi"
        ? "Không thể co giãn với kích thước này. Hãy chọn lại cửa sổ hoặc tắt co giãn tọa độ."
        : "Cannot scale to this client size. Reselect the target or turn off coordinate scaling.");
}
