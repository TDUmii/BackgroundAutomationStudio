using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

/// <summary>In-memory scan sequences only. These tests never enumerate a window or send input.</summary>
[Collection("Input and capture timing")]
public sealed class VisualConfirmationRunnerTests
{
    private static readonly VisualMatchResult Seen = new(true, 30, 52, .995, 10, 9);
    private static readonly VisualMatchResult Absent = VisualMatchResult.NotFound;
    private static readonly VisualConfirmationContext Stable = new(0, 0, false, (800, 600));
    private static Task Ready(CancellationToken _) => Task.CompletedTask;

    private static Task<VisualMatchResult> Wait(Func<CancellationToken, VisualMatchResult?> scan,
        int required = 2, bool disappear = false, bool click = false, Func<bool>? ready = null,
        Func<CancellationToken, Task>? wait = null, Func<VisualConfirmationContext>? context = null,
        CancellationToken stop = default, int timeout = 5000, int poll = 2, VisualWaitEvidence? evidence = null) =>
        BackgroundAutomationRunner.WaitForMatchAsync(timeout, poll, disappear, "deadline", scan,
            ready ?? (() => true), wait ?? Ready, stop, evidence, required, click, context);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleConfirmationKeepsOneShotSemanticsAndSkipsAllExtraProbes(bool disappear)
    {
        var calls = 0;
        var expected = disappear ? Absent : Seen;
        Assert.Same(expected, await Wait(_ => { calls++; return expected; }, 1, disappear,
            context: () => throw new InvalidOperationException("An opt-in probe leaked into a single scan."), timeout: 0));
        Assert.Equal(1, calls);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => Wait(_ => { calls++; return null; }, 1,
            disappear, timeout: 0));
        Assert.Equal("deadline", error.Message);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public async Task AllRequiredScansRunAndOnlyTheLatestResultIsReturned(int required, bool disappear)
    {
        var calls = 0;
        VisualMatchResult? latest = null;
        var result = await Wait(_ =>
        {
            calls++;
            return latest = (disappear ? Absent : Seen) with { SourceFrame = (800, 600, calls) };
        }, required, disappear);
        Assert.Equal(required, calls);
        Assert.Same(latest, result);
        Assert.Equal(required, result.SourceFrame!.Value.ReadyAt);
    }

    [Theory]
    [InlineData(false, "miss")]
    [InlineData(false, "null")]
    [InlineData(false, "transient")]
    [InlineData(false, "not-ready")]
    [InlineData(true, "miss")]
    [InlineData(true, "null")]
    [InlineData(true, "transient")]
    [InlineData(true, "not-ready")]
    public async Task OnlyConsecutiveUsableObservationsCount(bool disappear, string interruption)
    {
        var scans = 0;
        var success = disappear ? Absent : Seen;
        var value = await Wait(_ => ++scans != 3 ? success : interruption switch
        {
            "miss" => disappear ? Seen : Absent,
            "null" => null,
            "transient" => throw new VisualCaptureException("frame unavailable"),
            _ => success
        }, 3, disappear, ready: () => interruption != "not-ready" || scans != 3);
        Assert.Same(success, value);
        Assert.Equal(6, scans);
    }

    [Fact]
    public async Task ClickUsesLatestPointButDoesNotFollowSlowDrift()
    {
        int[] centers = [100, 104, 108, 112, 109];
        var scans = 0;
        var matched = await Wait(_ => Seen with { CenterX = centers[scans++] }, 3, click: true);
        Assert.Equal(5, scans);
        var click = BackgroundAutomationRunner.CreateVisualClick(new ClickImageAction { OffsetX = -7 }, matched, 300, 300);
        Assert.Equal(102, click.ClientX);
    }

    [Theory]
    [InlineData(4, 4, 2)]
    [InlineData(-4, 4, 2)]
    [InlineData(4, -4, 2)]
    [InlineData(-4, -4, 2)]
    [InlineData(5, 0, 3)]
    [InlineData(-5, 0, 3)]
    [InlineData(0, 5, 3)]
    [InlineData(0, -5, 3)]
    public async Task ClickToleranceIsInclusiveOnEachClientAxis(int dx, int dy, int expected)
    {
        var scans = 0;
        var moved = Seen with { CenterX = Seen.CenterX + dx, CenterY = Seen.CenterY + dy };
        var matched = await Wait(_ => ++scans == 1 ? Seen : moved, click: true);
        Assert.Equal(expected, scans);
        var click = Assert.IsType<RightClickAction>(BackgroundAutomationRunner.CreateVisualClick(
            new ClickColorAction { OffsetX = 2, OffsetY = -3, RightClick = true }, matched, 100, 100));
        Assert.Equal((moved.CenterX + 2, moved.CenterY - 3), (click.ClientX, click.ClientY));
    }

    [Fact]
    public async Task PlainWaitDoesNotRequireTheCueToStayStill()
    {
        var scans = 0;
        var match = await Wait(_ => Seen with { CenterX = ++scans * 300 }, 3);
        Assert.Equal((3, 900), (scans, match.CenterX));
    }

    [Fact]
    public void ExtremeCenterDifferencesNeverWrapBackIntoTolerance()
    {
        var tracker = new VisualConfirmationTracker(2, false, true);
        Assert.False(tracker.Observe(Seen with { CenterY = int.MaxValue }, null));
        Assert.False(tracker.Observe(Seen with { CenterY = int.MinValue }, null));
        Assert.Equal(1, tracker.Current);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("focus-epoch")]
    [InlineData("foreground")]
    [InlineData("width")]
    [InlineData("height")]
    public async Task ChangedContextBetweenPollsStartsOver(string reason)
    {
        var scans = 0;
        var context = Stable;
        var next = reason switch
        {
            "pause" => context with { PauseEpoch = 2 },
            "focus-epoch" => context with { ReadinessEpoch = 1 },
            "foreground" => context with { Foreground = true },
            "width" => context with { Client = (801, 600) },
            _ => context with { Client = (800, 601) }
        };
        await Wait(_ => { scans++; return Seen; }, wait: _ =>
        {
            if (scans == 1) context = next;
            return Task.CompletedTask;
        }, context: () => context);
        Assert.Equal(3, scans);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickPauseAndResumeDuringTheLastScanDiscardsThatFrame(bool disappear)
    {
        var scans = 0;
        var pause = new InputPause();
        var result = await Wait(_ =>
        {
            if (++scans == 2) { pause.Pause(); pause.Resume(); }
            return disappear ? Absent : Seen;
        }, disappear: disappear, context: () => Stable with { PauseEpoch = pause.Epoch });
        Assert.Equal(!disappear, result.Found);
        Assert.Equal(4, scans);
    }

    [Fact]
    public async Task AFocusOrSizeChangeSampledOnlyDuringTheDelayStillInvalidatesEarlierFrames()
    {
        var scans = 0;
        var boundaries = 0;
        var context = Stable;
        await Wait(_ => { scans++; return Seen; }, wait: _ =>
        {
            if (scans == 1) context = ++boundaries == 1 ? Stable with { Client = (640, 480) } : Stable;
            return Task.CompletedTask;
        }, context: () => context);
        Assert.True(boundaries >= 2);
        Assert.Equal(3, scans);
    }

    [Fact]
    public async Task AReadyCheckThatTemporarilyFailsBetweenPollsBreaksTheSequence()
    {
        var scans = 0;
        var readinessChecks = 0;
        await Wait(_ => { scans++; return Seen; }, ready: () => ++readinessChecks != 2);
        Assert.Equal(3, scans);
    }

    [Fact]
    public async Task WrongSizedUnavailableOrRepeatedPixelsNeverProveDisappearance()
    {
        var scans = 0;
        var result = await Wait(_ => (++scans) switch
        {
            1 => Absent with { SourceFrame = (800, 600, 10) },
            2 => Absent with { SourceFrame = (801, 600, 11) },
            3 or 4 => Absent with { SourceFrame = (800, 600, 12) },
            5 => Absent with { SourceFrame = (800, 600, 13) },
            6 => Absent with { SourceFrame = (800, 600, 11) },
            _ => Absent with { SourceFrame = (800, 600, scans + 20L) }
        }, disappear: true, context: () => Stable);
        Assert.False(result.Found);
        Assert.Equal(8, scans);
    }

    [Fact]
    public async Task FrameSizeChangeResetsTheSequenceEvenWithoutAWindowProbe()
    {
        var scans = 0;
        var result = await Wait(_ => Seen with { SourceFrame = (++scans == 1 ? 800 : 640, 480, scans) });
        Assert.Equal((3, 640), (scans, result.SourceFrame!.Value.Width));
    }

    [Fact]
    public async Task ARejectedCaptureIsNeverRetriedEvenAfterAQualifyingFrame()
    {
        var scans = 0;
        var error = await Assert.ThrowsAsync<VisualCaptureException>(() =>
            Wait(_ => ++scans == 1 ? Seen : throw new VisualCaptureException("denied", false)));
        Assert.Equal("denied", error.Message);
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task StopDuringAReadyCheckCannotAuthorizeTheLastResult()
    {
        using var stop = new CancellationTokenSource();
        var scans = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Wait(_ => { scans++; return Seen; },
            ready: () => { if (scans == 2) stop.Cancel(); return true; }, stop: stop.Token));
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task StopDuringTheContextCheckCannotAuthorizeTheLastResult()
    {
        using var stop = new CancellationTokenSource();
        var scans = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Wait(_ => { scans++; return Seen; },
            context: () => { if (scans == 2) stop.Cancel(); return Stable; }, stop: stop.Token));
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task AnUncooperativeFinalScanCannotCommitAfterStop()
    {
        using var stop = new CancellationTokenSource();
        using var unblock = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scans = 0;
        var task = Wait(_ =>
        {
            if (++scans == 1) return Seen;
            blocked.TrySetResult();
            unblock.Wait(TimeSpan.FromSeconds(6));
            finished.TrySetResult();
            return Seen;
        }, stop: stop.Token);
        try
        {
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(finished.Task.IsCompleted);
        }
        finally { unblock.Set(); await finished.Task.WaitAsync(TimeSpan.FromSeconds(4)); }
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task OneDeadlineCoversAllConfirmationsAndPreservesTheBestStreak()
    {
        var scans = 0;
        var error = await Assert.ThrowsAsync<TimeoutException>(() => Wait(ct =>
        {
            if (++scans <= 2) return Seen;
            if (scans == 3) return null;
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            ct.ThrowIfCancellationRequested();
            return Seen;
        }, 3, timeout: 800, evidence: new VisualWaitEvidence()).WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.Contains("2/3", error.Message);
        Assert.StartsWith("deadline", error.Message);
        Assert.Equal(4, scans);
    }

    [Fact]
    public async Task CaptureFailureKeepsItsCauseAndReportsPreviousProgress()
    {
        var scans = 0;
        var error = await Assert.ThrowsAsync<TimeoutException>(() => Wait(_ =>
            ++scans == 1 ? Seen : throw new VisualCaptureException("synthetic failure"),
            timeout: 450, poll: 50, evidence: new VisualWaitEvidence()));
        Assert.Contains("1/2", error.Message);
        Assert.Contains("synthetic failure", error.Message);
        Assert.IsType<VisualCaptureException>(error.InnerException);
    }

    [Fact]
    public void TimeoutExplanationIsLocalizableAndExposesNoCoordinates()
    {
        var tracker = new VisualConfirmationTracker(5, false, true);
        tracker.Observe(Seen with { CenterX = 4321 }, Stable);
        tracker.Observe(Seen with { CenterX = 4322 }, Stable);
        tracker.Observe(null, Stable);
        tracker.Observe(Seen, Stable);
        Assert.Equal((1, 2), (tracker.Current, tracker.Best));
        Assert.Contains("2/5", tracker.Explain("timeout", "en"));
        Assert.Contains("2/5", tracker.Explain("timeout", "vi"));
        Assert.Contains("liên tiếp", tracker.Explain("timeout", "vi"));
        Assert.Contains("sequence", tracker.Explain("timeout", "en"));
        Assert.DoesNotContain("4321", tracker.Explain("timeout", "en"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EverySevenScanSequenceMatchesTheConsecutiveObservationRule(int required)
    {
        foreach (var disappear in new[] { true, false })
        for (var code = 0; code < 2187; code++) // 3^7 combinations of valid presence, absence or no observation.
        {
            var tracker = new VisualConfirmationTracker(required, disappear, false);
            var sequence = code;
            int length = 0, best = 0;
            for (var i = 0; i < 7; i++)
            {
                var digit = sequence % 3;
                sequence /= 3;
                var match = digit switch { 0 => Seen, 1 => Absent, _ => null };
                length = digit == (disappear ? 1 : 0) ? length + 1 : 0;
                best = Math.Max(length, best);
                var accepted = tracker.Observe(match, Stable);
                Assert.Equal((length == required, length, best), (accepted, tracker.Current, tracker.Best));
                if (accepted) break;
            }
        }
    }

    [Fact]
    public void ARepeatedFrameCannotLeakItsObservationIntoTheLastValidEvidence()
    {
        var tracker = new VisualConfirmationTracker(2, false, true);
        var evidence = new VisualWaitEvidence();
        var match = Seen with { SourceFrame = (800, 600, 10), Observation = MatchObservation.Color(4321, 4321, 10) };
        Assert.False(tracker.Observe(match, Stable, evidence));
        Assert.Contains("4", evidence.Explain("observation"));
        Assert.False(tracker.Observe(match, Stable, evidence));
        Assert.DoesNotContain("4", evidence.Explain("observation"));
        Assert.Equal((0, 1), (tracker.Current, tracker.Best));
    }

    [Fact]
    public async Task StopBetweenFramesNeverStartsASecondCapture()
    {
        using var stop = new CancellationTokenSource();
        var scans = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Wait(_ => { scans++; return Seen; }, wait: _ =>
            {
                if (scans == 1) stop.Cancel();
                return Task.CompletedTask;
            }, stop: stop.Token));
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task ExpiryDuringTheFinalContextProbeCannotConfirmAVisualClick()
    {
        var scans = 0;
        var scanToken = CancellationToken.None;
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => Wait(ct =>
        {
            scanToken = ct;
            scans++;
            return Seen;
        }, click: true, context: () =>
        {
            if (scans == 2) scanToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(4));
            return Stable;
        }, timeout: 500));
        Assert.Equal(2, scans);
        Assert.Contains("1/2", timeout.Message);
    }

    [Fact]
    public async Task FinalClickUsesTheTimeOfTheReturnedFrameAndStillExpires()
    {
        var now = Stopwatch.GetTimestamp();
        var old = now - Stopwatch.Frequency;
        var scans = 0;
        var found = await Wait(_ => Seen with { SourceFrame = (800, 600, ++scans == 1 ? old : now) },
            click: true, context: () => Stable);
        var point = BackgroundAutomationRunner.CreateVisualClick(new ClickColorAction(), found, 800, 600);
        var click = new BackgroundAutomationRunner.VisualClick(point, 0, Stable.Client, found.SourceFrame!.Value.ReadyAt);
        click.Validate(true, 0, Stable.Client, now + Stopwatch.Frequency / 4);
        Assert.Throws<InvalidOperationException>(() => click.Validate(true, 0, Stable.Client, now + Stopwatch.Frequency));
        Assert.Throws<InvalidOperationException>(() => click.Validate(true, 1, Stable.Client, now));
        Assert.Throws<InvalidOperationException>(() => click.Validate(true, 0, (801, 600), now));
    }

    [Theory]
    [InlineData("key-wait-image")]
    [InlineData("key-wait-color")]
    [InlineData("short-click-image")]
    [InlineData("short-click-color")]
    [InlineData("count-zero")]
    [InlineData("count-too-large")]
    public async Task AnInvalidLateRowCannotResolveOrActivateTheWindow(string reason)
    {
        AutomationAction invalid = reason switch
        {
            "key-wait-image" => new WaitForImageAction { HoldKeys = "RIGHT", Confirmations = 2, TemplatePng = [1] },
            "key-wait-color" => new WaitForColorAction { HoldKeys = "RIGHT", Confirmations = 2 },
            "short-click-image" => new ClickImageAction { Confirmations = 3, TimeoutMilliseconds = 100,
                PollIntervalMilliseconds = 50, TemplatePng = [1] },
            "count-zero" => new WaitForColorAction { Confirmations = 0 },
            "count-too-large" => new ClickColorAction { Confirmations = 6 },
            _ => new ClickColorAction { Confirmations = 3, TimeoutMilliseconds = 100, PollIntervalMilliseconds = 50 }
        };
        var windows = new NoWindows();
        using var runner = new BackgroundAutomationRunner(windows, () => PlaybackModes.GameBackground);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(new WindowTarget(),
            [new KeyPressAction { KeyName = "W" }, invalid], PlaybackRunOptions.Count(1)));
        Assert.False(windows.Attempted);
        Assert.False(runner.IsRunning);
    }

    private sealed class NoWindows : IWindowManager
    {
        public bool Attempted { get; private set; }
        private Exception Forbidden() { Attempted = true; return new NotSupportedException(); }
        public IntPtr Resolve(WindowTarget target) => throw Forbidden();
        public void Activate(IntPtr hwnd) => throw Forbidden();
        public WindowTarget GetTarget(IntPtr hwnd) => throw Forbidden();
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw Forbidden();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => throw Forbidden();
        public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint) => throw Forbidden();
    }
}
