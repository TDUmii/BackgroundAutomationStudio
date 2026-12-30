using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class GamePointerGestureTests
{
    private static KeyHoldAction Hold(string keys, bool linked = true) =>
        new() { KeyName = keys, ContinueKeys = linked, Milliseconds = 2 };

    private static DragAction Drag(string? keys = "W", bool linked = false) =>
        new() { HeldKeys = keys, ContinueKeys = linked, StartX = 0, StartY = 0, EndX = 60, EndY = 30, Milliseconds = 60 };

    private static RecorderTimeline Record(string mode = PlaybackModes.GameForeground, bool moves = false)
    {
        var timeline = new RecorderTimeline(mode, moves, null, new AppSettings(), new RecorderMetrics(400, 3, 3, 4, 4));
        timeline.Focus(true, 0);
        return timeline;
    }

    private static IReadOnlyList<AutomationAction> Finish(RecorderTimeline timeline, int now)
    {
        timeline.Finish(now);
        var rows = timeline.TakeSteps();
        var parser = new ScriptParser();
        var script = parser.Serialize(rows);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid, script + Environment.NewLine + string.Join(", ", parsed.Errors));
        Assert.Equal(script, parser.Serialize(parsed.Actions));
        WorkflowPreflight.Validate(parsed.Actions, null, (500, 300));
        return parsed.Actions;
    }

    private static void Mouse(RecorderTimeline timeline, int message, long at, int x = 10, int y = 20) =>
        timeline.Mouse(message, new POINT(x, y), 500, 300, 120, at);

    private sealed class Fixture
    {
        public InputPause Pause { get; } = new();
        public bool Active { get; set; } = true;
        public List<string> Events { get; } = [];
        public List<(int X, int Y)> Moves { get; } = [];
        public List<int> ButtonFlags { get; } = [];
        public List<AutomationAction> Rows { get; } = [];
        public HashSet<ushort> Physical { get; } = [];
        public HashSet<ushort> Held { get; } = [];
        public bool Button { get; private set; }
        public Action<string>? After { get; set; }
        public Action<string>? Before { get; set; }
        public Action? Verify { get; set; }
        public Action<GamePointerAction>? Bind { get; set; }
        public int Settle { get; set; }
        public bool Background { get; set; }
        public int Waits { get; private set; }

        public async Task Run(IReadOnlyList<AutomationAction> rows, CancellationToken token = default)
        {
            var steps = PlaybackSteps.Enabled(rows, token);
            var parts = GameHoldSequence.Read(steps, 0, token) ?? throw new InvalidOperationException("Expected a gesture.");
            Assert.Equal(steps.Count, parts.Count);
            Rows.Add(parts[0].Row);
            await GameHoldSequence.PlayAsync(parts, Pause, () => Active && Pause.IsSet, ct =>
            {
                ct.ThrowIfCancellationRequested();
                Waits++;
                if (!Pause.IsSet) Pause.Resume();
                return Task.CompletedTask;
            }, Rows.Add, BindKey, token, Background ? null : key => Physical.Contains(key) || Held.Contains(key), bindPointer: BindPointer);
        }

        private (Action Down, Action Up) BindKey(HeldGameInput _, ushort key)
        {
            void Edge(bool down)
            {
                var edge = (down ? "+" : "-") + KeyNames.FromVirtualKey(key);
                Before?.Invoke(edge);
                Assert.DoesNotContain(key, Physical);
                Assert.True(down ? Held.Add(key) : Held.Remove(key), edge);
                Events.Add(edge);
                After?.Invoke(edge);
            }
            return (() => Edge(true), () => Edge(false));
        }

        private GamePointerGesture BindPointer(GamePointerAction action, HeldGameInput held)
        {
            Bind?.Invoke(action);
            void Edge(string label, bool? pressed = null)
            {
                Before?.Invoke(label);
                if (pressed.HasValue)
                {
                    Assert.NotEqual(Button, pressed.Value);
                    Button = pressed.Value;
                    ButtonFlags.Add(GamePointerGesture.ModifierFlags(held));
                }
                Events.Add(label);
                After?.Invoke(label);
            }
            return new GamePointerGesture(action, (x, y, dragging) =>
            {
                Assert.Equal(dragging, Button);
                Moves.Add((x, y));
                if (!dragging) Edge("move");
                else After?.Invoke("drag");
            }, (_, _) => Verify?.Invoke(),
                (right, second) => Edge(right ? "+R" : second ? "+2" : "+L", true),
                right => Edge(right ? "-R" : "-L", false),
                delta => Edge($"wheel{delta}"), 3, 600, Settle);
        }

        public void AssertIdle()
        {
            Assert.Empty(Held);
            Assert.False(Button);
        }
    }

    [Theory]
    [InlineData("CLICK 11 22", "+L,-L")]
    [InlineData("RIGHT_CLICK 11 22", "+R,-R")]
    [InlineData("DOUBLE_CLICK 11 22", "+L,-L,+2,-L")]
    [InlineData("MOVE 11 22", "")]
    [InlineData("SCROLL 11 22 -120", "wheel-120")]
    [InlineData("DRAG 11 22 30 50 10", "+L,-L")]
    public async Task EachModifiedPointerStepOwnsItsKeysOnlyOnce(string command, string middle)
    {
        var source = "HOLD LSHIFT+W 1\n# WITH_KEYS SHIFT+W\n# CONTINUE_KEYS\n" + command + "\n# CONTINUE_KEYS\nHOLD W 1";
        var parser = new ScriptParser();
        var parsed = parser.Parse(source);
        Assert.True(parsed.IsValid, string.Join(", ", parsed.Errors));
        Assert.Equal(source, parser.Serialize(parsed.Actions).Replace("\r\n", "\n"));
        var expected = new[] { "+LSHIFT", "+W", "move" }.Concat(middle.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Concat(["-LSHIFT", "-W"]).ToArray();
        foreach (var background in new[] { false, true })
        {
            var fixture = new Fixture { Background = background };
            await fixture.Run(parsed.Actions);
            Assert.Equal(expected, fixture.Events);
            Assert.Equal(parsed.Actions, fixture.Rows);
            Assert.All(fixture.ButtonFlags, flags => Assert.Equal(4, flags));
            fixture.AssertIdle();
        }
    }

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public async Task RecorderToPlaybackKeepsWDownBeforeDuringAndAfterOneDrag(string mode)
    {
        var timeline = Record(mode);
        timeline.Key('W', true, 0);
        Mouse(timeline, NativeMethods.WmLButtonDown, 10);
        timeline.Key('D', true, 18);
        timeline.Key('W', true, 19);
        timeline.Key('D', false, 26);
        Mouse(timeline, NativeMethods.WmLButtonUp, 40, 70, 50);
        timeline.Key('W', false, 54);
        var rows = Finish(timeline, 55);
        Assert.Equal(3, rows.Count);
        var drag = Assert.IsType<DragAction>(rows[1]);
        Assert.Equal("W", drag.HeldKeys);
        Assert.True(drag.ContinueKeys);
        Assert.Equal(new[] { new DragKeyChange(8, "W+D"), new DragKeyChange(16, "W") }, drag.KeyChanges);
        Assert.True(Assert.IsType<KeyHoldAction>(rows[2]).ContinueKeys);
        var fixture = new Fixture { Background = mode == PlaybackModes.GameBackground };
        await fixture.Run(WorkflowFunctionExpander.Plan(rows, []).Steps);
        Assert.Equal(new[] { "+W", "move", "+L", "+D", "-D", "-L", "-W" }, fixture.Events);
        Assert.Equal((10, 20), fixture.Moves[0]);
        Assert.Contains((26, 28), fixture.Moves);
        Assert.Contains((42, 36), fixture.Moves);
        Assert.Equal((70, 50), fixture.Moves[^1]);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task ADelayedTimerDeliversEveryCrossedEdgeOnceWithoutDroppingTheButton()
    {
        var drag = Drag();
        drag.KeyChanges = [new(1, "W+D"), new(2, null), new(3, "LCTRL"), new(4, "LCTRL+RSHIFT")];
        var fixture = new Fixture();
        var delayed = false;
        fixture.After = step =>
        {
            if (step != "drag" || delayed) return;
            delayed = true;
            Thread.Sleep(35);
        };
        await fixture.Run([drag, Hold("RSHIFT")]);
        Assert.Equal(new[] { "+W", "move", "+L", "+D", "-D", "-W", "+LCTRL", "+RSHIFT", "-L", "-LCTRL", "-RSHIFT" }, fixture.Events);
        Assert.Equal(new[] { 0, 12 }, fixture.ButtonFlags);
        Assert.Equal(new[] { 1, 2, 3, 4 }, fixture.Moves.Skip(1).Take(4).Select(point => point.X));
        Assert.Equal((60, 30), fixture.Moves[^1]);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task RecordingCanStartEmptyChangeKeysAndFinishEmptyInsideOneDrag()
    {
        var timeline = Record();
        Mouse(timeline, NativeMethods.WmLButtonDown, 10);
        timeline.Key('W', true, 16);
        timeline.Key('W', false, 23);
        timeline.Key('A', true, 27);
        timeline.Key('A', false, 29);
        Mouse(timeline, NativeMethods.WmLButtonUp, 35, 140, 250);
        var rows = Finish(timeline, 42);
        var drag = Assert.IsType<DragAction>(Assert.Single(rows));
        Assert.Null(drag.HeldKeys);
        Assert.Equal(new[] { new DragKeyChange(6, "W"), new DragKeyChange(13, null), new DragKeyChange(17, "A"), new DragKeyChange(19, null) }, drag.KeyChanges);
        var fixture = new Fixture();
        await fixture.Run(rows);
        Assert.Equal(new[] { "move", "+L", "+W", "-W", "+A", "-A", "-L" }, fixture.Events);
        fixture.AssertIdle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealModifierOnlyIntervalIsCapturedAcrossClickAndDoubleClick(bool twice)
    {
        var timeline = Record();
        timeline.Key(0xA0, true, 0);
        Mouse(timeline, NativeMethods.WmLButtonDown, 6);
        Mouse(timeline, NativeMethods.WmLButtonUp, 12);
        if (twice)
        {
            Mouse(timeline, NativeMethods.WmLButtonDown, 19);
            Mouse(timeline, NativeMethods.WmLButtonUp, 26);
        }
        timeline.Key(0xA0, false, 32);
        var rows = Finish(timeline, 33);
        Assert.Equal(3, rows.Count);
        var pointer = Assert.IsAssignableFrom<GamePointerAction>(rows[1]);
        Assert.Equal(twice, pointer is DoubleClickAction);
        Assert.Equal("LSHIFT", pointer.HeldKeys);
        Assert.True(pointer.ContinueKeys);
        Assert.Equal(twice ? 6 : 20, Assert.IsType<KeyHoldAction>(rows[2]).Milliseconds);
        var fixture = new Fixture();
        await fixture.Run(rows);
        Assert.Equal(twice ? new[] { "+LSHIFT", "move", "+L", "-L", "+2", "-L", "-LSHIFT" } :
            new[] { "+LSHIFT", "move", "+L", "-L", "-LSHIFT" }, fixture.Events);
        fixture.AssertIdle();
    }

    [Theory]
    [InlineData(NativeMethods.WmMouseMove)]
    [InlineData(NativeMethods.WmMouseWheel)]
    [InlineData(NativeMethods.WmRButtonDown)]
    public void RightClickWheelAndMovesKeepAContinuousChord(int message)
    {
        var timeline = Record(moves: true);
        timeline.Key('W', true, 0);
        Mouse(timeline, message, 70);
        timeline.Key('W', false, 110);
        var rows = Finish(timeline, 140);
        var pointer = Assert.IsAssignableFrom<GamePointerAction>(rows[1]);
        Assert.Equal("W", pointer.HeldKeys);
        Assert.True(pointer.ContinueKeys);
        Assert.True(Assert.IsType<KeyHoldAction>(rows[2]).ContinueKeys);
        Assert.Equal(110, rows.OfType<KeyHoldAction>().Sum(h => h.Milliseconds));
    }

    [Fact]
    public void AbandonedDragRestoresOnlyCompletedKeyboardIntervalsAndNoForeignKeys()
    {
        var timeline = Record();
        timeline.Key('W', true, 0);
        Mouse(timeline, NativeMethods.WmLButtonDown, 10);
        timeline.Key('D', true, 15);
        timeline.Focus(false, 25);
        timeline.Key('F', true, 30);
        timeline.Focus(true, 40);
        Mouse(timeline, NativeMethods.WmLButtonUp, 45);
        var rows = Finish(timeline, 50);
        Assert.All(rows, row => Assert.IsType<KeyHoldAction>(row));
        Assert.Equal(new[] { "W", "W", "W+D" }, rows.OfType<KeyHoldAction>().Select(h => h.KeyName));
        Assert.Equal(25, rows.OfType<KeyHoldAction>().Sum(h => h.Milliseconds));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("blur")]
    [InlineData("stop")]
    [InlineData("rapid")]
    public async Task InterruptDuringDragReleasesButtonBeforeNewlyAddedModifiersAndNeverReplays(string reason)
    {
        using var cancel = new CancellationTokenSource();
        var drag = Drag();
        drag.KeyChanges = [new(3, "W+LSHIFT"), new(30, "W")];
        var fixture = new Fixture();
        fixture.After = step =>
        {
            if (step != "+LSHIFT") return;
            if (reason == "stop") cancel.Cancel();
            else if (reason == "blur") fixture.Active = false;
            else { fixture.Pause.Pause(); if (reason == "rapid") fixture.Pause.Resume(); }
        };
        var run = fixture.Run([drag, Hold("W")], cancel.Token);
        if (reason == "stop") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else
        {
            var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() => run);
            Assert.Equal(reason is "pause" or "rapid", error.ManualPause);
        }
        Assert.Equal(new[] { "+W", "move", "+L", "+LSHIFT", "-L", "-LSHIFT", "-W" }, fixture.Events);
        Assert.Equal(new[] { 0, 4 }, fixture.ButtonFlags);
        Assert.Single(fixture.Rows);
        Assert.Equal(1, fixture.Waits);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task UserHeldKeyAtADragMarkerAbortsWithoutReleasingIt()
    {
        var fixture = new Fixture();
        var drag = Drag();
        drag.KeyChanges = [new(6, "W+D")];
        fixture.After = e => { if (e == "+L") fixture.Physical.Add('D'); };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Run([drag]));
        Assert.Equal(new[] { "+W", "move", "+L", "-L", "-W" }, fixture.Events);
        Assert.Contains((ushort)'D', fixture.Physical);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task PartialPointerDownAndRejectedReleaseHaveExplicitIndependentFailures()
    {
        var fixture = new Fixture { Before = e => { if (e == "+L") throw new InvalidOperationException("down rejected"); } };
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Run([Drag()]));
        Assert.Contains("down rejected", failure.Message);
        Assert.Equal(new[] { "+W", "move", "-W" }, fixture.Events);
        fixture.AssertIdle();
        var attempts = 0;
        fixture = new Fixture { Before = e => { if (e == "-L") { attempts++; throw new InvalidOperationException("up rejected"); } } };
        var release = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Run([new ClickAction { HeldKeys = "W" }]));
        Assert.Equal(2, attempts);
        Assert.Contains("up rejected", release.Message);
        Assert.Empty(fixture.Held);
        Assert.Equal(new[] { "+W", "move", "+L", "-W" }, fixture.Events);
    }

    [Fact]
    public async Task DroppingFocusBeforeWheelCannotDeliverIntoAnotherApplication()
    {
        var fixture = new Fixture();
        fixture.Verify = () => fixture.Active = false;
        await Assert.ThrowsAsync<GameInputInterruptedException>(() => fixture.Run([new ScrollAction { HeldKeys = "SHIFT" }]));
        Assert.Equal(new[] { "+LSHIFT", "move", "-LSHIFT" }, fixture.Events);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task StartingFromThePointerRebuildsItsFullChordWithoutLookingAtThePreviousRow()
    {
        var drag = Drag("W+CTRL", linked: true);
        var fixture = new Fixture();
        await fixture.Run([drag, Hold("W")]);
        Assert.Equal(new[] { "+LCTRL", "+W", "move", "+L", "-L", "-LCTRL", "-W" }, fixture.Events);
        Assert.Equal(new[] { 8, 8 }, fixture.ButtonFlags);
        fixture.AssertIdle();
    }

    [Fact]
    public void MarkedPointerDoesNotBridgeCallsDisabledRowsDelaysOrClearedStates()
    {
        var empty = new AutomationFunction { Name = "Empty" };
        foreach (var boundary in new AutomationAction[] { new WaitAction { Milliseconds = 0 }, new WaitAction { Enabled = false }, new CallFunctionAction { FunctionId = empty.Id } })
        {
            var plan = WorkflowFunctionExpander.Plan([Hold("W"), boundary, Drag("W", true)], [empty]);
            var steps = PlaybackSteps.Enabled(plan.Steps, default);
            Assert.Null(GameHoldSequence.Read(steps, 0, default));
            Assert.Single(GameHoldSequence.Read(steps, steps.Count - 1, default)!);
        }
        var delayed = Drag("W", true);
        delayed.DelayBefore = 15;
        Assert.Null(GameHoldSequence.Read([Hold("W"), delayed], 0, default));
        var cleared = Drag();
        cleared.KeyChanges = [new(5, null)];
        Assert.Single(GameHoldSequence.Read([cleared, Hold("W")], 0, default)!);
    }

    [Theory]
    [InlineData(813)]
    [InlineData(6420)]
    [InlineData(77819)]
    public void RandomRecordingPreservesEveryStateAndOffsetAcrossHundredsOfDrags(int seed)
    {
        var random = new Random(seed);
        int[] vocabulary = ['W', 'A', 'S', 'D', 0xA0, 0xA3, 0x26, 0x27];
        for (var gesture = 0; gesture < 200; gesture++)
        {
            var timeline = Record(gesture % 2 == 0 ? PlaybackModes.GameForeground : PlaybackModes.GameBackground);
            var active = vocabulary.Where(_ => random.Next(4) == 0).ToHashSet();
            foreach (var key in active) timeline.Key(key, true, 10);
            Mouse(timeline, NativeMethods.WmLButtonDown, 20);
            var expected = new List<(int Time, int[] Keys)> { (0, active.Order().ToArray()) };
            var now = 20;
            for (var i = 0; i < 30; i++)
            {
                now += random.Next(1, 55);
                var key = vocabulary[random.Next(vocabulary.Length)];
                var down = active.Add(key);
                if (!down) active.Remove(key);
                timeline.Key(key, down, now);
                if (down && random.Next(3) == 0) timeline.Key(key, true, now);
                expected.Add((now - 20, active.Order().ToArray()));
            }
            Mouse(timeline, NativeMethods.WmLButtonUp, now + 5, 200, 120);
            var rows = Finish(timeline, now + 10);
            var drag = Assert.Single(rows.OfType<DragAction>());
            var actual = new[] { new DragKeyChange(0, drag.HeldKeys) }.Concat(drag.KeyChanges ?? []).ToArray();
            Assert.Equal(expected.Count, actual.Length);
            for (var i = 0; i < actual.Length; i++)
            {
                Assert.Equal(expected[i].Time, actual[i].AtMilliseconds);
                Assert.Equal(expected[i].Keys, PointerKeyRules.Resolve(actual[i].Keys).Select(k => (int)k).Order());
            }
        }
    }

    [Theory]
    [InlineData("move")]
    [InlineData("+L")]
    [InlineData("-L")]
    [InlineData("+2")]
    public async Task StopInsideAnyDoubleClickEdgeCannotReissueAnEarlierEvent(string edge)
    {
        using var cancel = new CancellationTokenSource();
        var fixture = new Fixture();
        fixture.After = current => { if (edge == current) cancel.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Run([new DoubleClickAction { HeldKeys = "W" }, Hold("W")], cancel.Token));
        Assert.Single(fixture.Rows);
        Assert.Equal(1, fixture.Events.Count(e => e == "+W"));
        Assert.Equal(1, fixture.Events.Count(e => e == "-W"));
        Assert.Equal(edge == "move" ? 0 : 1, fixture.Events.Count(e => e == "+L"));
        Assert.Equal(edge == "+2" ? 1 : 0, fixture.Events.Count(e => e == "+2"));
        fixture.AssertIdle();
    }

    [Fact]
    public async Task ARejectedPointIsDetectedBeforeSendingTheFirstKeyOfAStandaloneGesture()
    {
        var fixture = new Fixture { Bind = _ => throw new InvalidOperationException("Covered") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Run([new ClickAction { HeldKeys = "SHIFT" }]));
        Assert.Empty(fixture.Events);
        fixture.AssertIdle();
    }

    [Fact]
    public async Task TargetDisappearingWhileSettlingCannotReceiveTheMouseDown()
    {
        var fixture = new Fixture { Settle = 200 };
        var repeated = false;
        fixture.After = current =>
        {
            if (current != "move" || repeated) return;
            repeated = true;
            fixture.Active = false;
        };
        await Assert.ThrowsAsync<GameInputInterruptedException>(() => fixture.Run([new ClickAction { HeldKeys = "SHIFT" }]));
        Assert.Equal(new[] { "+LSHIFT", "move", "-LSHIFT" }, fixture.Events);
        fixture.AssertIdle();
    }

    [Fact]
    public void RepeatedMovementKeysBetweenClickEdgesDoNotSplitAModifiedDoubleClick()
    {
        var timeline = Record();
        timeline.Key('W', true, 0);
        Mouse(timeline, NativeMethods.WmLButtonDown, 30);
        Mouse(timeline, NativeMethods.WmLButtonUp, 70);
        timeline.Key('W', true, 88);
        Mouse(timeline, NativeMethods.WmLButtonDown, 120);
        Mouse(timeline, NativeMethods.WmLButtonUp, 140);
        timeline.Key('W', false, 205);
        var rows = Finish(timeline, 210);
        Assert.Equal(3, rows.Count);
        Assert.Equal("W", Assert.IsType<DoubleClickAction>(rows[1]).HeldKeys);
    }

    [Fact]
    public void TooManyEmbeddedChangesCannotCommitAnUnusableGestureOrItsWait()
    {
        var timeline = new RecorderTimeline(PlaybackModes.GameForeground, false, null, new AppSettings(),
            new RecorderMetrics(400, 3, 3, 4, 4), maxActions: 5);
        timeline.Focus(true, 0);
        timeline.Key('S', true, 0);
        timeline.Key('S', false, 10);
        Mouse(timeline, NativeMethods.WmLButtonDown, 50);
        timeline.Key('W', true, 60);
        timeline.Key('W', false, 65);
        Mouse(timeline, NativeMethods.WmLButtonUp, 120, 120, 55);
        Assert.True(timeline.Full);
        var rows = Finish(timeline, 130);
        Assert.Equal("S", Assert.IsType<KeyPressAction>(Assert.Single(rows)).KeyName);
    }
}
