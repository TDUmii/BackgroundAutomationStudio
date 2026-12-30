using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    private static bool CurveReleased => Released && !Down(1) && !Down(2) && !Down(4);

    private async Task<string> SendCurveAsync(string mode, DragAction drag, bool replay = false)
    {
        _windows.Check();
        Require(CurveReleased, "Release both arrows and all mouse buttons before the curve test.");
        var foreground = mode == PlaybackModes.GameForeground;
        Require(!foreground || _target.Foreground, "Foreground curve requires the private receiver to be active.");
        var activations = _windows.Activations;
        var initialActive = NativeMethods.GetForegroundWindow();
        Require(NativeMethods.GetCursorPos(out var before), "Cannot verify the initial cursor.");
        var highlighted = new List<AutomationAction>();
        using var runner = Runner(mode);
        runner.CurrentActionChanged += (_, row) => { if (row != null) highlighted.Add(row); };
        drag.ContinueKeys = true;
        AutomationAction[] rows = [
            new KeyHoldAction { KeyName = "UP", Milliseconds = 95 },
            drag,
            new KeyHoldAction { KeyName = "UP", Milliseconds = 95, ContinueKeys = true }
        ];
        _target.TraceDragMoves = _cover.TraceDragMoves = true;
        try
        {
            await runner.RunAsync(_windows.Target, WorkflowFunctionExpander.Plan(rows, []).Steps, PlaybackRunOptions.Count(1), Token);
            await DrainAsync();
        }
        finally
        {
            _target.TraceDragMoves = _cover.TraceDragMoves = false;
            runner.Stop();
        }
        _windows.Check();
        Require(!runner.IsRunning && !runner.IsPaused && CurveReleased, "A curve left input held or the runner active.");
        Require(highlighted.SequenceEqual(rows), "The curve skipped, cloned or repeated a highlighted row.");
        Require(_windows.Activations == activations && NativeMethods.GetForegroundWindow() == initialActive,
            "The curve changed foreground ownership.");
        if (!foreground)
            Require(NativeMethods.GetCursorPos(out var after) && SamePoint(before, after),
                "Posted curve moved the physical pointer.");
        return CurveEvidence.VerifyReceived(_events, replay);
    }

    private async Task BackgroundCurveAsync()
    {
        Require(_cover.Foreground, "The private cover must be active.");
        var proof = await SendCurveAsync(PlaybackModes.GameBackground, CurveEvidence.Fixture());
        Require(_cover.Foreground && _target.Activations == _targetActivations, "Posted movement activated the target.");
        Console.WriteLine($"  covered receipt {proof} physical_cursor=unchanged released=true");
    }

    // Only reached from --live --recorder. The original desktop location is covered by
    // the private client for the entire physical stroke, including cursor restoration.
    private async Task RecordCurveAsync()
    {
        var (original, restore) = await PositionForDragAsync();
        var expectedEnd = new POINT(CurveEvidence.EndX, CurveEvidence.EndY);
        Require(NativeMethods.ClientToScreen(_target.Handle, ref expectedEnd) &&
            NativeMethods.WindowFromPoint(expectedEnd) == _target.Handle, "The curve endpoint is covered.");
        var settings = new AppSettings { PlaybackMode = PlaybackModes.GameForeground, RecordDragPath = true, RecordPointerPath = false };
        using var recorder = NewRecorder(settings);
        var reference = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = Width * 2, ReferenceClientHeight = Height * 2 };
        var recorded = new List<AutomationAction>();
        recorder.ActionRecorded += (_, row) => recorded.Add(row);
        var ticks = 0;
        // Match the shell timer. The recorder's independent, drag-only sampler should
        // preserve each 540 ms dwell much more closely than this coarse UI interval.
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => { ticks++; recorder.CheckTarget(); };
        IReadOnlyList<AutomationAction> steps;
        string receipt;
        try
        {
            Start(recorder, _target, reference, limit: 600);
            Require(recorder.WillRecordDragPath && !recorder.WillRecordPointerPath, "Timed drag opt-in did not take effect.");
            settings.RecordDragPath = false;
            timer.Start();
            receipt = await SendCurveAsync(PlaybackModes.GameForeground, CurveEvidence.Fixture());
            timer.Stop();
            Require(ticks >= 7 && recorder.IsRecording && recorder.IsTargetFocused && recorder.WillRecordDragPath,
                "The WPF recorder stopped, lost focus, missed timer ticks or changed mode during the drag.");
            steps = Finish(recorder);
            Console.WriteLine($"  completed_drag=true recording_notice={recorder.RecordingNotice ?? "none"}");
        }
        finally
        {
            timer.Stop();
            recorder.Cancel();
            await RestoreAfterDragAsync(original, restore, expectedEnd);
        }
        Require(NativeMethods.GetCursorPos(out var restored) && SamePoint(original, restored) && CurveReleased &&
            _target.Foreground, "The original cursor, foreground or released state was not restored.");
        Require(steps.SequenceEqual(recorded) && steps is [
            KeyHoldAction { KeyName: "UP" }, DragAction { HeldKeys: "UP", ContinueKeys: true, HasWaypoints: true },
            KeyHoldAction { KeyName: "UP", ContinueKeys: true }], "Recorder callbacks or the three curve rows changed.");
        var row = (DragAction)steps[1];
        Require(row is { StartX: 192, StartY: 220, EndX: CurveEvidence.EndX * 2, EndY: CurveEvidence.EndY * 2 },
            "Reference scaling changed the curve endpoints.");
        var parser = new ScriptParser();
        var result = parser.Parse(parser.Serialize([row]));
        Require(result.IsValid && result.Actions.Count == 1, "The recorded curve did not survive the script round-trip.");
        var replay = (DragAction)ClientGeometry.Adapt(result.Actions.Single(), reference, _target.Handle);
        var recordedProof = CurveEvidence.VerifyRecorded(replay);
        Console.WriteLine($"  foreground receipt {receipt} cursor_restored=true released=true");
        Console.WriteLine($"  WPF recording {recordedProof} timer_ticks={ticks} hooks_cleared=true");
        // Replay only the verified, fixture-bounded drag. Never play unrelated recorded
        // rows, user text or an external script. The physical pointer must remain still.
        _events.Clear();
        var roundTrip = await SendCurveAsync(PlaybackModes.GameBackground, replay, replay: true);
        Require(NativeMethods.GetCursorPos(out restored) && SamePoint(original, restored) && CurveReleased,
            "Recorded replay changed the restored pointer or physical input.");
        Console.WriteLine($"  recorded background replay {roundTrip} physical_cursor=unchanged released=true");
    }
}
