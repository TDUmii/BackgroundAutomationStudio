using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks(CancellationTokenSource stop)
{
    private readonly List<Receipt> _events = [];
    private readonly List<string> _missingPaths = [];
    private TestWindow _target = null!, _cover = null!;
    private BoundWindows _windows = null!;
    private CancellationToken Token => stop.Token;
    private byte[] _template = [];
    private int _targetActivations;
    public int Passed { get; private set; }

    public async Task RunAsync(IntPtr? recorderSink = null, bool captureOnly = false, bool visualKeys = false)
    {
        using var target = _target = new TestWindow(false, _events, stop);
        using var cover = _cover = new TestWindow(true, _events, stop);
        _cover.Activate();
        await UntilAsync(() => _cover.Foreground, "Initial activation");
        _windows = new BoundWindows(target, cover, stop);
        using var done = new CancellationTokenSource();
        var monitor = Task.Run(() => _windows.WatchAsync(done.Token));
        try
        {
            await Task.Delay(250, Token);
            if (captureOnly)
            {
                _windows.RequireStableCover();
                await CoveredCapturePairAsync();
                return;
            }
            Require(Released && !new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x01, 0x02 }.Any(Down),
                "Release arrow and modifier keys and mouse buttons before starting.");
            if (visualKeys)
            {
                await VisualKeysAsync();
                return;
            }
            if (recorderSink is { } sink)
            {
                await RecorderChecksAsync(sink, done, monitor);
                return;
            }
            await CheckAsync("identity", RejectForeignTargetAsync);
            await CheckAsync("foreground-chord", ForegroundAsync);
            await CheckAsync("foreground-continuity", () => LinkedHoldsAsync(PlaybackModes.GameForeground));
            await CheckAsync("screen-capture", ScreenAsync);
            await CheckAsync("stop-held-input", StopAsync);
            await CheckAsync("focus-loss-interrupt", BlurAsync);
            await CheckAsync("manual-hold-resume", PauseHoldAsync);
            await CheckAsync("duration-interrupt", ScheduleAsync);
            await CheckAsync("paused-deadline", PausedScheduleAsync);
            await CheckAsync("foreground-bounds", () => BoundsAsync(PlaybackModes.GameForeground));

            _cover.Activate();
            await UntilAsync(() => _cover.Foreground, "Cover activation");
            await Task.Delay(200, Token);
            _windows.RequireStableCover();
            _targetActivations = _target.Activations;
            await CheckAsync("background-input", BackgroundAsync);
            await CheckAsync("background-continuity", () => LinkedHoldsAsync(PlaybackModes.GameBackground));
            await CheckAsync("background-modified-drag", BackgroundGestureAsync);
            await CheckAsync("background-curved-drag", BackgroundCurveAsync);
            await CheckAsync("pause-background-click", () => PausePointerAsync(drag: false));
            await CheckAsync("pause-background-drag", () => PausePointerAsync(drag: true));
            await CheckAsync("background-bounds", () => BoundsAsync(PlaybackModes.GameBackground));
            await CheckAsync("covered-capture", CoveredAsync);
            await CheckAsync("covered-visual-clicks", MatchAsync);
            await CheckAsync("negative-and-cancel", NegativeAsync);
            await CheckAsync("capture-errors", CaptureErrorsAsync);
            _windows.Check();
            Require(_targetActivations == _target.Activations && Released, "Foreground or pressed state leaked during background tests.");
            if (_missingPaths.Count > 0)
                throw new InvalidOperationException("Capture route not exercised: " + string.Join(", ", _missingPaths));
        }
        finally
        {
            done.Cancel();
            await monitor;
        }
    }

    private async Task CheckAsync(string name, Func<Task> check)
    {
        _windows.Check();
        _events.Clear();
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"START {name}");
        await check();
        _windows.Check();
        Require(Released, "An arrow key is still held after " + name);
        Console.WriteLine($"PASS {name,-24} elapsed_ms={timer.ElapsedMilliseconds} events={_events.Count}");
        Passed++;
    }

    private BackgroundAutomationRunner Runner(string mode = PlaybackModes.GameForeground, int press = 75)
    {
        var runner = new BackgroundAutomationRunner(_windows, () => mode, () => press);
        runner.CurrentActionChanged += (_, action) => { if (action != null) _windows.Check(); };
        return runner;
    }

    private async Task OnceAsync(string mode, params AutomationAction[] actions)
    {
        using var runner = Runner(mode);
        await runner.RunAsync(_windows.Target, actions, PlaybackRunOptions.Count(1), Token);
        await DrainAsync();
        Require(!runner.IsRunning && !runner.IsPaused, "The runner did not return to idle.");
    }

    private async Task RejectForeignTargetAsync()
    {
        var other = new WindowManager().GetTarget(_cover.Handle);
        using var runner = Runner();
        await ExpectAsync<InvalidOperationException>(() =>
            runner.RunAsync(other, [new WaitAction { Milliseconds = 1 }], PlaybackRunOptions.Count(1), Token));
        Require(_cover.Foreground && _windows.Activations == 0, "The wrong target was activated.");
    }

    private async Task ForegroundAsync()
    {
        using var runner = Runner();
        var run = runner.RunAsync(_windows.Target,
            [Hold(210), new TypeTextAction { Text = Typed }], PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => BothHeld && _events.Count(e => e.Arrow && e.KeyDown) >= 2, "Simultaneous physical arrow state", run);
            Require(_target.Foreground && _windows.Activations == 1, "Expected exactly one initial target activation.");
            await run;
        }
        finally { runner.Stop(); await run; }
        await DrainAsync();
        VerifyChord(_events);
        VerifyText(_events);
        Require(!_events.Any(e => e.Cover), "The cover received foreground input.");
        Console.WriteLine($"  UP+RIGHT held together, E0-48/E0-4D down, reverse release. WM_CHAR {TextProof(_events)}.");
    }

    private async Task LinkedHoldsAsync(string mode)
    {
        // Arrow scans avoid text IME translation. VerifyChord independently checks that
        // the receiver saw exactly four edges with no extra UP release or re-press.
        var script = "HOLD UP 110\n# CONTINUE_KEYS\nHOLD UP+RIGHT 170\n# CONTINUE_KEYS\nHOLD UP 130";
        var parsed = new ScriptParser().Parse(script);
        Require(parsed.IsValid && parsed.Actions.Count == 3, "Linked hold fixture script did not parse.");
        var plan = WorkflowFunctionExpander.Plan(parsed.Actions, []);
        var observed = new List<AutomationAction>();
        using var runner = Runner(mode);
        runner.CurrentActionChanged += (_, row) => { if (row != null) observed.Add(row); };
        var run = runner.RunAsync(_windows.Target, plan.Steps, PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => _events.Count(e => e.Arrow && e.KeyDown && !e.Previous) >= 2, "Linked hold diagonal movement", run);
            Require(mode == PlaybackModes.GameForeground ? BothHeld && _target.Foreground : Released && _cover.Foreground,
                "The linked hold changed an unexpected keyboard or foreground state.");
            await run;
        }
        finally { runner.Stop(); await run; }
        await DrainAsync();
        VerifyChord(_events);
        Require(observed.SequenceEqual(parsed.Actions), "Linked holds repeated or skipped a highlighted row.");
        Require(!_events.Any(e => e.Cover && e.Arrow), "A linked hold reached the cover.");
        Console.WriteLine("  UP / UP+RIGHT / UP reached three rows with four arrow edges, no intermediate UP release.");
    }

    private async Task ScreenAsync()
    {
        var frame = await FrameAsync("Screen");
        _template = WindowFrameCapture.CropPng(frame.Png, TileX, TileY, TileWidth, TileHeight);
        Require(_template.Length > 32, "Failed to create the reference tile.");
    }

    private async Task StopAsync()
    {
        using var runner = Runner();
        var run = runner.RunAsync(_windows.Target, [Hold(10_000), new TypeTextAction { Text = Typed }], PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => BothHeld && _events.Count(e => e.Arrow && e.KeyDown) >= 2, "Input before Stop", run);
        }
        finally { runner.Stop(); await run; }
        await DrainAsync();
        VerifyChord(_events);
        Require(!_events.Any(e => e.IsCharacter) && !runner.IsRunning, "A step ran after Stop.");
    }

    private async Task BlurAsync()
    {
        using var runner = Runner();
        var starts = 0;
        runner.CurrentActionChanged += (_, action) => { if (action != null) starts++; };
        var run = runner.RunAsync(_windows.Target, [Hold(5_000), new KeyPressAction { KeyName = "LEFT" }],
            PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => BothHeld && _events.Count(e => e.Arrow && e.KeyDown) >= 2, "Initial chord before blur", run);
            await Task.Delay(65, Token);
            Require(BothHeld && _target.Foreground, "Chord was not fully held before switching focus.");
            // Switch only to the guard window. Sending Alt+Tab could focus an unrelated application.
            _cover.Activate();
            var interruption = await ExpectAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(2), Token));
            Require(interruption.GetType().Name == "GameInputInterruptedException" &&
                interruption.GetType().GetProperty("ManualPause")?.GetValue(interruption) is false &&
                interruption.Message.Contains("focus", StringComparison.OrdinalIgnoreCase),
                $"Unexpected focus-loss result: {interruption.GetType().Name}.");
            await UntilAsync(() => _cover.Foreground && Released, "Release after focus loss");
            Require(!runner.IsRunning && !runner.IsPaused, "A partially delivered HOLD is still waiting to resume.");
            _target.Activate();
            await UntilAsync(() => _target.Foreground, "Restore private target");
            runner.Resume();
            await Task.Delay(220, Token);
            VerifyChord(_events, allowCoverRelease: true);
            Require(starts == 1 && Released && !_events.Any(e => e.IsCharacter || e.KeyDown && (e.Cover || !e.Arrow)),
                "Focus restoration replayed the hold or started the next step.");
            Console.WriteLine("  Focus loss reported as an interruption, one release pair, no re-press after refocus.");
        }
        finally
        {
            if (!run.IsCompleted) { runner.Stop(); await run; }
        }
    }

    private async Task PauseHoldAsync()
    {
        const int duration = 1_400;
        using var runner = Runner();
        var run = runner.RunAsync(_windows.Target, [Hold(duration)], PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => BothHeld && _events.Count(e => e.Arrow && e.KeyDown) >= 2, "Chord before manual pause", run);
            var first = Stopwatch.StartNew();
            await Task.Delay(470, Token);
            Require(_target.Foreground && BothHeld, "Both arrows must still be held when Pause is requested.");
            runner.Pause();
            first.Stop();
            await UntilAsync(() => runner.IsPaused && Released && _events.Count(e => e.Arrow && e.KeyUp) == 2,
                "Manual pause releases the entire chord", run);
            await Task.Delay(450, Token);
            Require(!run.IsCompleted && runner.IsPaused && Released && _target.Foreground, "Pause did not preserve the idle target.");
            VerifyChord(_events);
            var remaining = Stopwatch.StartNew();
            runner.Resume();
            await UntilAsync(() => BothHeld && _target.Foreground, "Chord re-pressed after manual Resume", run);
            await run.WaitAsync(TimeSpan.FromSeconds(3), Token);
            remaining.Stop();
            await DrainAsync();
            VerifyChord(_events, pairs: 2);
            var active = first.ElapsedMilliseconds + remaining.ElapsedMilliseconds;
            Console.WriteLine($"  expected_active_ms={duration} before_pause_ms={first.ElapsedMilliseconds} after_resume_ms={remaining.ElapsedMilliseconds}");
            // Exclude the deliberately long pause. A full restart or a wall-clock hold
            // would each miss this range by more than the dispatch scheduling allowance.
            Require(Math.Abs(active - duration) <= 220 && remaining.ElapsedMilliseconds < duration - 200,
                $"Expected only the remaining portion after Resume. Observed {active} ms of active time.");
            Require(!_events.Any(e => e.Cover) && Released && !runner.IsRunning && !runner.IsPaused,
                "Manual pause leaked input or left a held key.");
        }
        finally { runner.Stop(); await run; }
    }

    private async Task PausePointerAsync(bool drag)
    {
        // Only Engine 3 is used here. The independent cover watchdog checks cursor and
        // foreground continuously. No physical mouse-down or movement is required.
        using var runner = Runner(PlaybackModes.GameBackground, press: 900);
        string? terminal = null;
        var completed = false;
        var starts = 0;
        runner.CurrentActionChanged += (_, action) => { if (action != null) starts++; };
        runner.StatusChanged += (_, status) =>
        {
            terminal = status;
            completed |= status.StartsWith("Delivery finished", StringComparison.Ordinal) ||
                status.StartsWith("Đã gửi xong", StringComparison.Ordinal);
        };
        AutomationAction gesture = drag
            ? new DragAction { StartX = 80, StartY = 120, EndX = 416, EndY = 186, Milliseconds = 1500 }
            : new ClickAction { ClientX = 80, ClientY = 120 };
        var run = runner.RunAsync(_windows.Target, [gesture, new KeyPressAction { KeyName = "LEFT" }],
            PlaybackRunOptions.Count(1), Token);
        try
        {
            await UntilAsync(() => _events.Any(e => e.Message == NativeMethods.WmLButtonDown), "Background mouse-down", run);
            if (drag) await Task.Delay(125, Token);
            Require(_cover.Foreground && !Down(1) && !_events.Any(e => e.Message == NativeMethods.WmLButtonUp),
                "Gesture was not active at the test pause point.");
            runner.Pause();
            runner.Resume(); // Deliberately within one dispatcher turn to catch missed pauses.
            await run.WaitAsync(TimeSpan.FromSeconds(2), Token);
            runner.Resume();
            await Task.Delay(175, Token);
            Require(_events is
                [
                    { Cover: false, Message: NativeMethods.WmLButtonDown, X: 80, Y: 120 },
                    { Cover: false, Message: NativeMethods.WmLButtonUp }
                ], $"Expected one background down/up and no next action. Received {_events.Count} events.");
            var release = _events[1];
            Require(drag ? release.X is >= 80 and < 416 && release.Y is >= 120 and <= 186 : release is { X: 80, Y: 120 },
                "The interrupted pointer gesture ran to its endpoint or released elsewhere.");
            Require(!completed && starts == 1 && !runner.IsRunning && !runner.IsPaused && !Down(1) &&
                (terminal?.Contains("paused during an action", StringComparison.OrdinalIgnoreCase) == true ||
                 terminal?.Contains("tạm dừng giữa thao tác", StringComparison.OrdinalIgnoreCase) == true),
                $"A paused one-shot gesture should stop with an interruption status. Last status: {terminal}");
            Console.WriteLine($"  One background down/up released at ({release.X},{release.Y}), no re-grab or next action.");
        }
        finally { runner.Stop(); await run; }
    }

    private async Task ScheduleAsync()
    {
        using var runner = Runner();
        var timer = Stopwatch.StartNew();
        await runner.RunAsync(_windows.Target, [Hold(10_000), new TypeTextAction { Text = Typed }],
            new PlaybackRunOptions(RepeatModes.Duration, 1, TimeSpan.FromMilliseconds(350), null), Token);
        var elapsed = timer.ElapsedMilliseconds;
        await DrainAsync();
        VerifyChord(_events);
        Require(elapsed is >= 250 and < 2500 && !_events.Any(e => e.IsCharacter) && !runner.IsRunning,
            $"The 350 ms schedule did not cut off a 10 s hold safely (elapsed={elapsed} ms).");
    }

    private async Task PausedScheduleAsync()
    {
        using var runner = Runner();
        var run = runner.RunAsync(_windows.Target, [new WaitAction { Milliseconds = 10_000 }, new TypeTextAction { Text = Typed }],
            new PlaybackRunOptions(RepeatModes.UntilTime, 1, TimeSpan.Zero, DateTimeOffset.Now.AddMilliseconds(450)), Token);
        try
        {
            runner.Pause();
            Require(runner.IsPaused, "The pause command did not take effect.");
            await run.WaitAsync(TimeSpan.FromSeconds(3), Token);
        }
        finally { runner.Stop(); await run; }
        Require(!runner.IsRunning && !runner.IsPaused && _events.Count == 0, "The wall-clock deadline leaked input or pause state.");
    }

    private async Task BoundsAsync(string mode)
    {
        Require(NativeMethods.GetCursorPos(out var before), "Cannot sample cursor position.");
        // Both invalid points are inside the larger fixture behind/in front of the target.
        var clickError = await ExpectAsync<InvalidOperationException>(() => OnceAsync(mode, new ClickAction { ClientX = Width, ClientY = 80 }));
        var dragError = await ExpectAsync<InvalidOperationException>(() => OnceAsync(mode, new DragAction
            { StartX = 100, StartY = 90, EndX = 120, EndY = Height, Milliseconds = 10 }));
        Require(clickError.Message.Contains($"({Width}, 80)") && dragError.Message.Contains($"(120, {Height})"),
            $"Unexpected bounds errors: {clickError.Message} / {dragError.Message}");
        await DrainAsync();
        Require(_events.Count == 0 && NativeMethods.GetCursorPos(out var after) && after.X == before.X && after.Y == before.Y,
            "An out-of-bounds step sent input or changed the pointer.");
    }

    private async Task BackgroundAsync()
    {
        await OnceAsync(PlaybackModes.GameBackground, Hold(130), new TypeTextAction { Text = Typed },
            new ClickAction { ClientX = PatchX, ClientY = PatchY });
        VerifyChord(_events);
        VerifyText(_events);
        Console.WriteLine($"  Posted WM_CHAR {TextProof(_events)}.");
        VerifyClicks(_events, (PatchX, PatchY));
        Require(!_events.Any(e => e.Cover) && _targetActivations == _target.Activations, "Background input leaked into the active cover.");
    }

    private async Task CoveredAsync()
    {
        var point = new POINT(PatchX, PatchY);
        Require(NativeMethods.ClientToScreen(_target.Handle, ref point) && NativeMethods.WindowFromPoint(point) == _cover.Handle,
            "The test region is not actually covered.");
        _ = await FrameAsync("Windows.Graphics.Capture");
    }

    private async Task<CapturedClientFrame> FrameAsync(string expectedMethod)
    {
        _windows.Check();
        var frame = await WindowFrameCapture.CaptureClientAsync(_target.Handle, Token);
        _windows.Check();
        Require(frame.Width == Width && frame.Height == Height, $"Bad frame size {frame.Width}x{frame.Height}.");
        var patch = WindowFrameCapture.SampleColorHex(frame.Png, PatchX, PatchY);
        Require(NearColor(patch, PatchColor), $"Captured {patch}, expected target patch {PatchColor}. Cover color is {CoverColor}.");
        Console.WriteLine($"  backend={frame.Method} frame={frame.Width}x{frame.Height} patch={patch} fallback={frame.FallbackReason ?? "none"}");
        if (frame.Method != expectedMethod) _missingPaths.Add($"{expectedMethod} (observed {frame.Method})");
        return frame;
    }

    private static bool NearColor(string actual, string expected) =>
        ColorScanAction.TryParseColor(actual, out var r, out var g, out var b) &&
        ColorScanAction.TryParseColor(expected, out var er, out var eg, out var eb) &&
        Math.Abs(r - er) <= 10 && Math.Abs(g - eg) <= 10 && Math.Abs(b - eb) <= 10;

    private async Task MatchAsync()
    {
        await OnceAsync(PlaybackModes.GameBackground,
            new ClickColorAction { ColorHex = PatchColor, Tolerance = 10, MinimumPixels = 4_000, TimeoutMilliseconds = 5_000 },
            new ClickImageAction { TemplateName = "Fixture", TemplatePng = _template, SimilarityPercent = 92, TimeoutMilliseconds = 5_000 });
        VerifyClicks(_events, (PatchX, PatchY), (TileX + TileWidth / 2, TileY + TileHeight / 2));
        Require(!_events.Any(e => e.Cover), "Visual click reached the foreground cover.");
        Console.WriteLine($"  Real WM_LBUTTONDOWN/UP at ({PatchX},{PatchY}) and ({TileX + TileWidth / 2},{TileY + TileHeight / 2}).");
    }

    private async Task NegativeAsync()
    {
        var missing = await ExpectAsync<TimeoutException>(() => OnceAsync(PlaybackModes.GameBackground,
            new ClickColorAction { ColorHex = CoverColor, Tolerance = 4, MinimumPixels = 500, TimeoutMilliseconds = 0 }));
        Require(missing.InnerException == null, "A capture error is not proof of a negative match.");
        using var runner = Runner(PlaybackModes.GameBackground);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = runner.RunAsync(_windows.Target, [new WaitForColorAction
            { ColorHex = CoverColor, MinimumPixels = 500, TimeoutMilliseconds = 30_000 }, new ClickAction { ClientX = 50, ClientY = 50 }],
            PlaybackRunOptions.Count(1), cancel.Token);
        try
        {
            await Task.Delay(130, Token);
            Require(!run.IsCompleted, "A missing-color wait was reported as complete.");
            cancel.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(2), Token);
        }
        finally { runner.Stop(); await run; }
        await DrainAsync();
        Require(_events.Count == 0 && !runner.IsRunning, "Missing or cancelled scan caused an input event.");
    }

    private async Task CaptureErrorsAsync()
    {
        await ExpectAsync<OperationCanceledException>(() => WindowFrameCapture.CaptureClientAsync(_target.Handle, new CancellationToken(true)));
        await ExpectAsync<VisualCaptureException>(() => WindowFrameCapture.CaptureClientAsync(IntPtr.Zero, Token));
        await ExpectAsync<ArgumentOutOfRangeException>(() => Task.FromResult(WindowFrameCapture.CropPng(_template, TileWidth, 0, 1, 1)));
        Require(_events.Count == 0, "A failed capture sent input.");
    }

    private static bool Down(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
    private static bool Released => !Down(0x26) && !Down(0x27);
    private static bool BothHeld => Down(0x26) && Down(0x27);
    private static KeyHoldAction Hold(int milliseconds) => new() { KeyName = Chord, Milliseconds = milliseconds };
    private Task DrainAsync() => Task.Delay(90, Token);

    private async Task UntilAsync(Func<bool> predicate, string operation, Task? pending = null)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate())
        {
            Token.ThrowIfCancellationRequested();
            if (pending?.IsFaulted == true) await pending;
            if (timer.ElapsedMilliseconds > 2500 || pending?.IsCompleted == true)
                throw new InvalidOperationException(operation + " was not observed.");
            await Task.Delay(6, Token);
        }
    }

    private static async Task<TException> ExpectAsync<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException expected) { return expected; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
