using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

internal static class QuietSelfChecks
{
    internal static void Run(string[] ordinary, string path, string hash, string session)
    {
        int rejected = 0;
        void Reject(Action test)
        {
            try { test(); }
            catch (Exception error) when (error is ArgumentException or CheckFailure) { rejected++; return; }
            throw new CheckFailure("quiet-accepted-negative-control");
        }

        var quiet = Plan.Parse(["--live", "--quiet", "--mode", "background", "--exe", path, "--sha256", hash,
            "--language", "vi", "--iterations", "10"])!;
        Require(quiet is { Quiet: true, Background: true, Iterations: 10 } &&
            quiet.Engine == PlaybackModes.GameBackground && !Plan.Parse(ordinary)!.Quiet &&
            Plan.Parse([.. ordinary, "--quiet"])!.Quiet, "quiet-cli");
        Require(quiet.Confirmations == 1 && Plan.Parse([.. ordinary, "--quiet", "--confirmations", "5"])!.Confirmations == 5,
            "quiet-confirmation-cli");
        Reject(() => Plan.Parse([.. ordinary, "--confirmations", "2"]));
        foreach (var invalid in new[] { "-1", "0", "6", "2.5", "NaN", "3 ", " 3" })
            Reject(() => Plan.Parse([.. ordinary, "--quiet", "--confirmations", invalid]));
        Reject(() => Plan.Parse([.. ordinary, "--quiet", "--confirmations", "2", "--confirmations", "2"]));
        Require(Plan.Parse(["--live", "--mode", "foreground", "--exe", path, "--sha256", hash])
            is { Quiet: false, Background: false }, "ordinary-foreground-changed");
        var pid = Environment.ProcessId == 17 ? 18 : 17;
        var child = quiet.Child(session, pid, 19);
        Require(!child.UseShellExecute && child.FileName == path && child.ArgumentList.SequenceEqual(
            ["--practice-room-quiet", session, pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "19", "vi"]),
            "quiet-child-contract");
        var activation = PracticeActivation.Parse(child.ArgumentList.ToArray());
        Require(activation is { Quiet: true, Vietnamese: true } && activation.Arguments().SequenceEqual(child.ArgumentList) &&
            PracticeActivation.Parse(Plan.Parse(ordinary)!.Child(session, pid, 19).ArgumentList.ToArray()) is { Quiet: false } &&
            PracticeActivation.Parse([.. child.ArgumentList, "extra"]) == null &&
            PracticeActivation.Parse(["--practice-room-quiet", session, "0", "19", "vi"]) == null &&
            PracticeActivation.Parse(["--practice-room-quiet", session, pid.ToString(), "invalid", "vi"]) == null,
            "quiet-child-parser");
        foreach (var input in new string[][]
        {
            ["--quiet"], ["--headless", "--quiet"], ["--live", "--quiet", "--exe", path, "--sha256", hash],
            ["--inspect", "--quiet", "--exe", path, "--sha256", hash],
            ["--live", "--quiet", "--mode", "foreground", "--exe", path, "--sha256", hash],
            ["--live", "--mode", "foreground", "--exe", path, "--sha256", hash, "--quiet"],
            [.. ordinary, "--quiet", "--quiet"], [.. ordinary, "--quiet", "--mode", "foreground"],
            [.. ordinary, "--quiet", "--key", "R"], [.. ordinary, "--quiet", "--pid", "42"],
            [.. ordinary, "--quiet", "--script", "WAIT 500"], [.. ordinary, "--quiet", "--language"],
            [.. ordinary, "--quiet", "--iterations", "-1"]
        }) Reject(() => Plan.Parse(input));
        Reject(() => (quiet with { Background = false }).Child(session, pid, 19));

        var roomBox = new Client(-840, -100, 720, 448);
        var coverBox = new Client(-846, -106, 732, 460);
        var room = new QuietSurface(20, 100, 101, 0, QuietSurface.Passive, true, true, false, true, true, roomBox, roomBox);
        var guard = new QuietSurface(30, 200, 201, 0, QuietSurface.Passive, false, true, false, true, true, coverBox, coverBox);
        void Check(QuietSurface a, QuietSurface b, int foreground = 60, int above = 30, int below = 20, int tail = 10) =>
            QuietSurface.Confirm(a, b, foreground, above, below, tail, 10);
        Check(room, guard);
        Check(room, guard, foreground: 61); // Ordinary app changes are permitted.
        Check(room, guard, foreground: 0);
        foreach (var bad in new[]
        {
            room with { Enabled = false }, room with { Visible = false }, room with { Minimized = true },
            room with { Extended = 0 }, room with { Extended = QuietSurface.Passive | 8 },
            room with { Extended = QuietSurface.Passive | 0x40000 }, room with { Owner = 15 },
            room with { Tagged = false }, room with { Root = false }, room with { Pid = 0 },
            room with { Thread = 0 }, room with { Thread = guard.Thread }, room with { Pid = guard.Pid },
            room with { Hwnd = guard.Hwnd }, room with { Outer = roomBox with { X = -850 } },
            room with { Content = roomBox with { Width = 721 } }
        }) Reject(() => Check(bad, guard));
        foreach (var bad in new[]
        {
            guard with { Enabled = true }, guard with { Visible = false }, guard with { Owner = 77 },
            guard with { Extended = NativeMethods.WsExNoActivate }, guard with { Extended = NativeMethods.WsExToolWindow },
            guard with { Tagged = false }, guard with { Content = coverBox with { Width = 725 } }
        }) Reject(() => Check(room, bad));
        Reject(() => Check(room, guard, foreground: 20));
        Reject(() => Check(room, guard, foreground: 30));
        Reject(() => Check(room, guard, above: 40));
        Reject(() => Check(room, guard, below: 40));
        Reject(() => Check(room, guard, tail: 11));

        var target = new WindowTarget { LastKnownHwnd = 20, ProcessId = 100, ProcessName = "Room",
            WindowClassName = "Room", WindowTitle = PracticeRoomProject.WindowTitle(session, true) };
        IReadOnlyList<AutomationAction> Fixture() => PracticeRoomProject.Create(target, PlaybackModes.GameBackground, true).Actions;
        QuietEvidence.Literal(Fixture());
        var guarded = Fixture();
        foreach (var i in new[] { 1, 4, 5 }) ((ColorScanAction)guarded[i]).Confirmations = 3;
        QuietEvidence.Literal(guarded, 3);
        Reject(() => QuietEvidence.Literal(guarded));
        Reject(() => QuietEvidence.Literal(guarded, 0));
        var streak = new Evidence(guarded);
        streak.Advance(guarded[0]);
        streak.Advance(guarded[1]);
        streak.Match(PracticeRoom.Ready, true);
        streak.Match(PracticeRoom.Ready, true);
        Reject(() => streak.Advance(guarded[2]));
        streak.Match(PracticeRoom.Ready, false);
        streak.Match(PracticeRoom.Ready, true);
        Reject(() => streak.Advance(guarded[2]));
        streak.Match(PracticeRoom.Ready, true);
        streak.Match(PracticeRoom.Ready, true);
        Require(streak.Streak(2) == 3, "quiet-streak-reset");
        streak.Advance(guarded[2]);
        ((ColorScanAction)guarded[2]).Confirmations = 2;
        Reject(() => QuietEvidence.Literal(guarded, 3));
        Reject(() => new Evidence(guarded));
        foreach (var alter in new Action<IReadOnlyList<AutomationAction>>[]
        {
            actions => ((KeyPressAction)actions[0]).KeyName = "LEFT",
            actions => ((WaitForColorAction)actions[1]).RegionX++,
            actions => ((WaitForColorAction)actions[2]).HoldKeys = "UP",
            actions => ((WaitForColorAction)actions[2]).PollIntervalMilliseconds++,
            actions => ((DragAction)actions[3]).Waypoints = [new(499, 238, 242), new(1000, 384, 308)],
            actions => ((DragAction)actions[3]).HeldKeys = "R",
            actions => ((ClickColorAction)actions[4]).OffsetX = 1,
            actions => ((ClickColorAction)actions[4]).RightClick = true,
            actions => ((WaitForColorAction)actions[5]).MinimumPixels++,
            actions => actions[5].DelayBefore = 1,
            actions => actions[1].Enabled = false
        })
        {
            var rows = Fixture();
            alter(rows);
            Reject(() => QuietEvidence.Literal(rows));
        }
        Reject(() => QuietEvidence.Literal(Fixture().Skip(1).ToArray()));

        foreach (var scale in new[] { 1, 2 })
        foreach (var sample in new[]
        {
            (2, PracticeRoom.Ready, "#657D94", true),
            (2, PracticeRoom.Green, PracticeRoom.Green, false),
            (3, PracticeRoom.Ready, "#657D94", false), (3, PracticeRoom.Green, "#657D94", true),
            (5, PracticeRoom.Green, "#657D94", false), (5, PracticeRoom.Green, PracticeRoom.Amber, true),
            (6, PracticeRoom.Green, PracticeRoom.Amber, false), (6, PracticeRoom.Green, PracticeRoom.Green, true)
        })
        {
            var (index, gate, lamp, success) = sample;
            var frame = Frame(gate, lamp, scale);
            var row = (ColorScanAction)Fixture()[index - 1];
            var match = VisualMatchingService.FindColorInPng(frame.Png, row.ColorHex, row.Tolerance,
                row.MinimumPixels * scale * scale, row.RegionX * scale, row.RegionY * scale,
                row.RegionWidth * scale, row.RegionHeight * scale);
            Require(match.Found == success, "quiet-test-raster");
            QuietEvidence.VerifyFrame(frame, index, match);
            Reject(() => QuietEvidence.VerifyFrame(frame with { Method = "PrintWindow" }, index, match));
            Reject(() => QuietEvidence.VerifyFrame(frame with { Method = "Screen" }, index, match));
            Reject(() => QuietEvidence.VerifyFrame(frame with { FallbackReason = "test" }, index, match));
            Reject(() => QuietEvidence.VerifyFrame(frame with { Width = 321 }, index, match));
            Reject(() => QuietEvidence.VerifyFrame(frame, index, match with { Found = !success }));
            Reject(() => QuietEvidence.VerifyFrame(frame, index, match with { Observation = null }));
            Reject(() => QuietEvidence.VerifyFrame(Frame("#010203", lamp, scale), index, match));
            if (index == 5 && success)
                Reject(() => QuietEvidence.VerifyFrame(frame, index, match with { CenterX = 0 }));
        }
        foreach (var mode in new[] { PlaybackModes.GameForeground, PlaybackModes.Automatic, PlaybackModes.Win32Messages, PlaybackModes.GameBackground })
        {
            using var runner = new BackgroundAutomationRunner(new NeverResolve(), () => mode, null, null, allowForegroundRecovery: false);
            var invalid = new WindowTarget { IsPractice = mode != PlaybackModes.GameBackground };
            try { runner.RunAsync(invalid, Fixture(), PlaybackRunOptions.Count(1)).GetAwaiter().GetResult(); }
            catch (InvalidOperationException e) when (e.Message == "Passive delivery requires a background practice room.")
            { rejected++; continue; }
            throw new CheckFailure("quiet-runner-accepted-invalid-target");
        }
        Console.WriteLine($"PASS quiet_contracts=child,passive-only,identity,cover,z-order,literal-plan,wgc-cues rejected={rejected} inputs=0");
    }

    private static CapturedClientFrame Frame(string signal, string lamp, int scale)
    {
        using var mat = new Mat(448 * scale, 720 * scale, MatType.CV_8UC3, Scalar.Black);
        static Scalar Color(string hex)
        {
            Require(ColorScanAction.TryParseColor(hex, out var r, out var g, out var b), "quiet-test-color");
            return new Scalar(b, g, r);
        }
        Cv2.Rectangle(mat, new Rect(581 * scale, 127 * scale, 72 * scale, 22 * scale), Color(signal), -1);
        Cv2.Circle(mat, new Point(618 * scale, 288 * scale), 22 * scale, Color(lamp), -1);
        return new CapturedClientFrame(mat.ImEncode(".png"), mat.Width, mat.Height, "Windows.Graphics.Capture");
    }

    private sealed class NeverResolve : IWindowManager
    {
        private static Exception Unexpected() => new CheckFailure("quiet-headless-tried-to-resolve");
        public WindowTarget GetTarget(IntPtr hwnd) => throw Unexpected();
        public IntPtr Resolve(WindowTarget target) => throw Unexpected();
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw Unexpected();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => throw Unexpected();
        public void Activate(IntPtr hwnd) => throw Unexpected();
        public bool IsPointInsideTarget(IntPtr hwnd, POINT point) => throw Unexpected();
    }
}
