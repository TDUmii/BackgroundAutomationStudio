using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualFrameFreshnessTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SlowMatchingCannotRenewTheAgeOfAnOldFrame(bool image)
    {
        // The pixels were already available 750 ms before the hypothetical mouse-down.
        var now = Stopwatch.GetTimestamp();
        var ready = now - Stopwatch.Frequency * 3 / 4;
        using var scene = new Mat(new Size(140, 80), MatType.CV_8UC3, new Scalar(34, 37, 40));
        Cv2.Rectangle(scene, new Rect(64, 37, 12, 12), new Scalar(0, 0, 250), -1);
        using var needle = new Mat(scene, new Rect(64, 37, 12, 12));
        var matcher = new VisualMatchingService((_, _) =>
            Task.FromResult(new CapturedPixels(scene.Clone(), "Test") { ReadyAt = ready }));
        var result = image
            ? matcher.Find(IntPtr.Zero, VisionImage.Encode(needle), 0, 0, 0, 0, 1)
            : matcher.FindColor(IntPtr.Zero, "#FA0000", 0, 20, 0, 0, 0, 0);
        Assert.True(result.Found);
        Assert.Equal((140, 80, ready), result.SourceFrame);
        Assert.False(result.CoversClient((141, 80)));
        Assert.False(result.CoversClient((140, 78)));
        Assert.True(result.CoversClient((140, 80)));
        var click = BackgroundAutomationRunner.CreateVisualClick(
            image ? new ClickImageAction() : new ClickColorAction(), result, 140, 80);
        var guarded = new BackgroundAutomationRunner.VisualClick(click, 4, (140, 80), result.SourceFrame!.Value.ReadyAt);
        Assert.Throws<InvalidOperationException>(() => guarded.Validate(true, 4, (140, 80), now));
        guarded.Validate(true, 4, (140, 80), ready + Stopwatch.Frequency / 4);
    }

    [Fact]
    public void AFailedSearchFromTheWrongSizeDoesNotProveDisappearance()
    {
        var matcher = new VisualMatchingService((_, _) => Task.FromResult(new CapturedPixels(
            new Mat(new Size(64, 32), MatType.CV_8UC3, new Scalar(44, 22, 38)), "Test")));
        var result = matcher.FindColor(IntPtr.Zero, "#FA0000", 0, 10, 0, 0, 0, 0);
        Assert.False(result.Found);
        Assert.False(result.CoversClient((128, 64)));
        Assert.True(result.CoversClient((64, 32)));
        Assert.Equal(VisualMatchResult.NotFound, result);
        Assert.Null(VisualMatchResult.NotFound.SourceFrame);
    }
}
