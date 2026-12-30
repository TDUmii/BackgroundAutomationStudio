using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

/// <summary>Do not accept an arbitrary project, including one from disk. Check the small
/// in-source practice plan before input, then verify the runner visited it in order.</summary>
internal sealed class Evidence
{
    private readonly IReadOnlyList<AutomationAction> _steps;
    private int _step;
    private int _matches;
    private readonly int[] _streaks = new int[7];
    internal int Streak(int step) => _streaks[step];
    private bool _negativeGate;
    internal int Step => Volatile.Read(ref _step);
    internal int Scans { get; private set; }
    internal int ExpectedCount => _steps.Count;

    internal Evidence(IReadOnlyList<AutomationAction> steps)
    {
        _steps = steps;
        Require(steps.Count == 6 && steps.All(step => step.Enabled && step.DelayBefore == 0) &&
            steps[0] is KeyPressAction { KeyName: "R" } &&
            steps[1] is WaitForColorAction { HoldKeys: null, WaitForDisappear: false, ColorHex: PracticeRoom.Ready } &&
            steps[2] is WaitForColorAction { HoldKeys: "RIGHT", WaitForDisappear: false, ColorHex: PracticeRoom.Green } &&
            steps[3] is DragAction { Milliseconds: 1500, HeldKeys: null, ContinueKeys: false, KeyChanges: null, Waypoints.Count: 2 } &&
            steps[4] is ClickColorAction { ColorHex: PracticeRoom.Amber, RightClick: false, OffsetX: 0, OffsetY: 0 } &&
            steps[5] is WaitForColorAction { HoldKeys: null, WaitForDisappear: false, ColorHex: PracticeRoom.Green }, "unexpected-plan");
        var drag = (DragAction)steps[3];
        for (var i = 0; i < PracticeRoom.Route.Count; i++)
        {
            var expected = PracticeRoom.Route[i];
            var (x, y) = DragPath.PositionAt(drag, i * 500);
            Require(x == expected.X && y == expected.Y, "unexpected-curve");
        }
        foreach (var i in new[] { 1, 2, 4, 5 })
        {
            var scan = (ColorScanAction)steps[i];
            Require(scan.Confirmations is >= 1 and <= 5 && (i != 2 || scan.Confirmations == 1), "unexpected-confirmations");
            var center = i < 3 ? PracticeRoom.Signal : PracticeRoom.Lamp;
            Require(scan.RegionX + scan.RegionWidth / 2 == center.X && scan.RegionY + scan.RegionHeight / 2 == center.Y &&
                scan.RegionWidth == (i < 3 ? 86 : 58) && scan.RegionHeight == (i < 3 ? 36 : 58) &&
                scan.Tolerance is >= 0 and <= 9 && scan.MinimumPixels is >= 240 and <= 300 &&
                scan.TimeoutMilliseconds is > 0 and <= 12000 && scan.PollIntervalMilliseconds is >= 50 and <= 150,
                "unexpected-scan");
        }
    }

    internal void Advance(AutomationAction action)
    {
        var i = Step;
        Require(i < _steps.Count && ReferenceEquals(_steps[i], action), "unexpected-step-order");
        if (i is 2 or 3 or 5) Require((_matches & (1 << i)) != 0, "missing-matched-step");
        Volatile.Write(ref _step, i + 1);
    }

    internal void Match(string color, bool found)
    {
        var step = Step;
        Require(step is 2 or 3 or 5 or 6 && _steps[step - 1] is ColorScanAction scan &&
            string.Equals(color, scan.ColorHex, StringComparison.Ordinal), "unexpected-match");
        Scans++;
        if (step == 3 && !found) _negativeGate = true;
        // Prove every required observation independently of the runner. Reset on a
        // miss so an earlier completed streak cannot authorize a later failed scan.
        _streaks[step] = found ? _streaks[step] + 1 : 0;
        if (step == 3 && found) Require(_negativeGate, "gate-already-open");
        var needed = ((ColorScanAction)_steps[step - 1]).Confirmations;
        if (_streaks[step] >= needed) _matches |= 1 << step;
        else _matches &= ~(1 << step);
    }

    internal void Finish()
    {
        Require(Step == 6 && _negativeGate && _matches == ((1 << 2) | (1 << 3) | (1 << 5) | (1 << 6)),
            "incomplete-visual-proof");
    }

    internal static void ConfirmWitness(CapturedClientFrame frame, bool background, bool complete)
    {
        Require(frame.Method == (background ? "Windows.Graphics.Capture" : "Screen"), "unexpected-capture-backend");
        Require(frame.Width > 0 && frame.Height > 0, "empty-client");
        // Sample broad flat interiors away from the checkmark and the antialiased edges.
        string Color(int x, int y) => WindowFrameCapture.SampleColorHex(frame.Png,
            (int)Math.Round(x * (double)frame.Width / PracticeRoom.Width),
            (int)Math.Round(y * (double)frame.Height / PracticeRoom.Height));
        Require(Close(Color(590, 138), complete ? PracticeRoom.Green : PracticeRoom.Ready), "gate-witness");
        Require(Close(Color(604, 289), complete ? PracticeRoom.Green : "#657D94"), "beacon-witness");
    }

    internal static bool Close(string actual, string expected) =>
        ColorScanAction.TryParseColor(actual, out var r, out var g, out var b) &&
        ColorScanAction.TryParseColor(expected, out var er, out var eg, out var eb) &&
        Math.Abs(r - er) <= 9 && Math.Abs(g - eg) <= 9 && Math.Abs(b - eb) <= 9;
}

/// <summary>Observe the real matcher without replacing its capture or matching algorithms.</summary>
internal sealed class ObservedMatcher(PrivateWindows windows, Evidence proof) : IVisualMatchingService
{
    private readonly VisualMatchingService _actual = new();

    public VisualMatchResult Find(IntPtr hwnd, byte[] png, int x, int y, int w, int h, double threshold) =>
        throw new CheckFailure("unexpected-image-action");

    public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int minimumPixels, int x, int y, int w, int h) =>
        throw new CheckFailure("missing-observation-token");

    public VisualMatchResult FindColor(IntPtr hwnd, string color, int tolerance, int minimumPixels,
        int x, int y, int w, int h, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        windows.CheckTarget(hwnd);
        var match = _actual.FindColor(hwnd, color, tolerance, minimumPixels, x, y, w, h, token);
        token.ThrowIfCancellationRequested();
        windows.CheckTarget(hwnd);
        proof.Match(color, match.Found);
        return match;
    }
}
