using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

internal static class SelfChecks
{
    private const string Id = "4c236c19173d43859e76ec9bd16326ac";
    private const string Path = @"D:\Release\BackgroundAutomationStudio.exe";
    private static readonly string Digest = new('1', 64);

    internal static void Run()
    {
        Require(Plan.Parse([]) == null && Plan.Parse(["--headless"]) == null, "unsafe-default");
        string[] valid = ["--live", "--mode", "background", "--exe", Path, "--sha256", Digest];
        QuietSelfChecks.Run(valid, Path, Digest, Id);
        foreach (var input in new string[][]
        {
            ["--live"], ["--mode", "foreground"], ["--inspect", "--exe", Path, "--sha256", "a"],
            ["--headless", "--live"], ["--live", "--exe", Path, "--sha256", Digest],
            ["--live", "--mode", "other", "--exe", Path, "--sha256", Digest],
            ["--live", "--mode", "foreground", "--exe", @"\\server\BackgroundAutomationStudio.exe", "--sha256", Digest],
            ["--live", "--mode", "foreground", "--exe", @"D:\Other.exe", "--sha256", Digest],
            ["--live", "--mode", "background", "--exe", @"D:\x:ads\BackgroundAutomationStudio.exe", "--sha256", Digest],
            [.. valid, "--iterations", "0"], [.. valid, "--iterations", "11"], [.. valid, "--language", "both"],
            [.. valid, "--pid", "1234"], [.. valid, "--hwnd", "1234"], [.. valid, "--script", "KEY Q"],
            [.. valid, "--key", "LEFT"], [.. valid, "--mode", "foreground"], [.. valid, "--project", "x.json"]
        }) Reject(() => Plan.Parse(input));
        var inspect = Plan.Parse(["--inspect", "--exe", Path, "--sha256", Digest])!;
        Reject(() => inspect.Child(Id, 10, 11));
        var plan = Plan.Parse([.. valid, "--language", "en", "--iterations", "2"])!;
        var child = plan.Child(Id, 17, 19);
        Require(plan.Background && plan.Iterations == 2 && child.FileName == Path && !child.UseShellExecute &&
            child.ArgumentList.SequenceEqual(["--practice-room", Id, "17", "19", "en"]), "unsafe-child-command");
        Reject(() => plan.Child("--preview", 5, 6));
        Reject(() => plan.Child(Id, 0, 6));
        Reject(() => plan.Child(Id, 5, -1));
        foreach (var vi in new[] { true, false })
        foreach (var background in new[] { true, false })
        {
            var engine = background ? PlaybackModes.GameBackground : PlaybackModes.GameForeground;
            var target = new WindowTarget
            {
                ProcessName = "Fixture.exe", ProcessId = 42, LastKnownHwnd = 43, WindowClassName = "Fixture",
                WindowTitle = PracticeRoomProject.WindowTitle(Id, vi)
            };
            Require(PracticeRoomProject.MatchesLaunch(target, 42, Id, vi) &&
                !PracticeRoomProject.MatchesLaunch(target, 44, Id, vi) &&
                !PracticeRoomProject.MatchesLaunch(target, 42, Id, !vi), "bad-session-guard");
            var project = PracticeRoomProject.Create(target, engine, vi);
            var steps = project.Actions;
            var proof = new Evidence(steps);
            var room = new PracticeRoom();
            room.Reset();
            proof.Advance(steps[0]);
            proof.Advance(steps[1]);
            proof.Match(PracticeRoom.Ready, true);
            proof.Advance(steps[2]);
            Reject(() => proof.Match(PracticeRoom.Green, true));
            proof.Match(PracticeRoom.Green, false);
            room.StartDrive();
            for (var i = 0; i < 160; i++) room.Advance(10);
            Require(room.Stage == PracticeStage.Route && !room.Active, "synthetic-gate");
            proof.Match(PracticeRoom.Green, true);
            proof.Advance(steps[3]);
            var drag = (DragAction)steps[3];
            room.Press(new PracticePoint(drag.StartX, drag.StartY));
            for (var at = 0; at < drag.Milliseconds; at += 37)
            {
                var (x, y) = DragPath.PositionAt(drag, at);
                room.Move(new PracticePoint(x, y));
            }
            room.Release(new PracticePoint(drag.EndX, drag.EndY));
            Require(room.Stage == PracticeStage.Beacon, "synthetic-curve");
            proof.Advance(steps[4]);
            proof.Match(PracticeRoom.Amber, true);
            room.Press(PracticeRoom.Lamp);
            room.Release(PracticeRoom.Lamp);
            Require(room.Stage == PracticeStage.Complete && !room.Active, "synthetic-finish");
            proof.Advance(steps[5]);
            Reject(proof.Finish);
            proof.Match(PracticeRoom.Green, true);
            proof.Finish();
            Reject(() => proof.Advance(steps[0]));
            var repeat = new ScriptParser().Parse(new ScriptParser().Serialize(steps));
            Require(repeat.IsValid, "practice-script");
            _ = new Evidence(repeat.Actions);
            ((KeyPressAction)steps[0]).KeyName = "Q";
            Reject(() => new Evidence(steps));
            foreach (var complete in new[] { false, true })
            {
                var frame = Witness(complete, background);
                Evidence.ConfirmWitness(frame, background, complete);
                Reject(() => Evidence.ConfirmWitness(frame, background, !complete));
                Reject(() => Evidence.ConfirmWitness(frame, !background, complete));
                Reject(() => Evidence.ConfirmWitness(frame with { Method = "PrintWindow" }, background, complete));
            }
        }
        foreach (var size in new[] { new Client(-900, 20, 720, 448), new Client(10, -100, 1080, 672), new Client(0, 0, 576, 358) })
        {
            Require(size.Covers(size) && !size.Covers(size with { X = size.X - 1 }) &&
                !size.Covers(size with { Height = size.Height + 1 }), "invalid-coverage");
            foreach (var point in PracticeRoom.Route) Require(size.OnRoute(size.Map(point)), "route-guard");
            Require(!size.OnRoute(size.Map(PracticeRoom.Lamp)), "missed-route-displacement");
            Require(!size.Near(new POINT(int.MaxValue, int.MinValue), PracticeRoom.Lamp), "cursor-overflow");
        }
        Console.WriteLine("PASS contracts=arguments,launcher,identity,project,curve,cues,cursor,coverage inputs=0");
    }

    private static CapturedClientFrame Witness(bool complete, bool background)
    {
        using var frame = new Mat(448, 720, MatType.CV_8UC3, Scalar.Black);
        static Scalar Bgr(string hex)
        {
            Require(ColorScanAction.TryParseColor(hex, out var r, out var g, out var b), "invalid-cue");
            return new Scalar(b, g, r);
        }
        Cv2.Rectangle(frame, new Rect(581, 127, 72, 22), Bgr(complete ? PracticeRoom.Green : PracticeRoom.Ready), -1);
        Cv2.Circle(frame, new Point(618, 288), 22, Bgr(complete ? PracticeRoom.Green : "#657D94"), -1);
        return new(frame.ImEncode(".png"), 720, 448, background ? "Windows.Graphics.Capture" : "Screen");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is ArgumentException or CheckFailure) { return; }
        throw new CheckFailure("self-check-accepted-negative-control");
    }
}
