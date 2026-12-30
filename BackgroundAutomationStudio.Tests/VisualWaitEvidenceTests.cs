using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualWaitEvidenceTests
{
    private static VisualMatchResult SplitLetters() =>
        VisualMatchResult.NotFound with { Observation = MatchObservation.Color(121, 1149, 650) };

    [Fact]
    public async Task ColorMissDescribesTheConnectedThresholdWithoutDesignatingAClick()
    {
        var evidence = new VisualWaitEvidence();
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            0, 100, false, "deadline", _ => SplitLetters(), () => true,
            _ => Task.CompletedTask, default, evidence));
        Assert.StartsWith("deadline", timeout.Message);
        Assert.Contains("121", timeout.Message);
        Assert.Contains("650", timeout.Message);
        Assert.Throws<InvalidOperationException>(() =>
            BackgroundAutomationRunner.CreateVisualClick(new ClickColorAction(), SplitLetters(), 640, 480));
    }

    [Fact]
    public async Task ChangedTargetCannotLeakRejectedFrameDataOrSatisfyDisappearance()
    {
        var evidence = new VisualWaitEvidence();
        evidence.Observe(SplitLetters());
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            0, 100, true, "deadline", _ => SplitLetters(), () => false,
            _ => Task.CompletedTask, default, evidence));
        Assert.NotEqual("deadline", timeout.Message);
        Assert.DoesNotContain("121", timeout.Message);
        Assert.DoesNotContain("650", timeout.Message);
    }

    [Fact]
    public async Task AnInvalidCaptureHasItsOwnExplanation()
    {
        var evidence = new VisualWaitEvidence();
        evidence.Observe(SplitLetters());
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            0, 100, false, "deadline", _ => throw new VisualCaptureException("no usable image"), () => true,
            _ => Task.CompletedTask, default, evidence));
        Assert.Contains("no usable image", timeout.Message);
        Assert.DoesNotContain("121", timeout.Message);
        Assert.IsType<VisualCaptureException>(timeout.InnerException);
    }

    [Fact]
    public void ANewValidatedFrameReplacesTheEarlierObservation()
    {
        var evidence = new VisualWaitEvidence();
        evidence.Observe(SplitLetters());
        evidence.Observe(new VisualMatchResult(true, 42, 42, 0.96, 20, 20)
            { Observation = MatchObservation.Image(0.96, 0.95) });
        var explanation = evidence.Explain("last");
        Assert.DoesNotContain("121", explanation);
        Assert.Contains("96", explanation);
        Assert.Contains("95", explanation);
        evidence.Observe(VisualMatchResult.NotFound);
        Assert.Equal("last", evidence.Explain("last"));
    }

    [Fact]
    public void HeldVisualWaitIsVisibleOnEachWorkflowRow()
    {
        var wait = new WaitForColorAction { HoldKeys = "right" };
        Assert.StartsWith("Hold RIGHT", ActionPresentation.Describe(wait, false));
        Assert.StartsWith("Giữ RIGHT", ActionPresentation.Describe(wait, true));
        wait.HoldKeys = null;
        Assert.DoesNotContain("RIGHT", ActionPresentation.Describe(wait, false));
    }
}
