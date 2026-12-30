using System.ComponentModel;
using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class GameInputInterruptionTests
{
    private static Task Ready(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingTheTargetMidChordEndsEvenAResumableHoldWithoutRepeating(bool resume)
    {
        var events = new List<string>();
        var ready = true;
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            HeldGameInput.PlayAsync(30, resume, () => ready, Ready, held =>
            {
                held.Press(() => events.Add("+SHIFT"), () => events.Add("-SHIFT"));
                ready = false;
                return false;
            }, CancellationToken.None));
        Assert.False(error.ManualPause);
        Assert.Equal(new[] { "+SHIFT", "-SHIFT" }, events);
    }

    [Fact]
    public async Task ACompletedChordCannotAutomaticallyResumeOnFocusLoss()
    {
        var events = new List<string>();
        var ready = true;
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            HeldGameInput.PlayAsync(50_000, true, () => ready, Ready, held =>
            {
                held.Press(() => events.Add("+W"), () => events.Add("-W"));
                held.Press(() => events.Add("+D"), () => events.Add("-D"));
                ready = false;
                return true;
            }, CancellationToken.None, pause: new InputPause()));
        Assert.False(error.ManualPause);
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, events);
    }

    [Fact]
    public async Task BeforeAnyDownSafePreflightCanWaitAndRetry()
    {
        var attempts = 0;
        var events = new List<string>();
        await HeldGameInput.PlayAsync(1, false, () => true, Ready, held =>
        {
            if (++attempts == 1) return false;
            held.Press(() => events.Add("+W"), () => events.Add("-W"));
            return true;
        }, CancellationToken.None);
        Assert.Equal(2, attempts);
        Assert.Equal(new[] { "+W", "-W" }, events);
    }

    [Fact]
    public async Task ManualPauseJustBeforeFirstDownRevalidatesWithoutCountingAnAttemptAsDelivered()
    {
        var input = new InputPause();
        var events = new List<string>();
        var attempts = 0;
        await HeldGameInput.PlayAsync(1, false, () => input.IsSet, _ =>
        {
            events.Add("check");
            input.Resume();
            return Task.CompletedTask;
        }, held =>
        {
            if (++attempts == 1) input.Pause();
            held.Press(() => events.Add("down"), () => events.Add("up"));
            return true;
        }, CancellationToken.None, pause: input).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { "check", "check", "down", "up" }, events);
    }

    [Fact]
    public async Task LastWaitSliceCannotReportSuccessWhilePaused()
    {
        using var cancel = new CancellationTokenSource();
        var finalCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var run = BackgroundAutomationRunner.DelayWithPauseAsync(1, token =>
        {
            if (++calls == 1) return Task.CompletedTask;
            finalCheck.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, cancel.Token);
        await finalCheck.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(run.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task PauseAndResumeInsideAChordCannotSneakThroughBetweenTimerTicks()
    {
        var input = new InputPause();
        var events = new List<string>();
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            HeldGameInput.PlayAsync(5000, true, () => input.IsSet, Ready, held =>
            {
                held.Press(() => events.Add("+W"), () => events.Add("-W"));
                input.Pause();
                Assert.Equal("-W", events[^1]);
                input.Resume();
                held.Press(() => events.Add("+A"), () => events.Add("-A"));
                return true;
            }, CancellationToken.None, pause: input));
        Assert.True(error.ManualPause);
        Assert.Equal(new[] { "+W", "-W" }, events);
    }

    [Fact]
    public async Task ManualPauseReleasesSynchronouslyAndNeverReplaysATap()
    {
        var input = new InputPause();
        var events = new List<string>();
        var run = HeldGameInput.PlayAsync(50_000, false, () => input.IsSet, Ready, held =>
        {
            held.Press(() => events.Add("+LMB"), () => events.Add("-LMB"));
            return true;
        }, CancellationToken.None, pause: input);
        input.Pause();
        Assert.Equal(new[] { "+LMB", "-LMB" }, events);
        input.Resume();
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(error.ManualPause);
        Assert.Equal(2, events.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedDragNeverRegrabsOrMovesAfterTheRelease(bool manual)
    {
        var input = new InputPause();
        var active = true;
        var events = new List<string>();
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            HeldGameInput.PlayAsync(60_000, true, () => input.IsSet && active, Ready, held =>
            {
                held.Press(() => events.Add("down"), () => events.Add("up"));
                return true;
            }, CancellationToken.None, _ =>
            {
                events.Add("move");
                if (manual) input.Pause(); else active = false;
            }, input).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(manual, error.ManualPause);
        Assert.Equal(new[] { "down", "move", "up" }, events);
    }

    [Fact]
    public async Task StopDuringDragCompletesTheCurrentMoveBeforeReleaseAndSendsNoMoreMoves()
    {
        using var cancel = new CancellationTokenSource();
        var events = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HeldGameInput.PlayAsync(60_000, false, () => true, Ready, held =>
            {
                held.Press(() => events.Add("down"), () => events.Add("up"));
                return true;
            }, cancel.Token, _ =>
            {
                events.Add("start move");
                cancel.Cancel();
                events.Add("end move");
            }).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { "down", "start move", "end move", "up" }, events);
    }

    [Fact]
    public void StopInsideTheLastDownUnwindsTheWholeChordInReverse()
    {
        using var cancel = new CancellationTokenSource();
        var events = new List<string>();
        using var held = new HeldGameInput(cancel.Token);
        held.Press(() => events.Add("+W"), () => events.Add("-W"));
        Assert.Throws<OperationCanceledException>(() =>
            held.Press(() => { events.Add("+D"); cancel.Cancel(); }, () => events.Add("-D")));
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, events);
    }

    [Fact]
    public async Task RefusedInputAndAllRefusedReleasesReachTheUser()
    {
        var attempts = new List<string>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HeldGameInput.PlayAsync(100, true, () => true, Ready, held =>
            {
                held.Press(() => { }, () => { attempts.Add("W"); throw new Win32Exception(1, "rejected W"); }, "W");
                held.Press(() => { }, () => { attempts.Add("SHIFT"); throw new Win32Exception(2, "rejected SHIFT"); }, "SHIFT");
                held.Press(() => throw new Win32Exception(3, "failed to press D"), () => attempts.Add("D"));
                return true;
            }, CancellationToken.None));
        Assert.Equal(new[] { "SHIFT", "SHIFT", "W", "W" }, attempts);
        Assert.Contains("rejected W", error.Message);
        Assert.Contains("rejected SHIFT", error.Message);
        Assert.Contains("failed to press D", error.Message);
        Assert.Equal(3, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
    }

    [Fact]
    public async Task ReleaseFailureIsReportedEvenWhenUserStops()
    {
        using var cancel = new CancellationTokenSource();
        var attempts = 0;
        var run = HeldGameInput.PlayAsync(60_000, false, () => true, Ready, held =>
        {
            held.Press(() => { }, () => { attempts++; throw new Win32Exception(1, "blocked release"); });
            return true;
        }, cancel.Token);
        cancel.Cancel();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Contains("blocked release", error.Message);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task StopWhileManuallyPausedCannotRestartTheHold()
    {
        using var cancel = new CancellationTokenSource();
        var input = new InputPause();
        var events = new List<string>();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = HeldGameInput.PlayAsync(60_000, true, () => input.IsSet, token =>
        {
            if (input.IsSet) return Task.CompletedTask;
            paused.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, held =>
        {
            held.Press(() => events.Add("down"), () => events.Add("up"));
            return true;
        }, cancel.Token, pause: input);
        input.Pause();
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { "down", "up" }, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondClickCannotWaitForARefocusOrSurviveRapidPauseResume(bool manual)
    {
        var input = new InputPause();
        var ready = true;
        var waits = 0;
        var sequence = new InputSequence(() => ready, _ => { waits++; return Task.CompletedTask; }, input);
        await sequence.WaitAsync(CancellationToken.None);
        sequence.Start(input.Epoch);
        if (manual) { input.Pause(); input.Resume(); } else ready = false;
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            GameInputDispatcher.WaitBetweenClicksAsync(500, sequence, CancellationToken.None));
        Assert.Equal(manual, error.ManualPause);
        await Assert.ThrowsAsync<GameInputInterruptedException>(() => sequence.WaitAsync(CancellationToken.None));
        Assert.Equal(1, waits);
    }

    [Fact]
    public async Task SchedulerStallCannotTurnDoubleClickIntoTwoIndependentClicks()
    {
        var sequence = new InputSequence(() => true, Ready, null);
        sequence.Start(0, doubleClickTime: 1);
        await Task.Delay(25);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sequence.WaitAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ASecondDownThatArrivedOnTimeCanFinishItsUpAfterTheDeadline()
    {
        var sequence = new InputSequence(() => true, Ready, null);
        sequence.Start(0, doubleClickTime: 1);
        sequence.Start(0, doubleClickTime: 1);
        await Task.Delay(25);
        Assert.True(sequence.IsReady());
    }

    [Fact]
    public async Task LosingReadinessInsideTheFinalDragMoveCannotReportSuccess()
    {
        var active = true;
        var releases = 0;
        await Assert.ThrowsAsync<GameInputInterruptedException>(() => HeldGameInput.PlayAsync(1, false, () => active, Ready, held =>
        {
            held.Press(() => { }, () => releases++);
            return true;
        }, CancellationToken.None, progress =>
        {
            if (progress == 1) active = false;
        }).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, releases);
    }

    [Fact]
    public void PausedForegroundGuardRespectsAUserSwitchToTheGame()
    {
        var guard = new BackgroundAutomationRunner.ForegroundGuard(0);
        var other = new IntPtr(1);
        var game = new IntPtr(2);
        Assert.Equal(IntPtr.Zero, guard.Observe(other, false, true, 0));
        Assert.Equal(other, guard.Observe(game, true, true, 0));
        Assert.Equal(IntPtr.Zero, guard.Observe(game, true, false, 1));
        Assert.Equal(IntPtr.Zero, guard.Observe(game, true, true, 1));
        Assert.Equal(IntPtr.Zero, guard.Observe(other, false, true, 1));
        Assert.Equal(IntPtr.Zero, guard.Observe(game, true, true, 2));
        Assert.Equal(IntPtr.Zero, guard.Observe(game, true, true, 2));
    }

    [Fact]
    public void VisualClickRejectsOldMatchesResizesAndRapidPauseResume()
    {
        var start = Stopwatch.GetTimestamp();
        var visual = new BackgroundAutomationRunner.VisualClick(new ClickAction(), 42, (1024, 768), start);
        visual.Validate(true, 42, (1024, 768), start + Stopwatch.Frequency / 4);
        Assert.Throws<InvalidOperationException>(() => visual.Validate(true, 43, (1024, 768), start));
        Assert.Throws<InvalidOperationException>(() => visual.Validate(true, 42, (1025, 768), start));
        Assert.Throws<InvalidOperationException>(() => visual.Validate(false, 42, (1024, 768), start));
        Assert.Throws<InvalidOperationException>(() => visual.Validate(true, 42, (1024, 768), start + Stopwatch.Frequency));
    }

    [Theory]
    [InlineData(0u, 1u, 1)]
    [InlineData(1u, 1u, 2)]
    [InlineData(1u, 0u, 3)]
    public void PartialUnicodeDeliveryRetriesOnlyTheUpAndKeepsTheOriginalFailure(uint accepted, uint acceptedUp, int calls)
    {
        var requests = new List<INPUT[]>();
        var error = Record.Exception(() => GameInputDispatcher.SendUnicode('漢', inputs =>
        {
            requests.Add(inputs);
            return requests.Count == 1 ? accepted : acceptedUp;
        }, () => 5));
        Assert.NotNull(error);
        Assert.DoesNotContain("漢", error.ToString());
        Assert.Equal(calls, requests.Count);
        Assert.Equal(2, requests[0].Length);
        foreach (var retry in requests.Skip(1))
            Assert.Equal(NativeMethods.KeyeventfUnicode | NativeMethods.KeyeventfKeyup, Assert.Single(retry).Data.Keyboard.Flags);
        if (calls == 3)
        {
            Assert.IsType<InvalidOperationException>(error);
            Assert.Contains("Unicode", error.Message);
        }
        else Assert.Equal(5, Assert.IsType<Win32Exception>(error).NativeErrorCode);
    }
}
