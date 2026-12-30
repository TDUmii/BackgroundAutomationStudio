using System.Windows.Input;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed record WorkflowStartPrompt(string Title, string Hint, string Label = "", ICommand? Command = null,
    bool Examples = false, bool OfferColorWait = false)
{
    public bool HasCommand => Command != null;
    internal static readonly WorkflowStartPrompt Hidden = new("", "");
}

public sealed partial class MainViewModel
{
    // Every shortcut is the same command as the target, input or transport control.
    // In particular, selecting a game never starts a recording or runs a sample.
    public WorkflowStartPrompt StartPrompt
    {
        get
        {
            if (Actions.Count != 0) return WorkflowStartPrompt.Hidden;
            if (IsPreview)
                return new(L("Edit a copy", "Chỉnh sửa bản sao"),
                    L("Add a step or open the script. Preview keeps games, recording and playback off.",
                        "Thêm thao tác hoặc mở thẻ Mã lệnh. Chế độ xem trước không mở game, ghi hay chạy quy trình."),
                    LocalizationService.Get("SampleSteps"), SampleCommand);
            if (IsConnectingSteam)
                return new(L("Waiting for the game window", "Đang chờ cửa sổ game"),
                    L("Check Steam for prompts. You can stop waiting with Esc and leave the game open.",
                        "Kiểm tra thông báo trong Steam. Nhấn Esc để dừng chờ và giữ game đang mở."),
                    LocalizationService.Get("CancelWait"), CancelSteamConnectCommand);
            if (IsRecording)
                return new(L("Recording your first steps", "Đang ghi các bước đầu tiên"),
                    L("Use the target window. Stop recording to review the steps here.",
                        "Hãy thao tác trong cửa sổ đích. Dừng ghi để xem lại các bước tại đây."),
                    LocalizationService.Get("StopRecord"), StopRecordCommand);
            if (!HasTarget)
                return new(LocalizationService.Get("NoActions"), LocalizationService.Get("NoActionsHelp"), Examples: true);
            if (IsPractice && !CanUseTarget)
                return new(L("Return to Night Harbor", "Trở lại Cảng Đêm"),
                    L("Reopen the room to record a new route or capture a signal.",
                        "Mở lại phòng tập để ghi đường đi mới hoặc lấy mẫu màu đèn."),
                    PracticeButtonLabel, PracticeCommand);
            if (IsSteamTarget && !_steamConnected)
                return new(L("Connect the game to record", "Kết nối game để ghi"),
                    L("Open this game through Steam, then record or capture a color. You can also add steps manually.",
                        "Mở game qua Steam để ghi thao tác hoặc lấy mẫu màu. Bạn cũng có thể tự thêm từng bước."),
                    LocalizationService.Get("SteamOpen"), ConnectSteamCommand);
            if (!GameModeMatches)
                return new(L("Choose the required input mode", "Chọn chế độ điều khiển phù hợp"),
                    GameModeMismatchHint, UseGameModeLabel, UseGameModeCommand);
            if (!CanRecord && IsIdle)
                return new(L("Before recording", "Trước khi ghi"),
                    !_stopAvailable ? LocalizationService.Get("HotkeyUnavailable") :
                    ScheduleError.Length > 0 ? ScheduleError :
                    L("Fix the script to enable recording.", "Sửa lỗi trong mã lệnh để bật tính năng ghi."));
            var game = IsSteamTarget || IsPractice;
            return new(L("Ready for your first step", "Sẵn sàng cho bước đầu tiên"),
                game ? L("Record a short sequence, or wait for a color in the game before sending the next action.",
                    "Ghi một chuỗi thao tác ngắn hoặc chờ một màu xuất hiện trong game trước khi gửi thao tác tiếp theo.")
                    : L("Record in the selected window or use Add action to create one step at a time.",
                        "Ghi trong cửa sổ đã chọn hoặc dùng Thêm thao tác để tạo từng bước."),
                LocalizationService.Get("Record"), StartRecordCommand, OfferColorWait: game);
        }
    }
}
