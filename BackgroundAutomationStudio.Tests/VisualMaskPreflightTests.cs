using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualMaskPreflightTests
{
    private static readonly WindowTarget Target = new()
        { ScaleToClient = true, ReferenceClientWidth = 1280, ReferenceClientHeight = 720 };

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(3, 3, false)]
    [InlineData(1, 2, false)]
    public void CheckActualScaledMaskBeforeAnyEarlierInput(int x, int y, bool remains)
    {
        using var tiny = new Mat(new Size(4, 4), MatType.CV_8UC4, Scalar.All(0));
        tiny.Set(y, x, new Vec4b(11, 200, 61, 255));
        var wait = new WaitForImageAction { TemplatePng = VisionImage.Encode(tiny), WaitForDisappear = true };
        AutomationAction[] steps = [new KeyPressAction { KeyName = "A" }, wait];
        WorkflowPreflight.Validate(steps, Target, (1280, 720));
        WorkflowPreflight.Validate(steps, Target, (1920, 1080));
        if (remains) WorkflowPreflight.Validate(steps, Target, (320, 180));
        else
        {
            var error = Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate(steps, Target, (320, 180)));
            Assert.Contains("2", error.Message);
        }
    }

    [Fact]
    public void ATransparentMarginMaySurviveAtANearbyScale()
    {
        // At the primary 0.5x size this point is absent, but 1.2x of 0.5x samples it.
        using var sparse = new Mat(new Size(10, 10), MatType.CV_8UC4, Scalar.All(0));
        sparse.Set(1, 1, new Vec4b(11, 200, 61, 255));
        var template = VisionImage.Encode(sparse);
        var wait = new WaitForImageAction { TemplatePng = template, WaitForDisappear = true };
        WorkflowPreflight.Validate([wait], Target, (640, 360));
        using var frame = new Mat(new Size(50, 50), MatType.CV_8UC3, new Scalar(11, 200, 61));
        var result = VisualMatchingService.FindInPng(VisionImage.Encode(frame), template, 0, 0, 0, 0, 1, .5, .5);
        Assert.True(result.Found);
    }

    [Fact]
    public void SixteenBitAlphaMustRemainVisibleAfterNormalization()
    {
        using var barelyVisible = new Mat(new Size(20, 10), MatType.CV_16UC4, new Scalar(65535, 200, 3000, 1));
        var template = VisionImage.Encode(barelyVisible);
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.ValidateTemplate(template));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate(
            [new WaitForImageAction { TemplatePng = template }], Target, (1280, 720)));
    }
}
