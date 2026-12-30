using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class VisualReleaseAuditTests
{
    private static Mat Surface() => new(new Size(120, 80), MatType.CV_8UC3, new Scalar(70, 65, 60));

    [Fact]
    public void DisappearingScaleMaskCannotAuthorizeWait()
    {
        using var frame = Surface();
        using var tiny = new Mat(new Size(4, 4), MatType.CV_8UC4, Scalar.All(0));
        tiny.Set(3, 3, new Vec4b(11, 200, 61, 255));
        var png = VisionImage.Encode(tiny);
        FramePickerSession.ValidateTemplate(png);
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindInPng(
            VisionImage.Encode(frame), png, 0, 0, 0, 0, .9, .25, .25));
    }

    [Fact]
    public void TransparentRgbCannotBleedIntoTheClickTargetOnResize()
    {
        using var frame = Surface();
        using var template = new Mat(new Size(4, 4), MatType.CV_8UC4, new Scalar(0, 0, 240, 0));
        template.Set(0, 0, new Vec4b(0, 240, 0, 255));
        frame.Set(3, 2, new Vec3b(0, 15, 225));
        frame.Set(60, 80, new Vec3b(0, 240, 0));
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(template),
            0, 0, 0, 0, 1, .25, .25);
        Assert.Equal((true, 80, 60), (result.Found, result.CenterX, result.CenterY));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResizedClientCannotQuietlyClipAnExplicitSearchArea(bool image)
    {
        using var frame = Surface();
        using var template = new Mat(new Size(5, 5), MatType.CV_8UC3, new Scalar(11, 200, 61));
        var matcher = new VisualMatchingService((_, _) => Task.FromResult(new CapturedPixels(frame.Clone(), "Test")));
        if (image)
            Assert.Throws<InvalidOperationException>(() => matcher.Find(IntPtr.Zero, VisionImage.Encode(template), 100, 20, 35, 40, .99));
        else
            Assert.Throws<InvalidOperationException>(() => matcher.FindColor(IntPtr.Zero, "#3DC80B", 0, 3, 100, 20, 35, 40));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewCannotClaimDisappearanceInAPartialSearchArea(bool image)
    {
        using var frame = Surface();
        using var needle = new Mat(new Size(5, 5), MatType.CV_8UC3, new Scalar(11, 200, 61));
        AutomationAction action = image
            ? new WaitForImageAction { TemplatePng = VisionImage.Encode(needle), RegionX = 90, RegionWidth = 50,
                RegionY = 0, RegionHeight = 40, WaitForDisappear = true }
            : new WaitForColorAction { ColorHex = "#3DC80B", RegionX = 90, RegionWidth = 50,
                RegionY = 0, RegionHeight = 40, WaitForDisappear = true };
        var pixels = new CapturedClientFrame(VisionImage.Encode(frame), frame.Width, frame.Height, "Test");
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.Preview(action, new WindowTarget(), pixels));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(.9)]
    public void EqualGrayscaleDecoysCannotHideAnExactColorMatch(double threshold)
    {
        // Both team fills map to gray level 69. Only the last icon has the exact requested color.
        using var frame = new Mat(new Size(32 * 16, 16), MatType.CV_8UC3, new Scalar(35, 28, 20));
        for (var index = 0; index < 32; index++)
        {
            Cv2.Rectangle(frame, new Rect(index * 16 + 2, 2, 12, 12),
                index == 31 ? new Scalar(0, 0, 230) : new Scalar(0, 20, 191), -1);
            Cv2.Line(frame, new Point(index * 16 + 3, 4), new Point(index * 16 + 9, 8), Scalar.White);
        }
        using var needle = new Mat(frame, new Rect(31 * 16, 0, 16, 16));
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            0, 0, 0, 0, threshold);
        Assert.Equal((true, 31 * 16 + 8, 8, 1.0), (result.Found, result.CenterX, result.CenterY, result.Similarity));
        // The same fallback must neither search outside its ROI nor inflate a similar color.
        var outside = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            16, 0, 30 * 16, 16, 1);
        Assert.False(outside.Found);
        Assert.InRange(outside.Similarity, .91, .94);
        var inside = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            16, 0, 31 * 16, 16, threshold);
        Assert.Equal((true, 504, 8, 1.0), (inside.Found, inside.CenterX, inside.CenterY, inside.Similarity));
    }
}
