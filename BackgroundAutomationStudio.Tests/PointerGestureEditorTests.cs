using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class PointerGestureEditorTests
{
    [Fact]
    public void AllPointerKindsAcceptOptionalKeysWithoutTouchingOtherFields()
    {
        foreach (var action in new GamePointerAction[] { new ClickAction(), new RightClickAction(),
                     new DoubleClickAction(), new MovePointerAction(), new ScrollAction(), new DragAction() })
        {
            var id = action.Id;
            var draft = new PointerGestureDraft(action) { Keys = " shift + w ", ContinueKeys = true };
            Assert.True(draft.CanContinue);
            Assert.Equal(action is DragAction, draft.SupportsChanges);
            Assert.True(draft.Apply(action, out var message, out _), message);
            Assert.Equal("SHIFT+W", action.HeldKeys);
            Assert.True(action.ContinueKeys);
            Assert.Equal(id, action.Id);
            Assert.Contains("SHIFT+W", ActionPresentation.Describe(action, true));
            draft.Keys = " ";
            Assert.False(draft.CanContinue);
            Assert.False(draft.ContinueKeys);
            Assert.True(draft.Apply(action, out message, out _), message);
            Assert.Null(action.HeldKeys);
            Assert.False(action.HasKeyGesture);
        }
    }

    [Fact]
    public void EditingTimesAndKeysCommitsOneCompleteSnapshot()
    {
        var original = new DragAction
        {
            HeldKeys = "W", ContinueKeys = true, Milliseconds = 900,
            KeyChanges = [new(200, "W+D"), new(430, null)]
        };
        var draft = new PointerGestureDraft(original);
        Assert.Equal("NONE", draft.Changes[1].Keys);
        draft.Changes[0].Time = "240";
        draft.Changes[0].Keys = " w + a ";
        var added = draft.Add(original.Milliseconds);
        Assert.Equal("665", added.Time);
        added.Keys = "d";
        Assert.Equal("W+D", original.KeyChanges![0].Keys);
        Assert.True(draft.Apply(original, out var message, out _), message);
        Assert.Equal(new DragKeyChange[] { new(240, "W+A"), new(430, null), new(665, "D") }, original.KeyChanges);
        draft.Changes.RemoveAt(1);
        Assert.Equal(3, original.KeyChanges!.Count);
        Assert.Contains("3 key changes", ActionPresentation.Describe(original, false));
        Assert.Contains("3 mốc đổi phím", ActionPresentation.Describe(original, true));
        Assert.Contains("# DRAG_KEYS 430 NONE", new ScriptParser().Serialize([original]));
    }

    [Theory]
    [InlineData("0", "D")]
    [InlineData("-5", "D")]
    [InlineData("10", "D")]
    [InlineData("9", "D")]
    [InlineData("019.0", "D")]
    [InlineData("200", "D")]
    [InlineData("201", "D")]
    [InlineData("2147483648", "D")]
    [InlineData("", "D")]
    [InlineData("80", "")]
    [InlineData("80", "W W")]
    [InlineData("80", "W+")]
    [InlineData("80", "SHIFT+LSHIFT")]
    [InlineData("80", "D+W")]
    public void InvalidChangesLeaveEvenEarlierEditsUncommitted(string time, string chord)
    {
        var original = new DragAction { HeldKeys = "A", Milliseconds = 200, KeyChanges = [new(40, "B")] };
        var draft = new PointerGestureDraft(original) { Keys = "W" };
        draft.Changes.Clear();
        draft.Changes.Add(new("10", "W+D"));
        draft.Changes.Add(new(time, chord));
        Assert.False(draft.Apply(original, out var error, out var row));
        Assert.Equal(1, row);
        Assert.NotEmpty(error);
        Assert.Equal("A", original.HeldKeys);
        Assert.Equal(new DragKeyChange(40, "B"), Assert.Single(original.KeyChanges!));
    }

    [Fact]
    public void NoTimeBetweenAdjacentTicksIsNeverInvented()
    {
        var drag = new DragAction { Milliseconds = 150, KeyChanges = [new(149, "W")] };
        var draft = new PointerGestureDraft(drag);
        var row = draft.Add(150);
        Assert.Empty(row.Time);
        Assert.False(draft.Apply(drag, out _, out _));
        draft.Changes.Remove(row);
        Assert.True(draft.Apply(drag, out _, out _));
    }

    [Fact]
    public void AChangeCannotBeAppliedToTheWrongActionType()
    {
        var drag = new DragAction { Milliseconds = 150, KeyChanges = [new(149, "W")] };
        var draft = new PointerGestureDraft(drag);
        Assert.False(draft.Apply(new ClickAction(), out _, out _));
        Assert.Throws<InvalidOperationException>(() => new PointerGestureDraft(new ClickAction()).Add(400));
    }

    [Fact]
    public Task IncompatibleModeIsReportedBeforeSteamCanBeOpened() => EditorTest.Run((vm, dialogs, runner) =>
    {
        vm.SetTarget(new WindowTarget { SteamAppId = 42, LaunchOnRun = true });
        vm.ScriptText = "WAIT 25\n# WITH_KEYS SHIFT\nCLICK 80 80";
        Assert.Empty(vm.ScriptErrors);
        vm.CheckCommand.Execute(null);
        Assert.True(vm.LastRunFailed);
        Assert.Contains("2", vm.RunSummary);
        var failure = vm.RunSummary;
        vm.RunCommand.Execute(null);
        Assert.True(vm.LastRunFailed);
        Assert.Equal(failure, vm.RunSummary);
        Assert.Empty(runner.Runs);
        Assert.Empty(dialogs.Errors);
        vm.ActiveMode = PlaybackModes.GameForeground;
        vm.CheckCommand.Execute(null);
        Assert.False(vm.LastRunFailed);
        Assert.Empty(runner.Runs);
        return Task.CompletedTask;
    });
}
