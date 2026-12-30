using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;
using Windows.Graphics.Imaging;

namespace BackgroundAutomationStudio.Tests;

/// <summary>All images and callbacks are synthetic. These checks do not start a capture session.</summary>
[Collection("Input and capture timing")]
public sealed class WgcCaptureTests
{
    [Fact]
    public void LockedSoftwareBitmap_UsesExactRoiAndReleasesTheSourceBeforeReturning()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
        var pixels = new byte[37 * 19 * 4];
        new Random(42).NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var roi = new Rect(6, 3, 31, 16);
        Mat output;
        using (var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, 37, 19, BitmapAlphaMode.Ignore))
            output = GraphicsWindowCapture.CopyClient(bitmap, roi);
        using (output)
        {
            Assert.Equal(MatType.CV_8UC3, output.Type());
            Assert.Equal(roi.Size, output.Size());
            for (var y = 0; y < roi.Height; y++)
                for (var x = 0; x < roi.Width; x++)
                {
                    var index = ((roi.Y + y) * 37 + roi.X + x) * 4;
                    Assert.Equal(new Vec3b(pixels[index], pixels[index + 1], pixels[index + 2]), output.At<Vec3b>(y, x));
                }
        }
    }

    [Fact]
    public void InvalidPlaneNeverBecomesANativePointer()
    {
        var ok = new Rect(1, 1, 2, 3);
        Assert.True(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 64, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 63, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 11, 0, 64, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, -1, 64, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, -16, 0, 64, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, int.MaxValue, 0, uint.MaxValue, ok));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 64, new Rect(-1, 0, 2, 2)));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 64, new Rect(1, 1, 2, 4)));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 64, new Rect(1, 2, int.MaxValue, 2)));
        Assert.False(GraphicsWindowCapture.ValidPlane(3, 4, 16, 4, 64, new Rect(1, 2, 1, 0)));
    }

    [Fact]
    public async Task NotificationBeforeAwait_IsConsumedOnceEvenDuringAnEventBurst()
    {
        var arrival = new FrameArrival();
        for (var i = 0; i < 100; i++) arrival.Notify();
        var reads = 0;
        var result = await arrival.ReadAsync(() => { reads++; return "frame"; }, TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.Equal("frame", result);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task EmptyNotification_DoesNotFinishUntilAFrameArrives()
    {
        var arrival = new FrameArrival();
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var task = arrival.ReadAsync(() =>
        {
            if (Interlocked.Increment(ref reads) != 1) return "new";
            firstRead.TrySetResult();
            return null;
        }, TimeSpan.FromSeconds(10), CancellationToken.None);
        arrival.Notify();
        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.False(task.IsCompleted);
        arrival.Notify();
        Assert.Equal("new", await task.WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task DelayedNotification_PerformsOneFinalNonBlockingReadBeforeTimingOut()
    {
        var arrival = new FrameArrival();
        var reads = 0;
        var frame = await arrival.ReadAsync(() => { reads++; return "already-ready"; },
            TimeSpan.FromMilliseconds(25), CancellationToken.None);
        Assert.Equal("already-ready", frame);
        Assert.Equal(1, reads);
        await Assert.ThrowsAsync<FrameArrivalTimeout>(() => new FrameArrival().ReadAsync<string>(() => { reads++; return null; },
            TimeSpan.FromMilliseconds(25), CancellationToken.None));
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_IgnoresLateNotificationsAndNeverReadsAnExtraFrame(bool signalFirst)
    {
        using var cancel = new CancellationTokenSource();
        var arrival = new FrameArrival();
        var reads = 0;
        if (signalFirst) { arrival.Notify(); cancel.Cancel(); }
        var capture = arrival.ReadAsync(() => { reads++; return "should-not-read"; },
            TimeSpan.FromSeconds(30), cancel.Token);
        cancel.Cancel();
        arrival.Notify();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.WaitAsync(TimeSpan.FromSeconds(3)));
        arrival.Notify();
        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task Retry_FirstFrameTimeoutRevalidatesOwnerAndMakesOneFreshRequest()
    {
        var attempt = new CaptureAttempt();
        var checks = 0;
        var calls = 0;
        var result = await attempt.WithFirstFrameRetryAsync(() => checks++,
            () => ++calls == 1 ? Task.FromException<string>(new FrameArrivalTimeout()) : Task.FromResult("fresh"),
            CancellationToken.None);
        Assert.Equal("fresh", result);
        Assert.Equal((2, 2, 1), (checks, calls, attempt.Retries));
    }

    [Fact]
    public async Task Retry_StopsOnRepeatedTimeoutAndReportsAStableContentFreeCode()
    {
        var attempt = new CaptureAttempt();
        var calls = 0;
        var timeout = await Assert.ThrowsAsync<FrameArrivalTimeout>(() =>
            attempt.WithFirstFrameRetryAsync(() => { }, () => { calls++; return Task.FromException<string>(new FrameArrivalTimeout()); },
                CancellationToken.None));
        Assert.Equal((2, 1), (calls, attempt.Retries));
        Assert.Equal("first-frame-timeout", CaptureAttempt.FailureCode(timeout));
        var code = CaptureAttempt.FailureCode(new COMException("Private window title", unchecked((int)0x887A0005)));
        Assert.Equal("COMException 0x887A0005", code);
    }

    [Fact]
    public async Task Retry_ClosedOrResizedWindowIsNotRetargeted()
    {
        var attempt = new CaptureAttempt();
        var checks = 0;
        var calls = 0;
        await Assert.ThrowsAsync<VisualCaptureException>(() => attempt.WithFirstFrameRetryAsync(
            () => { if (++checks == 2) throw CaptureTarget.Changed(); },
            () => { calls++; return Task.FromException<string>(new FrameArrivalTimeout()); }, CancellationToken.None));
        Assert.Equal((2, 1, 0), (checks, calls, attempt.Retries));
    }

    [Fact]
    public async Task Retry_ExplicitStopPreventsASecondRequest()
    {
        using var cancel = new CancellationTokenSource();
        var attempt = new CaptureAttempt();
        var checks = 0;
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.WithFirstFrameRetryAsync(
            () => { if (++checks == 2) cancel.Cancel(); },
            () => { calls++; return Task.FromException<string>(new FrameArrivalTimeout()); }, cancel.Token));
        Assert.Equal((2, 1, 0), (checks, calls, attempt.Retries));
    }

    [Fact]
    public async Task AccessDenied_IsNeverRetriedOrClassifiedAsBackendUnavailable()
    {
        foreach (var denied in new Exception[] { new UnauthorizedAccessException(), new System.ComponentModel.Win32Exception(5),
            new COMException("denied", unchecked((int)0x80070005)), new COMException("denied", unchecked((int)0x887A002B)) })
        {
            var attempt = new CaptureAttempt();
            var calls = 0;
            var error = await Record.ExceptionAsync(() => attempt.WithFirstFrameRetryAsync(
                () => { }, () => { calls++; return Task.FromException<string>(denied); }, CancellationToken.None));
            Assert.Same(denied, error);
            Assert.True(CaptureAttempt.Denied(denied));
            Assert.Equal((1, 0), (calls, attempt.Retries));
        }
        Assert.False(CaptureAttempt.Denied(new COMException("device removed", unchecked((int)0x887A0005))));
    }
}
