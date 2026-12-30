using System.Collections.Concurrent;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

/// <summary>Synthetic delivery only. No real HWND, keyboard state, capture device or desktop.</summary>
[Collection("Input and capture timing")]
public sealed class VisualKeyWaitTests
{
    private static readonly VisualMatchResult Seen = new(true, 5, 5, 1, 3, 3);
    private static readonly VisualMatchResult Absent = VisualMatchResult.NotFound;
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(8);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Precheck_AlreadySatisfiedNeverEvenBindsAKey(bool image, bool disappear)
    {
        using var game = new Game();
        game.Scan = (_, _) => disappear ? Absent : Seen;
        game.IsDown = _ => throw new InvalidOperationException("No input should be consulted.");
        await game.Run(image, disappear);
        Assert.False(game.Delivery!.Pressed);
        Assert.Equal(["scan1"], game.Log.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OneChordSpansAllUnmatchedFrames_AndReleasesInReverse(bool image, bool disappear)
    {
        using var game = new Game();
        game.Scan = (index, _) => (index >= 3) != disappear ? Seen : Absent;
        await game.Run(image, disappear);
        Assert.True(game.Delivery!.Pressed);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "scan3", "-W", "-LSHIFT"], game.Log.ToArray());
        game.Pause.Pause();
        game.Stop.Cancel();
        Assert.Equal(2, game.Log.Count(x => x.StartsWith('-')));
    }

    [Fact]
    public async Task FailedPrechecksAreRetriedWithoutInputAndCannotProveDisappearance()
    {
        using var game = new Game();
        game.Scan = (index, _) => index switch
        {
            1 => throw new VisualCaptureException("blank"),
            2 => null,
            3 => Seen,
            _ => Absent
        };
        await game.Run(disappear: true);
        Assert.Equal(["scan1", "scan2", "scan3", "+LSHIFT", "+W", "scan4", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task DeniedPrecheckDoesNotAuthorizeAnyKeyOrRetry()
    {
        using var game = new Game();
        game.Scan = (_, _) => throw new VisualCaptureException("denied", false);
        var failure = await Assert.ThrowsAsync<VisualCaptureException>(() => game.Run(disappear: true));
        Assert.False(failure.IsTransient);
        Assert.Equal(["scan1"], game.Log.ToArray());
    }

    [Fact]
    public async Task APhysicallyHeldKeyRequiresANewPrecheckBeforeAnyDown()
    {
        using var game = new Game();
        game.IsDown = key => key == 'W';
        game.Scan = (index, _) => index == 1 ? Absent : Seen;
        await game.Run();
        Assert.Equal(["scan1", "scan2"], game.Log.ToArray());
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("denied")]
    [InlineData("null")]
    [InlineData("matcher")]
    [InlineData("cancelled")]
    public async Task FailedMidHoldScanStopsAndReleasesWithoutCountingAsDisappearance(string failure)
    {
        using var game = new Game();
        game.Scan = (i, _) => i == 1 ? Seen : failure switch
        {
            "blank" => throw new VisualCaptureException("blank"),
            "denied" => throw new VisualCaptureException("denied", false),
            "null" => null,
            "cancelled" => throw new OperationCanceledException(),
            _ => throw new InvalidOperationException("matching failed")
        };
        var error = await Record.ExceptionAsync(() => game.Run(disappear: true));
        Assert.NotNull(error);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
        Assert.Equal(2, game.Scans);
    }

    [Fact]
    public async Task StopFromInsideFirstKeyDownImmediatelyUnwindsOnlyTheAcceptedDown()
    {
        using var game = new Game();
        game.Down = _ => game.Stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => game.Run());
        Assert.Equal(["scan1", "+LSHIFT", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task RejectedSecondKeyDownCannotReleaseAKeyWhichWasNeverAccepted()
    {
        using var game = new Game();
        game.Down = key => { if (key == 'W') throw new InvalidOperationException("rejected"); };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => game.Run());
        Assert.Equal("rejected", error.Message);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task FailedUpIsRetriedAndCannotPreventOtherReleasesOrHideOriginalFailure()
    {
        using var game = new Game();
        game.Scan = (i, _) => i == 1 ? Absent : throw new VisualCaptureException("invalid frame");
        game.Up = key => { if (key == 'W') throw new InvalidOperationException("could not release"); };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => game.Run());
        var causes = Assert.IsType<AggregateException>(error.InnerException);
        Assert.Contains(causes.InnerExceptions, ex => ex is VisualCaptureException);
        Assert.Contains("invalid frame", error.Message);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task QuickPauseAndResumeBetweenDownEventsDoesNotRegrab()
    {
        using var game = new Game();
        game.Down = _ => { game.Pause.Pause(); game.Pause.Resume(); };
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() => game.Run());
        Assert.True(error.ManualPause);
        Assert.Equal(["scan1", "+LSHIFT", "-LSHIFT"], game.Log.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopOrQuickPauseFromFinalKeyUpDoesNotMarkTheRunSuccessful(bool stop)
    {
        using var game = new Game();
        game.Scan = (i, _) => i == 1 ? Absent : Seen;
        game.Up = key =>
        {
            if (key != 'W') return;
            if (stop) game.Stop.Cancel();
            else { game.Pause.Pause(); game.Pause.Resume(); }
        };
        if (stop) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => game.Run());
        else Assert.True((await Assert.ThrowsAsync<GameInputInterruptedException>(() => game.Run())).ManualPause);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task PauseDuringTargetVerificationCanNeverAuthorizeAKeyDown()
    {
        using var game = new Game();
        game.Verify = () =>
        {
            if (game.Scans != 1) return;
            game.Pause.Pause();
            game.Pause.Resume();
        };
        Assert.True((await Assert.ThrowsAsync<GameInputInterruptedException>(() => game.Run())).ManualPause);
        Assert.Equal(["scan1"], game.Log.ToArray());
    }

    [Fact]
    public async Task WorkerReleasesHeldKeysWithTheDispatchersContinuationsBlocked()
    {
        using var game = new Game();
        game.Scan = (i, _) => i == 1 ? Absent : Seen;
        var previous = SynchronizationContext.Current;
        Task run;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new StalledUi());
            run = game.Run();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        await run.WaitAsync(TestLimit);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("pause")]
    [InlineData("blur")]
    [InlineData("geometry")]
    [InlineData("closed")]
    [InlineData("recipient")]
    [InlineData("modifier")]
    public async Task InterruptedDuringBlockedCapture_ReleasesBeforeTheUncooperativeWorkerReturns(string reason)
    {
        using var game = new Game();
        using var blocker = new BlockedScan();
        var lost = 0;
        game.Scan = (i, ct) => i == 1 ? Absent : blocker.Read(ct);
        game.Verify = () =>
        {
            if (Volatile.Read(ref lost) == 0) return;
            if (reason is "geometry" or "closed" or "recipient") throw new InvalidOperationException(reason);
        };
        game.Ready = () => Volatile.Read(ref lost) == 0 || reason != "blur";
        game.IsDown = key => key == 0xA3 && reason == "modifier" && Volatile.Read(ref lost) == 1;
        var play = game.Run();
        try
        {
            await blocker.Entered.Task.WaitAsync(TestLimit);
            if (reason == "cancel") game.Stop.Cancel();
            else if (reason == "pause") { game.Pause.Pause(); game.Pause.Resume(); }
            else Volatile.Write(ref lost, 1);
            if (reason is "pause" or "cancel")
                Assert.Equal(["-W", "-LSHIFT"], game.Log.TakeLast(2).ToArray());
            var failure = await Record.ExceptionAsync(() => play.WaitAsync(TestLimit));
            Assert.NotNull(failure);
            Assert.IsNotType<TimeoutException>(failure);
            if (reason == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(failure);
            if (reason == "pause") Assert.True(Assert.IsType<GameInputInterruptedException>(failure).ManualPause);
            if (reason is "geometry" or "closed" or "recipient") Assert.Equal(reason, failure.Message);
            Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
            Assert.False(blocker.Exited.Task.IsCompleted);
        }
        finally { await blocker.UnblockAsync(); }
        Assert.Equal(2, game.Scans);
        Assert.Equal(2, game.Log.Count(e => e.StartsWith('+')));
    }

    [Fact]
    public async Task ABlockedCancellationCallbackCannotHoldTheChordOrDelayStop()
    {
        using var game = new Game();
        using var blocker = new BlockedScan();
        using var callback = new ManualResetEventSlim();
        var callbackBegan = Signal();
        game.Scan = (i, ct) =>
        {
            if (i == 1) return Absent;
            using var registration = ct.Register(() =>
            {
                callbackBegan.TrySetResult();
                callback.Wait(TestLimit);
            });
            return blocker.Read(ct);
        };
        var play = game.Run();
        try
        {
            await blocker.Entered.Task.WaitAsync(TestLimit);
            game.Stop.Cancel();
            Assert.Equal(["-W", "-LSHIFT"], game.Log.TakeLast(2).ToArray());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => play.WaitAsync(TestLimit));
            await callbackBegan.Task.WaitAsync(TestLimit);
            Assert.False(blocker.Exited.Task.IsCompleted);
        }
        finally { callback.Set(); await blocker.UnblockAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverallDeadlineAndPerScanWatchdogBothBoundANativeHang(bool scanWatchdog)
    {
        using var game = new Game();
        using var blocker = new BlockedScan();
        game.Scan = (i, ct) => i == 1 ? Absent : blocker.Read(ct);
        var play = game.Run(timeout: scanWatchdog ? 20_000 : 1400,
            watchdog: scanWatchdog ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(6));
        try
        {
            await blocker.Entered.Task.WaitAsync(TestLimit);
            var timedOut = await Assert.ThrowsAsync<TimeoutException>(() => play.WaitAsync(TestLimit));
            Assert.True(play.IsCompleted);
            if (!scanWatchdog) Assert.Equal("test timeout", timedOut.Message);
            Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
            Assert.False(blocker.Exited.Task.IsCompleted);
        }
        finally { await blocker.UnblockAsync(); }
    }

    [Fact]
    public async Task ProlongedBlindPrecheckTimesOutWithoutInputAndReportsCaptureFailure()
    {
        using var game = new Game();
        game.Scan = (_, _) => throw new VisualCaptureException("no usable frame");
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => game.Run(timeout: 400));
        Assert.IsType<VisualCaptureException>(timeout.InnerException);
        Assert.Contains("no usable frame", timeout.Message);
        Assert.DoesNotContain(game.Log, e => e.StartsWith('+'));
    }

    [Fact]
    public async Task PauseDuringPrecheckCannotTurnALateFalseResultIntoInput()
    {
        using var game = new Game();
        using var blocker = new BlockedScan();
        game.Scan = (_, ct) => blocker.Read(ct);
        var play = game.Run(disappear: true);
        try
        {
            await blocker.Entered.Task.WaitAsync(TestLimit);
            game.Pause.Pause();
            game.Pause.Resume();
            Assert.True((await Assert.ThrowsAsync<GameInputInterruptedException>(() => play.WaitAsync(TestLimit))).ManualPause);
        }
        finally { await blocker.UnblockAsync(); }
        Assert.Equal(["scan1"], game.Log.ToArray());
    }

    [Fact]
    public void TargetCheck_PinsWindowOwnerPositionSizeAndTargetFocusForBothEngines()
    {
        var original = new CaptureTarget(new IntPtr(7), 300, 600, -10, 15, 640, 480);
        foreach (var active in new[] { true, false })
        {
            BackgroundAutomationRunner.VerifyVisualTarget(original, original, active, active);
            Assert.Throws<GameInputInterruptedException>(() =>
                BackgroundAutomationRunner.VerifyVisualTarget(original, original, active, !active));
        }
        foreach (var changed in new[] { original with { Hwnd = new IntPtr(8) }, original with { ProcessId = 301 },
            original with { ThreadId = 601 } })
            Assert.False(Assert.Throws<VisualCaptureException>(() =>
                BackgroundAutomationRunner.VerifyVisualTarget(original, changed, false, false)).IsTransient);
        foreach (var changed in new[] { original with { X = 9 }, original with { Y = 25 },
            original with { Width = 641 }, original with { Height = 400 } })
            Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.VerifyVisualTarget(original, changed, false, false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterruptionInsideLastRecipientOrFocusCheckCannotCountAsSuccess(bool stop, bool duringVerify)
    {
        using var game = new Game();
        var released = false;
        game.Scan = (i, _) => i == 1 ? Absent : Seen;
        game.Up = _ => released = true;
        void Interrupt()
        {
            if (!released) return;
            if (stop) game.Stop.Cancel();
            else { game.Pause.Pause(); game.Pause.Resume(); }
        }
        if (duringVerify) game.Verify = Interrupt;
        else game.Ready = () => { Interrupt(); return true; };
        if (stop) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => game.Run());
        else Assert.True((await Assert.ThrowsAsync<GameInputInterruptedException>(() => game.Run())).ManualPause);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    [Fact]
    public async Task DeadlineDuringLastFocusCheckCannotCountAsSuccess()
    {
        using var game = new Game();
        var released = false;
        game.Scan = (i, _) => i == 1 ? Absent : Seen;
        game.Up = _ => released = true;
        game.Ready = () =>
        {
            if (released) Thread.Sleep(620);
            return true;
        };
        await Assert.ThrowsAsync<TimeoutException>(() => game.Run(timeout: 500));
        Assert.True(released);
        Assert.Equal(["scan1", "+LSHIFT", "+W", "scan2", "-W", "-LSHIFT"], game.Log.ToArray());
    }

    private sealed class Game : IDisposable
    {
        internal readonly InputPause Pause = new();
        internal readonly CancellationTokenSource Stop = new();
        internal readonly ConcurrentQueue<string> Log = new();
        internal int Scans;
        internal Action Verify = () => { };
        internal Func<bool> Ready = () => true;
        internal Func<ushort, bool>? IsDown;
        internal Action<ushort>? Down, Up;
        internal Func<int, CancellationToken, VisualMatchResult?> Scan = (_, _) => Absent;
        internal VisualKeyWait.Delivery? Delivery;

        internal Task Run(bool image = false, bool disappear = false, int timeout = 20_000, TimeSpan? watchdog = null)
        {
            IVisualKeyWait wait = image
                ? new WaitForImageAction { HoldKeys = "W+SHIFT", TimeoutMilliseconds = timeout, PollIntervalMilliseconds = 50, WaitForDisappear = disappear }
                : new WaitForColorAction { HoldKeys = "W+SHIFT", TimeoutMilliseconds = timeout, PollIntervalMilliseconds = 50, WaitForDisappear = disappear };
            Delivery = new VisualKeyWait.Delivery((_, key) =>
            {
                var name = KeyNames.FromVirtualKey(key);
                return (() => { Log.Enqueue("+" + name); Down?.Invoke(key); },
                    () => { Log.Enqueue("-" + name); Up?.Invoke(key); });
            }, Verify, IsDown);
            return VisualKeyWait.PlayAsync(wait, "test timeout", ct =>
            {
                var number = Interlocked.Increment(ref Scans);
                Log.Enqueue($"scan{number}");
                return Scan(number, ct);
            }, Ready, Pause, Delivery, Stop.Token, watchdog);
        }
        public void Dispose() { Stop.Cancel(); Stop.Dispose(); }
    }

    private sealed class StalledUi : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }

    private sealed class BlockedScan : IDisposable
    {
        private readonly ManualResetEventSlim _finish = new();
        internal readonly TaskCompletionSource Entered = Signal(), Exited = Signal();

        internal VisualMatchResult Read(CancellationToken ignored)
        {
            Entered.TrySetResult();
            try
            {
                if (!_finish.Wait(TimeSpan.FromSeconds(30))) throw new InvalidOperationException("Test failed to unblock the worker.");
                return Seen;
            }
            finally { Exited.TrySetResult(); }
        }

        internal async Task UnblockAsync()
        {
            _finish.Set();
            if (Entered.Task.IsCompleted) await Exited.Task.WaitAsync(TestLimit);
        }

        public void Dispose() { _finish.Set(); _finish.Dispose(); }
    }
}
