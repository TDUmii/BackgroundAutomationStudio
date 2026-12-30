using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class GameRecorderTests
{
    private static readonly RecorderMetrics Metrics = new(400, 3, 3, 4, 4);
    private static RecorderTimeline Begin(string mode = PlaybackModes.GameForeground, bool path = false,
        WindowTarget? reference = null, AppSettings? settings = null, int maximum = 999)
    {
        var session = new RecorderTimeline(mode, path, reference, settings ?? new AppSettings(), Metrics, maxActions: maximum);
        session.Focus(true, 0);
        return session;
    }

    private static IReadOnlyList<AutomationAction> Complete(RecorderTimeline session, long elapsed)
    {
        session.Finish(elapsed);
        var steps = session.TakeSteps();
        Assert.Empty(session.TakeSteps());
        var parser = new ScriptParser();
        var script = parser.Serialize(steps);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid, script);
        Assert.Equal(script, parser.Serialize(parsed.Actions));
        return steps;
    }

    private static string Script(RecorderTimeline session, long elapsed) =>
        new ScriptParser().Serialize(Complete(session, elapsed)).Replace("\r\n", "\n");

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public void DiagonalMovementIsASequenceOfDistinctTimedChords(string mode)
    {
        var timeline = Begin(mode);
        timeline.Key('W', true, 100);
        timeline.Key('W', true, 150); // keyboard auto-repeat
        timeline.Key('D', true, 400);
        timeline.Key('W', true, 500);
        timeline.Key('D', true, 600);
        timeline.Key('D', false, 900);
        timeline.Key('W', false, 1100);
        Assert.Equal("HOLD W 300\n# CONTINUE_KEYS\nHOLD W+D 500\n# CONTINUE_KEYS\nHOLD W 200", Script(timeline, 1200));
    }

    [Fact]
    public void ComplexOverlapDoesNotDuplicateAnEntireKeyDuration()
    {
        var timeline = Begin();
        timeline.Key(0xA0, true, 0);
        timeline.Key('W', true, 100);
        timeline.Key(0x20, true, 200);
        timeline.Key('W', false, 250);
        timeline.Key(0x20, false, 320);
        timeline.Key(0xA0, false, 420);
        var steps = Complete(timeline, 500);
        Assert.Equal(new[] { "LSHIFT", "LSHIFT+W", "LSHIFT+W+SPACE", "LSHIFT+SPACE", "LSHIFT" },
            steps.Cast<KeyHoldAction>().Select(a => a.KeyName));
        Assert.Equal(420, steps.Cast<KeyHoldAction>().Sum(a => a.Milliseconds));
    }

    [Fact]
    public void SameMillisecondEdgesRecordOneChordRatherThanStrayModifierTaps()
    {
        var timeline = Begin();
        timeline.Key(0xA3, true, 300);
        timeline.Key('X', true, 300);
        timeline.Key('X', false, 300);
        timeline.Key(0xA3, false, 300);
        Assert.Equal("KEY RCTRL+X", Script(timeline, 350));
    }

    [Fact]
    public void SameMillisecondStartAndEndRetainARealHoldAndDoNotEmitZeroLengthSteps()
    {
        var timeline = Begin();
        timeline.Key('W', true, 0);
        timeline.Key('D', true, 0);
        timeline.Key('D', false, 600);
        timeline.Key('W', false, 600);
        Assert.Equal("HOLD W+D 600", Script(timeline, 700));
    }

    [Theory]
    [InlineData(0x20, "SPACE")]
    [InlineData(0xA1, "RSHIFT")]
    [InlineData(0xA2, "LCTRL")]
    [InlineData(0xA5, "RALT")]
    [InlineData(0x25, "LEFT")]
    [InlineData(0x87, "F24")]
    [InlineData(0x65, "NUMPAD5")]
    [InlineData(0xBE, "PERIOD")]
    public void RecordSupportedSpecialKeysAndIgnoreUnmatchedUps(int vk, string key)
    {
        var timeline = Begin();
        timeline.Key(vk, false, 0);
        timeline.Key(vk, true, 100);
        timeline.Key(vk, true, 104);
        timeline.Key(vk, false, 130);
        timeline.Key(vk, false, 200);
        Assert.Equal("KEY " + key, Script(timeline, 300));
    }

    [Fact]
    public void EndRecordingFlushesOnlyTheActualRemainingHold()
    {
        var timeline = Begin();
        timeline.Key('A', true, 40);
        timeline.Key('D', true, 240);
        timeline.Key('D', false, 560);
        timeline.Finish(730);
        timeline.Key('A', false, 950);
        timeline.Mouse(NativeMethods.WmRButtonDown, new POINT(1, 1), 50, 50, 0, 1200);
        Assert.Equal("HOLD A 200\n# CONTINUE_KEYS\nHOLD A+D 320\n# CONTINUE_KEYS\nHOLD A 170", Script(timeline, 1500));
    }

    [Theory]
    [InlineData(0x77)] // Ctrl+Shift+F8 - Record
    [InlineData(0x78)] // Ctrl+Shift+F9 - Run
    [InlineData(0x79)] // Ctrl+Shift+F10 - Pause
    public void StudioShortcutsAreExcludedIncludingModifiersAndRepeats(int vk)
    {
        var timeline = Begin();
        timeline.Key('W', true, 0);
        timeline.Key(0xA2, true, 200);
        timeline.Key(0xA0, true, 220);
        timeline.Key(vk, true, 240);
        timeline.Key(vk, true, 270);
        timeline.Key(vk, false, 280);
        timeline.Key(0xA2, false, 300);
        timeline.Key(0xA0, false, 310);
        timeline.Key('W', false, 500);
        Assert.Equal("HOLD W 200", Script(timeline, 550));
    }

    [Fact]
    public void CustomHotkeysAndModeAreSnapshottedForTheSession()
    {
        var settings = new AppSettings { RecordHotkey = "ALT+R" };
        var timeline = Begin(settings: settings);
        settings.RecordHotkey = "CTRL+F11";
        timeline.Key(0xA4, true, 1);
        timeline.Key('R', true, 10);
        timeline.Key('R', false, 20);
        timeline.Key(0xA4, false, 21);
        timeline.Key('R', true, 30);
        timeline.Key('R', false, 45);
        Assert.Equal("KEY R", Script(timeline, 100));
    }

    [Theory]
    [InlineData(0xA4, 0x09)]
    [InlineData(0xA5, 0x1B)]
    [InlineData(0x11, 0x1B)]
    [InlineData(0x5B, 'D')]
    [InlineData(0x5C, 'R')]
    public void SystemFocusSwitchChordsAreNotReplayed(int mod, int key)
    {
        var timeline = Begin();
        timeline.Key(mod, true, 0);
        timeline.Key(key, true, 40);
        timeline.Key(key, false, 70);
        timeline.Key(mod, false, 90);
        Assert.Empty(Complete(timeline, 100));
    }

    [Fact]
    public void FocusLossEndsTheCurrentGestureAndExcludesTimeSpentElsewhere()
    {
        var timeline = Begin();
        timeline.Key('W', true, 50);
        timeline.Focus(false, 300);
        timeline.Key('W', false, 1200);
        timeline.Key('Q', true, 4000);
        timeline.Mouse(NativeMethods.WmRButtonDown, new POINT(10, 10), 100, 100, 0, 5000);
        Assert.Equal(300, timeline.ActiveTime(5000));
        timeline.Focus(true, 5300);
        timeline.Key('W', false, 5310);
        timeline.Key('D', true, 5400);
        timeline.Key('D', false, 5430);
        Assert.Equal("HOLD W 250\nWAIT 100\nKEY D", Script(timeline, 5500));
    }

    [Fact]
    public void AKeyAlreadyHeldWhenRecordingBeganIsIgnoredUntilRelease()
    {
        var timeline = Begin();
        timeline.IgnoreHeldKey('W');
        timeline.Key('W', true, 10);
        timeline.Key('W', true, 120);
        timeline.Key('W', false, 400);
        timeline.Key('W', true, 480);
        timeline.Key('W', false, 510);
        Assert.Equal("KEY W", Script(timeline, 540));
    }

    [Fact]
    public void DesktopTextIsNotTranslatedInAnotherWindowAndModifiersAreCleared()
    {
        var timeline = Begin(PlaybackModes.Automatic);
        var calls = 0;
        string Translate(bool shifted) { calls++; return shifted ? "H" : "h"; }
        timeline.Key(0xA0, true, 0);
        timeline.Key('H', true, 20, Translate);
        timeline.Key('H', false, 30, Translate);
        timeline.Focus(false, 40);
        timeline.Key(0xA0, false, 50);
        timeline.Key('H', true, 100, Translate);
        timeline.Focus(true, 400);
        timeline.Key('H', true, 430, Translate);
        Assert.Equal(2, calls);
        Assert.Equal("TYPE \"H\"\nWAIT 50\nTYPE \"h\"", Script(timeline, 470));
    }

    [Fact]
    public void DesktopConventionalShortcutsRemainSingleKeysAndRunHotkeyIsSkipped()
    {
        var timeline = Begin(PlaybackModes.Automatic);
        timeline.Key(0xA2, true, 10);
        timeline.Key('C', true, 50);
        timeline.Key('C', false, 60);
        timeline.Key(0xA2, false, 75);
        timeline.Key(0x11, true, 100);
        timeline.Key(0x10, true, 105);
        timeline.Key(0x78, true, 125);
        Assert.Equal("KEY LCTRL+C", Script(timeline, 135));
    }

    [Theory]
    [InlineData(10u, 20u, 10u, 20u, true)]
    [InlineData(10u, 20u, 0u, 0u, false)]
    [InlineData(10u, 20u, 11u, 20u, false)]
    [InlineData(10u, 20u, 10u, 21u, false)]
    [InlineData(0u, 0u, 0u, 0u, false)]
    public void WindowReuseOrClosureInvalidatesTheSession(uint pid, uint thread, uint livePid, uint liveThread, bool expected) =>
        Assert.Equal(expected, RecorderService.SameOwner(pid, thread, livePid, liveThread));

    [Fact]
    public void InvalidReferenceIsRejectedBeforeAnyHookIsNeeded()
    {
        var reference = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = 1920 };
        Assert.Throws<InvalidOperationException>(() => Begin(reference: reference));
    }

    [Fact]
    public void AFullRecordingCannotEndWithAHangingWait()
    {
        var timeline = Begin(maximum: 2);
        timeline.Key('A', true, 0);
        timeline.Key('A', false, 15);
        timeline.Key('B', true, 120);
        timeline.Key('B', false, 200);
        Assert.True(timeline.Full);
        Assert.Equal("KEY A", Script(timeline, 200));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(15, -25)]
    [InlineData(640, 50)]
    [InlineData(400, 360)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void NoRecordedCoordinatesFromTitleBarsOrOutsideTheClient(int x, int y)
    {
        var timeline = Begin(path: true);
        var point = new POINT(x, y);
        foreach (var message in new[] { NativeMethods.WmMouseMove, NativeMethods.WmMouseWheel,
                     NativeMethods.WmLButtonDown, NativeMethods.WmLButtonUp, NativeMethods.WmRButtonDown })
            timeline.Mouse(message, point, 640, 360, 120, 10);
        Assert.Empty(Complete(timeline, 100));
    }

    [Fact]
    public void ReleaseOnAnOccluderCannotTurnIntoAClickOrAnOutsideDrag()
    {
        var timeline = Begin(path: true);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(0, 0), 100, 100, 0, 0);
        Assert.True(timeline.TrackingDrag);
        timeline.Mouse(NativeMethods.WmLButtonUp, null, 100, 100, 0, 50);
        Assert.False(timeline.TrackingDrag);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(10, 10), 100, 100, 0, 60);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(12, 12), 100, 100, 0, 100);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(-1, 10), 100, 100, 0, 120);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(11, 11), 100, 100, 0, 150);
        Assert.Empty(Complete(timeline, 200));
    }

    [Fact]
    public void LosingFocusDropsAnUnfinishedDragAndResetsSampling()
    {
        var timeline = Begin(path: true);
        var point = new POINT(10, 10);
        timeline.Mouse(NativeMethods.WmMouseMove, point, 100, 100, 0, 1000);
        timeline.Mouse(NativeMethods.WmLButtonDown, point, 100, 100, 0, 1001);
        timeline.Focus(false, 1010);
        timeline.Focus(true, 4010);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(11, 11), 100, 100, 0, 4011);
        timeline.Mouse(NativeMethods.WmMouseMove, point, 100, 100, 0, 4020);
        Assert.Equal("MOVE 10 10\n# DELAY 20\nMOVE 10 10", Script(timeline, 4022));
    }

    [Fact]
    public void EverySampleUsesItsOwnLiveSizeAndTheOriginalReference()
    {
        var reference = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = 1920, ReferenceClientHeight = 1080 };
        var timeline = Begin(path: true, reference: reference);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(320, 180), 640, 360, 0, 100);
        // Changing settings while a session is active must not change its coordinate system.
        reference.ReferenceClientWidth = 800;
        reference.ScaleToClient = false;
        timeline.Mouse(NativeMethods.WmRButtonDown, new POINT(1279, 719), 1280, 720, 0, 160);
        timeline.Mouse(NativeMethods.WmMouseWheel, new POINT(800, 450), 1600, 900, -240, 260);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(400, 225), 1600, 900, 0, 300);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(959, 539), 960, 540, 0, 630);
        Assert.Equal("MOVE 960 540\nWAIT 60\nRIGHT_CLICK 1919 1079\nWAIT 100\nSCROLL 960 540 -240\nWAIT 40\nDRAG 480 270 1919 1079 330",
            Script(timeline, 650));
    }

    [Fact]
    public void PathRecordingIsOptInAndForegroundOnly()
    {
        foreach (var timeline in new[] { Begin(path: false), Begin(PlaybackModes.GameBackground, true),
                     Begin(PlaybackModes.Automatic, true) })
        {
            timeline.Mouse(NativeMethods.WmMouseMove, new POINT(9, 9), 100, 100, 0, 0);
            Assert.Empty(Complete(timeline, 400));
        }
    }

    [Fact]
    public void ADragDoesNotProduceSampledMoveActions()
    {
        var timeline = Begin(path: true);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(2, 3), 100, 100, 0, 50);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(19, 20), 100, 100, 0, 110);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(33, 39), 100, 100, 0, 230);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(98, 99), 100, 100, 0, 300);
        Assert.Equal("DRAG 2 3 98 99 250", Script(timeline, 320));
    }

    [Fact]
    public void PointerInputSplitsAnOngoingWalkWithoutDuplicatingItsTime()
    {
        var timeline = Begin(path: true);
        timeline.Key('W', true, 50);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(70, 80), 100, 100, 0, 150);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(71, 81), 100, 100, 0, 155);
        timeline.Key('W', false, 250);
        Assert.Equal("HOLD W 100\n# WITH_KEYS W\n# CONTINUE_KEYS\nMOVE 70 80\n# CONTINUE_KEYS\nHOLD W 100", Script(timeline, 280));
    }

    [Fact]
    public void DoubleClickIsRecognizedWithoutAnOutOfSessionTimer()
    {
        var timeline = Begin();
        var point = new POINT(90, 50);
        timeline.Mouse(NativeMethods.WmLButtonDown, point, 100, 100, 0, 100);
        timeline.Mouse(NativeMethods.WmLButtonUp, point, 100, 100, 0, 140);
        timeline.Tick(200);
        timeline.Mouse(NativeMethods.WmLButtonDown, point, 100, 100, 0, 250);
        timeline.Mouse(NativeMethods.WmLButtonUp, point, 100, 100, 0, 290);
        timeline.Tick(600);
        timeline.Mouse(NativeMethods.WmLButtonDown, point, 100, 100, 0, 750);
        timeline.Mouse(NativeMethods.WmLButtonUp, point, 100, 100, 0, 780);
        timeline.Tick(1400);
        Assert.Equal("DOUBLE_CLICK 90 50\nWAIT 460\nCLICK 90 50", Script(timeline, 1500));
    }

    [Fact]
    public void NoActiveHooksAreNeededToCancelAnIdleRecorder()
    {
        using var recorder = new RecorderService(new WindowManager());
        recorder.Cancel();
        recorder.CheckTarget();
        Assert.False(recorder.IsRecording);
        Assert.False(recorder.IsTargetFocused);
        Assert.Null(recorder.StopReason);
        Assert.Null(recorder.RecordingNotice);
        Assert.Empty(recorder.Stop());
        Assert.Throws<InvalidOperationException>(() => recorder.Start(IntPtr.Zero, null, 0));
    }

    [Theory]
    [InlineData(0x10u, 0x2Au, 0u, 0xA0)]
    [InlineData(0x10u, 0x36u, 0u, 0xA1)]
    [InlineData(0x11u, 0x1Du, 0u, 0xA2)]
    [InlineData(0x11u, 0x1Du, 1u, 0xA3)]
    [InlineData(0x12u, 0x38u, 0u, 0xA4)]
    [InlineData(0x12u, 0x38u, 1u, 0xA5)]
    [InlineData(0xA5u, 0x38u, 0u, 0xA5)]
    [InlineData(0x57u, 0x11u, 0u, 0x57)]
    public void PreserveModifierSideOnGenericAndSidedHooks(uint key, uint scan, uint flags, int expected) =>
        Assert.Equal(expected, RecorderService.PhysicalKey(key, scan, flags));

    [Fact]
    public void AFailedReadKeepsCompletedActionsWithoutInventingAnEnding()
    {
        var timeline = Begin();
        timeline.Key('A', true, 0);
        timeline.Key('A', false, 300);
        timeline.Key('D', true, 400);
        timeline.KeepCompletedSteps();
        Assert.Equal("HOLD A 300", Script(timeline, 2000));
    }

    [Fact]
    public void ReturningFromOutsideTheTargetWhileHoldingTheButtonDoesNotRecordPointerPath()
    {
        var timeline = Begin(path: true);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(5, 10), 100, 100, 0, 100);
        timeline.Mouse(NativeMethods.WmMouseMove, null, 100, 100, 0, 140);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(10, 10), 100, 100, 0, 200);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(10, 10), 100, 100, 0, 220);
        timeline.Mouse(NativeMethods.WmMouseMove, new POINT(20, 20), 100, 100, 0, 260);
        Assert.Equal("MOVE 20 20", Script(timeline, 300));
    }

    [Fact]
    public void ADragOccupiesItsOwnIntervalRatherThanExtendingSimultaneousMovement()
    {
        var timeline = Begin(path: true);
        timeline.Key('W', true, 0);
        timeline.Mouse(NativeMethods.WmLButtonDown, new POINT(5, 10), 100, 100, 0, 100);
        timeline.Mouse(NativeMethods.WmLButtonUp, new POINT(95, 90), 100, 100, 0, 360);
        timeline.Key('W', false, 560);
        Assert.Equal("HOLD W 100\n# WITH_KEYS W\n# CONTINUE_KEYS\nDRAG 5 10 95 90 260\n# CONTINUE_KEYS\nHOLD W 200", Script(timeline, 600));
    }

    [Theory]
    [InlineData(49313)]
    [InlineData(17433)]
    [InlineData(88123)]
    public void RandomizedKeyTransitionsPreserveTheActiveSetAndEveryInterval(int seed)
    {
        var timeline = Begin(maximum: 1500);
        int[] keys = ['W', 'A', 'S', 'D', 0x20, 0xA0, 0xA3, 0x25];
        var rng = new Random(seed);
        var active = new HashSet<int>();
        var expected = new List<(int[] Keys, int Milliseconds)>();
        long now = 0;
        for (var i = 0; i < 500; i++)
        {
            var key = keys[rng.Next(keys.Length)];
            var down = active.Add(key);
            if (!down) active.Remove(key);
            timeline.Key(key, down, now);
            if (down) timeline.Key(key, true, now + 1);
            var duration = rng.Next(150, 600);
            if (active.Count != 0) expected.Add((active.Order().ToArray(), duration));
            now += duration;
        }
        var actual = Complete(timeline, now).OfType<KeyHoldAction>().ToArray();
        Assert.Equal(expected.Count, actual.Length);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Milliseconds, actual[i].Milliseconds);
            Assert.Equal(expected[i].Keys, GameInputDispatcher.ResolveChord(actual[i].KeyName).Select(k => (int)k).Order());
            var linked = i > 0 && !expected[i - 1].Keys.SequenceEqual(expected[i].Keys) &&
                expected[i - 1].Keys.Intersect(expected[i].Keys).Any();
            Assert.Equal(linked, actual[i].ContinueKeys);
        }
    }
}
