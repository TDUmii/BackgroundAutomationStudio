using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static BackgroundAutomationStudio.Practice.PracticeRoom;

namespace BackgroundAutomationStudio.Practice;

/// <summary>An original vector harbor. Only the moving car, checkpoints and signals redraw.
/// Flat center colors are deliberately stable across frames and monitor scale changes.</summary>
internal sealed class PracticeBoard : FrameworkElement
{
    private readonly DrawingGroup _harbor = new();
    private readonly Dictionary<string, SolidColorBrush> _colors = [];
    internal PracticeRoom Room { get; } = new();

    public PracticeBoard()
    {
        using (var drawing = _harbor.Open()) PaintHarbor(drawing);
        _harbor.Freeze();
    }

    private SolidColorBrush Ink(string hex)
    {
        if (_colors.TryGetValue(hex, out var found)) return found;
        var color = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        color.Freeze();
        return _colors[hex] = color;
    }

    private void Block(DrawingContext g, string color, double x, double y, double w, double h, double radius = 0) =>
        g.DrawRoundedRectangle(Ink(color), null, new Rect(x, y, w, h), radius, radius);
    private void Oval(DrawingContext g, string color, double x, double y, double rx, double ry) =>
        g.DrawEllipse(Ink(color), null, new Point(x, y), rx, ry);
    private void Line(DrawingContext g, string color, double x, double y, double endX, double endY, double width = 1) =>
        g.DrawLine(new Pen(Ink(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            new Point(x, y), new Point(endX, endY));
    private void Shape(DrawingContext g, string color, string path) => g.DrawGeometry(Ink(color), null, Geometry.Parse(path));
    private void Number(DrawingContext g, int value, double x, double y, string color)
    {
        var text = new FormattedText(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 14, Ink(color), 1);
        g.DrawText(text, new Point(x - text.Width * .5, y - text.Height * .5 - 1));
    }

    private void PaintHarbor(DrawingContext g)
    {
        var sky = new LinearGradientBrush(Ink("#142547").Color, Ink("#5B6497").Color, 90);
        sky.GradientStops.Insert(1, new GradientStop(Ink("#294469").Color, .49));
        g.DrawRectangle(sky, null, new Rect(20, 69, 680, 286));
        var random = new Random(83);
        for (var i = 0; i < 86; i++)
        {
            var r = random.NextDouble() * .95 + .3;
            Oval(g, i % 4 == 0 ? "#A8D0F3" : "#789AC9", random.Next(24, 699), random.Next(70, 158), r, r);
        }
        Oval(g, "#1420C7EA", 455, 126, 51, 51);
        Oval(g, "#1820C7EA", 455, 126, 38, 38);
        Oval(g, "#F9EDC7", 455, 126, 27, 27);
        Oval(g, "#F1DFAD", 446, 116, 5, 5);
        Oval(g, "#F1DFAD", 467, 135, 3.8, 3.8);
        Shape(g, "#455785", "M20,165 L74,146 106,166 168,114 212,145 233,132 283,167 319,142 367,170 428,155 450,168 503,140 567,172 619,128 700,151 700,226 20,226 Z");
        Shape(g, "#7885AC", "M129,147 L168,114 195,133 178,128 169,133 161,126 Z M477,155 L503,140 532,155 506,148 497,151 497,147 Z");
        Shape(g, "#293E62", "M20,151 L89,179 122,153 179,192 242,151 278,172 327,174 365,190 398,162 444,181 490,163 531,190 594,168 629,176 700,139 700,232 20,232 Z");
        Shape(g, "#243551", "M20,166 L80,193 119,184 151,198 184,186 254,197 299,185 337,199 405,185 477,200 541,185 587,199 680,176 700,186 700,235 20,235 Z");
        for (var x = 25; x < 698;)
        {
            var w = random.Next(13, 36);
            var y = random.Next(177, 209);
            Block(g, "#182E48", x, y, w, 226 - y);
            for (var y1 = y + 5; y1 < 214; y1 += 7)
                for (var x1 = x + 3; x1 < x + w - 3; x1 += 7)
                    if (random.Next(3) == 0) Block(g, random.Next(2) == 0 ? "#AD896F" : "#6384AA", x1, y1, 3.5, 2);
            x += w + 2;
        }
        // Two loading cranes, the near pier, and the water beneath the route.
        foreach (var x in new[] { 297, 340 })
        {
            Line(g, "#13263D", x, 211, x, 165, 4);
            Line(g, "#13263D", x - 10, 178, x + 35, 162, 3);
            Line(g, "#13263D", x, 164, x + 26, 165, 1.5);
            Line(g, "#13263D", x + 30, 165, x + 30, 182);
            Block(g, "#102339", x - 7, 174, 13, 9, 1.3);
            Block(g, "#FAC596", x - 5, 175, 5, 3, 1);
        }
        g.DrawRectangle(new LinearGradientBrush(Ink("#1B4056").Color, Ink("#0C1C32").Color, 90),
            null, new Rect(18, 214, 684, 143));
        for (var i = 0; i < 185; i++)
        {
            var x = random.Next(10, 697);
            var y = random.Next(215, 355);
            var bright = x is > 413 and < 486 && i % 2 == 0;
            Block(g, bright ? "#658999" : i % 2 == 0 ? "#23516A" : "#1C394F", x, y, random.Next(4, 37), 1.4, .7);
        }
        Block(g, "#102233", 20, 210, 680, 5);
        foreach (var x in new[] { 62, 252, 523, 665 })
        {
            Block(g, "#11253B", x - 5, 111, 10, 102);
            Block(g, "#36516B", x - 4, 113, 2, 97);
            Block(g, "#0D2033", x - 12, 106, 24, 10, 3);
            Line(g, "#142A42", x - 1, 151, x - 13, 115, 3);
            Line(g, "#142A42", x + 1, 151, x + 13, 115, 3);
            Block(g, "#5A7593", x - 10, 106, 20, 2);
            Block(g, "#172B42", x - 13, 205, 26, 8, 2);
        }
        Line(g, "#0A182A", 20, 110, 700, 110, 4.5);
        Line(g, "#6D8BAD", 20, 108, 700, 108, 1.5);
        Line(g, "#111D33", 20, 103, 700, 103, 1.5);
        for (var x = 93; x < 520; x += 40)
            Block(g, "#9FBBD4", x, 109, 5, 2, 1);
        // A small moored boat makes the lower area read as water without cluttering its markers.
        Shape(g, "#294D69", "M291,298 L344,298 334,309 305,309 Z");
        Block(g, "#385E77", 305, 290, 19, 8, 1);
        Block(g, "#83A6AE", 309, 292, 6, 3);
        Line(g, "#537D96", 318, 281, 318, 290, 1.5);
        Shape(g, "#A57D73", "M318,281 L327,284 318,286 Z");
        Block(g, "#2A475F", 301, 313, 38, 1.5, 1);
        Block(g, "#233F5D", 314, 318, 16, 1, 1);
        Block(g, "#0F2236", 603, 130, 27, 82);
        Block(g, "#2E4A64", 606, 149, 5, 60, 2);
        Block(g, "#0C1D31", 571, 117, 92, 42, 10);
        Block(g, "#4C6882", 575, 121, 84, 34, 8);
        Block(g, "#101F32", 577, 123, 80, 30, 7);
    }

    private void CableCar(DrawingContext g)
    {
        g.PushTransform(new TranslateTransform(98 + 445 * Room.Progress, 167));
        foreach (var x in new[] { -10, 10 })
        {
            Oval(g, "#09192B", x, -56, 5, 5);
            Oval(g, "#8FA8BD", x, -56, 2.5, 2.5);
        }
        Line(g, "#0E1B2E", -11, -51, 11, -51, 4);
        Line(g, "#101D2B", -5, -51, -5, -37, 4);
        Line(g, "#101D2B", 5, -51, 5, -37, 4);
        Line(g, "#101D2B", 5, -37, 0, -30, 4);
        Line(g, "#101D2B", -5, -37, 0, -30, 4);
        Block(g, "#0C1E32", -37, -29, 74, 54, 13);
        Block(g, "#F07455", -34, -26, 68, 48, 10);
        Block(g, "#FFAB79", -29, -26, 58, 4, 2);
        Block(g, "#A13A39", -29, 15, 58, 7, 3);
        Block(g, "#11253A", -30, -19, 60, 26, 6);
        Block(g, "#BAE6E8", -27, -16, 24, 20, 3);
        Block(g, "#97CFDF", 1, -16, 26, 20, 3);
        Shape(g, "#CDEFF2", "M2,-15 L19,-15 7,3 2,3 Z M-26,-15 L-11,-15 -24,3 -26,3 Z");
        Block(g, "#F1EFD3", -33, 9, 66, 3, 1);
        Block(g, "#FDE59C", 28, 13, 5, 3, 1);
        Block(g, "#142138", -25, 23, 50, 3, 1);
        g.Pop();
    }

    protected override void OnRender(DrawingContext g)
    {
        g.PushClip(new RectangleGeometry(new Rect(20, 69, 680, 286), 12, 12));
        g.DrawDrawing(_harbor);
        CableCar(g);
        var cable = Room.Stage == PracticeStage.Cable;
        Block(g, cable ? Ready : Green, 581, 127, 72, 22, 5);
        if (cable)
        {
            foreach (var x in new[] { 604, 617, 630 })
            {
                Line(g, "#14263E", x - 3, 133, x + 2, 138, 2.5);
                Line(g, "#14263E", x + 2, 138, x - 3, 143, 2.5);
            }
        }
        else Check(g, 617, 138, .8);
        if (Room.Stage == PracticeStage.Complete)
        {
            Shape(g, "#36F7CE78", "M615,270 L678,157 705,193 630,289 Z");
            Shape(g, "#31F7CE78", "M615,271 L542,190 530,219 604,282 Z");
        }
        PaintRoute(g);
        var lamp = Lamp;
        var active = Room.Stage is PracticeStage.Beacon or PracticeStage.Complete;
        var finished = Room.Stage == PracticeStage.Complete;
        var tint = finished ? Green : active ? Amber : "#657D94";
        Block(g, "#0A1826", lamp.X - 13, lamp.Y + 12, 26, 22, 4);
        Block(g, "#31465F", lamp.X - 21, lamp.Y + 29, 42, 6, 3);
        Oval(g, "#0D1B2D", lamp.X, lamp.Y, 32, 32);
        Oval(g, tint, lamp.X, lamp.Y, 29, 29);
        Oval(g, "#17273D", lamp.X, lamp.Y, 26.5, 26.5);
        var radius = Room.Pressed ? 19 : 22;
        Oval(g, tint, lamp.X, lamp.Y, radius, radius);
        if (finished) Check(g, lamp.X, lamp.Y, 1.18);
        else
        {
            // Keep the amber target solid through its center for a repeatable color click.
            if (!active)
            {
                Block(g, "#1B3047", lamp.X - 8, lamp.Y - 1, 16, 12, 2);
                g.DrawRoundedRectangle(null, new Pen(Ink("#1B3047"), 3), new Rect(lamp.X - 5, lamp.Y - 10, 10, 13), 5, 5);
            }
            else
                for (var i = 0; i < 5; i++)
                {
                    var a = (i + 2) * Math.PI / 8;
                    Line(g, tint, lamp.X + 37 * Math.Cos(a), lamp.Y - 37 * Math.Sin(a),
                        lamp.X + 43 * Math.Cos(a), lamp.Y - 43 * Math.Sin(a), 2.5);
                }
        }
        g.Pop();
    }

    private void Check(DrawingContext g, double x, double y, double scale)
    {
        Line(g, "#0E342B", x - 8 * scale, y, x - 2 * scale, y + 6 * scale, 3);
        Line(g, "#0E342B", x - 2 * scale, y + 6 * scale, x + 9 * scale, y - 6 * scale, 3);
    }

    private void PaintRoute(DrawingContext g)
    {
        var live = Room.Stage != PracticeStage.Cable;
        for (var i = 1; i < Route.Count; i++)
        {
            var a = Route[i - 1];
            var b = Route[i];
            var segment = Room.Checkpoint >= i;
            Line(g, "#0A1D30", a.X, a.Y, b.X, b.Y, 7);
            var pen = new Pen(Ink(segment ? Green : live ? "#89D8FF" : "#5B819C"), 2.5);
            if (!segment) pen.DashStyle = new DashStyle([2.5, 2.5], 0);
            g.DrawLine(pen, new Point(a.X, a.Y), new Point(b.X, b.Y));
        }
        for (var i = 0; i < Route.Count; i++)
        {
            var p = Route[i];
            var done = i <= Room.Checkpoint && live;
            var tint = done ? Green : live ? "#A4DCFF" : "#7398B5";
            Oval(g, "#0A1C31", p.X, p.Y, 20, 20);
            Oval(g, tint, p.X, p.Y, 16, 16);
            Oval(g, "#152F47", p.X, p.Y, 13, 13);
            if (done && i != Room.Checkpoint)
            {
                Oval(g, Green, p.X, p.Y, 12, 12);
                Check(g, p.X, p.Y, .7);
            }
            else if (i > 0) Number(g, i, p.X, p.Y, live ? "#E2F6FF" : "#9EBAD3");
        }
        var (x, y) = Room.Cell;
        Oval(g, "#0E2237", x, y, 22, 22);
        Oval(g, live ? "#55DAFF" : "#587D9C", x, y, 19.5, 19.5);
        Oval(g, "#164062", x, y, 15.5, 15.5);
        g.PushTransform(new TranslateTransform(x, y));
        Shape(g, live ? "#93EEFF" : "#93B2CA", "M-1,-12 L-8,2 -1,2 -3,12 9,-3 2,-3 5,-12 Z");
        g.Pop();
    }
}
