using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    private async Task RecorderChecksAsync(IntPtr sink, CancellationTokenSource done, Task monitor)
    {
        Require(!Down('W') && !Down('D'), "Release W and D before starting the recorder check.");
        await ActivateForRecordingAsync(_target);
        await CheckAsync("record-overlap", RecordOverlapAsync);
        await CheckAsync("record-private-hotkeys", () => RecordShortcutAsync(sink));
        await CheckAsync("record-focus-exclusion", RecordFocusAsync);
        await CheckAsync("record-stop-and-rebind", RecordRebindAsync);
        await CheckAsync("record-limit-cancel", RecordLimitAsync);
        await CheckAsync("record-drag", () => RecordDragAsync(false));
        await CheckAsync("record-modified-drag", () => RecordDragAsync(true));
        await CheckAsync("record-curved-drag", RecordCurveAsync);

        // The final assertion deliberately closes one of the two fixtures. Disarm the
        // two-window watchdog only after all synthetic input is complete and released.
        Console.WriteLine("START record-window-close");
        using var recorder = NewRecorder();
        await ActivateForRecordingAsync(_cover);
        Start(recorder, _cover);
        await SendOwnedAsync(_cover, new KeyPressAction { KeyName = "UP" });
        await ActivateForRecordingAsync(_target);
        recorder.CheckTarget();
        _windows.Check();
        Require(!recorder.IsTargetFocused && Released && !Down('W') && !Down('D') && !Down(1), "Unexpected pressed state before fixture teardown.");
        done.Cancel();
        await monitor;
        Token.ThrowIfCancellationRequested();
        _cover.Dispose();
        recorder.CheckTarget();
        Require(_target.Ready && _target.Foreground && !recorder.IsRecording && !string.IsNullOrEmpty(recorder.StopReason),
            "Recorder did not stop when its own target was destroyed.");
        VerifySingleKey(Finish(recorder, interrupted: true), "UP");
        Console.WriteLine("PASS record-window-close      completed input preserved, hooks cleared");
        Passed++;
    }

    private RecorderService NewRecorder(AppSettings? settings = null)
    {
        // Never instantiate SettingsService or read/write the operator's settings and hotkeys.
        settings ??= new AppSettings { PlaybackMode = PlaybackModes.GameForeground, RecordPointerPath = false };
        return new RecorderService(_windows, settingsProvider: () => settings);
    }

    private async Task ActivateForRecordingAsync(TestWindow window)
    {
        _windows.Check();
        window.Activate();
        await UntilAsync(() => window.Foreground && window.Ready, "Private recorder fixture activation");
        // Drain the WinEvent notification before any state-sensitive input.
        await Task.Delay(65, Token);
        _windows.Check();
        Require(window.Foreground, "A different window became active before recording.");
    }

    private void Start(RecorderService recorder, TestWindow window, WindowTarget? reference = null, int limit = 100)
    {
        _windows.Check();
        Require(window.Foreground && window.Ready, "The intended receiver must own focus before starting the recorder.");
        recorder.Start(window.Handle, reference, limit);
        Require(recorder.IsRecording && recorder.IsTargetFocused && recorder.StopReason == null, "Recording did not start in the chosen fixture.");
        VerifyHookState(recorder, installed: true);
    }

    private static void VerifyHookState(RecorderService recorder, bool installed)
    {
        // Behavioral checks alone would miss a dangling callback gated by IsRecording=false.
        // Inspect only this in-process test instance, never handles from another application.
        var sampler = typeof(RecorderService).GetField("_dragSampler", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Update the drag sampler guard.");
        Require(sampler.GetValue(recorder) == null, "A drag sampler was retained outside the physical stroke.");
        foreach (var fieldName in new[] { "_keyboardHook", "_mouseHook", "_foregroundHook" })
        {
            var field = typeof(RecorderService).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            var hook = field?.GetValue(recorder) as IntPtr? ?? throw new InvalidOperationException("Update recorder hook verification for " + fieldName);
            if (installed && fieldName == "_foregroundHook") continue; // Production can poll when WinEvent is unavailable.
            Require((hook != IntPtr.Zero) == installed, $"{fieldName} did not reflect the active recording lifetime.");
        }
    }

    private static IReadOnlyList<AutomationAction> Finish(RecorderService recorder, bool interrupted = false)
    {
        var steps = recorder.Stop();
        Require(!recorder.IsRecording && !recorder.IsTargetFocused && recorder.Elapsed == TimeSpan.Zero, "Recorder did not return to idle.");
        Require((recorder.StopReason != null) == interrupted, $"Unexpected recording termination reason. {recorder.StopReason}");
        VerifyHookState(recorder, installed: false);
        Require(recorder.Stop().Count == 0, "A recording was returned more than once.");
        var parser = new ScriptParser();
        var script = parser.Serialize(steps);
        var parsed = parser.Parse(script);
        Require(parsed.IsValid && parser.Serialize(parsed.Actions) == script, "Recorded steps did not round-trip through the Studio DSL.");
        return steps;
    }

    private static void VerifySingleKey(IReadOnlyList<AutomationAction> steps, string name)
    {
        Require(steps.Count == 1 && (steps[0] is KeyPressAction key && key.KeyName == name ||
            steps[0] is KeyHoldAction hold && hold.KeyName == name), $"Expected one {name} action, observed {steps.Count} steps.");
    }

    private async Task SendOwnedAsync(TestWindow receiver, AutomationAction action)
    {
        bool Ready() => receiver.Ready && receiver.Foreground && !Token.IsCancellationRequested;
        Task CheckAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _windows.Check();
            Require(Ready(), "Lost the explicitly selected private input receiver.");
            return Task.CompletedTask;
        }
        await GameInputDispatcher.DispatchAsync(receiver.Handle, action, 65, Ready, CheckAsync, Token);
        await DrainAsync();
        _windows.Check();
        Require(Ready(), "Focus changed during the controlled input.");
    }

    private async Task RecordOverlapAsync()
    {
        using var recorder = NewRecorder();
        var observed = new List<Guid>();
        recorder.ActionRecorded += (_, step) => observed.Add(step.Id);
        Start(recorder, _target);
        var states = new List<string>();
        var watch = Stopwatch.StartNew();
        using (PressMovement('W'))
        {
            await SampleAsync(120);
            using (PressMovement('D'))
            {
                await SampleAsync(170);
            }
            await SampleAsync(130);
        }
        await UntilAsync(() => !Down('W') && !Down('D'), "W and D release");
        watch.Stop();
        await DrainAsync();
        var steps = Finish(recorder);
        Console.WriteLine($"  W/D async states=[{string.Join(", ", states)}] {MovementProof()}");
        Console.WriteLine($"  recorder=[{StepProof(steps)}] callbacks={observed.Count} wall_ms={watch.ElapsedMilliseconds}");
        Require(steps is [KeyHoldAction { KeyName: "W", ContinueKeys: false },
            KeyHoldAction { KeyName: "W+D", ContinueKeys: true }, KeyHoldAction { KeyName: "W", ContinueKeys: true }],
            $"Expected W, W+D, W as three holds. Observed {steps.Count} steps.");
        var lengths = steps.Cast<KeyHoldAction>().Select(step => step.Milliseconds).ToArray();
        Require(lengths.All(ms => ms >= 40) && Math.Abs(lengths.Sum() - watch.ElapsedMilliseconds) < 250,
            "Recorded overlapping holds duplicated or dropped a physical interval.");
        Require(observed.SequenceEqual(steps.Select(step => step.Id)), "Event stream diverged from the final recording.");
        Console.WriteLine($"  W / W+D / W durations_ms=[{string.Join(", ", lengths)}] wall_ms={watch.ElapsedMilliseconds}");

        async Task SampleAsync(int milliseconds)
        {
            // A downstream input method can transform an alphabetic event after the
            // recorder's low-level hook has seen it. The recorder output and callback
            // IDs are the acceptance criteria. Async state is independent diagnostic data.
            await Task.Delay(milliseconds, Token);
            _windows.Check();
            recorder.CheckTarget();
            Require(_target.Foreground && recorder.IsTargetFocused && recorder.IsRecording,
                "The recorder lost its fixture during movement.");
            states.Add($"{(Down('W') ? "W" : "-")}{(Down('D') ? "D" : "-")}");
        }
    }

    private string MovementProof()
    {
        var edges = _events.Where(e => !e.Cover && (e.KeyDown || e.KeyUp) && e.Code is 'W' or 'D')
            .Select(e => $"{(char)e.Code}{(e.KeyDown ? "+" : "-")}:0x{e.Scan:X2}");
        return $"fixture_edges=[{string.Join(", ", edges)}] packets={_events.Count(e => e.Code == 0xE7 && e.KeyDown)} chars={_events.Count(e => e.IsCharacter)}";
    }

    private static string StepProof(IEnumerable<AutomationAction> steps)
    {
        // Only the fixture's expected, fixed vocabulary is printable. Never emit a recorded
        // text payload, a translated character, a user-defined key name or a window caption.
        static string Known(string key) => key is "W" or "D" or "W+D" or "UP" or "RIGHT" or "LSHIFT" or "RSHIFT" or
            "F17" or "F18" or "F19" or "BACKSPACE" ? key : "other";
        return string.Join(", ", steps.Take(12).Select(step => step switch
        {
            KeyHoldAction hold => $"HOLD {Known(hold.KeyName)} {hold.Milliseconds}",
            KeyPressAction key => "KEY " + Known(key.KeyName),
            WaitAction delay => $"WAIT {delay.Milliseconds}",
            TypeTextAction text => $"TEXT({text.Text.Length})",
            _ => step.ActionType
        }));
    }

    private MovementKey PressMovement(char key)
    {
        _windows.Check();
        Require(_target.Foreground && _target.Ready && key is 'W' or 'D' && !Down(key) &&
            !new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(Down), "Physical input is busy or focus changed before a movement key.");
        return new MovementKey(key);
    }

    // Independent key edges create a genuine overlapping hold. A sequential playback script
    // would lift W between segments and could not prove the recorder's chord segmentation.
    private sealed class MovementKey : IDisposable
    {
        private const uint KeyEventScanCode = 0x0008;
        private readonly ushort _scan;

        public MovementKey(char key)
        {
            var scan = NativeMethods.MapVirtualKey(key, NativeMethods.MapvkVkToVsc);
            Require(scan is > 0 and < 256, $"Cannot map the private {key} key on the active keyboard layout.");
            _scan = (ushort)scan;
            Send(false);
        }
        public void Dispose() => Send(true);

        private void Send(bool up)
        {
            var input = new INPUT
            {
                Type = NativeMethods.InputKeyboard,
                Data = new INPUTUNION { Keyboard = new KEYBDINPUT
                    { ScanCode = _scan, Flags = KeyEventScanCode | (up ? NativeMethods.KeyeventfKeyup : 0) } }
            };
            Require(NativeMethods.SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1, "Windows did not accept a private movement-key edge.");
        }
    }

    private async Task RecordShortcutAsync(IntPtr sink)
    {
        using var run = new GlobalHotkeyService(0xB461);
        using var pause = new GlobalHotkeyService(0xB462);
        using var record = new GlobalHotkeyService(0xB463);
        var settings = new AppSettings
        {
            PlaybackMode = PlaybackModes.GameForeground, RecordPointerPath = false,
            RunHotkey = "SHIFT+F17", PauseHotkey = "SHIFT+F18", RecordHotkey = "SHIFT+F19"
        };
        var shortcuts = new[] { settings.RunHotkey, settings.PauseHotkey, settings.RecordHotkey };
        var hits = new int[3];
        run.Pressed += (_, _) => hits[0]++;
        pause.Pressed += (_, _) => hits[1]++;
        record.Pressed += (_, _) => hits[2]++;
        var runRegistered = run.Register(sink, shortcuts[0]);
        var pauseRegistered = pause.Register(sink, shortcuts[1]);
        var recordRegistered = record.Register(sink, shortcuts[2]);
        Require(runRegistered && pauseRegistered && recordRegistered,
            "Test hotkeys Shift+F17/F18/F19 must be available. No shortcut was sent.");
        using var recorder = NewRecorder(settings);
        // This fixture owns its registrations directly instead of opening MainWindow.
        // Pass only the actual results, exactly as the editor does after registration.
        recorder.SetRegisteredShortcuts(settings, runRegistered, pauseRegistered, recordRegistered);
        Start(recorder, _target);
        // Changing our private settings afterwards must not change the current session.
        settings.PlaybackMode = PlaybackModes.Automatic;
        settings.RecordPointerPath = true;
        settings.RecordHotkey = settings.PauseHotkey = settings.RunHotkey = "SHIFT+F16";
        foreach (var shortcut in shortcuts) await SendOwnedAsync(_target, new KeyPressAction { KeyName = shortcut });
        Require(hits.SequenceEqual(new[] { 1, 1, 1 }), $"Expected three owned hotkeys, received [{string.Join(", ", hits)}].");
        Require(!recorder.WillRecordPointerPath && !Down(0x10), "Session settings or modifier state leaked.");
        await SendOwnedAsync(_target, new KeyPressAction { KeyName = "UP" });
        VerifySingleKey(Finish(recorder), "UP");
        Console.WriteLine("  Three real WM_HOTKEY notifications, no shortcut or modifier action, one subsequent UP.");
    }

    private async Task RecordFocusAsync()
    {
        using var recorder = NewRecorder(new AppSettings { PlaybackMode = PlaybackModes.Automatic });
        Start(recorder, _target);
        await SendOwnedAsync(_target, new TypeTextAction { Text = Typed });
        await ActivateForRecordingAsync(_cover);
        recorder.CheckTarget();
        Require(!recorder.IsTargetFocused && recorder.IsRecording, "The recorder did not enter the unfocused state.");
        var frozen = recorder.Elapsed;
        var inactive = Stopwatch.StartNew();
        await SendOwnedAsync(_cover, new TypeTextAction { Text = "hidden" });
        await Task.Delay(420, Token);
        recorder.CheckTarget();
        Require(recorder.Elapsed == frozen, "Inactive time was charged to the recording.");
        Require(_events.Count(e => e.Cover && e.IsCharacter) == 6, "The control window did not actually receive the test text.");
        inactive.Stop();
        await ActivateForRecordingAsync(_target);
        recorder.CheckTarget();
        Require(recorder.IsTargetFocused, "Target focus was not restored.");
        await SendOwnedAsync(_target, new TypeTextAction { Text = "R" });
        var active = recorder.Elapsed;
        var steps = Finish(recorder);
        Require(steps.Where(step => step is not WaitAction).ToList() is
            [TypeTextAction { Text: Typed }, TypeTextAction { Text: "R" }], "Text from the cover leaked into the recorded workflow.");
        var wait = steps.OfType<WaitAction>().Sum(step => step.Milliseconds);
        Require(wait <= active.TotalMilliseconds, "The recorded delay includes time spent on the cover.");
        Console.WriteLine($"  active_ms={active.TotalMilliseconds:F0} excluded_ms={inactive.ElapsedMilliseconds} recorded_wait_ms={wait} cover_text_retained=0");
    }

    private async Task RecordRebindAsync()
    {
        using var recorder = NewRecorder();
        var callbacks = 0;
        recorder.ActionRecorded += (_, _) => callbacks++;
        Start(recorder, _target);
        using (PressMovement('W'))
        {
            await Task.Delay(240, Token);
            _windows.Check();
            var first = Finish(recorder);
            Console.WriteLine($"  Stop while W held async={Down('W')} {MovementProof()} recorder=[{StepProof(first)}]");
            Require(first is [KeyHoldAction { KeyName: "W", Milliseconds: >= 150 }], "Stopping did not finalize the active hold.");
        }
        await UntilAsync(() => !Down('W'), "W release after recorder Stop");
        await SendOwnedAsync(_target, new KeyPressAction { KeyName = "RIGHT" });
        Require(callbacks == 1 && recorder.Stop().Count == 0, "A stopped session was still collecting events.");
        await ActivateForRecordingAsync(_cover);
        Start(recorder, _cover);
        await SendOwnedAsync(_cover, new KeyPressAction { KeyName = "UP" });
        VerifySingleKey(Finish(recorder), "UP");
        Require(callbacks == 2, "Restarting on another owned fixture retained duplicate recorder callbacks.");
        await ActivateForRecordingAsync(_target);
    }

    private async Task RecordLimitAsync()
    {
        using var recorder = NewRecorder();
        Start(recorder, _target, limit: 1);
        await SendOwnedAsync(_target, new KeyPressAction { KeyName = "RIGHT" });
        Require(!recorder.IsRecording, "Recorder did not automatically stop at its configured step limit.");
        VerifySingleKey(Finish(recorder, interrupted: true), "RIGHT");
        Start(recorder, _target);
        await SendOwnedAsync(_target, new KeyPressAction { KeyName = "UP" });
        recorder.Cancel();
        Require(Finish(recorder).Count == 0, "Cancel retained the previous session.");
        Start(recorder, _target);
        recorder.Dispose();
        Require(!recorder.IsRecording && recorder.Stop().Count == 0, "Dispose retained a recording.");
        VerifyHookState(recorder, installed: false);
    }
}
