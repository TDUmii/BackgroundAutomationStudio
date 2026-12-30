using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class DragPathDraftTests
{
    private static DragAction Curve() => new()
    {
        StartX = 0, StartY = 0, EndX = 400, EndY = 200, Milliseconds = 800,
        HeldKeys = "W", KeyChanges = [new(370, "W+D")],
        Waypoints = [new(100, 100, 25), new(600, 300, 125)]
    };

    [Fact]
    public void AddReplaceRemoveAndRestoreNeverMutateTheSource()
    {
        var source = Curve();
        var path = new DragPathDraft(source);
        Assert.False(path.CanRestore);
        path.Set(200, 100, 100, 800);
        path.Set(200, 110, 130, 800);
        Assert.True(path.Remove(100));
        Assert.False(path.Remove(100));
        Assert.True(path.CanRestore);
        var edited = (DragAction)source.Clone();
        path.Apply(edited);
        Assert.Equal([200, 600], edited.Waypoints!.Select(p => p.AtMilliseconds));
        Assert.Equal((110, 130), DragPath.PositionAt(edited, 200));
        Assert.Equal([100, 600], source.Waypoints!.Select(p => p.AtMilliseconds));
        path.Clear();
        path.Apply(edited);
        Assert.Null(edited.Waypoints);
        Assert.Equal(source.KeyChanges, edited.KeyChanges);
        Assert.Equal("W", edited.HeldKeys);
        path.Restore();
        Assert.False(path.CanRestore);
        path.Apply(edited);
        Assert.Equal(source.Waypoints, edited.Waypoints);
        Assert.NotSame(source.Waypoints, edited.Waypoints);
    }

    [Theory]
    [InlineData(0, 0, 100)]
    [InlineData(99, 0, 100)]
    [InlineData(100, 0, 600)]
    [InlineData(460, 100, 600)]
    [InlineData(600, 100, 800)]
    [InlineData(799, 600, 800)]
    [InlineData(800, 600, 800)]
    public void ScrubberUsesOrderedTimeAndIncludesEndpoints(int position, int previous, int next)
    {
        var path = new DragPathDraft(Curve());
        Assert.Equal(previous, path.Neighbor(position, 800, false));
        Assert.Equal(next, path.Neighbor(position, 800, true));
        path.Clear();
        Assert.Equal(0, path.Neighbor(position, 800, false));
        Assert.Equal(800, path.Neighbor(position, 800, true));
    }

    [Theory]
    [InlineData(-1, 2, 1)]
    [InlineData(0, 2, 1)]
    [InlineData(800, 2, 1)]
    [InlineData(801, 2, 1)]
    [InlineData(300, -1, 1)]
    [InlineData(300, 2, -1)]
    public void RejectsAnInvalidPointWithoutCommittingAnything(int time, int x, int y)
    {
        var path = new DragPathDraft(Curve());
        Assert.Throws<InvalidOperationException>(() => path.Set(time, x, y, 800));
        Assert.False(path.CanRestore);
        Assert.Equal(2, path.Count);
    }

    [Fact]
    public void ShorterDurationCannotSilentlyDeleteOrMoveAPoint()
    {
        var path = new DragPathDraft(Curve());
        var target = new DragAction { Milliseconds = 600 };
        var failure = Assert.Throws<InvalidOperationException>(() => path.Apply(target));
        Assert.Contains("600", failure.Message);
        Assert.Null(target.Waypoints);
        Assert.True(path.Remove(600));
        path.Apply(target);
        Assert.Single(target.Waypoints!);
    }

    [Fact]
    public void ReplacingAPointAtTheLimitIsAllowed()
    {
        var path = new DragPathDraft(new DragAction());
        for (var i = 1; i <= DragPath.MaximumWaypoints; i++)
            path.Set(i, i, i, int.MaxValue);
        path.Set(3, int.MaxValue, 0, int.MaxValue);
        Assert.Throws<InvalidOperationException>(() => path.Set(int.MaxValue - 1, 0, 0, int.MaxValue));
        var result = new DragAction { Milliseconds = int.MaxValue };
        path.Apply(result);
        Assert.Equal((int.MaxValue, 0), DragPath.PositionAt(result, 3));
        Assert.Equal(DragPath.MaximumWaypoints, path.Count);
    }

    [Fact]
    public void AppendReservesAllExistingTracksReplaceKeepsFunctionsOnly()
    {
        var project = new AutomationProject
        {
            Actions = [Curve(), new WaitAction()],
            Functions = [new AutomationFunction { Actions = [Curve()] }]
        };
        Assert.Equal(ProjectIntegrity.MaximumActions - 13, ProjectIntegrity.RemainingStepCapacity(project));
        Assert.Equal(ProjectIntegrity.MaximumActions - 6, ProjectIntegrity.RemainingStepCapacity(project, append: false));
    }

    [Fact]
    public void PathCountIsVisibleEvenWithoutAKeyTrack()
    {
        var action = Curve();
        Assert.Contains("2 intermediate points", ActionPresentation.Describe(action, false));
        Assert.Contains("1 key change", ActionPresentation.Describe(action, false));
        action.KeyChanges = null;
        action.HeldKeys = null;
        Assert.Contains("2 điểm giữa", ActionPresentation.Describe(action, true));
        action.Waypoints = null;
        Assert.DoesNotContain("điểm giữa", ActionPresentation.Describe(action, true));
    }
}
