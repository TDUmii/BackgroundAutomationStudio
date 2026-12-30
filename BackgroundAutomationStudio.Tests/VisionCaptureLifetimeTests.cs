using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class VisionCaptureLifetimeTests
{
    [Fact]
    public async Task InvalidHandleDoesNotFallBackToDesktop()
    {
        var error = await Assert.ThrowsAsync<VisualCaptureException>(() => WindowFrameCapture.CaptureClientAsync(IntPtr.Zero));
        Assert.True(error.IsTransient);
    }

    [Fact]
    public async Task PreCancelledRequestsDoNotBeginCaptureOrDecode()
    {
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowFrameCapture.CaptureClientPngAsync(IntPtr.Zero, token));
        var service = new VisualMatchingService();
        Assert.ThrowsAny<OperationCanceledException>(() => service.Find(IntPtr.Zero, [], 0, 0, 0, 0, 1, token));
        Assert.ThrowsAny<OperationCanceledException>(() => service.FindColor(IntPtr.Zero, "bad", 0, 1, 0, 0, 0, 0, token));
    }

    [Fact]
    public async Task CancelledNativeWork_IsNotDisposedFromUnderTheWorker_AndLateResultIsReleased()
    {
        using var cancel = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var mat = new Mat(new Size(5, 5), MatType.CV_8UC3, Scalar.Black);
        var task = WindowFrameCapture.RunBoundedAsync(async _ =>
        {
            entered.SetResult();
            await finish.Task;
            return new CapturedPixels(mat, "Fake");
        }, TimeSpan.FromSeconds(20), cancel.Token);

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(mat.IsDisposed);
        }
        finally { finish.SetResult(); }
        await UntilAsync(() => mat.IsDisposed);
    }

    [Fact]
    public async Task DeadlineWhileWorkersAreBusy_DoesNotCreateAnotherWorker()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(20);
        async Task<CapturedPixels> Run(TaskCompletionSource entered)
        {
            entered.SetResult();
            await finish.Task;
            return new CapturedPixels(new Mat(), "Fake");
        }
        var taskA = WindowFrameCapture.RunBoundedAsync(_ => Run(first), limit, CancellationToken.None);
        var taskB = WindowFrameCapture.RunBoundedAsync(_ => Run(second), limit, CancellationToken.None);
        try
        {
            await Task.WhenAll(first.Task, second.Task).WaitAsync(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<VisualCaptureException>(() =>
                WindowFrameCapture.RunBoundedAsync(_ => throw new InvalidOperationException("A third worker started."),
                    TimeSpan.FromMilliseconds(60), CancellationToken.None));
            Assert.True(error.IsTransient);
        }
        finally
        {
            finish.SetResult();
            using var a = await taskA;
            using var b = await taskB;
        }
        using var next = await WindowFrameCapture.RunBoundedAsync(
            _ => Task.FromResult(new CapturedPixels(new Mat(), "Recovered")), limit, CancellationToken.None);
        Assert.Equal("Recovered", next.Method);
    }

    [Fact]
    public async Task FailedNativeWork_ReleasesWorkerSlotAndPreservesError()
    {
        for (var i = 0; i < 4; i++)
        {
            var expected = new InvalidOperationException("Fake capture error.");
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => WindowFrameCapture.RunBoundedAsync(
                _ => throw expected, TimeSpan.FromSeconds(2), CancellationToken.None));
            Assert.Same(expected, actual);
        }
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate()) await Task.Delay(10, deadline.Token);
    }
}
