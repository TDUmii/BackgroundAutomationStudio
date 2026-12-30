using System.Diagnostics;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class GameHoldContinuityTests
{
    private static KeyHoldAction Hold(string name, bool link = true, int milliseconds = 2) =>
        new() { KeyName = name, ContinueKeys = link, Milliseconds = milliseconds };
    private static PlaybackSteps Enabled(params AutomationAction[] rows) => PlaybackSteps.Enabled(rows, default);
    private static IReadOnlyList<GameHoldSequence.Segment> Parse(params AutomationAction[] rows) =>
        GameHoldSequence.Read(Enabled(rows), 0, default) ?? throw new InvalidOperationException("Expected a linked sequence.");
    private static Task Ready(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private sealed class Keyboard
    {
        public List<string> Events { get; } = [];
        public HashSet<ushort> Owned { get; } = [];
        public HashSet<ushort> Physical { get; } = [];
        public Action<string>? After { get; set; }
        public Func<string, bool>? Reject { get; set; }
        public bool Down(ushort key) => Owned.Contains(key) || Physical.Contains(key);
        public (Action Down, Action Up) Bind(HeldGameInput _, ushort key)
        {
            void Edge(bool down)
            {
                var edge = (down ? "+" : "-") + KeyNames.FromVirtualKey(key);
                if (Reject?.Invoke(edge) == true) throw new InvalidOperationException("Rejected " + edge);
                Assert.DoesNotContain(key, Physical);
                Assert.True(down ? Owned.Add(key) : Owned.Remove(key), "Unexpected edge " + edge);
                Events.Add(edge);
                After?.Invoke(edge);
            }
            return (() => Edge(true), () => Edge(false));
        }
    }

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public async Task RecordingThroughScriptAndPlanProducesOnlyFourPhysicalEdges(string mode)
    {
        var recorded = new List<AutomationAction>();
        var timeline = new RecorderTimeline(mode, false, null, new AppSettings(), new RecorderMetrics(400, 2, 2, 4, 4), recorded.Add);
        timeline.Focus(true, 0);
        timeline.Key('W', true, 10);
        timeline.Key('D', true, 24);
        timeline.Key('W', true, 26);
        timeline.Key('D', false, 35);
        timeline.Key('W', false, 48);
        timeline.Finish(100);
        var steps = timeline.TakeSteps();
        Assert.Equal(recorded, steps);
        Assert.Equal(new[] { false, true, true }, steps.Cast<KeyHoldAction>().Select(a => a.ContinueKeys));
        var parser = new ScriptParser();
        var script = parser.Serialize(steps);
        Assert.Equal("HOLD W 14\n# CONTINUE_KEYS\nHOLD W+D 11\n# CONTINUE_KEYS\nHOLD W 13", script.Replace("\r\n", "\n"));
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid);
        var plan = WorkflowFunctionExpander.Plan(parsed.Actions, []);
        var sequence = GameHoldSequence.Read(PlaybackSteps.Enabled(plan.Steps, default), 0, default)!;
        var keyboard = new Keyboard();
        var current = new List<AutomationAction> { sequence[0].Row };
        await GameHoldSequence.PlayAsync(sequence, new InputPause(), () => true, Ready, current.Add, keyboard.Bind, default,
            mode == PlaybackModes.GameForeground ? keyboard.Down : null);
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
        Assert.Empty(keyboard.Owned);
        Assert.Equal(plan.Steps, current);
        for (var i = 0; i < current.Count; i++) Assert.Same(parsed.Actions[i], current[i]);
    }

    [Fact]
    public void ContinuityRoundTripsDisabledDelayedNotesAndBilingualDiagnostics()
    {
        var parser = new ScriptParser();
        var step = Hold("W+D");
        step.Enabled = false;
        step.Note = "Đổi hướng";
        step.DelayBefore = 99;
        var serialized = parser.Serialize([step]);
        var parsed = parser.Parse(serialized);
        Assert.True(parsed.IsValid);
        Assert.True(Assert.IsType<KeyHoldAction>(Assert.Single(parsed.Actions)).ContinueKeys);
        Assert.Equal(serialized, parser.Serialize(parsed.Actions));
        foreach (var lang in new[] { "vi", "en" })
        {
            var missing = Assert.Single(parser.Parse("   # CONTINUE_KEYS", lang).Errors);
            var wrong = Assert.Single(parser.Parse("   # CONTINUE_KEYS\nKEY W", lang).Errors);
            Assert.Equal((1, 4), (missing.Line, missing.Column));
            Assert.Equal(missing, wrong);
            Assert.Contains("HOLD", missing.Message);
            var duplicate = Assert.Single(parser.Parse("# CONTINUE_KEYS\n   # continue_keys\nHOLD W 1", lang).Errors);
            Assert.Equal((2, 4), (duplicate.Line, duplicate.Column));
            var value = Assert.Single(parser.Parse("  # CONTINUE_KEYS  secret", lang).Errors);
            Assert.Equal((1, 20), (value.Line, value.Column));
            Assert.DoesNotContain("secret", value.Message);
        }
        Assert.False(Assert.IsType<KeyHoldAction>(Assert.Single(parser.Parse("# CONTINUE_KEYS_EXTRA\nHOLD W 1").Actions)).ContinueKeys);
    }

    [Fact]
    public void NewOptionalBooleanPreservesOldJsonCloneAndHistory()
    {
        var old = JsonSerializer.Deserialize<AutomationAction>("""{"$type":"keyHold","keyName":"W","milliseconds":128}""", ProjectService.JsonOptions);
        var hold = Assert.IsType<KeyHoldAction>(old);
        Assert.False(hold.ContinueKeys);
        Assert.DoesNotContain("continueKeys", JsonSerializer.Serialize<AutomationAction>(hold, ProjectService.JsonOptions));
        var history = new WorkflowHistory();
        history.Reset([hold]);
        hold.ContinueKeys = true;
        Assert.True(history.Capture([hold]));
        Assert.False(history.Capture([hold]));
        var json = JsonSerializer.Serialize<AutomationAction>(hold, ProjectService.JsonOptions);
        Assert.Contains("\"continueKeys\": true", json);
        Assert.True(Assert.IsType<KeyHoldAction>(JsonSerializer.Deserialize<AutomationAction>(json, ProjectService.JsonOptions)).ContinueKeys);
        Assert.True(Assert.IsType<KeyHoldAction>(hold.Clone()).ContinueKeys);
        Assert.True(history.TryUndo(out var prior));
        Assert.False(Assert.IsType<KeyHoldAction>(Assert.Single(prior)).ContinueKeys);
        Assert.True(history.TryRedo(out var redo));
        Assert.True(Assert.IsType<KeyHoldAction>(Assert.Single(redo)).ContinueKeys);
        Assert.Equal(hold.Id, redo[0].Id);
    }

    [Fact]
    public void PlanAndExpandKeepSeparateScopesEvenAroundEmptyAndNestedCalls()
    {
        var inner = new AutomationFunction { Name = "Empty" };
        var nested = new CallFunctionAction { FunctionName = inner.Name };
        var outer = new AutomationFunction { Name = "Outer", Actions = [Hold("W+D"), Hold("W"), nested, Hold("W+S"), Hold("W")] };
        var call = new CallFunctionAction { FunctionName = outer.Name };
        AutomationAction[] rows = [Hold("W"), call, Hold("W+D"), Hold("W"), nested, Hold("W+D")];
        var plan = WorkflowFunctionExpander.Plan(rows, [inner, outer]);
        Assert.Equal(8, plan.Steps.Count);
        Assert.All(plan.SourceRows.Skip(1).Take(4), row => Assert.Same(call, row));
        foreach (var flat in new[] { plan.Steps, WorkflowFunctionExpander.Expand(rows, [inner, outer]) })
        {
            var steps = PlaybackSteps.Enabled(flat, default);
            var counts = Enumerable.Range(0, steps.Count).Select(index => GameHoldSequence.Read(steps, index, default)?.Count ?? 1);
            Assert.Equal(new[] { 1, 2, 1, 2, 1, 2, 1, 1 }, counts);
            Assert.Same(outer.Actions[0], steps[1]);
            Assert.Same(rows[^1], steps[^1]);
        }
        Assert.All(outer.Actions.OfType<KeyHoldAction>(), row => Assert.True(row.ContinueKeys));
    }

    [Fact]
    public void NoLinkAcrossManualHoldDisabledStepDelayWaitUnchangedOrDisjointSet()
    {
        var gap = Hold("W+D");
        gap.DelayBefore = 1;
        foreach (var rows in new AutomationAction[][]
        {
            [Hold("W"), Hold("W+D", false)],
            [Hold("W"), new WaitAction { Enabled = false }, Hold("W+D")],
            [Hold("W"), new CallFunctionAction { Enabled = false }, Hold("W+D")],
            [Hold("W"), gap],
            [Hold("W"), new WaitAction { Milliseconds = 0 }, Hold("W+D")],
            [Hold("W"), Hold("D")],
            [Hold("W+D"), Hold("D+W")],
            [Hold("SHIFT+W"), Hold("W+LSHIFT")],
            [Hold("W"), new ClickAction(), Hold("W+D")]
        })
        {
            Assert.Null(GameHoldSequence.Read(PlaybackSteps.Enabled(rows, default), 0, default));
            Assert.Null(GameHoldSequence.Read(PlaybackSteps.Enabled(WorkflowFunctionExpander.Plan(rows, []).Steps, default), 0, default));
            Assert.Null(GameHoldSequence.Read(PlaybackSteps.Enabled(WorkflowFunctionExpander.Expand(rows, []), default), 0, default));
        }
    }

    [Fact]
    public async Task StartingInTheMiddleOrRepeatingRebuildsTheWholeFirstChord()
    {
        var sequence = Parse(Hold("W+D"), Hold("D"), Hold("D+SPACE"));
        var keyboard = new Keyboard();
        var current = new List<AutomationAction>();
        for (var run = 0; run < 2; run++)
        {
            current.Add(sequence[0].Row);
            await GameHoldSequence.PlayAsync(sequence, new InputPause(), () => true, Ready, current.Add, keyboard.Bind, default, keyboard.Down);
            Assert.Empty(keyboard.Owned);
        }
        Assert.Equal(Enumerable.Repeat(new[] { "+W", "+D", "-W", "+SPACE", "-SPACE", "-D" }, 2).SelectMany(x => x), keyboard.Events);
        Assert.Equal(6, current.Count);
    }

    [Fact]
    public async Task ManualPauseInsideRowReleasesAndRebuildsOnlyThatRow()
    {
        var keyboard = new Keyboard();
        var pause = new InputPause();
        var order = new List<string> { "W" };
        var interrupted = false;
        keyboard.After = edge =>
        {
            if (edge == "+D" && !interrupted)
            {
                interrupted = true;
                pause.Pause();
            }
        };
        var sequence = Parse(Hold("W"), Hold("W+D"), Hold("W"));
        await GameHoldSequence.PlayAsync(sequence, pause, () => pause.IsSet, token =>
        {
            if (!pause.IsSet)
            {
                Assert.Empty(keyboard.Owned);
                pause.Resume();
            }
            return Ready(token);
        }, row => order.Add(Assert.IsType<KeyHoldAction>(row).KeyName), keyboard.Bind, default, keyboard.Down).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { "W", "W+D", "W" }, order);
        Assert.Equal(new[] { "+W", "+D", "-D", "-W", "+W", "+D", "-D", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task ManualPauseBetweenRowsReleasesAndResumesAtNextRowExactlyOnce()
    {
        var keyboard = new Keyboard();
        var pause = new InputPause();
        var order = new List<string>();
        var sequence = Parse(Hold("W"), Hold("W+D"), Hold("D"));
        await GameHoldSequence.PlayAsync(sequence, pause, () => pause.IsSet, Ready, row =>
        {
            order.Add(Assert.IsType<KeyHoldAction>(row).KeyName);
            if (order.Count != 1) return;
            pause.Pause();
            Assert.Empty(keyboard.Owned);
            pause.Resume();
        }, keyboard.Bind, default, keyboard.Down).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { "W+D", "D" }, order);
        Assert.Equal(new[] { "+W", "-W", "+W", "+D", "-W", "-D" }, keyboard.Events);
    }

    [Fact]
    public void ResumedDurationSubtractsOnlyTimeBeforeSynchronousRelease()
    {
        var pause = new InputPause();
        var keyboard = new Keyboard();
        using var held = new HeldGameInput(default, pause);
        GameHoldSequence.Transition(held, ['W', 'D'], keyboard.Bind, keyboard.Down, default);
        var started = Stopwatch.GetTimestamp() - 10 * Stopwatch.Frequency;
        pause.Pause();
        Assert.Empty(keyboard.Owned);
        var duration = TimeSpan.FromSeconds(30);
        var remaining = held.RemainingAfterPause(started, duration);
        Assert.InRange(remaining.TotalSeconds, 18, 20);
        pause.Resume();
        Assert.Equal(remaining, held.RemainingAfterPause(started, duration));
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task LostFocusAtTheBoundaryReleasesRemainingKeysWithoutAnotherDownOrWait()
    {
        var keyboard = new Keyboard();
        var ready = true;
        var waits = 0;
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() =>
            GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D")), new InputPause(), () => ready,
                token => { waits++; return Ready(token); }, _ => ready = false, keyboard.Bind, default));
        Assert.False(error.ManualPause);
        Assert.Equal(1, waits);
        Assert.Equal(new[] { "+W", "-W" }, keyboard.Events);
    }

    [Theory]
    [InlineData("+W")]
    [InlineData("+D")]
    [InlineData("-D")]
    [InlineData("-W")]
    public async Task StopAtEveryEdgeUnwindsOnlySuccessfulDowns(string stopEdge)
    {
        using var cancel = new CancellationTokenSource();
        var keyboard = new Keyboard();
        keyboard.After = edge => { if (edge == stopEdge) cancel.Cancel(); };
        var run = GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D"), Hold("W")), new InputPause(),
            () => true, Ready, _ => { }, keyboard.Bind, cancel.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Empty(keyboard.Owned);
        Assert.Equal(stopEdge == "+W" ? new[] { "+W", "-W" } : new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task HeldByUserAtTransitionAbortsWithoutReleasingTheirKey()
    {
        var keyboard = new Keyboard();
        var sequence = Parse(Hold("W"), Hold("W+D"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => GameHoldSequence.PlayAsync(sequence, new InputPause(),
            () => true, Ready, _ => keyboard.Physical.Add('D'), keyboard.Bind, default, keyboard.Down));
        Assert.Equal(new[] { "+W", "-W" }, keyboard.Events);
        Assert.Contains((ushort)'D', keyboard.Physical);
    }

    [Fact]
    public async Task KeyHeldBeforeStartingIsNeverClaimedOrReleasedEvenIfStopped()
    {
        using var cancel = new CancellationTokenSource();
        var keyboard = new Keyboard();
        keyboard.Physical.Add('W');
        var run = GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D")), new InputPause(),
            () => true, Ready, _ => { }, keyboard.Bind, cancel.Token, keyboard.Down);
        Assert.False(run.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(keyboard.Events);
        Assert.Contains((ushort)'W', keyboard.Physical);
    }

    [Fact]
    public async Task ReplacingARecipientBetweenSegmentsCannotSendToItsReplacement()
    {
        var keyboard = new Keyboard();
        var checks = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D")), new InputPause(),
                () => true, Ready, _ => { }, keyboard.Bind, default, verifyRecipient: () =>
                {
                    if (++checks == 2) throw new InvalidOperationException("Recipient changed");
                }));
        Assert.Equal(2, checks);
        Assert.Equal(new[] { "+W", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task PartialAdditionInterruptedByPauseIsNotAutomaticallyReissued()
    {
        var keyboard = new Keyboard();
        var pause = new InputPause();
        keyboard.After = edge =>
        {
            if (edge == "+D")
            {
                pause.Pause();
                pause.Resume();
            }
        };
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() => GameHoldSequence.PlayAsync(
            Parse(Hold("W"), Hold("W+D+SPACE")), pause, () => pause.IsSet, Ready, _ => { }, keyboard.Bind, default));
        Assert.True(error.ManualPause);
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task StopWhilePausedDuringTheSecondHoldNeverRestartsEitherSegment()
    {
        using var cancel = new CancellationTokenSource();
        var pause = new InputPause();
        var keyboard = new Keyboard();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        keyboard.After = edge => { if (edge == "+D") pause.Pause(); };
        var run = GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D", true, 60000), Hold("W")), pause,
            () => pause.IsSet, token =>
            {
                if (pause.IsSet) return Ready(token);
                paused.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            }, _ => { }, keyboard.Bind, cancel.Token);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(keyboard.Owned);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
    }

    [Fact]
    public async Task FocusLostInsideTimedSegmentReleasesPromptlyAndStopsBeforeNextRow()
    {
        var keyboard = new Keyboard();
        var off = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<string>();
        var secondDown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        keyboard.After = edge => { if (edge == "+D") secondDown.TrySetResult(); };
        var run = GameHoldSequence.PlayAsync(Parse(Hold("W"), Hold("W+D", true, 60000), Hold("W")), new InputPause(),
            () => !off.Task.IsCompleted, Ready, row => observed.Add(Assert.IsType<KeyHoldAction>(row).KeyName), keyboard.Bind, default);
        await secondDown.Task.WaitAsync(TimeSpan.FromSeconds(2));
        off.TrySetResult();
        var error = await Assert.ThrowsAsync<GameInputInterruptedException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(error.ManualPause);
        Assert.Equal(new[] { "+W", "+D", "-D", "-W" }, keyboard.Events);
        Assert.Equal(new[] { "W+D" }, observed);
    }

    [Fact]
    public void RecorderResetsAtFocusChangeButPreservesExplicitPointerState()
    {
        var timeline = new RecorderTimeline(PlaybackModes.GameForeground, false, null, new AppSettings(), new RecorderMetrics(400, 3, 3, 3, 3));
        timeline.Focus(true, 0);
        timeline.Key('W', true, 0);
        timeline.Key('D', true, 10);
        timeline.Focus(false, 25);
        timeline.Focus(true, 500);
        timeline.Key('W', true, 500);
        timeline.Key('A', true, 510);
        timeline.Mouse(NativeMethods.WmRButtonDown, new POINT(10, 10), 400, 300, 0, 525);
        timeline.Key('A', false, 540);
        timeline.Key('W', false, 560);
        timeline.Finish(600);
        var rows = timeline.TakeSteps();
        Assert.Equal(new[] { "W", "W+D", "W", "W+A", "W+A", "W" }, rows.OfType<KeyHoldAction>().Select(x => x.KeyName));
        Assert.Equal(new[] { false, true, false, true, true, true }, rows.OfType<KeyHoldAction>().Select(x => x.ContinueKeys));
        Assert.True(Assert.Single(rows.OfType<RightClickAction>()).ContinueKeys);
    }

    [Fact]
    public async Task SyntheticLeftModifierDoesNotMaskAPhysicalRightModifier()
    {
        var keyboard = new Keyboard();
        var sequence = Parse(Hold("SHIFT+W"), Hold("LSHIFT+W+D"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => GameHoldSequence.PlayAsync(sequence, new InputPause(),
            () => true, Ready, _ => keyboard.Physical.Add(0xA1), keyboard.Bind, default, keyboard.Down));
        Assert.Equal(new[] { "+LSHIFT", "+W", "-W", "-LSHIFT" }, keyboard.Events);
        Assert.Contains((ushort)0xA1, keyboard.Physical);
    }

    [Theory]
    [InlineData("+D")]
    [InlineData("-D")]
    public async Task FailedTransitionDoesNotReplayAndStillReleasesAllOtherKeys(string badEdge)
    {
        var keyboard = new Keyboard();
        var attempts = 0;
        keyboard.Reject = edge =>
        {
            if (edge != badEdge) return false;
            attempts++;
            return true;
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => GameHoldSequence.PlayAsync(
            Parse(Hold("W"), Hold("W+D"), Hold("W"), Hold("W+SPACE")), new InputPause(),
            () => true, Ready, _ => { }, keyboard.Bind, default));
        Assert.Contains("Rejected " + badEdge, error.Message);
        Assert.Equal(badEdge.StartsWith('+') ? 1 : 2, attempts);
        Assert.Equal(badEdge.StartsWith('+') ? new[] { "+W", "-W" } : new[] { "+W", "+D", "-W" }, keyboard.Events);
        Assert.DoesNotContain((ushort)'W', keyboard.Owned);
    }

    [Fact]
    public void RandomizedTransitionsNeverCycleACommonKeyAndAlwaysRestoreAnEmptySet()
    {
        var keyboard = new Keyboard();
        var random = new Random(81720);
        ushort[] all = ['W', 'A', 'S', 'D', 0xA0, 0xA2, 0x20, 0x26, 0x27];
        var expected = new List<string>();
        var active = new List<ushort>();
        using (var held = new HeldGameInput(default))
        {
            for (var i = 0; i < 10_000; i++)
            {
                var next = all.Where(_ => random.Next(4) == 0).OrderBy(_ => random.Next()).ToArray();
                foreach (var key in active.ToArray().Reverse())
                {
                    if (next.Contains(key)) continue;
                    expected.Add("-" + KeyNames.FromVirtualKey(key));
                    active.Remove(key);
                }
                foreach (var key in next)
                {
                    if (active.Contains(key)) continue;
                    expected.Add("+" + KeyNames.FromVirtualKey(key));
                    active.Add(key);
                }
                GameHoldSequence.Transition(held, next, keyboard.Bind, keyboard.Down, default);
                Assert.True(keyboard.Owned.SetEquals(next));
                Assert.Equal(expected.Count, keyboard.Events.Count);
            }
        }
        expected.AddRange(active.AsEnumerable().Reverse().Select(k => "-" + KeyNames.FromVirtualKey(k)));
        Assert.Equal(expected, keyboard.Events);
        Assert.Empty(keyboard.Owned);
    }
}
