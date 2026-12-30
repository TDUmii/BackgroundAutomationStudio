using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class UniformSearchTests
{
    private static readonly Rect Roi = new(21, 13, 584, 468);
    private static readonly Scalar Fill = new(87, 137, 213);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void EveryPlacementInAUniformRoiHasTheSameScore(bool alpha, bool exact)
    {
        using var frame = new Mat(new Size(650, 530), MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(frame, Roi, Fill, -1);
        using var template = new Mat(new Size(24, 18), alpha ? MatType.CV_8UC4 : MatType.CV_8UC3,
            new Scalar(exact ? 87 : 88, 137, 213, 255));
        if (alpha) Cv2.Rectangle(template, new Rect(0, 0, 24, 3), new Scalar(222, 11, 5, 0), -1);
        var match = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(template),
            Roi.X, Roi.Y, Roi.Width, Roi.Height, 1);
        Assert.Equal(exact, match.Found);
        Assert.Equal(exact ? (Roi.X + 12, Roi.Y + 9) : (0, 0), (match.CenterX, match.CenterY));
        Assert.Equal(exact ? 1.0 : 1 - 1 / Math.Sqrt(3) / 255, match.Similarity, 8);
        Assert.True(match.Observation!.HasCandidate);
    }

    [Fact]
    public void OneDifferentPixelOutsideTheProbesMustBeSearched()
    {
        using var frame = new Mat(new Size(650, 530), MatType.CV_8UC3, Fill);
        frame.Set(182, 327, new Vec3b(255, 0, 0));
        using var template = new Mat(frame, new Rect(325, 179, 18, 22));
        var match = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(template),
            Roi.X, Roi.Y, Roi.Width, Roi.Height, 1);
        Assert.Equal((true, 334, 190, 1.0), (match.Found, match.CenterX, match.CenterY, match.Similarity));
    }

    [Fact]
    public void AConstantBackgroundHasNoPositiveCorrelationWithATexturedIcon()
    {
        using var frame = new Mat(new Size(650, 530), MatType.CV_8UC3, Fill);
        using var template = new Mat(new Size(20, 20), MatType.CV_8UC3, Fill);
        Cv2.Rectangle(template, new Rect(8, 6, 4, 9), Scalar.White, -1);
        var match = VisualMatchingService.FindInPng(VisionImage.Encode(frame), VisionImage.Encode(template),
            0, 0, 0, 0, .9);
        Assert.False(match.Found);
        Assert.False(match.Observation!.HasCandidate);
        Assert.Null(match.Observation.BestSimilarity);
    }
}
