using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class ReleaseInputLongPressTests
{
    private static RecorderTimeline Begin(string mode, bool capturePath)
    {
        var timeline = new RecorderTimeline(mode, false, null, new AppSettings { RecordDragPath = capturePath },
            new RecorderMetrics(400, 3, 3, 4, 4));
        timeline.Focus(true, 0);
        return timeline;
    }

    private static void Mouse(RecorderTimeline record, int edge, int at, int x = 70, int y = 90) =>
        record.Mouse(edge, new POINT(x, y), 320, 200, 0, at);

    [Theory]
    [InlineData(PlaybackModes.GameBackground, true)]
    [InlineData(PlaybackModes.GameBackground, false)]
    [InlineData(PlaybackModes.GameForeground, true)]
    [InlineData(PlaybackModes.GameForeground, false)]
    public void StationaryGamePressKeepsItsDurationAndFollowingDelay(string mode, bool timedPath)
    {
        var record = Begin(mode, timedPath);
        Mouse(record, NativeMethods.WmLButtonDown, 30);
        Mouse(record, NativeMethods.WmMouseMove, 300);
        Mouse(record, NativeMethods.WmLButtonUp, 1030);
        Mouse(record, NativeMethods.WmRButtonDown, 1170, 80, 110);
        record.Finish(1200);
        var steps = record.TakeSteps();
        var row = Assert.IsType<DragAction>(steps[0]);
        Assert.Equal((70, 90, 70, 90, 1000), (row.StartX, row.StartY, row.EndX, row.EndY, row.Milliseconds));
        Assert.Equal(140, Assert.IsType<WaitAction>(steps[1]).Milliseconds);
        Assert.IsType<RightClickAction>(steps[2]);
        var parser = new ScriptParser();
        var parsed = parser.Parse(parser.Serialize(steps));
        Assert.True(parsed.IsValid);
        Assert.Equal(1000, Assert.IsType<DragAction>(parsed.Actions[0]).Milliseconds);
        WorkflowPreflight.Validate(parsed.Actions, null, (320, 200), default, mode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContinuingMovementSurvivesASecondClickHeldInPlace(bool path)
    {
        var record = Begin(PlaybackModes.GameBackground, path);
        record.Key('W', true, 0);
        Mouse(record, NativeMethods.WmLButtonDown, 100);
        Mouse(record, NativeMethods.WmLButtonUp, 150);
        Mouse(record, NativeMethods.WmLButtonDown, 240);
        Mouse(record, NativeMethods.WmLButtonUp, 1340);
        record.Key('W', false, 1510);
        record.Finish(1600);
        var steps = record.TakeSteps();
        Assert.Collection(steps,
            row => Assert.True(row is KeyHoldAction { KeyName: "W", Milliseconds: 100 }),
            row => Assert.True(row is ClickAction { HeldKeys: "W", ContinueKeys: true }),
            row => Assert.True(row is KeyHoldAction { ContinueKeys: true, KeyName: "W", Milliseconds: 90 }),
            row => Assert.True(row is DragAction { HeldKeys: "W", StartX: 70, EndX: 70, Milliseconds: 1100, ContinueKeys: true }),
            row => Assert.True(row is KeyHoldAction { KeyName: "W", Milliseconds: 170, ContinueKeys: true }));
        var linked = GameHoldSequence.Read(PlaybackSteps.Enabled(steps, default), 0, default);
        Assert.Equal(5, linked?.Count);
    }

    [Theory]
    [InlineData(249, false)]
    [InlineData(250, true)]
    [InlineData(600, true)]
    public void OnlyDeliberateHoldsUseTheStationaryPath(int duration, bool held)
    {
        var record = Begin(PlaybackModes.GameForeground, true);
        Mouse(record, NativeMethods.WmLButtonDown, 0);
        Mouse(record, NativeMethods.WmMouseMove, 20, 72, 88);
        Mouse(record, NativeMethods.WmLButtonUp, duration, 71, 89);
        record.Finish(2000);
        var action = Assert.Single(record.TakeSteps());
        if (!held) { Assert.IsType<ClickAction>(action); return; }
        var row = Assert.IsType<DragAction>(action);
        Assert.True(row.IsStationary);
        Assert.Equal((70, 90, 70, 90), (row.StartX, row.StartY, row.EndX, row.EndY));
        Assert.Equal(duration, row.Milliseconds);
        Assert.Null(row.Waypoints);
        Assert.Equal(30, BackgroundAutomationRunner.RepeatGap(row, new ClickAction(), 60, TimeSpan.Zero));
        Assert.Equal(30, BackgroundAutomationRunner.RepeatGap(new DoubleClickAction(), row, 60, TimeSpan.Zero));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(new RightClickAction(), row, 60, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FocusLossOrAnOccludedReleaseCannotCommitAPartialLongPress(bool blur)
    {
        var record = Begin(PlaybackModes.GameForeground, false);
        Mouse(record, NativeMethods.WmLButtonDown, 0);
        if (blur) record.Focus(false, 400);
        record.Mouse(NativeMethods.WmLButtonUp, null, 320, 200, 0, 1200);
        record.Finish(1400);
        Assert.Empty(record.TakeSteps());
    }

    [Fact]
    public void ARealLoopStillReplaysItsCornersAfterALongPress()
    {
        var record = Begin(PlaybackModes.GameForeground, true);
        Mouse(record, NativeMethods.WmLButtonDown, 10);
        Mouse(record, NativeMethods.WmMouseMove, 100, 200, 100);
        Mouse(record, NativeMethods.WmLButtonUp, 810);
        record.Finish(900);
        var drag = Assert.IsType<DragAction>(Assert.Single(record.TakeSteps()));
        Assert.False(drag.IsStationary);
        Assert.Equal((200, 100), DragPath.PositionAt(drag, 90));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneInitialMovementAndOneButtonPairEvenWhenKeysChange(bool withKeys)
    {
        var drag = new DragAction
        {
            StartX = 12, EndX = 12, StartY = 34, EndY = 34, Milliseconds = 45,
            KeyChanges = withKeys ? [new(10, "D"), new(38, null)] : null
        };
        var events = new List<string>();
        var parts = GameHoldSequence.Read([drag], 0, default);
        Assert.NotNull(parts);
        await GameHoldSequence.PlayAsync(parts, new InputPause(), () => true, _ => Task.CompletedTask,
            _ => Assert.Fail("Single press should not advance another row."),
            (_, key) => (() => events.Add("+" + (char)key), () => events.Add("-" + (char)key)), default,
            bindPointer: (action, _) => new GamePointerGesture(action,
                (x, y, down) => events.Add($"move {x} {y} {down}"),
                (_, _) => events.Add("verify"), (_, _) => events.Add("down"),
                _ => events.Add("up"), _ => Assert.Fail("Unexpected wheel."), 45, 500));
        var expected = new List<string> { "move 12 34 False", "verify", "down" };
        if (withKeys) expected.AddRange(["+D", "-D"]);
        expected.Add("up");
        Assert.Equal(expected, events);
    }

    [Fact]
    public Task EditorPreservesNoteKeysAndTimingThroughEditCopySaveAndReopen() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            var record = Begin(PlaybackModes.GameBackground, false);
            Mouse(record, NativeMethods.WmLButtonDown, 0);
            record.Key('W', true, 100);
            record.Key('W', false, 700);
            Mouse(record, NativeMethods.WmLButtonUp, 1000);
            record.Finish(1100);
            var press = Assert.IsType<DragAction>(Assert.Single(record.TakeSteps()));
            press.Note = "Giữ 1 giây";
            var parser = new ScriptParser();
            vm.ScriptText = parser.Serialize([press]);
            Assert.Empty(vm.ScriptErrors);
            var original = Assert.IsType<DragAction>(Assert.Single(vm.Actions));
            Assert.Equal(new DragKeyChange[] { new(100, "W"), new(700, null) }, original.KeyChanges);
            vm.SelectedAction = original;
            vm.EditCommand.Execute(null);
            var changed = Assert.IsType<DragAction>(Assert.Single(vm.Actions));
            Assert.NotSame(original, changed);
            Assert.Equal(original.Id, changed.Id);
            var path = new DragPathDraft(changed);
            var draft = new PointerGestureDraft(changed);
            draft.Changes[0].Time = "125";
            draft.Changes[0].Keys = "shift + d";
            path.Apply(changed);
            Assert.True(draft.Apply(changed, out var message, out _), message);
            vm.CopyCommand.Execute(null);
            vm.PasteCommand.Execute(null);
            Assert.Equal(2, vm.Actions.Count);
            Assert.NotEqual(vm.Actions[0].Id, vm.Actions[1].Id);
            Assert.True(await vm.SaveAsync(true));
            await vm.OpenAsync(dialogs.Path);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            Assert.Equal(2, vm.Actions.Count);
            var roundTrip = parser.Parse(vm.ScriptText);
            Assert.True(roundTrip.IsValid);
            Assert.Equal(2, roundTrip.Actions.Count);
            foreach (var item in vm.Actions.Concat(roundTrip.Actions))
            {
                var result = Assert.IsType<DragAction>(item);
                Assert.True(result.IsStationary);
                Assert.Equal("Giữ 1 giây", result.Note);
                Assert.Equal(1000, result.Milliseconds);
                Assert.Equal((70, 90, 70, 90), (result.StartX, result.StartY, result.EndX, result.EndY));
                Assert.Equal(new DragKeyChange[] { new(125, "SHIFT+D"), new(700, null) }, result.KeyChanges);
            }
        });

    [Theory]
    [InlineData(PlaybackModes.Automatic, 1000)]
    [InlineData(PlaybackModes.GameBackground, 30)]
    [InlineData(PlaybackModes.GameForeground, 85)]
    public void NormalClicksKeepTheExistingAction(string mode, int duration)
    {
        var record = Begin(mode, true);
        Mouse(record, NativeMethods.WmLButtonDown, 10);
        Mouse(record, NativeMethods.WmLButtonUp, 10 + duration);
        record.Finish(2000);
        Assert.IsType<ClickAction>(Assert.Single(record.TakeSteps()));
    }
}
