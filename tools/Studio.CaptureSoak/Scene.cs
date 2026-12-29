using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace Studio.CaptureSoak;

/// <summary>Positions, colors and sequence bits are generated independently of the matcher.</summary>
internal sealed class Scene : IDisposable
{
    internal const int MaxWidth = 352, MaxHeight = 224;
    private const int StampBits = 24;
    private readonly int _stamp;
    private readonly Rect _chip;
    private readonly Rect _icon;
    private readonly Scalar _color;
    private readonly byte[] _template;
    internal Mat Image { get; }
    internal int Width => Image.Width;
    internal int Height => Image.Height;
    internal bool Resized { get; }
    internal int Index { get; }
    internal int? ObservedIndex { get; private set; }

    internal Scene(int seed, int index)
    {
        Index = index;
        // Seven captures at one size make it possible to separate resize failures from stale
        // draws. Odd dimensions exercise 24-bit stride padding and high-DPI window bounds.
        var group = index / 7;
        var size = new Random(unchecked(seed * 113 + group * 389));
        var width = (group & 1) == 0 ? size.Next(252, 301) : size.Next(307, MaxWidth + 1);
        var height = (group & 1) == 0 ? size.Next(151, 182) : size.Next(185, MaxHeight + 1);
        Resized = index > 0 && index % 7 == 0;
        var rng = new Random(unchecked(seed * 65537 ^ index * 16777619));
        _stamp = (index + 1) ^ (seed & 0xffffff);
        Image = new Mat(height, width, MatType.CV_8UC3, new Scalar(39, 32, 25));
        for (var bit = 0; bit < StampBits; bit++)
            Cv2.Rectangle(Image, new Rect(10 + bit * 8, 8, 7, 8), (_stamp & (1 << bit)) != 0 ? Scalar.All(241) : Scalar.All(54), -1);
        // The two sentinels distinguish stale-but-valid frames from blank, shifted or covered content.
        Cv2.Rectangle(Image, new Rect(206, 8, 8, 8), new Scalar(181, 59, 207), -1);
        Cv2.Rectangle(Image, new Rect(width - 12, height - 12, 8, 8), new Scalar(38, 185, 240), -1);

        _color = new Scalar(rng.Next(20, 85), rng.Next(160, 240), rng.Next(28, 110));
        var cw = rng.Next(16, 43);
        var ch = index % 11 == 3 ? 1 : rng.Next(12, 38);
        _chip = new Rect(rng.Next(6, width / 2 - cw - 5), rng.Next(26, height - ch - 12), cw, ch);
        Cv2.Rectangle(Image, _chip, _color, -1);
        // A smaller same-color island should never be chosen instead of the chip.
        Cv2.Rectangle(Image, new Rect(3, height - 6, 3, 3), _color, -1);

        var iconWidth = rng.Next(28, 47);
        var iconHeight = rng.Next(24, 42);
        _icon = new Rect(rng.Next(width / 2 + 8, width - iconWidth - 8), rng.Next(24, height - iconHeight - 13), iconWidth, iconHeight);
        using var glyph = new Mat(iconHeight, iconWidth, MatType.CV_8UC3, new Scalar(97, 60, 45));
        Cv2.Rectangle(glyph, new Rect(2, 2, iconWidth - 4, iconHeight - 4), new Scalar(222, 167, 117), 2);
        Cv2.Line(glyph, new Point(6, 6), new Point(iconWidth - 7, iconHeight - 7), Scalar.White, 2);
        if (index % 2 == 0)
            Cv2.Circle(glyph, new Point(iconWidth - 10, 9), 4, new Scalar(22, 122, 251), -1);
        else
            Cv2.Rectangle(glyph, new Rect(6, iconHeight - 12, 9, 6), new Scalar(22, 122, 251), -1);
        _template = VisionImage.Encode(glyph);
        using var destination = new Mat(Image, _icon);
        glyph.CopyTo(destination);
    }

    internal CapturedClientFrame SyntheticFrame() => new(VisionImage.Encode(Image), Width, Height, "Synthetic");

    internal string? Check(CapturedClientFrame frame, bool headless)
    {
        if (frame.Method != (headless ? "Synthetic" : "Windows.Graphics.Capture")) return "unexpected_backend";
        if (frame.Width != Width || frame.Height != Height) return "wrong_size";
        using var captured = VisionImage.Decode(frame.Png);
        if (captured.Width != Width || captured.Height != Height) return "wrong_png_size";
        if (!Near(captured.At<Vec3b>(12, 210), new Scalar(181, 59, 207)) ||
            !Near(captured.At<Vec3b>(Height - 8, Width - 8), new Scalar(38, 185, 240))) return "missing_sentinel";
        var stamp = 0;
        for (var bit = 0; bit < StampBits; bit++)
        {
            var value = captured.At<Vec3b>(12, 13 + bit * 8);
            if (Near(value, Scalar.All(241))) stamp |= 1 << bit;
            else if (!Near(value, Scalar.All(54))) return "damaged_stamp";
        }
        ObservedIndex = (stamp ^ _stamp ^ (Index + 1)) - 1;
        if (stamp != _stamp) return "stale_frame";

        var hex = $"#{(int)_color.Val2:X2}{(int)_color.Val1:X2}{(int)_color.Val0:X2}";
        var color = VisualMatchingService.FindColorInPng(frame.Png, hex, 6, Math.Max(10, _chip.Width * _chip.Height / 2), 0, 0, 0, 0);
        if (!color.Found) return "color_missing";
        if (!IsExpected(color, _chip)) return "color_position";
        var icon = VisualMatchingService.FindInPng(frame.Png, _template, Width / 2, 18, Width - Width / 2, Height - 18, .94);
        if (!icon.Found) return "image_missing";
        if (!IsExpected(icon, _icon)) return "image_position";
        if (VisualMatchingService.FindColorInPng(frame.Png, hex, 6, 10, Width / 2, 0, Width - Width / 2, Height).Found)
            return "color_false_positive";
        if (VisualMatchingService.FindInPng(frame.Png, _template, 0, 0, Width / 2, Height, .94).Found)
            return "image_false_positive";
        return null;
    }

    private static bool Near(Vec3b pixel, Scalar reference) =>
        Math.Abs(pixel.Item0 - reference.Val0) <= 6 && Math.Abs(pixel.Item1 - reference.Val1) <= 6 && Math.Abs(pixel.Item2 - reference.Val2) <= 6;

    private static bool IsExpected(VisualMatchResult actual, Rect expected) =>
        Math.Abs(actual.CenterX - (expected.X + expected.Width / 2)) <= 1 &&
        Math.Abs(actual.CenterY - (expected.Y + expected.Height / 2)) <= 1 &&
        Math.Abs(actual.Width - expected.Width) <= 1 && Math.Abs(actual.Height - expected.Height) <= 1;

    internal static void CheckOracle(int seed)
    {
        using var first = new Scene(seed, 0);
        using var second = new Scene(seed, 1);
        var source = first.SyntheticFrame();
        if (first.Check(source, true) is not null ||
            second.Check(source, true) != "stale_frame" ||
            first.Check(source with { Method = "PrintWindow" }, false) != "unexpected_backend" ||
            first.Check(source with { Width = source.Width + 1 }, true) != "wrong_size")
            throw new InvalidOperationException("The ground-truth fixture did not detect a stale frame, backend or size mismatch.");
        using var cover = new Mat(first.Height, first.Width, MatType.CV_8UC3, new Scalar(41, 35, 30));
        if (first.Check(source with { Png = VisionImage.Encode(cover) }, true) != "missing_sentinel")
            throw new InvalidOperationException("The cover was incorrectly accepted as the target.");
        using var shifted = first.Image.Clone();
        Cv2.Rectangle(shifted, first._chip, Scalar.Black, -1);
        if (first.Check(source with { Png = VisionImage.Encode(shifted) }, true) != "color_missing")
            throw new InvalidOperationException("A missing color was accepted.");
        using var missing = first.Image.Clone();
        Cv2.Rectangle(missing, first._icon, Scalar.Black, -1);
        if (first.Check(source with { Png = VisionImage.Encode(missing) }, true) != "image_missing")
            throw new InvalidOperationException("A missing template was accepted.");
    }

    public void Dispose() => Image.Dispose();
}
