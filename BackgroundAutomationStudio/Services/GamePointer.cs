using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

internal static class GamePointer
{
    public static void ValidateAction(IntPtr target, AutomationAction action)
    {
        switch (action)
        {
            case PointerAction pointer:
                ValidateClientPoint(target, pointer.ClientX, pointer.ClientY);
                break;
            case DragAction drag:
                ValidateClientPoint(target, drag.StartX, drag.StartY);
                ValidateClientPoint(target, drag.EndX, drag.EndY);
                if (drag.Waypoints is { } points)
                {
                    var size = ClientGeometry.ReadSize(target);
                    foreach (var point in points) ValidateBounds(point.ClientX, point.ClientY, size.Width, size.Height);
                }
                break;
        }
    }

    public static void ValidateClientPoint(IntPtr target, int x, int y)
    {
        if (!NativeMethods.GetClientRect(target, out var client))
            throw new InvalidOperationException(L("Cannot read the target's client area.", "Không đọc được vùng khách của cửa sổ đích."));
        ValidateBounds(x, y, client.Width, client.Height);
    }

    internal static void ValidateBounds(long x, long y, int width, int height)
    {
        if (x < 0 || y < 0 || x >= width || y >= height)
            throw new InvalidOperationException(L(
                $"Point ({x}, {y}) falls outside the {width} x {height} client area. Check the target size and offsets.",
                $"Điểm ({x}, {y}) nằm ngoài vùng khách {width} x {height}. Hãy kiểm tra kích thước cửa sổ và độ lệch."));
    }

    public static POINT ResolveVisiblePoint(IntPtr target, int x, int y)
    {
        ValidateClientPoint(target, x, y);
        var screenPoint = new POINT(x, y);
        if (!NativeMethods.ClientToScreen(target, ref screenPoint))
            throw new InvalidOperationException(L("Cannot locate the target point.", "Không xác định được vị trí điểm đích."));
        var hit = NativeMethods.WindowFromPoint(screenPoint);
        if (hit == IntPtr.Zero || (hit != target && NativeMethods.GetAncestor(hit, NativeMethods.GaRoot) != target))
            throw new InvalidOperationException(L(
                $"Target point ({x}, {y}) is covered or off screen. Uncover the game and try again.",
                $"Điểm ({x}, {y}) bị che hoặc nằm ngoài màn hình. Hãy để game hiển thị rồi thử lại."));
        return screenPoint;
    }

    public static void VerifyCursor(IntPtr target, int x, int y)
    {
        var expected = ResolveVisiblePoint(target, x, y);
        if (!NativeMethods.GetCursorPos(out var cursor) || cursor.X != expected.X || cursor.Y != expected.Y)
            throw new InvalidOperationException(L(
                "The cursor moved or the game locked it. Playback stopped before the click.",
                "Con trỏ đã di chuyển hoặc bị game khóa. Đã dừng trước khi nhấp chuột."));
    }

    // Aim for the center of the pixel's normalized interval, including negative monitor origins.
    internal static int AbsoluteCoordinate(int pixel, int origin, int size)
    {
        var relative = (long)pixel - origin;
        if (relative < 0 || relative >= size)
            throw new InvalidOperationException(L("The target is outside the virtual desktop.", "Điểm đích nằm ngoài màn hình ảo."));
        return (int)((2 * relative + 1) * 32768 / size);
    }

    private static string L(string english, string vietnamese) => LocalizationService.Language == "vi" ? vietnamese : english;
}
