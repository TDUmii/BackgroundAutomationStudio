using System.Collections.Concurrent;
using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;
using static Studio.DesktopChecks.VisualKeyEvidence;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    private async Task VisualKeysAsync()
    {
        await CheckAsync("visual-bound-owner", async () =>
        {
            var other = new WindowManager().GetTarget(_cover.Handle);
            using var runner = Runner();
            var started = false;
            runner.CurrentActionChanged += (_, row) => started |= row != null;
            await ExpectAsync<InvalidOperationException>(() => runner.RunAsync(other,
                [new WaitForColorAction { HoldKeys = Chord, ColorHex = PatchColor }], PlaybackRunOptions.Count(1), Token));
            Require(!started && !_events.Any() && _cover.Foreground && _windows.Activations == 0,
                "An unbound window was allowed to start a visual workflow.");
        });

        _target.Activate();
        await UntilAsync(() => _target.Foreground, "Activate the private receiver");
        await Task.Delay(175, Token);
        await CheckAsync("visual-screen-reference", ScreenAsync);
        Require(_missingPaths.Count == 0, "The initial template must be acquired via unobstructed screen capture.");
        await CasesAsync(false);
        await CheckAsync("visual-fg-blur", () => RunVisualCaseAsync(VisualCase.Blur, false));

        await UntilAsync(() => _cover.Foreground && Released, "Cover after foreground interruption");
        await Task.Delay(180, Token);
        _windows.RequireStableCover();
        _targetActivations = _target.Activations;
        await CheckAsync("visual-covered-wgc", CoveredAsync);
        Require(_missingPaths.Count == 0, "The covered receiver must be captured via Windows.Graphics.Capture.");
        await CasesAsync(true);
        await CheckAsync("visual-bg-stop", () => RunVisualCaseAsync(VisualCase.Stop, true));
        await CheckAsync("visual-bg-resize", () => RunVisualCaseAsync(VisualCase.Resize, true));
        Require(_target.Activations == _targetActivations && _windows.Activations == 0 && _cover.Foreground && Released,
            "The background visual waits changed activation or physical keyboard state.");

        async Task CasesAsync(bool covered)
        {
            foreach (var test in new[] { VisualCase.Satisfied, VisualCase.ColorAppear, VisualCase.ImageAppear,
                VisualCase.ColorDisappear, VisualCase.ImageDisappear, VisualCase.Timeout, VisualCase.Cancel, VisualCase.Pause })
                await CheckAsync($"visual-{(covered ? "bg" : "fg")}-{test}", () => RunVisualCaseAsync(test, covered));
        }
    }

    internal static IReadOnlyList<AutomationAction> VisualScript(VisualCase test, byte[] template)
    {
        const int poll = 180;
        var timeout = test == VisualCase.Timeout ? 2400 : 12_000;
        WaitForColorAction Color(bool disappear, bool absent = false) => new()
        {
            HoldKeys = Chord, ColorHex = absent ? CoverColor : PatchColor, Tolerance = 10, MinimumPixels = 4000,
            RegionX = 54, RegionY = 105, RegionWidth = 124, RegionHeight = 90,
            WaitForDisappear = disappear, PollIntervalMilliseconds = poll, TimeoutMilliseconds = timeout
        };
        WaitForImageAction Tile(bool disappear, bool absent = false) => new()
        {
            HoldKeys = Chord, TemplateName = "Private cue", TemplatePng = template, SimilarityPercent = 92,
            RegionX = absent ? 54 : TileX, RegionY = TileY, RegionWidth = TileWidth, RegionHeight = TileHeight,
            WaitForDisappear = disappear, PollIntervalMilliseconds = poll, TimeoutMilliseconds = timeout
        };
        // The final WAIT is an observable canary, with no side effects even on a bad advance.
        var canary = new WaitAction { Milliseconds = 30 };
        AutomationAction[] actions = test == VisualCase.Satisfied
            ? [Color(false), Tile(false), Color(true, true), Tile(true, true), canary]
            : [Image(test) ? Tile(Disappear(test)) : Color(Disappear(test), test == VisualCase.Timeout), canary];
        var parser = new ScriptParser();
        var script = parser.Serialize(actions);
        var parsed = parser.Parse(script);
        Require(parsed.IsValid && parsed.Actions.Count == actions.Length && parser.Serialize(parsed.Actions) == script &&
            parsed.Actions.SkipLast(1).All(row => row is IVisualKeyWait { HoldKeys: Chord }),
            "The visual fixture lost its HOLD chord or changed during the script round trip.");
        return parsed.Actions;
    }

    private async Task RunVisualCaseAsync(VisualCase test, bool covered)
    {
        var cue = new VisualCue(test != VisualCase.Satisfied && !Disappear(test));
        var probe = new VisualProbe(this, cue, covered, Interrupt(test));
        var steps = VisualScript(test, _template);
        var started = new ConcurrentQueue<AutomationAction>();
        var mode = covered ? PlaybackModes.GameBackground : PlaybackModes.GameForeground;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var runner = new BackgroundAutomationRunner(_windows, () => mode, visualMatching: probe);
        var completed = false;
        var paused = false;
        runner.CurrentActionChanged += (_, row) =>
        {
            if (row == null) return;
            _windows.Check();
            started.Enqueue(row);
        };
        runner.StatusChanged += (_, text) =>
        {
            completed |= text.StartsWith("Delivery finished", StringComparison.Ordinal) ||
                text.StartsWith("Game macro completed", StringComparison.Ordinal) ||
                text.StartsWith("Đã hoàn tất macro game", StringComparison.Ordinal) || text.StartsWith("Đã gửi xong", StringComparison.Ordinal);
            paused |= text.Contains("paused during an action", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("tạm dừng giữa thao tác", StringComparison.OrdinalIgnoreCase);
        };
        _target.ShowCue(cue);
        Task? run = null;
        try
        {
            await Task.Delay(70, Token);
            await CheckCuePixelsAsync(cue, covered);
            var clock = Stopwatch.StartNew();
            run = runner.RunAsync(_windows.Target, steps, PlaybackRunOptions.Count(1), cancellation.Token);
            if (Interrupt(test))
            {
                // A real positive result is waiting to return from the matcher. The runner
                // must let go even if the native call does not acknowledge cancellation.
                await Task.WhenAny(probe.Pending, run).WaitAsync(TimeSpan.FromSeconds(10), Token);
                if (run.IsCompleted) await run;
                Require(!run.IsCompleted && probe.Pending.IsCompleted && cue.Phase == 1 && (covered ? Released : BothHeld),
                    "The visual wait did not hold the chord during a pending positive match.");
                switch (test)
                {
                    case VisualCase.Cancel: cancellation.Cancel(); break;
                    case VisualCase.Stop: runner.Stop(); break;
                    case VisualCase.Pause: runner.Pause(); runner.Resume(); break;
                    case VisualCase.Blur: _cover.Activate(); break;
                    case VisualCase.Resize: _windows.Check(); _target.ShrinkCoveredReceiver(); break;
                }
                var limit = run.WaitAsync(TimeSpan.FromMilliseconds(2500), Token);
                if (test is VisualCase.Blur or VisualCase.Resize)
                {
                    var error = await ExpectAsync<InvalidOperationException>(() => limit);
                    Require(test == VisualCase.Blur
                        ? error.GetType().Name == "GameInputInterruptedException" &&
                            error.GetType().GetProperty("ManualPause")?.GetValue(error) is false
                        : error.Message.Contains("moved or resized", StringComparison.OrdinalIgnoreCase) ||
                            error.Message.Contains("di chuyển hoặc đổi kích thước", StringComparison.OrdinalIgnoreCase),
                        "The interruption reason did not match the injected focus or geometry change.");
                }
                else await limit;
                await UntilAsync(() => Released && _events.Count(e => e.Arrow && e.KeyUp) == 2,
                    "Both arrow releases while the valid image result is still withheld");
                Require(!probe.Returned.IsCompleted, "Release waited for the pending scan to return.");
                probe.AllowReturn();
                await probe.Returned.WaitAsync(TimeSpan.FromSeconds(2), Token);
            }
            else if (test == VisualCase.Timeout)
            {
                var error = await ExpectAsync<TimeoutException>(() => run);
                Require(error.InnerException == null && clock.ElapsedMilliseconds >= 2250 &&
                    (error.Message.Contains("Last valid frame", StringComparison.OrdinalIgnoreCase) ||
                     error.Message.Contains("Khung hợp lệ cuối", StringComparison.OrdinalIgnoreCase)),
                    "A capture failure or early expiry cannot prove timeout on a real missing color.");
            }
            else await run;

            await DrainAsync();
            Require(!runner.IsRunning && !runner.IsPaused && Released && completed == Complete(test) &&
                paused == (test == VisualCase.Pause), "The visual wait reported a false completion or leaked running state.");
            var rows = started.ToArray();
            Require(rows.SequenceEqual(Complete(test) ? steps : steps.SkipLast(1)), "Unexpected row order or execution after a failed wait.");
            var scans = probe.Scans.ToArray();
            VisualKeyEvidence.Verify(test, covered, _events, cue, scans,
                rows.Count(row => row is IVisualKeyWait), rows.Contains(steps[^1]));
            if (test != VisualCase.Blur)
                await CheckCuePixelsAsync(cue, covered, test == VisualCase.Resize ? Width - 7 : Width);
            Require(cue.Prints == 0 && (!covered || _target.Activations == _targetActivations),
                "The receiver used a print fallback or was unexpectedly activated.");
            Console.WriteLine($"  {(covered ? "WGC" : "Screen")} scans={scans.Length} held_scans={scans.Count(s => s.Phase == 1)} " +
                $"chords={cue.Presses} ups={_events.Count(e => e.KeyUp)} next_row={rows.Contains(steps[^1])} print_fallbacks={cue.Prints}");
        }
        finally
        {
            runner.Stop();
            probe.AllowReturn();
            if (run is { IsCompleted: false }) await run.WaitAsync(TimeSpan.FromSeconds(3));
            if (_target.Owned) _target.ShowCue(null);
        }
    }

    private void VerifyFixtureSurface(bool covered)
    {
        _windows.Check();
        var expected = covered ? _cover : _target;
        Require(expected.Foreground, "The fixture foreground changed during visual matching.");
        foreach (var point in new[] { new POINT(PatchX, PatchY), new POINT(TileX + 40, TileY + 38) })
        {
            var screen = point;
            Require(NativeMethods.ClientToScreen(_target.Handle, ref screen) && NativeMethods.WindowFromPoint(screen) == expected.Handle,
                "The color or image region was not under the expected private window.");
        }
    }

    private async Task CheckCuePixelsAsync(VisualCue cue, bool covered, int width = Width)
    {
        VerifyFixtureSurface(covered);
        var frame = await WindowFrameCapture.CaptureClientAsync(_target.Handle, Token);
        VerifyFixtureSurface(covered);
        Require(frame.Width == width && frame.Height == Height &&
            frame.Method == (covered ? "Windows.Graphics.Capture" : "Screen") && frame.FallbackReason == null,
            $"Expected the private {(covered ? "WGC" : "screen")} frame. Received {frame.Width}x{frame.Height} via {frame.Method}.");
        var color = WindowFrameCapture.SampleColorHex(frame.Png, PatchX, PatchY);
        var tile = WindowFrameCapture.SampleColorHex(frame.Png, TileX + 3, TileY + 3);
        Require(NearColor(color, cue.Visible ? PatchColor : "#12283C") && NearColor(tile, cue.Visible ? "#267FA8" : "#12283C"),
            "The fixture did not display the expected color and image state before or after the hold.");
    }

    /// <summary>Observe production matching directly. Never manufacture a match, miss, frame or key.</summary>
    private sealed class VisualProbe(LiveChecks owner, VisualCue cue, bool covered, bool interrupt) : IVisualMatchingService
    {
        private readonly VisualMatchingService _actual = new();
        private readonly TaskCompletionSource _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ConcurrentQueue<VisualScan> Scans = new();
        internal Task Pending => _pending.Task;
        internal Task Returned => _returned.Task;
        internal void AllowReturn() => _allow.TrySetResult();

        public VisualMatchResult Find(IntPtr hwnd, byte[] png, int x, int y, int w, int h, double threshold) =>
            throw new InvalidOperationException("The runner lost the image cancellation token.");

        public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int pixels, int x, int y, int w, int h) =>
            throw new InvalidOperationException("The runner lost the color cancellation token.");

        public VisualMatchResult Find(IntPtr hwnd, byte[] png, int x, int y, int w, int h, double threshold,
            CancellationToken token, double sx = 1, double sy = 1) =>
            Observe(hwnd, true, token, () => _actual.Find(hwnd, png, x, y, w, h, threshold, token, sx, sy));

        public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int pixels, int x, int y, int w, int h,
            CancellationToken token) =>
            Observe(hwnd, false, token, () => _actual.FindColor(hwnd, color, tolerance, pixels, x, y, w, h, token));

        private VisualMatchResult Observe(IntPtr hwnd, bool image, CancellationToken token, Func<VisualMatchResult> measure)
        {
            token.ThrowIfCancellationRequested();
            Require(token.CanBeCanceled && hwnd == owner._target.Handle, "The visual worker is not bound to the private target.");
            owner.VerifyFixtureSurface(covered);
            var phase = cue.Phase;
            var measured = measure();
            token.ThrowIfCancellationRequested();
            owner.VerifyFixtureSurface(covered);
            Require(cue.Prints == 0, "A print fallback cannot authorize a visual-key action.");
            Require(cue.Phase == phase && measured.Observation is { } observation &&
                observation.MeetsThreshold == measured.Found && (image ? observation.RequiredSimilarity != null : observation.RequiredPixels != null),
                "Missing or inconsistent visual evidence from the production matcher.");
            Scans.Enqueue(new VisualScan(image, measured.Found, phase, BothHeld, Released));
            if (interrupt && phase == 1 && measured.Found)
            {
                _pending.TrySetResult();
                try
                {
                    // Bound the test barrier even if the controlling dispatcher stalls.
                    if (!_allow.Task.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Late-frame barrier expired.");
                }
                finally { _returned.TrySetResult(); }
            }
            return measured;
        }
    }
}
