using BackgroundAutomationStudio.Services;
using static BackgroundAutomationStudio.Services.CaptureStep;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class CaptureTraceTests
{
    [Fact]
    public void CaptureFailure_IsIndependentOfLocalizedMessageAndHResult()
    {
        var blank = VisionImage.BlankFrame();
        var changed = CaptureTarget.Changed();
        var target = new CaptureTarget(new IntPtr(1), 1, 1, 100, 200, 40, 30);
        var crop = Assert.Throws<VisualCaptureException>(() => target.ClientCrop(50, 35, default, default));
        Assert.Equal(blank.HResult, changed.HResult);
        Assert.Equal(changed.HResult, crop.HResult);
        Assert.Equal(CaptureFailure.BlankFrame, blank.Failure);
        Assert.Equal(CaptureFailure.TargetChanged, changed.Failure);
        Assert.Equal(CaptureFailure.ClientCrop, crop.Failure);
        Assert.Equal(CaptureFailure.Unknown, new VisualCaptureException("Anything").Failure);
        Assert.True(blank.IsTransient && changed.IsTransient && crop.IsTransient);
    }

    [Fact]
    public void FirstFrameRetry_DoesNotMixTimingsFromTheTwoWgcPools()
    {
        var trace = new CaptureTrace();
        trace.Mark(Request, 1);
        trace.Mark(WgcSetup, 2);
        trace.Mark(WgcStart, 3);
        trace.Mark(WgcWait, 4);
        trace.Mark(WgcSetup, 5);
        Assert.Equal(2, trace.WgcAttempts);
        Assert.Equal(1, trace[Request]);
        Assert.Equal(5, trace[WgcSetup]);
        Assert.Null(trace[WgcStart]);
        Assert.Null(trace[WgcWait]);
        Assert.Null(trace.FrameTicks);
    }

    [Fact]
    public void FailedFallback_RetainsItsReasonAndLastStageWithoutAnImage()
    {
        var trace = new CaptureTrace();
        trace.Mark(WgcWait);
        trace.ViaFallback(CaptureAttempt.FailureCode(new FrameArrivalTimeout()));
        trace.Mark(PrintWindow);
        trace.Seal();
        trace.FrameTime(TimeSpan.FromTicks(999));
        trace.Mark(Complete);
        trace.ViaFallback("ignored");
        Assert.Null(trace.FrameTicks);
        Assert.Null(trace[Complete]);
        Assert.Equal("first-frame-timeout", trace.Fallback);
        Assert.Equal(WgcWait, trace.FallbackAt);
        Assert.Equal(PrintWindow, trace.Step);
    }

    [Fact]
    public async Task BackendCancellation_IsNotADelayedWorkerTimeout()
    {
        var trace = new CaptureTrace();
        var error = await Assert.ThrowsAsync<VisualCaptureException>(() => WindowFrameCapture.RunBoundedAsync(
            _ =>
            {
                trace.Mark(WgcCopy);
                return Task.FromCanceled<CapturedPixels>(new CancellationToken(true));
            }, TimeSpan.FromSeconds(20), CancellationToken.None, trace));
        Assert.Equal(CaptureFailure.BackendCancelled, error.Failure);
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.True(error.IsTransient);
        Assert.Equal(WgcCopy, trace.Step);
    }

    [Fact]
    public async Task ExternalCancellation_SnapshotsStageEvenIfWorkerCompletesLater()
    {
        var trace = new CaptureTrace();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var capture = WindowFrameCapture.RunBoundedAsync(async _ =>
        {
            trace.Mark(WgcWait);
            entered.SetResult();
            await finish.Task;
            trace.Mark(WgcFrame);
            exited.SetResult();
            throw new OperationCanceledException();
        }, TimeSpan.FromSeconds(20), stop.Token, trace);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { finish.TrySetResult(); }
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WgcWait, trace.Step);
        Assert.Null(trace[WgcFrame]);
    }
}
