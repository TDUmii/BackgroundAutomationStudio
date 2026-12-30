using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

/// <summary>Synthetic client coordinates and state only. Never creates, resolves or activates an HWND.</summary>
public sealed class PracticeRoomTests
{
    private const string Session = "a42157cd1261472fa3932b4b23ba8cda";
    private static WindowTarget Target(bool vi = false) => new()
    {
        ProcessName = "Studio.exe", ProcessId = 300, LastKnownHwnd = 200,
        WindowTitle = PracticeRoomProject.WindowTitle(Session, vi), WindowTitleContains = "do not copy me",
        RecordedX = -20, RecordedY = 41, RecordedWidth = 736, RecordedHeight = 487,
        WindowClassName = "HwndWrapper", ReferenceClientWidth = 1024, ReferenceClientHeight = 620
    };

    [Theory]
    [InlineData(PlaybackModes.GameForeground, false)]
    [InlineData(PlaybackModes.GameBackground, false)]
    [InlineData(PlaybackModes.GameForeground, true)]
    [InlineData(PlaybackModes.GameBackground, true)]
    public void PracticeProject_SixStepsAreBoundToTheOriginalRoomAndUseTheSameClientSpace(string mode, bool vi)
    {
        var original = Target(vi);
        var project = PracticeRoomProject.Create(original, mode, vi);
        var copy = Assert.IsType<WindowTarget>(project.Target);
        Assert.NotSame(original, copy);
        Assert.Equal("do not copy me", original.WindowTitleContains);
        Assert.Empty(copy.WindowTitleContains);
        Assert.Equal(original.WindowTitle, copy.WindowTitle);
        Assert.Equal(original.LastKnownHwnd, copy.LastKnownHwnd);
        Assert.Equal(original.ProcessId, copy.ProcessId);
        Assert.Equal((720, 448), (copy.ReferenceClientWidth, copy.ReferenceClientHeight));
        Assert.True(copy.ScaleToClient);
        Assert.False(copy.LaunchOnRun);
        Assert.False(copy.IsSteam);
        Assert.Equal(6, project.Actions.Count);
        Assert.Equal("R", Assert.IsType<KeyPressAction>(project.Actions[0]).KeyName);
        var ready = Assert.IsType<WaitForColorAction>(project.Actions[1]);
        Assert.Null(ready.HoldKeys);
        Assert.Equal(PracticeRoom.Ready, ready.ColorHex);
        var move = Assert.IsType<WaitForColorAction>(project.Actions[2]);
        Assert.Equal("RIGHT", move.HoldKeys);
        Assert.Equal(PracticeRoom.Green, move.ColorHex);
        Assert.True(move.TimeoutMilliseconds > PracticeRoom.RideMilliseconds);
        var drag = Assert.IsType<DragAction>(project.Actions[3]);
        Assert.Equal(2, drag.Waypoints!.Count);
        Assert.True(drag.Waypoints[0].AtMilliseconds > 0 &&
            drag.Waypoints[0].AtMilliseconds < drag.Waypoints[1].AtMilliseconds &&
            drag.Waypoints[1].AtMilliseconds < drag.Milliseconds);
        Assert.Equal(PracticeRoom.Amber, Assert.IsType<ClickColorAction>(project.Actions[4]).ColorHex);
        var finish = Assert.IsType<WaitForColorAction>(project.Actions[5]);
        Assert.Equal(PracticeRoom.Green, finish.ColorHex);
        Assert.Null(finish.HoldKeys);
        Assert.All(project.Actions, row => Assert.NotEmpty(row.Note));
        WorkflowPreflight.Validate(project.Actions, copy, (1080, 672), default, mode);
        ProjectIntegrity.Validate(project, default, forSaving: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("a42157cd-1261-472f-a393-2b4b23ba8cda")]
    [InlineData("sample account name")]
    [InlineData("X\nanother window")]
    public void TitleDoesNotAcceptArbitraryText(string session)
    {
        Assert.Throws<ArgumentException>(() => PracticeRoomProject.WindowTitle(session, true));
        Assert.False(PracticeRoomProject.MatchesLaunch(Target(), 300, session, false));
    }

    [Fact]
    public void OnlyTheExactLaunchedChildIdentityAndSessionCanMatch()
    {
        var target = Target();
        Assert.False(PracticeRoomProject.MatchesLaunch(null, 300, Session, false));
        Assert.True(PracticeRoomProject.MatchesLaunch(target, 300, Session, false));
        Assert.False(PracticeRoomProject.MatchesLaunch(target, 999, Session, false));
        Assert.False(PracticeRoomProject.MatchesLaunch(target, 300, Session, true));
        Assert.False(PracticeRoomProject.MatchesLaunch(target, 300, Guid.NewGuid().ToString("N"), false));
        target.WindowTitle += " copy";
        Assert.False(PracticeRoomProject.MatchesLaunch(target, 300, Session, false));
        Assert.Throws<InvalidOperationException>(() => PracticeRoomProject.Create(target, PlaybackModes.GameForeground, false));
    }

    [Theory]
    [InlineData(PlaybackModes.Automatic)]
    [InlineData(PlaybackModes.UiAutomation)]
    [InlineData(PlaybackModes.Win32Messages)]
    [InlineData("Unknown")]
    public void PracticeRejectsNonGameModes(string mode) =>
        Assert.Throws<InvalidOperationException>(() => PracticeRoomProject.Create(Target(), mode, false));

    [Theory]
    [InlineData("PID")]
    [InlineData("HWND")]
    [InlineData("Steam")]
    [InlineData("process")]
    [InlineData("class")]
    public void UnsafeTargetsAreRejectedWithoutResolvingWindows(string field)
    {
        var target = Target();
        switch (field)
        {
            case "PID": target.ProcessId = 0; break;
            case "HWND": target.LastKnownHwnd = 0; break;
            case "Steam": target.SteamAppId = 1; break;
            case "process": target.ProcessName = " "; break;
            case "class": target.WindowClassName = ""; break;
        }
        Assert.False(PracticeRoomProject.MatchesLaunch(target, 300, Session, false));
        Assert.Throws<InvalidOperationException>(() => PracticeRoomProject.Create(target, PlaybackModes.GameBackground, false));
    }

    [Theory]
    [InlineData(576, 358)]
    [InlineData(720, 448)]
    [InlineData(900, 560)]
    [InlineData(1080, 672)]
    [InlineData(1440, 896)]
    [InlineData(913, 569)]
    public void ExactProjectPathCompletesAtFractionalAndMixedDpiWithoutARealWindow(int width, int height)
    {
        var project = PracticeRoomProject.Create(Target(), PlaybackModes.GameForeground, false);
        var drag = Assert.IsType<DragAction>(project.Actions[3]);
        var room = AtRoute();
        PracticePoint Map(int x, int y)
        {
            var clientX = ClientGeometry.ScalePixel(x, PracticeRoom.Width, width);
            var clientY = ClientGeometry.ScalePixel(y, PracticeRoom.Height, height);
            Assert.True(PracticeRoom.TryPoint(clientX, clientY, width, height, out var point));
            return point;
        }
        room.Press(Map(drag.StartX, drag.StartY));
        foreach (var waypoint in drag.Waypoints!) room.Move(Map(waypoint.ClientX, waypoint.ClientY));
        room.Release(Map(drag.EndX, drag.EndY));
        Assert.Equal(PracticeStage.Beacon, room.Stage);
        var beacon = Assert.IsType<ClickColorAction>(project.Actions[4]);
        var click = Map(beacon.RegionX + beacon.RegionWidth / 2, beacon.RegionY + beacon.RegionHeight / 2);
        room.Press(click);
        room.Release(click);
        Assert.Equal(PracticeStage.Complete, room.Stage);
        room.Reset();
        Assert.Equal(PracticeStage.Cable, room.Stage);
        Assert.Equal(0, room.Progress);
        Assert.False(room.Active);
    }

    [Fact]
    public void DragRequiresTheCorrectOrderAndAReleaseNearTheFinalPoint()
    {
        var room = AtRoute();
        var points = PracticeRoom.Route;
        room.Press(points[0]);
        room.Move(points[2]);
        room.Move(points[1]);
        room.Release(points[3]);
        Assert.True(room.Retry);
        Assert.Equal(PracticeStage.Route, room.Stage);
        Assert.Equal(points[0], room.Cell);
        room.Press(points[0]);
        room.Move(points[1]);
        room.Move(points[2]);
        room.Move(points[3]);
        room.Release(new PracticePoint(680, 330));
        Assert.Equal(PracticeStage.Route, room.Stage);
        room.Press(points[0]);
        room.Move(points[1]);
        room.Move(points[2]);
        room.Release(points[3]);
        Assert.Equal(PracticeStage.Beacon, room.Stage);
        room.Release(PracticeRoom.Lamp);
        Assert.Equal(PracticeStage.Beacon, room.Stage);
        room.Press(PracticeRoom.Lamp);
        room.Release(points[3]);
        Assert.Equal(PracticeStage.Beacon, room.Stage);
        room.Press(PracticeRoom.Lamp);
        room.Release(PracticeRoom.Lamp);
        Assert.Equal(PracticeStage.Complete, room.Stage);
    }

    [Theory]
    [InlineData(577, 359, 10)]
    [InlineData(720, 448, 1500)]
    [InlineData(903, 558, 131)]
    [InlineData(1440, 896, 213)]
    public void CoalescedPlaybackStillVisitsTheScaledCorners(int width, int height, int interval)
    {
        var project = PracticeRoomProject.Create(Target(), PlaybackModes.GameBackground, false);
        var drag = Assert.IsType<DragAction>(ClientGeometry.Adapt(project.Actions[3], project.Target!, width, height));
        DragPath.Validate(drag, default);
        var playback = new DragPlayback(drag);
        var room = AtRoute();
        PracticePoint Point(int x, int y)
        {
            Assert.True(PracticeRoom.TryPoint(x, y, width, height, out var result));
            return result;
        }
        room.Press(Point(drag.StartX, drag.StartY));
        for (var t = interval; t < drag.Milliseconds + interval; t += interval)
            playback.Advance(t, (x, y) => room.Move(Point(x, y)), _ => throw new InvalidOperationException(), () => { });
        Assert.True(playback.Complete);
        room.Release(Point(drag.EndX, drag.EndY));
        Assert.Equal(PracticeStage.Beacon, room.Stage);
    }

    [Fact]
    public void KeyboardAndPointerAlternativesDoNotBypassTheCurrentStage()
    {
        var room = new PracticeRoom();
        room.KeyboardStep();
        room.Light();
        room.Press(PracticeRoom.Route[0]);
        room.Release(PracticeRoom.Lamp);
        Assert.Equal(PracticeStage.Cable, room.Stage);
        room.Press(new PracticePoint(98, 167));
        Assert.True(room.PointerDrive);
        room.Advance(100);
        room.Release(new PracticePoint(110, 168));
        Assert.False(room.Active);
        Assert.InRange(room.Progress, .01, .15);
        room.StartDrive();
        for (var i = 0; i < 16; i++) room.Advance(100);
        room.KeyboardStep();
        Assert.Equal(1, room.Checkpoint);
        room.KeyboardStep();
        room.KeyboardStep();
        Assert.Equal(PracticeStage.Beacon, room.Stage);
        room.Light();
        Assert.Equal(PracticeStage.Complete, room.Stage);
    }

    [Fact]
    public void LosingFocusOrCaptureCancelsMotionDragAndClickWithoutFinishing()
    {
        var room = new PracticeRoom();
        room.StartDrive();
        room.Advance(double.NaN);
        room.Advance(double.PositiveInfinity);
        room.Advance(-1);
        Assert.Equal(0, room.Progress);
        room.Advance(30000);
        var stopped = room.Progress;
        Assert.InRange(stopped, 0, .1);
        room.Stop();
        room.Advance(30000);
        Assert.Equal(stopped, room.Progress);
        room = AtRoute();
        room.Press(PracticeRoom.Route[0]);
        room.Move(PracticeRoom.Route[1]);
        room.Stop();
        room.Move(PracticeRoom.Route[2]);
        room.Release(PracticeRoom.Route[3]);
        Assert.False(room.Active);
        Assert.Equal(0, room.Checkpoint);
        Assert.Equal(PracticeStage.Route, room.Stage);
        for (var i = 0; i < 3; i++) room.KeyboardStep();
        room.Press(PracticeRoom.Lamp);
        room.Stop();
        room.Release(PracticeRoom.Lamp);
        Assert.Equal(PracticeStage.Beacon, room.Stage);
    }

    [Theory]
    [InlineData(-1, 0, 720, 448)]
    [InlineData(720, 20, 720, 448)]
    [InlineData(0, 448, 720, 448)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 0, 32768, 540)]
    public void NegativeOrUnrepresentableMessageCoordinatesAreNeverAccepted(int x, int y, int w, int h) =>
        Assert.False(PracticeRoom.TryPoint(x, y, w, h, out _));

    private static PracticeRoom AtRoute()
    {
        var room = new PracticeRoom();
        room.StartDrive();
        for (var i = 0; i < 16; i++) room.Advance(100);
        Assert.False(room.Active);
        Assert.Equal(PracticeStage.Route, room.Stage);
        return room;
    }
}
