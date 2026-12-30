using System.Globalization;
using System.Windows.Data;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Views;

/// <summary>Summarize the text currently being edited, including drafts not yet committed to the action.</summary>
public sealed class ScanOptionSummary : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        return Format(values, parameter is "Timing", LocalizationService.Language == "vi");
    }

    internal static string Format(object[] values, bool timing, bool vi)
    {
        if (timing)
        {
            if (values is not [string timeout, string poll, int count] ||
                !FrameNumberRule.For("Timeout").Accepts(timeout) || !FrameNumberRule.For("Poll").Accepts(poll) ||
                count is < 1 or > VisualConfirmation.Maximum)
                return vi ? "Kiểm tra thời gian và số lần quét" : "Check scan timing and confirmations";

            var milliseconds = int.Parse(timeout, CultureInfo.CurrentCulture);
            var duration = milliseconds > 0 && milliseconds % 1000 == 0
                ? $"{milliseconds / 1000} s" : $"{milliseconds} ms";
            var interval = int.Parse(poll, CultureInfo.CurrentCulture);
            var checks = count == 1 ? (vi ? "1 lần" : "1 check")
                : vi ? $"{count} lần liên tiếp" : $"{count} checks in a row";
            return vi ? $"Chờ tối đa {duration}   ·   mỗi {interval} ms   ·   {checks}"
                : $"Up to {duration}   ·   every {interval} ms   ·   {checks}";
        }
        if (values is not [string x, string y, string width, string height] ||
            !int.TryParse(x, out var left) || !int.TryParse(y, out var top) ||
            !int.TryParse(width, out var w) || !int.TryParse(height, out var h) ||
            left < 0 || top < 0 || w < 0 || h < 0 || (w == 0 ^ h == 0))
            return vi ? "Kiểm tra tọa độ và kích thước vùng" : "Check region coordinates and size";
        if (w == 0) return vi ? "Toàn cửa sổ   ·   Nhập tọa độ" : "Full client   ·   Enter coordinates";
        return vi ? $"{w} × {h} tại {left}, {top}   ·   Sửa tọa độ" : $"{w} × {h} at {left}, {top}   ·   Edit coordinates";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
