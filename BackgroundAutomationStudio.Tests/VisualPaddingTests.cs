using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualPaddingTests
{
    private static readonly Rect Roi = new(21, 8, 120, 90);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(82, 0)]
    [InlineData(0, 66)]
    [InlineData(82, 66)]
    [InlineData(11, 31)]
    public void RectangularAlphaSupportsAsymmetricPaddingAtEveryEdge(int x, int y)
    {
        using var frame = new Mat(new Size(172, 120), MatType.CV_8UC3, new Scalar(31, 75, 105));
        using var needle = new Mat(new Size(38, 24), MatType.CV_8UC4, new Scalar(255, 130, 180, 0));
        var mask = new Rect(3, 2, 19, 13);
        Cv2.Rectangle(needle, mask, new Scalar(19, 244, 120, 255), -1);
        Cv2.Line(needle, new Point(4, 3), new Point(19, 12), new Scalar(205, 18, 62, 255));
        using var content = new Mat(needle, mask);
        using var placement = new Mat(frame, new Rect(Roi.X + x + mask.X, Roi.Y + y + mask.Y, mask.Width, mask.Height));
        Cv2.CvtColor(content, placement, ColorConversionCodes.BGRA2BGR);
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            Roi.X, Roi.Y, Roi.Width, Roi.Height, 1);
        Assert.Equal((true, Roi.X + x + 19, Roi.Y + y + 12, 38, 24),
            (result.Found, result.CenterX, result.CenterY, result.Width, result.Height));
    }

    [Fact]
    public void VisibleContentInsideTheRoiIsNotEnoughWhenPaddingWouldProtrude()
    {
        using var frame = new Mat(new Size(172, 120), MatType.CV_8UC3, new Scalar(31, 75, 105));
        using var needle = new Mat(new Size(38, 24), MatType.CV_8UC4, Scalar.All(0));
        Cv2.Rectangle(needle, new Rect(12, 6, 4, 4), new Scalar(23, 12, 214, 255), -1);
        Cv2.Rectangle(frame, new Rect(Roi.X + 1, Roi.Y + 1, 4, 4), new Scalar(23, 12, 214), -1);
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            Roi.X, Roi.Y, Roi.Width, Roi.Height, 1);
        Assert.False(result.Found);
    }

    [Fact]
    public void OneTransparentHoleRequiresTheNonRectangularMask()
    {
        using var frame = new Mat(new Size(100, 60), MatType.CV_8UC3, new Scalar(31, 75, 105));
        using var needle = new Mat(new Size(25, 25), MatType.CV_8UC4, new Scalar(22, 167, 207, 255));
        needle.Set(7, 6, new Vec4b(255, 255, 255, 0));
        Cv2.Rectangle(frame, new Rect(57, 12, 25, 25), new Scalar(22, 167, 207), -1);
        frame.Set(19, 63, new Vec3b(0, 0, 0));
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(needle),
            0, 0, 0, 0, 1);
        Assert.Equal((true, 69, 24), (result.Found, result.CenterX, result.CenterY));
    }
}
