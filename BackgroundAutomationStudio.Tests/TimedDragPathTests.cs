using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class TimedDragPathTests
{
    private static DragAction Curve() => new()
    {
        StartX = 0, StartY = 0, EndX = 100, EndY = 100, Milliseconds = 100,
        Waypoints = [new(10, 40, 0), new(30, 40, 60), new(70, 40, 60), new(90, 100, 60)]
    };

    private static RecorderTimeline Recorder(bool enabled = true, string mode = PlaybackModes.GameForeground,
        bool moves = false, WindowTarget? reference = null, int maximum = 200000)
    {
        var settings = new AppSettings { RecordDragPath = enabled };
        var timeline = new RecorderTimeline(mode, moves, reference, settings, new RecorderMetrics(400, 3, 3, 4, 4), maxActions: maximum);
        settings.RecordDragPath = !enabled;
        timeline.Focus(true, 0);
        return timeline;
    }

    private static void Edge(RecorderTimeline session, int message, long at, int x, int y, int width = 400, int height = 300) =>
        session.Mouse(message, new POINT(x, y), width, height, 0, at);

    private static IReadOnlyList<AutomationAction> Finish(RecorderTimeline timeline, long at = 1000)
    {
        timeline.Finish(at);
        var steps = timeline.TakeSteps();
        var parser = new ScriptParser();
        var script = parser.Serialize(steps);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid, string.Join(", ", parsed.Errors));
        Assert.Equal(script, parser.Serialize(parsed.Actions));
        return steps;
    }

    [Fact]
    public void OlderProjectsSettingsAndStraightDragsKeepTheirOldBehavior()
    {
        Assert.False(JsonSerializer.Deserialize<AppSettings>("{}")!.RecordDragPath);
        var row = Assert.IsType<DragAction>(Assert.Single(ProjectIntegrity.Read(Encoding.UTF8.GetBytes(
            """{"version":1,"actions":[{"$type":"drag","startX":5,"startY":7,"endX":15,"endY":17,"milliseconds":20}]}"""), default).Actions));
        Assert.False(row.HasWaypoints);
        Assert.False(row.HasGameGesture);
        Assert.Null(row.Waypoints);
        Assert.Equal((10, 12), DragPath.PositionAt(row, 10));
        Assert.DoesNotContain("waypoints", JsonSerializer.Serialize<AutomationAction>(row, ProjectService.JsonOptions));
        Assert.Equal("DRAG 5 7 15 17 20", new ScriptParser().Serialize([row]));
        WorkflowPreflight.Validate([row], null, null, default, PlaybackModes.Automatic);
        var fixture = Recorder(false, moves: true);
        Edge(fixture, NativeMethods.WmLButtonDown, 5, 5, 7);
        Edge(fixture, NativeMethods.WmMouseMove, 10, 90, 90);
        Edge(fixture, NativeMethods.WmLButtonUp, 25, 15, 17);
        Assert.Null(Assert.IsType<DragAction>(Assert.Single(Finish(fixture))).Waypoints);
    }

    [Theory]
    [InlineData(-9, 0, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(5, 20, 0)]
    [InlineData(10, 40, 0)]
    [InlineData(20, 40, 30)]
    [InlineData(40, 40, 60)]
    [InlineData(69, 40, 60)]
    [InlineData(70, 40, 60)]
    [InlineData(80, 70, 60)]
    [InlineData(95, 100, 80)]
    [InlineData(int.MaxValue, 100, 100)]
    public void PiecewiseInterpolationRespectsTimeAndStationaryIntervals(int elapsed, int x, int y) =>
        Assert.Equal((x, y), DragPath.PositionAt(Curve(), elapsed));

    [Fact]
    public void SerializationTimingHistoryAndClonesRetainTheCurveAndKeys()
    {
        var row = Curve();
        row.HeldKeys = "W";
        row.KeyChanges = [new(10, "W+D"), new(96, "W")];
        row.ContinueKeys = true;
        row.DelayBefore = 9;
        row.Note = "Góc cua";
        row.Enabled = false;
        var expected = row.Waypoints!.ToArray();
        var clone = Assert.IsType<DragAction>(row.Clone());
        Assert.NotSame(row.Waypoints, clone.Waypoints);
        Assert.Equal(expected, clone.Waypoints);
        var project = new AutomationProject { Actions = [row] };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
        var restored = Assert.IsType<DragAction>(Assert.Single(ProjectIntegrity.Read(bytes, default).Actions));
        Assert.Equal(expected, restored.Waypoints);
        var parser = new ScriptParser();
        var script = parser.Serialize(project.Actions);
        Assert.Contains("# DRAG_POINT 30 40 60", script);
        Assert.Contains("# DRAG_KEYS 10 W+D", script);
        Assert.Contains("# DISABLED DRAG", script);
        var decoded = parser.Parse(script);
        Assert.True(decoded.IsValid);
        var parsed = Assert.IsType<DragAction>(Assert.Single(decoded.Actions));
        Assert.Equal(script, parser.Serialize(decoded.Actions));
        Assert.Equal(row.DelayBefore, parsed.DelayBefore);
        Assert.Equal(row.KeyChanges, parsed.KeyChanges);
        Assert.Equal(expected, parsed.Waypoints);
        Assert.False(parsed.Enabled);
        var history = new WorkflowHistory();
        history.Reset([row]);
        row.Waypoints = expected.ToArray();
        Assert.False(history.Capture([row]));
        var newPoints = new[] { new DragWaypoint(20, 125, 95) };
        row.Waypoints = newPoints;
        newPoints[0] = new DragWaypoint(21, 999, 1);
        Assert.Equal(125, row.Waypoints![0].ClientX);
        Assert.True(history.Capture([row]));
        Assert.True(history.TryUndo(out var undo));
        Assert.Equal(expected, Assert.IsType<DragAction>(Assert.Single(undo)).Waypoints);
        Assert.True(history.TryRedo(out var redo));
        Assert.Equal(125, Assert.IsType<DragAction>(Assert.Single(redo)).Waypoints![0].ClientX);
    }

    [Fact]
    public void AWholeDelayedTickVisitsEveryCornerAndUpdatesKeysAfterArriving()
    {
        var row = Curve();
        row.HeldKeys = "W";
        row.KeyChanges = [new(10, "W+D"), new(20, "W"), new(50, null), new(90, "LSHIFT")];
        var clock = new DragPlayback(row);
        var events = new List<string>();
        clock.Advance(200, (x, y) => events.Add($"move {x} {y}"),
            keys => events.Add("keys " + string.Join('+', keys.Select(key => KeyNames.FromVirtualKey(key)))), () => { });
        Assert.True(clock.Complete);
        Assert.Equal(new[] { "move 40 0", "keys W+D", "move 40 30", "keys W", "move 40 60", "keys ",
            "move 100 60", "keys LSHIFT", "move 100 100" }, events);
        clock.Advance(200, (_, _) => Assert.Fail("Unexpected repeated movement."), _ => Assert.Fail("Repeated key."), () => { });
    }

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public void OptInClosedLoopSurvivesTheRecorderEvenWhenItsEndMatchesItsStart(string mode)
    {
        var timeline = Recorder(mode: mode);
        Assert.True(timeline.RecordDragPath);
        Assert.False(timeline.IncludeMoves);
        timeline.Key('W', true, 0);
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 10, 10);
        Edge(timeline, NativeMethods.WmMouseMove, 20, 80, 10);
        Edge(timeline, NativeMethods.WmMouseMove, 28, 80, 90);
        timeline.Key('D', true, 28);
        Edge(timeline, NativeMethods.WmMouseMove, 37, 10, 90);
        timeline.Key('D', false, 40);
        Edge(timeline, NativeMethods.WmLButtonUp, 50, 10, 10);
        timeline.Key('W', false, 67);
        var steps = Finish(timeline);
        Assert.Equal(3, steps.Count);
        var drag = Assert.IsType<DragAction>(steps[1]);
        Assert.Equal(new[] { new DragWaypoint(10, 80, 10), new DragWaypoint(18, 80, 90), new DragWaypoint(27, 10, 90) }, drag.Waypoints);
        Assert.Equal(new[] { new DragKeyChange(18, "W+D"), new DragKeyChange(30, "W") }, drag.KeyChanges);
        Assert.Equal("W", drag.HeldKeys);
        Assert.True(drag.ContinueKeys);
        Assert.True(Assert.IsType<KeyHoldAction>(steps[2]).ContinueKeys);
        Assert.Equal(40, drag.Milliseconds);
        Assert.Null(timeline.PathNotice);
    }

    [Fact]
    public void SameMillisecondSamplesRetainTheLastPositionAndReportCoalescing()
    {
        var timeline = Recorder();
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 5, 7);
        Edge(timeline, NativeMethods.WmMouseMove, 15, 100, 100);
        Edge(timeline, NativeMethods.WmMouseMove, 15, 200, 100);
        Edge(timeline, NativeMethods.WmMouseMove, 50, 225, 75);
        Edge(timeline, NativeMethods.WmLButtonUp, 50, 240, 80);
        var row = Assert.IsType<DragAction>(Assert.Single(Finish(timeline)));
        Assert.Equal(new DragWaypoint(5, 200, 100), Assert.Single(row.Waypoints!));
        Assert.Equal((240, 80), DragPath.PositionAt(row, row.Milliseconds));
        Assert.NotNull(timeline.PathNotice);
    }

    [Fact]
    public void ARealPauseInsideTheStrokeIsNotSmoothedAway()
    {
        var timeline = Recorder();
        Edge(timeline, NativeMethods.WmLButtonDown, 5, 0, 1);
        Edge(timeline, NativeMethods.WmMouseMove, 10, 50, 21);
        Edge(timeline, NativeMethods.WmMouseMove, 250, 50, 21);
        Edge(timeline, NativeMethods.WmMouseMove, 430, 50, 21);
        Edge(timeline, NativeMethods.WmLButtonUp, 500, 90, 22);
        var row = Assert.IsType<DragAction>(Assert.Single(Finish(timeline)));
        Assert.Equal(new[] { new DragWaypoint(5, 50, 21), new DragWaypoint(425, 50, 21) }, row.Waypoints);
        Assert.Equal((50, 21), DragPath.PositionAt(row, 389));
        Assert.Equal(495, row.Milliseconds);
    }

    [Fact]
    public void ANoisyClickStaysAClickEvenWhenSamplingIsEnabled()
    {
        var timeline = Recorder();
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 10, 10);
        Edge(timeline, NativeMethods.WmMouseMove, 20, 11, 12);
        Edge(timeline, NativeMethods.WmLButtonUp, 50, 10, 10);
        Assert.IsType<ClickAction>(Assert.Single(Finish(timeline)));
    }

    [Fact]
    public void ReferenceScalingMapsEveryPointOnceAndPreservesPixelEdgesAndTiming()
    {
        var target = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = 800, ReferenceClientHeight = 600 };
        var timeline = Recorder(reference: target);
        Edge(timeline, NativeMethods.WmLButtonDown, 0, 0, 0);
        Edge(timeline, NativeMethods.WmMouseMove, 10, 399, 0);
        Edge(timeline, NativeMethods.WmMouseMove, 50, 120, 130);
        Edge(timeline, NativeMethods.WmLButtonUp, 60, 399, 299);
        var row = Assert.IsType<DragAction>(Assert.Single(Finish(timeline)));
        Assert.Equal(new[] { new DragWaypoint(10, 799, 0), new DragWaypoint(50, 240, 260) }, row.Waypoints);
        var scaled = Assert.IsType<DragAction>(ClientGeometry.Adapt(row, target, 200, 150));
        Assert.Equal(new[] { new DragWaypoint(10, 199, 0), new DragWaypoint(50, 60, 65) }, scaled.Waypoints);
        Assert.Equal(799, row.Waypoints![0].ClientX);
        Assert.Equal(row.Id, scaled.Id);
        Assert.Equal((199, 149), (scaled.EndX, scaled.EndY));
    }

    [Theory]
    [InlineData(155, 50, 401, 300)]
    [InlineData(-1, 18, 400, 300)]
    [InlineData(400, 2, 400, 300)]
    [InlineData(50, 300, 400, 300)]
    public void UnsafeSampleStopsWithAnExplanationAndNeverCommitsAPartialDrag(int x, int y, int width, int height)
    {
        var timeline = Recorder();
        MouseBeforeDrag(timeline);
        Edge(timeline, NativeMethods.WmMouseMove, 40, x, y, width, height);
        Assert.True(timeline.Full);
        Assert.False(timeline.TrackingPath);
        Assert.False(timeline.TrackingDrag);
        Assert.NotNull(timeline.PathNotice);
        Edge(timeline, NativeMethods.WmLButtonUp, 50, 40, 40);
        Assert.IsType<RightClickAction>(Assert.Single(Finish(timeline)));
    }

    private static void MouseBeforeDrag(RecorderTimeline timeline)
    {
        Edge(timeline, NativeMethods.WmRButtonDown, 0, 90, 75);
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 10, 20);
        Edge(timeline, NativeMethods.WmMouseMove, 20, 80, 20);
    }

    [Fact]
    public void AbandoningTheTargetPreventsFutureSamplesFromCompletingAnOldPath()
    {
        var timeline = Recorder();
        MouseBeforeDrag(timeline);
        timeline.Focus(false, 30);
        Edge(timeline, NativeMethods.WmMouseMove, 60, 67, 68);
        timeline.Focus(true, 90);
        Edge(timeline, NativeMethods.WmLButtonUp, 110, 10, 10);
        Assert.NotNull(timeline.PathNotice);
        Assert.IsType<RightClickAction>(Assert.Single(Finish(timeline)));
    }

    [Fact]
    public void DenseNonlinearPathStopsRatherThanSilentlyLosingACorner()
    {
        var timeline = Recorder();
        MouseBeforeDrag(timeline);
        for (var i = 0; i < DragPath.MaximumWaypoints + 10; i++)
            Edge(timeline, NativeMethods.WmMouseMove, 21 + i, 55 + i % 2 * 45, i % 99);
        Assert.True(timeline.Full);
        Assert.Contains(DragPath.MaximumWaypoints.ToString(), timeline.PathNotice);
        Assert.IsType<RightClickAction>(Assert.Single(Finish(timeline, 5000)));
    }

    [Fact]
    public void BoundedRecorderCompressesOnlyTimeLinearSamplesAtHighRates()
    {
        var recorder = new RecorderDragPath(new POINT(0, 0));
        for (var i = 1; i <= 250_000; i++)
        {
            Assert.True(recorder.Sample(i, new POINT(i * 3, i * 2), true));
            Assert.InRange(recorder.Count, 1, 2);
        }
        Assert.True(recorder.Finish(250_001, new POINT(750_003, 500_002), out var points));
        Assert.Null(points);
        Assert.False(recorder.MergedTimes);
    }

    [Fact]
    public void AZeroTimeLoopCannotTurnIntoAnUnintendedClickOrStationaryDrag()
    {
        var timeline = Recorder();
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 20, 20);
        Edge(timeline, NativeMethods.WmMouseMove, 10, 280, 120);
        Edge(timeline, NativeMethods.WmLButtonUp, 10, 20, 20);
        Assert.True(timeline.Full);
        Assert.NotNull(timeline.LimitReason);
        Assert.Empty(Finish(timeline));
    }

    [Fact]
    public void AbortingAnInvalidSecondPressKeepsTheCompletedFirstClick()
    {
        var timeline = Recorder();
        Edge(timeline, NativeMethods.WmLButtonDown, 10, 20, 20);
        Edge(timeline, NativeMethods.WmLButtonUp, 30, 20, 20);
        Edge(timeline, NativeMethods.WmLButtonDown, 70, 20, 20);
        Edge(timeline, NativeMethods.WmMouseMove, 80, 50, 19, 500, 300);
        Assert.NotNull(timeline.LimitReason);
        Assert.IsType<ClickAction>(Assert.Single(Finish(timeline)));
    }

    [Fact]
    public void ExactCapacityIsAcceptedAndBackwardsTimeIsRejected()
    {
        var buffer = new RecorderDragPath(new POINT(0, 0));
        for (var i = 1; i <= DragPath.MaximumWaypoints; i++)
            Assert.True(buffer.Sample(i, new POINT(i, i % 2 == 0 ? 10 : 100), true));
        Assert.True(buffer.Finish(DragPath.MaximumWaypoints + 1, new POINT(7, 44), out var points));
        Assert.Equal(DragPath.MaximumWaypoints, points!.Count);
        var invalid = new RecorderDragPath(new POINT(0, 0));
        Assert.True(invalid.Sample(22, new POINT(1, 2), true));
        Assert.False(invalid.Sample(20, new POINT(99, 88), true));
        Assert.False(invalid.Finish(15, new POINT(99, 88), out _));
    }

    [Fact]
    public void AConstantVelocityAndASpeedChangeAreNotTheSameStroke()
    {
        var buffer = new RecorderDragPath(new POINT(0, 0));
        Assert.True(buffer.Sample(10, new POINT(10, 20), true));
        Assert.True(buffer.Sample(20, new POINT(20, 40), true));
        Assert.True(buffer.Sample(30, new POINT(25, 50), true));
        Assert.True(buffer.Finish(40, new POINT(30, 60), out var points));
        Assert.Equal(new DragWaypoint(20, 20, 40), Assert.Single(points!));
    }

    [Fact]
    public void OneHundredThousandSyntheticSamplesAreExactlyReconstructableAtTheirOriginalTimes()
    {
        var random = new Random(94045);
        for (var trial = 0; trial < 200; trial++)
        {
            var buffer = new RecorderDragPath(new POINT(0, 0));
            var expected = new List<DragWaypoint>();
            var elapsed = 0;
            for (var i = 0; i < 500; i++)
            {
                elapsed += random.Next(1, 30);
                var x = i % 31 >= 15 && expected.Count > 0 ? expected[^1].ClientX : random.Next(1920);
                var y = i % 31 >= 15 && expected.Count > 0 ? expected[^1].ClientY : random.Next(1080);
                expected.Add(new(elapsed, x, y));
                Assert.True(buffer.Sample(elapsed, new POINT(x, y), true));
            }
            Assert.True(buffer.Finish(elapsed + 25, new POINT(1919, 1079), out var points));
            var row = new DragAction { StartX = 0, StartY = 0, EndX = 1919, EndY = 1079, Milliseconds = elapsed + 25, Waypoints = points };
            foreach (var point in expected)
                Assert.Equal((point.ClientX, point.ClientY), DragPath.PositionAt(row, point.AtMilliseconds));
        }
    }
}
