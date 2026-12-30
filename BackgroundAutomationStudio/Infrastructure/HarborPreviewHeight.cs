using System.Globalization;
using System.Windows.Data;

namespace BackgroundAutomationStudio.Infrastructure;

/// <summary>Reserve the height of all three choices before showing the optional illustration.</summary>
public sealed class HarborPreviewHeight : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var room = value is double height ? height - 342 : 0;
        return room < 66 ? 0d : Math.Min(190, room);
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
