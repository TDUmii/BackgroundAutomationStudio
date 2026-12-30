using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Infrastructure;

// The text label carries the complete meaning. Glyphs use only vector paths and
// the requested color. Recycled rows never decode or retain a project image.
public sealed class WorkflowStepGlyph : IMultiValueConverter
{
    private static readonly Brush Ink = Freeze(new SolidColorBrush(Color.FromRgb(160, 188, 226)));
    private static readonly Pen Outline = Freeze(new Pen(Ink, 1.45)
    {
        LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
    });
    private static readonly Pen Edge = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(161, 172, 189)), 1));
    private static readonly DrawingImage Mouse = Path("M9 1.5 C5 1.5 3.5 4 3.5 7 V11 C3.5 18 14.5 18 14.5 11 V7 C14.5 4 13 1.5 9 1.5 M9 2 V7 M4 7 H14 M6.5 4.7 V5.1");
    private static readonly DrawingImage Right = Path("M9 1.5 C5 1.5 3.5 4 3.5 7 V11 C3.5 18 14.5 18 14.5 11 V7 C14.5 4 13 1.5 9 1.5 M9 2 V7 M4 7 H14 M11.5 4.7 V5.1");
    private static readonly DrawingImage Pointer = Path("M3 2 L15.5 9 L10 10.2 L8.5 16 Z");
    private static readonly DrawingImage Drag = Path("M3.5 11.5 A2.3 2.3 0 1 0 3.6 11.5 M4 10 V7 Q4 4 7.5 4 H16 M12.5 1 L16 4 L12.5 7");
    private static readonly DrawingImage Wheel = Path("M9 2 V16 M5 6 L9 2 L13 6 M5 12 L9 16 L13 12");
    private static readonly DrawingImage Wait = Path("M9 2 A7 7 0 1 1 8.99 2 M9 5 V9 L12 11");
    private static readonly DrawingImage Key = Path("M2 4 H16 V14 H2 Z M5 7 H5.5 M8.7 7 H9.3 M12.5 7 H13 M6 11 H12");
    private static readonly DrawingImage Hold = Path("M2 7 H16 V15 H2 Z M6 11 H12 M9 1 V5 M6.5 2.5 L9 5 L11.5 2.5");
    private static readonly DrawingImage Text = Path("M3 6 V3 H15 V6 M9 3 V15 M6 15 H12");
    private static readonly DrawingImage Picture = Path("M2 3 H16 V15 H2 Z M2 13 L6 9 L9 12 L12 9 L16 13 M11 6.3 A1 1 0 1 1 10.99 6.3");
    private static readonly DrawingImage Swatch = Path("M3 10 L10 3 L15 8 L8 15 H3 Z M6 7 L11 12 M2 16 H16");
    private static readonly DrawingImage Function = Path("M6 2 H4.5 Q3 2 3 4 V7 L1.5 9 L3 11 V14 Q3 16 4.5 16 H6 M12 2 H13.5 Q15 2 15 4 V7 L16.5 9 L15 11 V14 Q15 16 13.5 16 H12 M7 9 H11");

    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (values.Length == 0) return DependencyProperty.UnsetValue;
        return values[0] switch
        {
            "Drag" => Drag, "Click" or "DoubleClick" => Mouse, "RightClick" => Right,
            "MovePointer" => Pointer, "Scroll" => Wheel,
            "KeyPress" => Key, "KeyHold" => Hold, "TypeText" => Text, "CallFunction" => Function,
            "ClickImage" or "WaitForImage" => Picture, "ClickColor" or "WaitForColor" => Swatch,
            ColorScanAction color when ColorScanAction.TryParseColor(color.ColorHex, out var r, out var g, out var b) =>
                Draw(null, new SolidColorBrush(Color.FromRgb(r, g, b))),
            ImageScanAction or ColorScanAction => Picture,
            Models.DragAction { IsStationary: false } => Drag,
            RightClickAction => Right,
            MovePointerAction => Pointer,
            ScrollAction => Wheel,
            GamePointerAction => Mouse,
            KeyPressAction => Key,
            KeyHoldAction => Hold,
            TypeTextAction => Text,
            CallFunctionAction => Function,
            _ => Wait
        };
    }

    private static DrawingImage Path(string data) => Draw(Geometry.Parse(data), null);

    private static DrawingImage Draw(Geometry? shape, Brush? fill)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 18, 18));
            if (shape != null) dc.DrawGeometry(null, Outline, shape);
            else dc.DrawRoundedRectangle(fill, Edge, new Rect(2.5, 2.5, 13, 13), 3, 3);
        }
        return Freeze(new DrawingImage(group));
    }

    private static T Freeze<T>(T item) where T : Freezable { item.Freeze(); return item; }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NarrowWorkflowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is double width && width < 440;
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
