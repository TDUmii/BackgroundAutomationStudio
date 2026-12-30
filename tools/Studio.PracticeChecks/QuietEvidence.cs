using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

/// <summary>The observation and the match must refer to the very same WGC pixels.
/// Never use desktop capture or PrintWindow as a quiet-mode fallback.</summary>
internal sealed class QuietEvidence(QuietWindows windows, Evidence proof, IReadOnlyList<AutomationAction> steps)
    : IVisualMatchingService
{
    internal int Frames { get; private set; }

    internal static void Literal(IReadOnlyList<AutomationAction> steps, int confirmations = 1)
    {
        Require(confirmations is >= 1 and <= 5 && steps.Count == 6 && steps.All(row => row.Enabled && row.DelayBefore == 0) &&
            steps[0] is KeyPressAction { KeyName: "R" } &&
            steps[1] is WaitForColorAction { HoldKeys: null, WaitForDisappear: false, ColorHex: "#68A5FF" } &&
            steps[2] is WaitForColorAction { HoldKeys: "RIGHT", WaitForDisappear: false, ColorHex: "#46E6A1" } &&
            steps[3] is DragAction
            {
                StartX: 93, StartY: 293, EndX: 523, EndY: 251, Milliseconds: 1500,
                HeldKeys: null, ContinueKeys: false, KeyChanges: null,
                Waypoints: [{ AtMilliseconds: 500, ClientX: 238, ClientY: 242 },
                    { AtMilliseconds: 1000, ClientX: 384, ClientY: 308 }]
            } &&
            steps[4] is ClickColorAction { ColorHex: "#FFB53E", OffsetX: 0, OffsetY: 0, RightClick: false } &&
            steps[5] is WaitForColorAction { HoldKeys: null, WaitForDisappear: false, ColorHex: "#46E6A1" },
            "quiet-nonliteral-plan");
        foreach (var i in new[] { 1, 2, 4, 5 })
        {
            var scan = (ColorScanAction)steps[i];
            Require(scan.Confirmations == (i == 2 ? 1 : confirmations), "quiet-confirmations");
            var expected = i switch
            {
                1 => (574, 120, 86, 36, 9, 240, 9000, 120),
                2 => (574, 120, 86, 36, 9, 240, 12000, 100),
                4 => (589, 259, 58, 58, 8, 300, 6000, 120),
                _ => (589, 259, 58, 58, 9, 300, 6000, 120)
            };
            Require((scan.RegionX, scan.RegionY, scan.RegionWidth, scan.RegionHeight, scan.Tolerance,
                scan.MinimumPixels, scan.TimeoutMilliseconds, scan.PollIntervalMilliseconds) == expected, "quiet-scan-plan");
        }
    }

    internal static async Task<CapturedClientFrame> CaptureAsync(QuietWindows windows, CancellationToken token) =>
        (await CaptureObservationAsync(windows, token).ConfigureAwait(false)).Frame;

    // Preserve the production pixel timestamp through PNG encoding and the independent
    // evidence check. Starting the 500 ms click budget before WGC delivers pixels would
    // reject fresh frames on a cold GPU. Starting it after verification would mask stale ones.
    private static async Task<(CapturedClientFrame Frame, long ReadyAt)> CaptureObservationAsync(
        QuietWindows windows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        windows.Check();
        var target = CaptureTarget.Read(windows.Room);
        Require(target.ProcessId == windows.Target.ProcessId && target.ThreadId == windows.Target.WindowThreadId &&
            new Client(target.X, target.Y, target.Width, target.Height) == windows.Bounds, "quiet-capture-binding");
        using var frame = await WindowFrameCapture.RunBoundedAsync(async ct =>
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new CheckFailure("quiet-wgc-platform");
            windows.Check();
            var attempt = new CaptureAttempt();
            // The shipping WGC backend creates the frame pool against the verified HWND
            // and explicitly disables cursor capture. No screen or print route is reachable.
            var pixels = await GraphicsWindowCapture.AcquireAsync(target, attempt, ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                target.AssertUnchanged();
                windows.Check();
                VisionImage.RequireContent(pixels);
                return new CapturedPixels(pixels, "Windows.Graphics.Capture") { WgcRetries = attempt.Retries };
            }
            catch { pixels.Dispose(); throw; }
        }, TimeSpan.FromSeconds(6), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        windows.Check();
        Require(frame.Image.Width == windows.Bounds.Width && frame.Image.Height == windows.Bounds.Height, "quiet-frame-size");
        return (new CapturedClientFrame(VisionImage.Encode(frame.Image), frame.Image.Width, frame.Image.Height, frame.Method),
            frame.ReadyAt);
    }

    public VisualMatchResult Find(IntPtr hwnd, byte[] template, int x, int y, int width, int height, double threshold) =>
        throw new CheckFailure("quiet-image-forbidden");

    public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int pixels,
        int x, int y, int width, int height) => throw new CheckFailure("quiet-token-missing");

    public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int pixels,
        int x, int y, int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Require(token.CanBeCanceled && windows.Room == hwnd && proof.Step is 2 or 3 or 5 or 6, "quiet-unexpected-request");
        windows.Check();
        var step = proof.Step;
        var request = (ColorScanAction)ClientGeometry.Adapt(steps[step - 1], windows.Target,
            windows.Bounds.Width, windows.Bounds.Height);
        Require((request.ColorHex, request.Tolerance, request.MinimumPixels, request.RegionX, request.RegionY,
            request.RegionWidth, request.RegionHeight) == (color, tolerance, pixels, x, y, width, height), "quiet-request-mismatch");
        CapturedClientFrame frame;
        long readyAt;
        try { (frame, readyAt) = CaptureObservationAsync(windows, token).GetAwaiter().GetResult(); }
        catch (VisualCaptureException)
        {
            // A production wait may retry a failed precheck. The acceptance suite
            // must not silently discard an unusable observation and pass on retry.
            throw new CheckFailure("quiet-unusable-wgc-frame");
        }
        var match = VisualMatchingService.FindColorInPng(frame.Png, color, tolerance, pixels, x, y, width, height, token)
            with { SourceFrame = (frame.Width, frame.Height, readyAt) };
        VerifyFrame(frame, step, match);
        token.ThrowIfCancellationRequested();
        windows.Check();
        Require(step == proof.Step, "quiet-stale-visual-result");
        proof.Match(color, match.Found);
        Frames++;
        return match;
    }

    internal static void VerifyFrame(CapturedClientFrame frame, int step, VisualMatchResult match)
    {
        Require(frame.Method == "Windows.Graphics.Capture" && frame.FallbackReason == null &&
            frame.Width is >= 320 and <= 8192 && frame.Height is >= 180 and <= 8192 &&
            step is 2 or 3 or 5 or 6, "quiet-unexpected-backend");
        Require(match.Observation is { RequiredPixels: > 0 } observation && observation.MeetsThreshold == match.Found,
            "quiet-inconsistent-match");
        using var png = VisionImage.Decode(frame.Png);
        Require(png.Width == frame.Width && png.Height == frame.Height, "quiet-raster-size");
        string At(int x, int y)
        {
            var point = png.At<OpenCvSharp.Vec3b>((int)Math.Round(y * (double)frame.Height / 448),
                (int)Math.Round(x * (double)frame.Width / 720));
            return $"#{point.Item2:X2}{point.Item1:X2}{point.Item0:X2}";
        }
        var blue = Evidence.Close(At(590, 138), PracticeRoom.Ready);
        var green = Evidence.Close(At(590, 138), PracticeRoom.Green);
        var lamp = At(604, 289);
        var idle = Evidence.Close(lamp, "#657D94");
        var amber = Evidence.Close(lamp, PracticeRoom.Amber);
        var lit = Evidence.Close(lamp, PracticeRoom.Green);
        // Step 2 may initially see the previous iteration's green finish, step 5
        // the pre-drag lamp, and step 6 the last amber frame while messages drain.
        Require(step switch
        {
            2 => match.Found ? blue && idle : green && lit,
            3 => idle && (match.Found ? green : blue),
            5 => green && (match.Found ? amber : idle),
            6 => green && (match.Found ? lit : amber),
            _ => false
        }, "quiet-frame-state");
        if (match.Found && step == 5)
        {
            var hit = new PracticePoint(match.CenterX * 720d / frame.Width, match.CenterY * 448d / frame.Height);
            Require(hit.Near(PracticeRoom.Lamp, 18), "quiet-off-beacon-click");
        }
    }
}
