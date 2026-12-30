using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Practice;

/// <summary>The launcher owns the child process. This factory never enumerates, activates,
/// starts or resolves a window. It only accepts an already verified live practice target.</summary>
public static class PracticeRoomProject
{
    private static string Prefix(bool vi) => vi ? "Phòng tập - Cảng Đêm | " : "Practice room - Night Harbor | ";

    public static string WindowTitle(string sessionId, bool vietnamese)
    {
        if (!Guid.TryParseExact(sessionId, "N", out var id) || id == Guid.Empty)
            throw new ArgumentException("Invalid practice session.", nameof(sessionId));
        return Prefix(vietnamese) + id.ToString("N");
    }

    public static bool MatchesLaunch(WindowTarget? target, int childProcessId, string sessionId, bool vietnamese)
    {
        if (target == null || childProcessId <= 0 || target.ProcessId != childProcessId || target.LastKnownHwnd == 0 ||
            !Guid.TryParseExact(sessionId, "N", out var id) || id == Guid.Empty ||
            target.IsSteam || string.IsNullOrWhiteSpace(target.ProcessName) || string.IsNullOrWhiteSpace(target.WindowClassName))
            return false;
        return string.Equals(target.WindowTitle, WindowTitle(sessionId, vietnamese), StringComparison.Ordinal);
    }

    public static AutomationProject Create(WindowTarget target, string playbackMode, bool vietnamese)
    {
        ArgumentNullException.ThrowIfNull(target);
        string L(string english, string vietnam) => vietnamese ? vietnam : english;
        if (!PlaybackModes.IsGame(playbackMode))
            throw new InvalidOperationException(L("Choose game mode 2 or 3 for the practice room.",
                "Hãy chọn chế độ game 2 hoặc 3 cho phòng tập."));
        var prefix = Prefix(vietnamese);
        if (target.WindowTitle?.StartsWith(prefix, StringComparison.Ordinal) != true ||
            !MatchesLaunch(target, target.ProcessId, target.WindowTitle[prefix.Length..], vietnamese))
            throw new InvalidOperationException(L("The practice room is unavailable. Open it again from Studio.",
                "Không tìm thấy phòng tập. Hãy mở lại từ Studio."));
        var gate = PracticeRoom.Signal;
        var lamp = PracticeRoom.Lamp;
        var route = PracticeRoom.Route;
        return new AutomationProject
        {
            Name = L("Night Harbor practice", "Tập luyện ở Cảng Đêm"),
            Target = new WindowTarget
            {
                WindowTitle = target.WindowTitle, WindowTitleContains = string.Empty,
                IsPractice = true, WindowThreadId = target.WindowThreadId,
                LastKnownHwnd = target.LastKnownHwnd, ProcessId = target.ProcessId, ProcessName = target.ProcessName,
                WindowClassName = target.WindowClassName,
                RecordedX = target.RecordedX, RecordedY = target.RecordedY,
                RecordedWidth = target.RecordedWidth, RecordedHeight = target.RecordedHeight,
                ScaleToClient = true, ReferenceClientWidth = PracticeRoom.Width, ReferenceClientHeight = PracticeRoom.Height
            },
            Actions =
            [
                new KeyPressAction { KeyName = "R", Note = L("Reset the room", "Đặt lại phòng tập") },
                new WaitForColorAction
                {
                    ColorHex = PracticeRoom.Ready, Tolerance = 9, MinimumPixels = 240,
                    RegionX = (int)gate.X - 43, RegionY = (int)gate.Y - 18, RegionWidth = 86, RegionHeight = 36,
                    TimeoutMilliseconds = 9000, PollIntervalMilliseconds = 120,
                    Note = L("Check the blue start signal", "Kiểm tra đèn xanh dương ở bến")
                },
                new WaitForColorAction
                {
                    HoldKeys = "RIGHT", ColorHex = PracticeRoom.Green, Tolerance = 9, MinimumPixels = 240,
                    RegionX = (int)gate.X - 43, RegionY = (int)gate.Y - 18, RegionWidth = 86, RegionHeight = 36,
                    TimeoutMilliseconds = 12000, PollIntervalMilliseconds = 100,
                    Note = L("Hold Right until the signal turns green", "Giữ phím phải đến khi đèn chuyển xanh lá")
                },
                new DragAction
                {
                    StartX = (int)route[0].X, StartY = (int)route[0].Y, EndX = (int)route[^1].X, EndY = (int)route[^1].Y,
                    Milliseconds = 1500,
                    Waypoints = [new(500, (int)route[1].X, (int)route[1].Y), new(1000, (int)route[2].X, (int)route[2].Y)],
                    Note = L("Drag the cell through both bends", "Kéo lõi qua hai khúc ngoặt")
                },
                new ClickColorAction
                {
                    ColorHex = PracticeRoom.Amber, Tolerance = 8, MinimumPixels = 300,
                    RegionX = (int)lamp.X - 29, RegionY = (int)lamp.Y - 29, RegionWidth = 58, RegionHeight = 58,
                    TimeoutMilliseconds = 6000, PollIntervalMilliseconds = 120,
                    Note = L("Light the amber beacon", "Bật đèn hiệu màu cam")
                },
                new WaitForColorAction
                {
                    ColorHex = PracticeRoom.Green, Tolerance = 9, MinimumPixels = 300,
                    RegionX = (int)lamp.X - 29, RegionY = (int)lamp.Y - 29, RegionWidth = 58, RegionHeight = 58,
                    TimeoutMilliseconds = 6000, PollIntervalMilliseconds = 120,
                    Note = L("Verify the green finish light", "Xác nhận đèn hoàn tất màu xanh lá")
                }
            ]
        };
    }
}
