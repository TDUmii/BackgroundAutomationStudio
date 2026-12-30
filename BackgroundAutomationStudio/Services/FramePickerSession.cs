using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Services;

internal enum FramePickerMode { Point, Drag, Template, Color, Region, Preview }

/// <summary>Maps DIPs to pixels in the fitted client image. The letterbox is never a selectable area.</summary>
internal readonly record struct FrameViewport(Rect Bounds, int Width, int Height)
{
    internal static FrameViewport Fit(double availableWidth, double availableHeight, int frameWidth, int frameHeight)
    {
        if (!double.IsFinite(availableWidth) || !double.IsFinite(availableHeight) || availableWidth <= 0 || availableHeight <= 0 ||
            !ValidSize(frameWidth, frameHeight)) return default;
        var ratio = Math.Min(availableWidth / frameWidth, availableHeight / frameHeight);
        var width = frameWidth * ratio;
        var height = frameHeight * ratio;
        return new FrameViewport(new Rect((availableWidth - width) / 2, (availableHeight - height) / 2, width, height), frameWidth, frameHeight);
    }

    internal POINT? Hit(Point p, bool clamp)
    {
        if (Width == 0 || Height == 0 || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        if (!clamp && (p.X < Bounds.Left || p.Y < Bounds.Top || p.X >= Bounds.Right || p.Y >= Bounds.Bottom)) return null;
        return new POINT(Math.Clamp((int)Math.Floor((Math.Clamp(p.X, Bounds.Left, Bounds.Right) - Bounds.Left) * Width / Bounds.Width), 0, Width - 1),
            Math.Clamp((int)Math.Floor((Math.Clamp(p.Y, Bounds.Top, Bounds.Bottom) - Bounds.Top) * Height / Bounds.Height), 0, Height - 1));
    }

    internal Point Center(POINT pixel) => new(Bounds.X + (pixel.X + .5) * Bounds.Width / Width, Bounds.Y + (pixel.Y + .5) * Bounds.Height / Height);

    internal Rect Map(Int32Rect pixels) => new(Bounds.X + pixels.X * Bounds.Width / Width, Bounds.Y + pixels.Y * Bounds.Height / Height,
        pixels.Width * Bounds.Width / Width, pixels.Height * Bounds.Height / Height);
}

internal readonly record struct FrameSelection(POINT Start, POINT End)
{
    public Int32Rect Bounds => new(Math.Min(Start.X, End.X), Math.Min(Start.Y, End.Y),
        Math.Abs(Start.X - End.X) + 1, Math.Abs(Start.Y - End.Y) + 1);
}

internal sealed record FramePreview(string Message, bool Satisfied, POINT? Point = null, Int32Rect? Match = null, Int32Rect? Region = null)
{
    internal MatchObservation? Observation { get; init; }
}

/// <summary>Selection changes are applied to the editor's working copy only after the user accepts.</summary>
internal static class FramePickerSession
{
    internal const int MaxTemplateBytes = 10 * 1024 * 1024;

    internal static async Task<byte[]> ReadTemplateAsync(string fileName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var file = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        if (file.Length is <= 0 or > MaxTemplateBytes) throw TemplateSizeError();
        var png = new byte[(int)file.Length];
        await file.ReadExactlyAsync(png, token).ConfigureAwait(false);
        await Task.Run(() => ValidateTemplate(png), token).ConfigureAwait(false);
        return png;
    }

    internal static bool ValidPngHeader(byte[]? png)
    {
        ReadOnlySpan<byte> magic = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        return png is { Length: >= 33 and <= MaxTemplateBytes } && png.AsSpan().StartsWith(magic) &&
            ValidSize(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    // The optional preflight callback examines the alpha channel while the decoded
    // bitmap is still alive. Never retain the native matrix or decode the PNG twice.
    internal static void ValidateTemplate(byte[] png, Action<OpenCvSharp.Mat?>? inspect = null)
    {
        if (!ValidPngHeader(png)) throw TemplateSizeError();
        using var decoded = Decode(png, preserveAlpha: true);
        if (decoded.Channels() != 4) { inspect?.Invoke(null); return; }
        using var alpha = new OpenCvSharp.Mat();
        OpenCvSharp.Cv2.ExtractChannel(decoded, alpha, 3);
        if (alpha.Depth() == OpenCvSharp.MatType.CV_16U)
            alpha.ConvertTo(alpha, OpenCvSharp.MatType.CV_8U, 1.0 / 257);
        var visible = OpenCvSharp.Cv2.CountNonZero(alpha);
        if (visible == 0)
            throw new InvalidOperationException(L("The template is completely transparent. Select a visible area.", "Ảnh mẫu hoàn toàn trong suốt. Hãy chọn vùng có nội dung."));
        inspect?.Invoke(visible == alpha.Width * alpha.Height ? null : alpha);
    }

    private static InvalidOperationException TemplateSizeError() => new(L(
        "Choose a valid PNG up to 10 MB and 32 megapixels, or crop a smaller area.",
        "Hãy chọn ảnh PNG hợp lệ tối đa 10 MB và 32 megapixel hoặc cắt vùng nhỏ hơn."));

    internal static BitmapSource DecodeFrame(CapturedClientFrame frame)
    {
        using var stream = new MemoryStream(frame.Png, writable: false);
        var source = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if (frame.Width != source.PixelWidth || frame.Height != source.PixelHeight || !ValidSize(frame.Width, frame.Height))
            throw CaptureTarget.Changed();
        var result = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        result.Freeze();
        return result;
    }

    internal static Color Pixel(BitmapSource source, POINT point)
    {
        GamePointer.ValidateBounds(point.X, point.Y, source.PixelWidth, source.PixelHeight);
        var pixel = new byte[4];
        source.CopyPixels(new Int32Rect(point.X, point.Y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    internal static byte[] CropTemplate(CapturedClientFrame frame, WindowTarget target, FrameSelection selection)
    {
        var rect = selection.Bounds;
        if (rect.Width == frame.Width && rect.Height == frame.Height)
            throw new InvalidOperationException(L("Select just the part to match. The whole window is not saved.",
                "Chỉ chọn phần cần tìm. Studio không lưu toàn bộ ảnh cửa sổ."));
        var scaleX = target.ScaleToClient ? target.ReferenceClientWidth / (double)frame.Width : 1;
        var scaleY = target.ScaleToClient ? target.ReferenceClientHeight / (double)frame.Height : 1;
        var bytes = WindowFrameCapture.CropPng(frame.Png, rect.X, rect.Y, rect.Width, rect.Height, scaleX, scaleY);
        if (bytes.Length > MaxTemplateBytes) throw TemplateSizeError();
        return bytes;
    }

    internal static void Apply(AutomationAction action, WindowTarget target, int width, int height, FramePickerMode mode,
        FrameSelection selection, byte[]? template = null, Color? color = null, int? searchMargin = null)
    {
        GamePointer.ValidateBounds(selection.Start.X, selection.Start.Y, width, height);
        GamePointer.ValidateBounds(selection.End.X, selection.End.Y, width, height);
        var start = ClientGeometry.ToReference(selection.Start, target, width, height);
        var end = ClientGeometry.ToReference(selection.End, target, width, height);
        // Compute the whole optional change before mutating the editor's working copy.
        var area = searchMargin is { } margin && mode is FramePickerMode.Color or FramePickerMode.Template
            ? FrameSearchArea.Around(selection, margin, width, height, target).Stored : (Int32Rect?)null;
        switch (mode, action)
        {
            case (FramePickerMode.Point, PointerAction pointer):
                (pointer.ClientX, pointer.ClientY) = (end.X, end.Y);
                break;
            case (FramePickerMode.Drag, Models.DragAction drag):
                (drag.StartX, drag.StartY, drag.EndX, drag.EndY) = (start.X, start.Y, end.X, end.Y);
                break;
            case (FramePickerMode.Color, ColorScanAction scan) when color is { } sample:
                scan.ColorHex = $"#{sample.R:X2}{sample.G:X2}{sample.B:X2}";
                break;
            case (FramePickerMode.Template, ImageScanAction image) when template is { Length: > 0 }:
                image.TemplatePng = template;
                image.TemplateName = L("Window selection.png", "Vùng đã chọn.png");
                break;
            case (FramePickerMode.Region, ImageScanAction or ColorScanAction):
                var rect = selection.Bounds;
                if (target.ScaleToClient)
                {
                    var (x, w) = ClientGeometry.ScaleRange(rect.X, rect.Width, width, target.ReferenceClientWidth);
                    var (y, h) = ClientGeometry.ScaleRange(rect.Y, rect.Height, height, target.ReferenceClientHeight);
                    rect = new Int32Rect(x, y, w, h);
                }
                SetRegion(action, rect);
                break;
            default: throw new InvalidOperationException(L("The selection does not match this action.", "Vùng chọn không phù hợp với thao tác này."));
        }
        if (area is { } scope) SetRegion(action, scope);
    }

    internal static void SetRegion(AutomationAction action, Int32Rect rect)
    {
        if (action is ImageScanAction image)
            (image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight) = (rect.X, rect.Y, rect.Width, rect.Height);
        else if (action is ColorScanAction color)
            (color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight) = (rect.X, rect.Y, rect.Width, rect.Height);
    }

    internal static FramePreview Preview(AutomationAction source, WindowTarget target, CapturedClientFrame frame,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var action = ClientGeometry.Adapt(source, target, frame.Width, frame.Height);
        if (action is PointerAction point)
        {
            GamePointer.ValidateBounds(point.ClientX, point.ClientY, frame.Width, frame.Height);
            return new FramePreview(L("Target point", "Điểm đích") + $"   X {point.ClientX}   Y {point.ClientY}", true, new POINT(point.ClientX, point.ClientY));
        }

        var region = action switch
        {
            ImageScanAction image => new Int32Rect(image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight),
            ColorScanAction color => new Int32Rect(color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight),
            _ => throw new InvalidOperationException()
        };
        var roi = VisionImage.Region(frame.Width, frame.Height, region.X, region.Y, region.Width, region.Height);
        Int32Rect? outline = region.Width > 0 ? new Int32Rect(roi.X, roi.Y, roi.Width, roi.Height) : null;
        var match = action switch
        {
            ImageScanAction image => VisualMatchingService.FindInPng(frame.Png, image.TemplatePng, region.X, region.Y, region.Width, region.Height,
                image.SimilarityPercent / 100d, image.TemplateScaleX, image.TemplateScaleY, token),
            ColorScanAction color => VisualMatchingService.FindColorInPng(frame.Png, color.ColorHex, color.Tolerance, color.MinimumPixels,
                region.X, region.Y, region.Width, region.Height, token),
            _ => throw new InvalidOperationException()
        };

        token.ThrowIfCancellationRequested();
        var disappear = action is WaitForImageAction { WaitForDisappear: true } or WaitForColorAction { WaitForDisappear: true };
        var result = (match.Found, disappear) switch
        {
            (true, true) => L("Still visible", "Vẫn còn hiển thị"),
            (true, false) => L("Match found", "Đã tìm thấy"),
            (false, true) => L("Disappearance condition met", "Đã đạt điều kiện biến mất"),
            _ when match.Observation?.HasCandidate == true => L("Below threshold", "Chưa đạt ngưỡng"),
            _ => L("No match", "Không tìm thấy")
        };
        var evidence = MatchObservation.Describe(match);
        if (evidence.Length != 0) result += "   " + evidence;
        if (!match.Found) return new FramePreview(result, disappear, Region: outline) { Observation = match.Observation };

        var at = new POINT(match.CenterX, match.CenterY);
        if (action is ClickImageAction or ClickColorAction)
        {
            var click = BackgroundAutomationRunner.CreateVisualClick(action, match, frame.Width, frame.Height);
            at = new POINT(click.ClientX, click.ClientY);
        }
        result += $"   X {at.X}   Y {at.Y}";
        // The center of a hollow color component may deliberately be outside its bounding-box center.
        Int32Rect? matched = action is ImageScanAction
            ? new Int32Rect(match.CenterX - match.Width / 2, match.CenterY - match.Height / 2, match.Width, match.Height)
            : null;
        return new FramePreview(result, !disappear, at, matched, outline) { Observation = match.Observation };
    }
}
