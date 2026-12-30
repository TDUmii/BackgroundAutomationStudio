using System.Globalization;
using System.Windows.Data;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Infrastructure;

/// <summary>Formats visible rows without localizing project files, scripts or user-entered notes.</summary>
public sealed class ActionPresentation : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 0 || values[0] is not AutomationAction action) return string.Empty;
        var vi = values.ElementAtOrDefault(1) as string == "vi";
        if (parameter is not ("Name" or "Step" or "Enable")) return Describe(action, vi);
        var name = action is DragAction { IsStationary: true }
            ? vi ? "Giữ chuột trái" : "Hold left button"
            : ActionTypeLocalizationConverter.Translate(action.ActionType);
        if (parameter is "Name" || values.ElementAtOrDefault(2) is not int index || index < 0) return name;

        // Identify repeated rows without announcing typed content, paths or private notes at list level.
        if (parameter is "Enable")
            return vi ? $"Bật bước {index + 1}, {name}" : $"Enable step {index + 1}, {name}";
        var step = vi ? $"Bước {index + 1}, {name}" : $"Step {index + 1}, {name}";
        if (action.IsCurrent) return step + (vi ? ", đang chạy" : ", running");
        return action.Enabled ? step : step + (vi ? ", bỏ qua" : ", skipped");
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    internal static string Describe(AutomationAction action, bool vi)
    {
        string L(string english, string vietnamese) => vi ? vietnamese : english;
        string Region(int x, int y, int width, int height) => width == 0 && height == 0
            ? L("Full window", "Toàn cửa sổ") : $"{width} × {height}  {L("at", "tại")} {x},{y}";
        string Click(bool right) => right ? L("Right click", "Nhấp phải") : L("Left click", "Nhấp trái");
        string Wait(bool disappear) => disappear ? L("Disappears", "Biến mất") : L("Appears", "Xuất hiện");
        var body = action switch
        {
            ImageScanAction image => string.Join("   ",
                image is ClickImageAction click ? Click(click.RightClick) : Wait(image is WaitForImageAction { WaitForDisappear: true }),
                $"{image.SimilarityPercent}%", Region(image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight)),
            ColorScanAction color => string.Join("   ",
                color is ClickColorAction click ? Click(click.RightClick) : Wait(color is WaitForColorAction { WaitForDisappear: true }),
                $"{color.ColorHex}  ±{color.Tolerance}", Region(color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight)),
            DragAction { IsStationary: true } press => $"{press.StartX},{press.StartY}   ·   {press.Milliseconds:N0} ms",
            TypeTextAction { Text.Length: 0 } => L("Empty text", "Văn bản trống"),
            TypeTextAction text => Preview(text.Text),
            KeyHoldAction { ContinueKeys: true } hold => $"{hold.Summary}   ·   {L("Continue shared keys", "Nối phím chung")}",
            CallFunctionAction { FunctionName.Length: 0 } => L("Choose a function", "Chọn hàm"),
            _ => action.Summary
        };
        if (action is VisualScanAction { Confirmations: > 1 } scan)
            body = L($"{scan.Confirmations} checks", $"{scan.Confirmations} lần") + "   ·   " + body;
        if (action is IVisualKeyWait { HoldKeys: { } held })
            body = $"{L("Hold", "Giữ")} {held}   ·   {body}";
        if (action is DragAction { Waypoints.Count: > 0 } path)
        {
            var count = path.Waypoints.Count;
            body += "   ·   " + L($"{count} intermediate {(count == 1 ? "point" : "points")}", $"{count} điểm giữa");
        }
        if (action is GamePointerAction { HasKeyGesture: true } pointer)
        {
            var keys = pointer.HeldKeys ?? "";
            if (pointer is DragAction { KeyChanges.Count: > 0 } drag)
            {
                var count = drag.KeyChanges.Count;
                var changes = L($"{count} key {(count == 1 ? "change" : "changes")}", $"{count} mốc đổi phím");
                keys = keys.Length == 0 ? changes : $"{keys} · {changes}";
            }
            body = $"{(pointer.ContinueKeys ? "↳ " : "")}{keys}   ·   {body}";
        }
        return action.DelayBefore == 0 ? body : $"{L("After", "Sau")} {action.DelayBefore:N0} ms  ·  {body}";
    }

    private static string Preview(string text)
    {
        const int limit = 160;
        var length = Math.Min(limit, text.Length);
        if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].ReplaceLineEndings(" ↵ ") + (length < text.Length ? "…" : "");
    }
}
