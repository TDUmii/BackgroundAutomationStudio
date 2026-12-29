using System.Buffers.Binary;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class GameVisionTests
{
    private static readonly Scalar Green = new(0x30, 0xc4, 0x05);
    private const string GreenHex = "#05C430";

    [Fact]
    public void Color_MinimumPixelsCountsSinglePixelsAndThinSegments()
    {
        using var image = Canvas(30, 20);
        image.Set(2, 4, new Vec3b(0x30, 0xc4, 0x05));
        Cv2.Line(image, new Point(10, 8), new Point(16, 8), Green);
        var png = VisionImage.Encode(image);

        var pixel = VisualMatchingService.FindColorInPng(png, GreenHex, 0, 1, 0, 0, 8, 8);
        var segment = VisualMatchingService.FindColorInPng(png, GreenHex, 0, 7, 2, 2, 25, 12);

        Assert.True(pixel.Found);
        Assert.Equal((4, 2, 1, 1), (pixel.CenterX, pixel.CenterY, pixel.Width, pixel.Height));
        Assert.Equal((13, 8, 7, 1), (segment.CenterX, segment.CenterY, segment.Width, segment.Height));
        Assert.False(VisualMatchingService.FindColorInPng(png, GreenHex, 0, 8, 0, 0, 0, 0).Found);
    }

    [Fact]
    public void Color_HollowComponentNeverClicksItsEmptyCenter()
    {
        using var image = Canvas(60, 60);
        Cv2.Rectangle(image, new Rect(25, 15, 19, 19), Green, 1);
        var png = VisionImage.Encode(image);

        var ring = VisualMatchingService.FindColorInPng(png, GreenHex, 0, 72, 10, 8, 40, 30);

        Assert.True(ring.Found);
        Assert.Equal((19, 19), (ring.Width, ring.Height));
        Assert.Equal(GreenHex, WindowFrameCapture.SampleColorHex(png, ring.CenterX, ring.CenterY));
        Assert.False(VisualMatchingService.FindColorInPng(png, GreenHex, 0, 73, 0, 0, 0, 0).Found);
    }

    [Fact]
    public void Color_LargestActualAreaWinsOverOutlineEnclosingMoreSpace()
    {
        using var image = Canvas(100, 65);
        Cv2.Rectangle(image, new Rect(4, 5, 29, 29), Green, 1);
        Cv2.Rectangle(image, new Rect(64, 28, 12, 12), Green, -1);
        var match = VisualMatchingService.FindColorInPng(VisionImage.Encode(image), GreenHex, 0, 1, 0, 0, 0, 0);
        Assert.Equal((70, 34, 12, 12), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Fact]
    public void Color_ClipsOversizedRegionWithoutWrappingCoordinates()
    {
        using var image = Canvas(100, 65);
        Cv2.Rectangle(image, new Rect(94, 59, 6, 6), Green, -1);
        var match = VisualMatchingService.FindColorInPng(VisionImage.Encode(image), GreenHex, 0, 16, 96, 61, int.MaxValue, int.MaxValue);
        Assert.Equal((98, 63, 4, 4), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Theory]
    [InlineData(100, 0, 1, 1)]
    [InlineData(0, 65, 4, 4)]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 0, 1, 0)]
    [InlineData(-1, 0, 5, 5)]
    [InlineData(0, -1, 5, 5)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue)]
    public void InvalidRegionCannotBecomeADifferentRegionOrFalseDisappearance(int x, int y, int width, int height)
    {
        using var image = Canvas(100, 65);
        var png = VisionImage.Encode(image);
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindColorInPng(png, "#000000", 0, 1, x, y, width, height));
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindInPng(png, png, x, y, width, height, .9));
    }

    [Fact]
    public void FlatTemplate_DoesNotMatchAnotherSolidColor()
    {
        using var image = new Mat(new Size(80, 40), MatType.CV_8UC3, new Scalar(60, 60, 60));
        using var template = new Mat(new Size(12, 10), MatType.CV_8UC3, new Scalar(255, 255, 255));
        var match = Match(image, template, .9);
        Assert.False(match.Found);
        Assert.InRange(match.Similarity, .23, .24);
    }

    [Fact]
    public void FlatTemplate_PureBlackMatchesDarkPatchWithExactCoordinates()
    {
        using var image = new Mat(new Size(80, 40), MatType.CV_8UC3, Scalar.White);
        using var template = Canvas(8, 8);
        Cv2.Rectangle(image, new Rect(28, 9, 8, 8), Scalar.Black, -1);
        var match = Match(image, template, 1);
        Assert.True(match.Found);
        Assert.Equal((32, 13, 8, 8), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Fact]
    public void TexturedTemplate_RejectsWrongColorSilhouetteAndFindsExactCandidate()
    {
        using var image = Canvas(120, 60);
        using var needle = Canvas(20, 20);
        Cv2.Rectangle(needle, new Rect(5, 5, 10, 10), new Scalar(0, 0, 255), -1);
        Cv2.Rectangle(image, new Rect(8, 8, 10, 10), new Scalar(0, 130, 0), -1); // Similar gray levels.
        using var truePatch = new Mat(image, new Rect(80, 20, 20, 20));
        needle.CopyTo(truePatch);

        var result = Match(image, needle, 1);

        Assert.True(result.Found);
        Assert.Equal((90, 30, 20, 20), (result.CenterX, result.CenterY, result.Width, result.Height));
        Assert.Equal(1d, result.Similarity);
    }

    [Fact]
    public void TransparentTemplate_IgnoresInvisibleMargins()
    {
        using var image = new Mat(new Size(90, 60), MatType.CV_8UC3, Scalar.White);
        using var needle = new Mat(new Size(12, 15), MatType.CV_8UC4, new Scalar(20, 40, 60, 0));
        Cv2.Rectangle(needle, new Rect(2, 4, 7, 5), new Scalar(48, 196, 5, 255), -1);
        Cv2.Rectangle(image, new Rect(30, 28, 7, 5), Green, -1);
        var match = Match(image, needle, 1);
        Assert.True(match.Found);
        Assert.Equal((34, 31, 12, 15), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Fact]
    public void TransparentTemplate_RejectsCompletelyInvisibleInput()
    {
        using var image = Canvas(90, 60);
        using var template = new Mat(new Size(10, 8), MatType.CV_8UC4, Scalar.All(0));
        Assert.Throws<InvalidOperationException>(() => Match(image, template, 0.2));
    }

    [Fact]
    public void Template_HandlesDifferentHorizontalAndVerticalClientScales()
    {
        using var image = Canvas(140, 100);
        using var template = Canvas(20, 16);
        Cv2.Rectangle(template, new Rect(3, 6, 9, 8), Green, -1);
        Cv2.Line(template, new Point(0, 2), new Point(15, 8), Scalar.White, 2);
        using var resized = new Mat(image, new Rect(76, 52, 30, 12));
        Cv2.Resize(template, resized, new Size(30, 12), 0, 0, InterpolationFlags.Linear);

        var match = VisualMatchingService.FindInPng(VisionImage.Encode(image), VisionImage.Encode(template), 60, 40, 60, 40, 1, 1.5, .75);

        Assert.True(match.Found);
        Assert.Equal((91, 58, 30, 12), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Fact]
    public void Template_HandlesSmallerNearbyScale()
    {
        using var image = Canvas(160, 100);
        using var template = Canvas(40, 30);
        Cv2.Rectangle(template, new Rect(7, 10, 18, 13), Green, -1);
        Cv2.Line(template, new Point(3, 2), new Point(30, 15), Scalar.White, 3);
        using var resized = new Mat(image, new Rect(40, 48, 32, 24));
        Cv2.Resize(template, resized, new Size(32, 24), 0, 0, InterpolationFlags.Area);

        var match = Match(image, template, 1);

        Assert.True(match.Found);
        Assert.Equal((56, 60, 32, 24), (match.CenterX, match.CenterY, match.Width, match.Height));
    }

    [Fact]
    public void Template_NeverAllocatesForOversizedScaleOrConfirmsDisappearWhenTemplateCannotFit()
    {
        using var image = Canvas(20, 20);
        var png = VisionImage.Encode(image);
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindInPng(png, png, 0, 0, 5, 5, .8));
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindInPng(png, png, 0, 0, 0, 0, .8, double.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => VisualMatchingService.FindInPng(png, png, 0, 0, 0, 0, .8, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => VisualMatchingService.FindInPng(png, png, 0, 0, 0, 0, .8, 1, 0));
    }

    [Fact]
    public void Png_HugeOrInvalidDimensionsAreRejectedBeforeDecode()
    {
        using var image = Canvas(16, 16);
        var png = VisionImage.Encode(image);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), int.MaxValue);
        Assert.Throws<InvalidOperationException>(() => VisionImage.Decode(png));
        Assert.Throws<InvalidOperationException>(() => VisionImage.Decode([]));
        Assert.Throws<InvalidOperationException>(() => VisionImage.Decode(new byte[200]));
        Assert.True(VisionImage.ValidSize(7680, 4320));
        Assert.False(VisionImage.ValidSize(8193, 4096));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void BlankLiveImage_IsNotAValidNegativeOrBlackMatch(int value)
    {
        using var image = new Mat(new Size(80, 40), MatType.CV_8UC3, Scalar.All(value));
        var ex = Assert.Throws<VisualCaptureException>(() => VisionImage.RequireContent(image));
        Assert.True(ex.IsTransient);
        Cv2.Rectangle(image, new Rect(6, 3, 7, 8), Green, -1);
        VisionImage.RequireContent(image);
    }

    [Fact]
    public void CropAndSample_MapExactPixelsAtBottomRightAndRejectOffClient()
    {
        using var image = Canvas(75, 41);
        Cv2.Rectangle(image, new Rect(73, 39, 2, 2), Green, -1);
        var png = VisionImage.Encode(image);
        var crop = WindowFrameCapture.CropPng(png, 70, 38, 5, 3);
        Assert.Equal("#000000", WindowFrameCapture.SampleColorHex(crop, 0, 0));
        Assert.Equal(GreenHex, WindowFrameCapture.SampleColorHex(crop, 4, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.SampleColorHex(crop, -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.SampleColorHex(crop, 4, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.CropPng(png, 70, 38, 6, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.CropPng(png, 70, 38, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.CropPng(png, int.MaxValue, 0, 2, 2));
    }

    [Theory]
    [InlineData(1.5, 1.5, 24, 18)]
    [InlineData(0.5, 0.5, 8, 6)]
    [InlineData(0.5, 2, 8, 24)]
    [InlineData(2, 0.5, 32, 6)]
    [InlineData(0.01, 0.01, 1, 1)]
    public void Crop_SavesCleanReferencePixelsAcrossIndependentAxes(double xScale, double yScale, int width, int height)
    {
        using var original = Canvas(36, 28);
        Cv2.Rectangle(original, new Rect(14, 12, 16, 12), Green, -1);
        var png = WindowFrameCapture.CropPng(VisionImage.Encode(original), 14, 12, 16, 12, xScale, yScale);
        using var crop = VisionImage.Decode(png);
        Assert.Equal((width, height), (crop.Width, crop.Height));
        Assert.Equal(GreenHex, WindowFrameCapture.SampleColorHex(png, 0, 0));
        Assert.Equal(GreenHex, WindowFrameCapture.SampleColorHex(png, width - 1, height - 1));
    }

    [Fact]
    public void Crop_InvalidOrOversizedReferenceIsRejectedBeforeAllocation()
    {
        using var image = Canvas(12, 15);
        var png = VisionImage.Encode(image);
        foreach (var scale in new[] { 0, -1, double.NaN, double.PositiveInfinity, double.MaxValue, 1000 })
            Assert.Throws<ArgumentOutOfRangeException>(() => WindowFrameCapture.CropPng(png, 0, 0, 12, 15, scale, scale));
    }

    [Fact]
    public void ClientGeometry_UsesExactDwmBoundsOrOuterWindowOnNegativeMonitor()
    {
        var target = new CaptureTarget(new IntPtr(10), 1, 2, -1630, 102, 800, 600);
        var extended = new RECT { Left = -1631, Top = 70, Right = -829, Bottom = 703 };
        var outer = new RECT { Left = -1638, Top = 70, Right = -822, Bottom = 710 };
        Assert.Equal(new Rect(0, 0, 800, 600), target.ClientCrop(800, 600, extended, outer));
        Assert.Equal(new Rect(1, 32, 800, 600), target.ClientCrop(802, 633, extended, outer));
        Assert.Equal(new Rect(8, 32, 800, 600), target.ClientCrop(816, 640, extended, outer));
        Assert.Throws<VisualCaptureException>(() => target.ClientCrop(802, 631, extended, outer));
        Assert.Throws<VisualCaptureException>(() => target.ClientCrop(320, 200, default, default));
    }

    private static Mat Canvas(int w, int h) => new(new Size(w, h), MatType.CV_8UC3, Scalar.Black);

    private static VisualMatchResult Match(Mat image, Mat template, double threshold) =>
        VisualMatchingService.FindInPng(VisionImage.Encode(image), VisionImage.Encode(template), 0, 0, 0, 0, threshold);
}
