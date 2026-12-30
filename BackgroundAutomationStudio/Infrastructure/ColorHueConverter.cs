using System.Globalization;
using System.Windows.Data;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Infrastructure;

/// <summary>Read the hue of the sampled color. Only an intentional slider edit selects a pure hue.</summary>
public sealed class ColorHueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!ColorScanAction.TryParseColor(value as string, out var red, out var green, out var blue))
            return Binding.DoNothing; // A partially typed hex code must not erase or move the current selection.

        int top = Math.Max(red, Math.Max(green, blue));
        int range = top - Math.Min(red, Math.Min(green, blue));
        if (range == 0) return 0d;
        var sector = top == red ? (green - blue) / (double)range
            : top == green ? 2 + (blue - red) / (double)range
            : 4 + (red - green) / (double)range;
        return Math.Round((sector * 60 + 360) % 360) % 360;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double hue || !double.IsFinite(hue)) return Binding.DoNothing;
        var sector = Math.Clamp(hue, 0d, 359d) / 60d;
        var index = (int)Math.Floor(sector);
        var rising = (int)Math.Round(255 * (sector - index));
        var falling = 255 - rising;
        (int r, int g, int b) = index switch
        {
            0 => (255, rising, 0), 1 => (falling, 255, 0), 2 => (0, 255, rising),
            3 => (0, falling, 255), 4 => (rising, 0, 255), _ => (255, 0, falling)
        };
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}
