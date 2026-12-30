using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class GameGestureAuditTests
{
    [Theory]
    [InlineData(PlaybackModes.GameForeground, false)]
    [InlineData(PlaybackModes.GameBackground, false)]
    [InlineData(PlaybackModes.GameForeground, true)]
    [InlineData(PlaybackModes.GameBackground, true)]
    public void SecondClickTurningIntoDragPreservesTheHeldInterval(string mode, bool changeDuringDrag)
    {
        var timeline = new RecorderTimeline(mode, false, null, new AppSettings { RecordDragPath = true },
            new RecorderMetrics(400, 3, 3, 4, 4));
        timeline.Focus(true, 0);
        timeline.Key('W', true, 0);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(10, 10), 400, 300, 0, 100);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(10, 10), 400, 300, 0, 140);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(10, 10), 400, 300, 0, 260);
        if (changeDuringDrag)
        {
            timeline.Key('D', true, 340);
            timeline.Key('D', false, 400);
        }
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(10, 80), 400, 300, 0, 450);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(90, 80), 400, 300, 0, 580);
        timeline.Key('W', false, 850);
        timeline.Finish(900);
        var rows = timeline.TakeSteps();
        Assert.Collection(rows,
            row => Assert.True(row is KeyHoldAction { KeyName: "W", Milliseconds: 100 }),
            row => Assert.True(row is ClickAction { HeldKeys: "W", ContinueKeys: true }),
            row => Assert.True(row is KeyHoldAction { KeyName: "W", ContinueKeys: true, Milliseconds: 120 }, row.GetType().Name),
            row => Assert.True(row is DragAction { HeldKeys: "W", ContinueKeys: true, Milliseconds: 320 }),
            row => Assert.True(row is KeyHoldAction { KeyName: "W", ContinueKeys: true, Milliseconds: 270 }));
        var script = new ScriptParser();
        var parsed = script.Parse(script.Serialize(rows));
        Assert.True(parsed.IsValid);
        Assert.Equal(5, GameHoldSequence.Read(PlaybackSteps.Enabled(parsed.Actions, default), 0, default)!.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopDuringLastReadinessCheckDoesNotSendTheDownOrMovement(bool press)
    {
        using var stop = new CancellationTokenSource();
        var events = new List<string>();
        using var held = new HeldGameInput(stop.Token, null, () => { stop.Cancel(); return true; });
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            if (press) held.Press(() => events.Add("+W"), () => events.Add("-W"), "W", 'W');
            else held.Send(() => events.Add("moved"));
        });
        Assert.Empty(events);
        Assert.False(held.Started);
    }

    [Fact]
    public void PauseAndResumeInsideAReadinessCheckCannotStartAPress()
    {
        var pause = new InputPause();
        var events = new List<string>();
        using var held = new HeldGameInput(default, pause, () => { pause.Pause(); pause.Resume(); return true; });
        var error = Assert.Throws<GameInputInterruptedException>(() =>
            held.Press(() => events.Add("+W"), () => events.Add("-W"), "W", 'W'));
        Assert.True(error.ManualPause);
        Assert.Empty(events);
        Assert.False(held.Started);
    }

    [Fact]
    public void PauseDuringKeyChangeCannotReuseAnIndexFromTheReleasedChord()
    {
        var pause = new InputPause();
        var interrupt = false;
        var events = new List<string>();
        using var held = new HeldGameInput(default, pause, () =>
        {
            if (interrupt) { pause.Pause(); pause.Resume(); }
            return true;
        });
        held.Press(() => events.Add("+W"), () => events.Add("-W"), "W", 'W');
        held.Press(() => events.Add("+D"), () => events.Add("-D"), "D", 'D');
        interrupt = true;
        var error = Assert.Throws<GameInputInterruptedException>(() => held.ReleaseRemoved(['W']));
        Assert.True(error.ManualPause);
        Assert.Equal(["+W", "+D", "-D", "-W"], events);
    }

    [Fact]
    public void StopFromInsideButtonReleaseDoesNotReleaseModifiersBeforeRetry()
    {
        var pause = new InputPause();
        var events = new List<string>();
        using var stop = new CancellationTokenSource();
        using var held = new HeldGameInput(stop.Token, pause);
        held.Press(() => { }, () => events.Add("-Ctrl"), "Ctrl", 0xA2);
        var attempt = 0;
        held.PressButton(() => { }, () =>
        {
            events.Add("up" + ++attempt);
            if (attempt != 1) return;
            stop.Cancel();
            throw new InvalidOperationException("First mouse-up rejected");
        }, false);
        pause.Pause();
        Assert.Equal(["up1", "up2", "-Ctrl"], events);
        Assert.False(held.OwnsKey(0xA2));
    }

    [Fact]
    public async Task StraightModifiedDragChecksTheClientBeforeContinuingAndReleasesOnChange()
    {
        var events = new List<string>();
        using var held = new HeldGameInput(default);
        held.Press(() => { }, () => events.Add("-W"), "W", 'W');
        var drag = new DragAction { HeldKeys = "W", StartX = 1, StartY = 2, EndX = 10, EndY = 20, Milliseconds = 5 };
        var gesture = new GamePointerGesture(drag, (_, _, dragging) => events.Add(dragging ? "drag" : "move"),
            (_, _) => { }, (_, _) => events.Add("down"), _ => events.Add("up"), _ => { }, 1, 500,
            CheckDragWindow: () => throw new InvalidOperationException("client changed"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => gesture.PlayAsync(held, _ => { }, default, true));
        Assert.Equal("client changed", error.Message);
        Assert.Equal(["move", "down", "up", "-W"], events);
    }

    [Fact]
    public async Task ClientChangeAtACornerStopsBeforeTheSimultaneousModifier()
    {
        var events = new List<string>();
        using var held = new HeldGameInput(default);
        held.Press(() => { }, () => events.Add("-W"), "W", 'W');
        var drag = new DragAction
        {
            HeldKeys = "W", StartX = 1, StartY = 2, EndX = 10, EndY = 20, Milliseconds = 5,
            Waypoints = [new(1, 3, 3)], KeyChanges = [new(1, "W+D")]
        };
        var changed = false;
        var gesture = new GamePointerGesture(drag, (_, _, dragging) =>
        {
            events.Add(dragging ? "corner" : "move");
            changed = dragging;
        }, (_, _) => { }, (_, _) => events.Add("down"), _ => events.Add("up"), _ => { }, 1, 500,
            CheckDragWindow: () => { if (changed) throw new InvalidOperationException("client changed"); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gesture.PlayAsync(held, _ => events.Add("+D"), default, true));
        Assert.Equal("client changed", error.Message);
        Assert.Equal(["move", "down", "corner", "up", "-W"], events);
    }

    [Fact]
    public void StopDuringStandalonePointerOrTextReadinessCannotPassTheLastGuard()
    {
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            GameInputDispatcher.RequireReady(() => { stop.Cancel(); return true; }, stop.Token));
    }

    [Fact]
    public void UnchangedFocusAndSizeCannotConcealAClientMovingBetweenMonitors()
    {
        var frame = new GameInputDispatcher.ForegroundClient(-2000, -20, 1200, 900);
        frame.EnsureSame(new(-2000, -20, 1200, 900));
        Assert.Throws<InvalidOperationException>(() => frame.EnsureSame(frame with { Left = 10 }));
        Assert.Throws<InvalidOperationException>(() => frame.EnsureSame(frame with { Top = -19 }));
        Assert.Throws<InvalidOperationException>(() => frame.EnsureSame(frame with { Width = 1199 }));
        Assert.Throws<InvalidOperationException>(() => frame.EnsureSame(frame with { Height = 901 }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GenuineDoubleClicksAndUnmodifiedInterPressGapsDoNotGainArtificialHolds(bool drag, bool withKeys)
    {
        var timeline = new RecorderTimeline(PlaybackModes.GameForeground, false, null, new AppSettings(),
            new RecorderMetrics(400, 3, 3, 4, 4));
        timeline.Focus(true, 0);
        if (withKeys) timeline.Key('W', true, 0);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(10, 10), 400, 300, 0, 100);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(10, 10), 400, 300, 0, 140);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(10, 10), 400, 300, 0, withKeys ? 140 : 260);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(drag ? 90 : 10, 10), 400, 300, 0, 300);
        if (withKeys) timeline.Key('W', false, 400);
        timeline.Finish(450);
        var rows = timeline.TakeSteps();
        Assert.Equal(withKeys ? 2 : 0, rows.OfType<KeyHoldAction>().Count());
        if (drag && !withKeys) Assert.Equal(120, Assert.Single(rows.OfType<WaitAction>()).Milliseconds);
        else Assert.DoesNotContain(rows, row => row is WaitAction);
        if (drag)
        {
            Assert.Single(rows.OfType<ClickAction>());
            Assert.Single(rows.OfType<DragAction>());
        }
        else Assert.Single(rows.OfType<DoubleClickAction>());
    }
}
