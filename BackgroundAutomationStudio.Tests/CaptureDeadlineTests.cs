using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class CaptureDeadlineTests
{
    // Advance only the monotonic clock. The real CancelAfter timer remains pending, as
    // when a native operation returns before a delayed thread-pool timer callback.
    private sealed class ManualClock(bool expireOnSecondRead = false) : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => expireOnSecondRead
            ? Interlocked.Exchange(ref _ticks, TimeSpan.TicksPerMinute)
            : Interlocked.Read(ref _ticks);
        internal void Set(TimeSpan elapsed) => Interlocked.Exchange(ref _ticks, elapsed.Ticks);
    }

    [Fact]
    public async Task WorkerQueuedPastDeadline_DoesNotStartNativeWork()
    {
        var calls = 0;
        var trace = new CaptureTrace();
        trace.Mark(CaptureStep.WorkerQueue);
        var error = await Assert.ThrowsAsync<VisualCaptureException>(() =>
            WindowFrameCapture.RunBoundedAsync(_ =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException();
            }, TimeSpan.FromSeconds(6), CancellationToken.None, trace, new ManualClock(true)));
        Assert.Equal(0, calls);
        Assert.Equal(CaptureFailure.Deadline, error.Failure);
        Assert.Equal(CaptureStep.WorkerQueue, trace.Step);
    }

    [Theory]
    [InlineData(6000)]
    [InlineData(6001)]
    [InlineData(50_000)]
    public async Task BlockedTimer_NeverReturnsLatePixels(int elapsedMs)
    {
        var clock = new ManualClock();
        using var image = new Mat();
        var error = await Assert.ThrowsAsync<VisualCaptureException>(() =>
            WindowFrameCapture.RunBoundedAsync(ct =>
            {
                clock.Set(TimeSpan.FromMilliseconds(elapsedMs));
                Assert.False(ct.IsCancellationRequested);
                return Task.FromResult(new CapturedPixels(image, "Synthetic"));
            }, TimeSpan.FromSeconds(6), CancellationToken.None, clock: clock));
        Assert.True(image.IsDisposed);
        Assert.Equal(CaptureFailure.Deadline, error.Failure);
        Assert.True(error.IsTransient);
    }

    [Fact]
    public async Task ResultInsideDeadline_RemainsOwnedByTheCaller()
    {
        var clock = new ManualClock();
        using var image = new Mat();
        using var result = await WindowFrameCapture.RunBoundedAsync(_ =>
        {
            clock.Set(TimeSpan.FromMilliseconds(5999));
            return Task.FromResult(new CapturedPixels(image, "Synthetic"));
        }, TimeSpan.FromSeconds(6), CancellationToken.None, clock: clock);
        Assert.Same(image, result.Image);
        Assert.False(image.IsDisposed);
    }
}
