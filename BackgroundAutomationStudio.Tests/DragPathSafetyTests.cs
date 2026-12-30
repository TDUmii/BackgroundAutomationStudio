using System.IO;
using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class DragPathSafetyTests
{
    private static DragAction Make(params DragWaypoint[] points) => new()
    {
        StartX = 0, StartY = 0, EndX = 10, EndY = 20, Milliseconds = 100, Waypoints = points
    };

    [Theory]
    [InlineData("# DRAG_POINT\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 50 11\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 50 11 12 13\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 50 11 -1\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 0 11 12\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 100 11 12\nDRAG 1 1 2 2 100", 1)]
    [InlineData("# DRAG_POINT 25 1 1\n# DRAG_POINT 20 2 2\nDRAG 1 1 2 2 100", 2)]
    [InlineData("# DRAG_POINT 30 1 1\n# DRAG_POINT 30 2 2\nDRAG 1 1 2 2 100", 2)]
    [InlineData("# DRAG_POINT 3 11 12\nMOVE 1 1", 1)]
    [InlineData("  # DRAG_POINT 1 1 1", 1)]
    [InlineData("# DRAG_POINT 2147483648 1 1\nDRAG 1 1 2 2 50", 1)]
    public void PathDiagnosticsPreserveTheSourceLineAndNeverSilentlyRepairInput(string source, int line)
    {
        var parser = new ScriptParser();
        var en = Assert.Single(parser.Parse(source, "en").Errors);
        var vi = Assert.Single(parser.Parse(source, "vi").Errors);
        Assert.Equal(line, en.Line);
        Assert.Equal((en.Line, en.Column), (vi.Line, vi.Column));
        Assert.NotEqual(en.Message, vi.Message);
    }

    [Fact]
    public void InterleavedKeysAndPointsCanShareATimeAndNeverSpillIntoTheFollowingCommand()
    {
        const string source = """
            # WITH_KEYS W
            # drag_point 10 90 50
            # DRAG_KEYS 10 W+RSHIFT
            # DRAG_POINT 60 99 99
            # DRAG_KEYS 30 W
            DRAG 1 1 40 60 90
            DRAG 1 1 40 60 90
            """;
        var parser = new ScriptParser();
        var parsed = parser.Parse(source);
        Assert.True(parsed.IsValid);
        var first = Assert.IsType<DragAction>(parsed.Actions[0]);
        Assert.Equal(2, first.Waypoints!.Count);
        Assert.Equal(2, first.KeyChanges!.Count);
        Assert.False(Assert.IsType<DragAction>(parsed.Actions[1]).HasGameGesture);
        var script = parser.Serialize(parsed.Actions);
        Assert.Equal(script, parser.Serialize(parser.Parse(script).Actions));
    }

    [Fact]
    public void InvalidProjectPathIsRejectedAtReadSaveAndBeforeAnyEarlierKeyCouldBeSent()
    {
        foreach (var drag in new[]
        {
            Make([null!]),
            Make(new DragWaypoint(5, -5, 1)),
            Make(new DragWaypoint(1, 5, -1)),
            Make(new DragWaypoint(0, 5, 1)),
            Make(new DragWaypoint(100, 5, 1)),
            Make(new DragWaypoint(5, 5, 1), new DragWaypoint(5, 6, 2)),
            Make(new DragWaypoint(15, 5, 1), new DragWaypoint(12, 6, 2))
        })
        {
            var project = new AutomationProject { Actions = [new KeyPressAction(), drag] };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
            Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(bytes, default));
            Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(project, default, forSaving: true));
            var error = Assert.Throws<InvalidOperationException>(() =>
                WorkflowPreflight.Validate(project.Actions, null, (500, 300), default, PlaybackModes.GameForeground));
            Assert.Contains("2", error.Message);
        }
    }

    [Fact]
    public void InteriorPointsMustFitBothTheLiveClientAndTheReference()
    {
        var drag = Make(new DragWaypoint(20, 499, 299));
        WorkflowPreflight.Validate([drag], null, (500, 300), default, PlaybackModes.GameBackground);
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([drag], null, (499, 300)));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([drag], null, (500, 299)));
        var reference = new WindowTarget { ReferenceClientWidth = 500, ReferenceClientHeight = 299, ScaleToClient = true };
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([drag], reference, (900, 800)));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([drag], null, (500, 300), default, PlaybackModes.Automatic));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([drag], null, (500, 300), default, PlaybackModes.Win32Messages));
    }

    [Fact]
    public void TheWaypointLimitIsInclusiveAndBothProjectBudgetsAccountForEveryNestedObject()
    {
        var script = new StringBuilder();
        var points = new List<DragWaypoint>();
        for (var i = 1; i <= DragPath.MaximumWaypoints; i++)
        {
            script.AppendLine($"# DRAG_POINT {i} {i % 80} 77");
            points.Add(new(i, i % 80, 77));
        }
        var parser = new ScriptParser();
        var line = $"DRAG 5 5 50 55 {DragPath.MaximumWaypoints + 10}";
        var parsed = parser.Parse(script.ToString() + line);
        Assert.True(parsed.IsValid);
        var drag = Assert.IsType<DragAction>(Assert.Single(parsed.Actions));
        Assert.Equal(DragPath.MaximumWaypoints, drag.Waypoints!.Count);
        drag.KeyChanges = [new(5, "SHIFT"), new(9, null)];
        var project = new AutomationProject { Actions = [drag], Functions = [new AutomationFunction { Name = "Sample", Actions = [drag.Clone()] }] };
        var cost = 1 + 1 + DragPath.MaximumWaypoints + 1 + 2;
        Assert.Equal(ProjectIntegrity.MaximumActions - 2 * cost, ProjectIntegrity.RemainingStepCapacity(project));
        ProjectIntegrity.Validate(project, default);
        var malformed = parser.Parse(script.ToString() + $"# DRAG_POINT {DragPath.MaximumWaypoints + 1} 6 8\n" + line);
        Assert.Equal(DragPath.MaximumWaypoints + 1, Assert.Single(malformed.Errors).Line);
        points.Add(new(DragPath.MaximumWaypoints + 1, 6, 8));
        drag.Waypoints = points;
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(project, default));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate(project.Actions, null, null));
    }

    [Fact]
    public void ProjectAndRecorderRefuseAGestureThatExceedsTheRemainingBudget()
    {
        var drag = Make(new DragWaypoint(20, 99, 99));
        var project = new AutomationProject();
        for (var i = 0; i <= ProjectIntegrity.MaximumActions / 3; i++) project.Actions.Add(drag);
        Assert.Equal(0, ProjectIntegrity.RemainingStepCapacity(project));
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(project, default));
        var recording = new RecorderTimeline(PlaybackModes.GameBackground, false, null, new AppSettings { RecordDragPath = true },
            new RecorderMetrics(400, 3, 3, 4, 4), maxActions: 3);
        recording.Focus(true, 0);
        recording.Mouse(NativeMethods.WmLButtonDown, new POINT(10, 10), 100, 100, 0, 20);
        recording.Mouse(NativeMethods.WmMouseMove, new POINT(10, 60), 100, 100, 0, 30);
        recording.Mouse(NativeMethods.WmMouseMove, new POINT(70, 60), 100, 100, 0, 40);
        recording.Mouse(NativeMethods.WmLButtonUp, new POINT(70, 90), 100, 100, 0, 50);
        Assert.True(recording.Full);
        Assert.NotNull(recording.PathNotice);
        recording.Finish(70);
        Assert.Empty(recording.TakeSteps());
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("pause")]
    [InlineData("blur")]
    [InlineData("resize")]
    public async Task InterruptionExactlyAtAPointPreventsItsKeyEdgeAndForcesOneRelease(string reason)
    {
        var drag = Make(new DragWaypoint(2, 70, 90), new DragWaypoint(4, 210, 10));
        drag.HeldKeys = "W";
        drag.KeyChanges = [new(2, "W+D"), new(3, "W")];
        var parts = GameHoldSequence.Read([drag], 0, default)!;
        var events = new List<string>();
        var pause = new InputPause();
        using var cancel = new CancellationTokenSource();
        var active = true;
        (Action Down, Action Up) BindKey(HeldGameInput held, ushort key) =>
            (() => events.Add("+" + KeyNames.FromVirtualKey(key)), () => events.Add("-" + KeyNames.FromVirtualKey(key)));
        GamePointerGesture BindPointer(GamePointerAction row, HeldGameInput held) => new(row, (x, y, dragging) =>
        {
            if (!dragging || (x, y) != (70, 90)) return;
            events.Add("at point");
            if (reason == "cancel") cancel.Cancel();
            else if (reason == "pause") { pause.Pause(); pause.Resume(); }
            else if (reason == "blur") active = false;
            else throw new InvalidOperationException("Resized");
        }, (_, _) => { }, (_, _) => events.Add("+mouse"), _ => events.Add("-mouse"), _ => Assert.Fail("Unexpected wheel."), 10, 500);
        var run = GameHoldSequence.PlayAsync(parts, pause, () => active && pause.IsSet, _ => Task.CompletedTask,
            _ => Assert.Fail("No additional rows expected."), BindKey, cancel.Token, bindPointer: BindPointer);
        if (reason == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else if (reason == "resize") await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        else
        {
            var interrupted = await Assert.ThrowsAsync<GameInputInterruptedException>(() => run);
            Assert.Equal(reason == "pause", interrupted.ManualPause);
        }
        Assert.Equal(new[] { "+W", "+mouse", "at point", "-mouse", "-W" }, events);
    }

    [Theory]
    [InlineData(415)]
    [InlineData(8423)]
    [InlineData(15592)]
    public void RandomDelayedTicksNeverLoseCornersOrMilestones(int seed)
    {
        var rng = new Random(seed);
        for (var sequence = 0; sequence < 100; sequence++)
        {
            var points = new List<DragWaypoint>();
            var changes = new List<DragKeyChange>();
            var expected = new List<string>();
            var now = 0;
            // X is time so the verifier detects a missing, repeated or out-of-order corner.
            for (var i = 0; i < 250; i++)
            {
                now += rng.Next(1, 80);
                var sample = new DragWaypoint(now, now, rng.Next(20, 350));
                points.Add(sample);
                expected.Add($"({now},{sample.ClientY})");
                if (i % 3 == 0)
                {
                    var key = changes.Count % 2 == 0 ? "D" : "W";
                    changes.Add(new(now, key));
                    expected.Add("+" + key);
                }
            }
            var row = new DragAction { EndX = now + 100, EndY = 5, Milliseconds = now + 100, Waypoints = points, KeyChanges = changes };
            DragPath.Validate(row, default);
            var playback = new DragPlayback(row);
            var observed = new List<string>();
            var times = points.Select(p => p.AtMilliseconds).ToHashSet();
            var elapsed = 0;
            while (!playback.Complete)
            {
                elapsed += rng.Next(1, 250);
                playback.Advance(elapsed, (x, y) => { if (times.Contains(x)) observed.Add($"({x},{y})"); },
                    keys => observed.Add("+" + KeyNames.FromVirtualKey(Assert.Single(keys))), () => { });
            }
            Assert.Equal(expected, observed);
        }
    }

    [Fact]
    public async Task AStationaryDwellStillChecksClientGeometryAndCannotHideAResize()
    {
        var drag = Make(new DragWaypoint(9999, 0, 0));
        drag.Milliseconds = 10000;
        var parts = GameHoldSequence.Read([drag], 0, default)!;
        var count = 0;
        var events = new List<string>();
        GamePointerGesture BindPointer(GamePointerAction row, HeldGameInput held) => new(row,
            (_, _, moving) => events.Add(moving ? "drag" : "start"), (_, _) => { },
            (_, _) => events.Add("down"), _ => events.Add("up"), _ => Assert.Fail("Unexpected wheel."), 10, 500,
            CheckDragWindow: () => { if (++count == 2) throw new InvalidOperationException("Resize inside dwell"); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => GameHoldSequence.PlayAsync(parts,
            new InputPause(), () => true, _ => Task.CompletedTask, _ => Assert.Fail("Unexpected row"),
            (_, _) => throw new InvalidOperationException("Unexpected key"), default, bindPointer: BindPointer)
            .WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("Resize inside dwell", error.Message);
        Assert.Equal(new[] { "start", "down", "up" }, events);
    }

    [Fact]
    public void CancellingMidCatchupDoesNotVisitEvenOneLaterWaypoint()
    {
        var drag = new DragAction
        {
            Milliseconds = 5000,
            Waypoints = Enumerable.Range(1, DragPath.MaximumWaypoints).Select(i => new DragWaypoint(i, i, i % 31)).ToArray()
        };
        using var cancel = new CancellationTokenSource();
        var playback = new DragPlayback(drag);
        var last = 0;
        Assert.Throws<OperationCanceledException>(() => playback.Advance(5000, (x, _) =>
        {
            last = x;
            if (x == 2000) cancel.Cancel();
        }, _ => Assert.Fail("Unexpected key."), cancel.Token.ThrowIfCancellationRequested));
        Assert.Equal(2000, last);
        Assert.False(playback.Complete);
    }
}
