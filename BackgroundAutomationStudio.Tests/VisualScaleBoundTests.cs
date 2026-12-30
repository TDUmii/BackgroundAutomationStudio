using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualScaleBoundTests
{
    private static Mat Icon()
    {
        var icon = new Mat(new Size(40, 40), MatType.CV_8UC3, new Scalar(17, 28, 39));
        Cv2.Rectangle(icon, new Rect(2, 3, 35, 34), new Scalar(0, 33, 219), -1);
        Cv2.Line(icon, new Point(7, 12), new Point(23, 27), new Scalar(120, 255, 255), 2);
        icon.Set(19, 19, new Vec3b(0, 240, 11));
        return icon;
    }

    private static Mat Masked(Mat icon)
    {
        var rgba = new Mat();
        Cv2.CvtColor(icon, rgba, ColorConversionCodes.BGR2BGRA);
        Cv2.Rectangle(rgba, new Rect(0, 0, 40, 2), new Scalar(14, 75, 195, 0), -1);
        return rgba;
    }

    [Theory]
    [InlineData(0, 1.0, true)]
    [InlineData(1, 1.0, false)]
    [InlineData(1, .99, true)]
    [InlineData(8, .99, true)]
    [InlineData(9, .99, true)]
    public void AProbeAloneCannotAcceptOrRejectAMaskedTemplate(byte change, double threshold, bool expected)
    {
        using var icon = Icon();
        using var rgba = Masked(icon);
        using var scene = new Mat(new Size(640, 520), MatType.CV_8UC3, new Scalar(12, 13, 14));
        // This decoy passes every probe but fails the complete RGB comparison.
        using var decoy = new Mat(scene, new Rect(56, 50, 40, 40));
        using var actual = new Mat(scene, new Rect(510, 351, 40, 40));
        icon.CopyTo(decoy);
        Cv2.Rectangle(decoy, new Rect(7, 22, 18, 4), Scalar.White, -1);
        icon.CopyTo(actual);
        actual.Set(19, 19, new Vec3b(change, 240, 11));
        var hit = VisualMatchingService.FindInPng(VisionImage.Encode(scene), VisionImage.Encode(rgba),
            11, 17, 600, 480, threshold);
        Assert.Equal(expected, hit.Found);
        Assert.Equal(expected ? (530, 371) : (0, 0), (hit.CenterX, hit.CenterY));
        Assert.Equal(1 - change / Math.Sqrt(40 * 38 * 3) / 255, hit.Similarity, 8);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APrecisionMatchAtAnotherScaleCanBeatANearMatch(bool masked)
    {
        using var icon = Icon();
        using var needle = masked ? Masked(icon) : icon.Clone();
        using var scene = new Mat(new Size(650, 490), MatType.CV_8UC3, new Scalar(12, 13, 14));
        using var close = new Mat(scene, new Rect(30, 50, 40, 40));
        using var exact = new Mat(scene, new Rect(555, 392, 36, 36));
        icon.CopyTo(close);
        close.Set(19, 19, new Vec3b(1, 240, 11));
        Cv2.Resize(icon, exact, exact.Size(), 0, 0, masked ? InterpolationFlags.Nearest : InterpolationFlags.Area);
        var hit = VisualMatchingService.FindInPng(VisionImage.Encode(scene), VisionImage.Encode(needle),
            0, 0, 0, 0, 1);
        Assert.Equal((true, 573, 410, 36, 36, 1d), (hit.Found, hit.CenterX, hit.CenterY, hit.Width, hit.Height, hit.Similarity));
    }

    [Fact]
    public void AnEntirelyTransparentProbeSetFallsBackToTheFullMask()
    {
        using var scene = new Mat(new Size(650, 490), MatType.CV_8UC3, new Scalar(1, 2, 3));
        using var needle = new Mat(new Size(40, 40), MatType.CV_8UC4, new Scalar(207, 112, 7, 0));
        Cv2.Rectangle(scene, new Rect(322, 319, 4, 5), new Scalar(50, 210, 40), -1);
        Cv2.Rectangle(needle, new Rect(2, 19, 4, 5), new Scalar(50, 210, 40, 255), -1);
        var hit = VisualMatchingService.FindInPng(VisionImage.Encode(scene), VisionImage.Encode(needle),
            0, 0, 0, 0, 1);
        Assert.Equal((true, 340, 320), (hit.Found, hit.CenterX, hit.CenterY));
    }
}
