using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class GameInputSafetyTests
{
    private static readonly VisualMatchResult Match = new(true, 10, 15, 0.98, 8, 6);
    private static Task Ready(CancellationToken token) => Task.CompletedTask;

    [Theory]
    [InlineData(-1920, 3840)]
    [InlineData(-1100, 1100)]
    [InlineData(0, 1920)]
    [InlineData(200, 3840)]
    [InlineData(0, 1)]
    [InlineData(-4096, 8192)]
    public void AbsoluteCoordinatesResolveToEveryExpectedPixel(int start, int length)
    {
        for (var index = 0; index < length; index++)
        {
            var normalized = GamePointer.AbsoluteCoordinate(start + index, start, length);
            Assert.InRange(normalized, 0, 65535);
            Assert.Equal(index, (int)((long)normalized * length / 65536));
        }
    }

    [Theory]
    [InlineData(-1921, -1920, 3840)]
    [InlineData(1920, -1920, 3840)]
    [InlineData(0, 0, 0)]
    [InlineData(int.MaxValue, int.MinValue, 4000)]
    public void OffDesktopCoordinatesAreNeverClampedToAnotherWindow(int point, int start, int length) =>
        Assert.Throws<InvalidOperationException>(() => GamePointer.AbsoluteCoordinate(point, start, length));

    [Theory]
    [InlineData(-11, 0)]
    [InlineData(0, -16)]
    [InlineData(90, 0)]
    [InlineData(0, 85)]
    public void OutsideOffsetsFailForBothImageAndColor(int x, int y)
    {
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickImageAction { OffsetX = x, OffsetY = y }, Match, 100, 100));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickColorAction { OffsetX = x, OffsetY = y }, Match, 100, 100));
    }

    [Fact]
    public void AValidOffsetCanReachEachClientEdge()
    {
        var near = BackgroundAutomationRunner.CreateVisualClick(new ClickImageAction { OffsetX = -10, OffsetY = -15 }, Match, 100, 100);
        var far = BackgroundAutomationRunner.CreateVisualClick(new ClickColorAction { OffsetX = 89, OffsetY = 84, RightClick = true }, Match, 100, 100);
        Assert.IsType<ClickAction>(near);
        Assert.IsType<RightClickAction>(far);
        Assert.Equal((0, 0), (near.ClientX, near.ClientY));
        Assert.Equal((99, 99), (far.ClientX, far.ClientY));
    }

    [Fact]
    public void NoClickOnMissingMatchOrIntegerOverflow()
    {
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickImageAction(), VisualMatchResult.NotFound, 100, 100));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickImageAction { OffsetX = 10000 }, Match with { CenterX = int.MaxValue }, 100, 100));
    }

    [Fact]
    public async Task ATransientCaptureErrorNeverCountsAsDisappearance()
    {
        var scans = 0;
        var match = await BackgroundAutomationRunner.WaitForMatchAsync(2000, 5, true, "timeout",
            _ => ++scans switch
            {
                1 => throw new VisualCaptureException("Blank game surface."),
                2 => null,
                3 => Match,
                _ => VisualMatchResult.NotFound
            }, () => true, Ready, CancellationToken.None);
        Assert.False(match.Found);
        Assert.Equal(4, scans);
    }

    [Fact]
    public async Task AScanCompletedDuringPauseIsDiscarded()
    {
        var scans = 0;
        var actual = await BackgroundAutomationRunner.WaitForMatchAsync(2000, 5, false, "timeout",
            _ => Match with { CenterX = ++scans }, () => scans != 1, Ready, CancellationToken.None);
        Assert.Equal(2, scans);
        Assert.Equal(2, actual.CenterX);
    }

    [Fact]
    public async Task ZeroTimeoutMeansOneImmediateScan()
    {
        var scans = 0;
        var error = await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            0, 250, true, "timeout", _ =>
            {
                scans++;
                throw new VisualCaptureException("Surface unavailable.");
            }, () => true, Ready, CancellationToken.None));
        Assert.Equal(1, scans);
        Assert.Contains("Surface unavailable.", error.Message);
        Assert.IsType<VisualCaptureException>(error.InnerException);
        Assert.Equal(Match, await BackgroundAutomationRunner.WaitForMatchAsync(0, 250, false, "timeout",
            _ => Match, () => true, Ready, CancellationToken.None));
    }

    [Fact]
    public async Task ADeniedCaptureFailsWithoutWaitingOrRetrying()
    {
        var scans = 0;
        await Assert.ThrowsAsync<VisualCaptureException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            60000, 50, true, "timeout", _ =>
            {
                scans++;
                throw new VisualCaptureException("Access denied.", false);
            }, () => true, Ready, CancellationToken.None));
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task StopInterruptsEvenANonCooperativeFrameReaderWithoutDispatchingItsResult()
    {
        using var cancel = new CancellationTokenSource();
        using var releaseReader = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = BackgroundAutomationRunner.WaitForMatchAsync(10_000, 100, false, "timeout", _ =>
        {
            started.TrySetResult();
            releaseReader.Wait(TimeSpan.FromSeconds(5));
            finished.TrySetResult();
            return Match;
        }, () => true, Ready, cancel.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(finished.Task.IsCompleted);
        }
        finally
        {
            releaseReader.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Theory]
    [InlineData(1000, 245, 244, true)]
    [InlineData(1000, 245, 245, false)]
    [InlineData(1000, 245, 800, false)]
    [InlineData(1000, 0, 0, false)]
    [InlineData(0, 0, 600, true)]
    public void MonotonicDeadlineRejectsAResultEvenWhenTheTimerCallbackIsLate(
        int timeout, int remaining, int elapsed, bool accepted)
    {
        Assert.Equal(accepted, BackgroundAutomationRunner.ScanWithinDeadline(timeout,
            TimeSpan.FromMilliseconds(remaining), TimeSpan.FromMilliseconds(elapsed)));
    }

    [Fact]
    public async Task VisualDeadlineCancelsALongScan()
    {
        var error = await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            70, 150, true, "expected timeout", token =>
            {
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
                return VisualMatchResult.NotFound;
            }, () => true, Ready, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("expected timeout", error.Message);
    }

    [Theory]
    [InlineData(RepeatModes.Duration)]
    [InlineData(RepeatModes.UntilTime)]
    public async Task ScheduleCancelsAnInProgressHold(string mode)
    {
        var duration = TimeSpan.FromMilliseconds(150);
        using var schedule = BackgroundAutomationRunner.StartSchedule(
            new PlaybackRunOptions(mode, 1, duration, DateTimeOffset.Now + duration));
        Assert.NotNull(schedule);
        var downs = 0;
        var ups = 0;
        var hold = HeldGameInput.PlayAsync(60_000, true, () => true, Ready, held =>
        {
            held.Press(() => downs++, () => ups++);
            return true;
        }, schedule.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hold.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal((1, 1), (downs, ups));
    }

    [Fact]
    public async Task APausedActionAlsoHonorsTheScheduleDeadline()
    {
        using var schedule = BackgroundAutomationRunner.StartSchedule(
            new PlaybackRunOptions(RepeatModes.Duration, 1, TimeSpan.FromMilliseconds(100), null));
        Assert.NotNull(schedule);
        var wait = BackgroundAutomationRunner.DelayWithPauseAsync(int.MaxValue,
            token => Task.Delay(Timeout.InfiniteTimeSpan, token), schedule.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void SchedulingRequiresValidBoundsAndSupportsUntimedRuns()
    {
        Assert.Null(BackgroundAutomationRunner.StartSchedule(PlaybackRunOptions.Count(1)));
        Assert.Null(BackgroundAutomationRunner.StartSchedule(new PlaybackRunOptions(RepeatModes.Infinite, 1, TimeSpan.Zero, null)));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.StartSchedule(
            new PlaybackRunOptions(RepeatModes.Duration, 1, TimeSpan.Zero, null)));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.StartSchedule(
            new PlaybackRunOptions(RepeatModes.UntilTime, 1, TimeSpan.Zero, DateTimeOffset.Now.AddSeconds(-1))));
    }

    [Fact]
    public void Engine3DoesNotSendAnySyntheticFocusToAnAlreadyActiveGame()
    {
        var messages = new List<int>();
        using (var session = new BackgroundAutomationRunner.SyntheticFocusSession(() => false,
                   (message, _) => { messages.Add(message); return true; }))
            session.Refresh(force: true);
        Assert.Empty(messages);
    }

    [Fact]
    public void Engine3DoesNotDeactivateAGameThatBecameForeground()
    {
        var background = true;
        var messages = new List<int>();
        using (var session = new BackgroundAutomationRunner.SyntheticFocusSession(() => background,
                   (message, _) => { messages.Add(message); return true; }))
            background = false;
        Assert.Equal(new[] { NativeMethods.WmActivateApp, NativeMethods.WmNcActivate, NativeMethods.WmActivate, NativeMethods.WmSetFocus }, messages);
    }

    [Fact]
    public void CleanupRechecksActualForegroundBeforeEveryMessage()
    {
        var background = true;
        var messages = new List<int>();
        using (var session = new BackgroundAutomationRunner.SyntheticFocusSession(() => background, (message, _) =>
        {
            messages.Add(message);
            if (message == NativeMethods.WmKillFocus) background = false;
            return true;
        }))
            Assert.Equal(4, messages.Count);
        Assert.Equal(5, messages.Count);
        Assert.Equal(NativeMethods.WmKillFocus, messages.Last());
    }
}
