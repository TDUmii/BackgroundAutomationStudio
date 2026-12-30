using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public enum SetupAction { None, Target, Schedule, Script, Settings, Mode, Room, Steps }

/// <summary>One suggestion beside the transport. Following it never starts a run or recording.</summary>
public sealed record SetupHint(string Message, SetupAction Action = SetupAction.None, string Label = "")
{
    public bool Visible => Message.Length > 0;
    public bool CanFix => Action != SetupAction.None;
    internal static readonly SetupHint Empty = new("");
}

public sealed partial class MainViewModel
{
    private bool _recordShortcutAvailable = true;
    private bool _pauseShortcutAvailable = true;

    public SetupHint Guidance
    {
        get
        {
            if (!IsIdle) return SetupHint.Empty;
            if (ScheduleError.Length > 0)
                return new(ScheduleError, SetupAction.Schedule, L("Fix schedule", "Sửa lịch"));
            if (ScriptErrors.Length > 0)
                return new(L("The script has errors.", "Mã lệnh có lỗi."), SetupAction.Script, L("Edit script", "Sửa mã lệnh"));
            if (IsPreview)
                return new(L("Preview only. Edit a copy or check the steps.", "Xem trước. Bạn có thể sửa bản sao và kiểm tra các bước."));
            if (!_stopAvailable)
                return new(L("Run/Stop shortcut unavailable.", "Phím Chạy/Dừng đang bận."), SetupAction.Settings, L("Change key", "Đổi phím"));
            if (!HasTarget)
                return Actions.Count == 0 ? SetupHint.Empty :
                    new(L("Choose where to run.", "Chưa chọn nơi chạy."), SetupAction.Target, L("Choose target", "Chọn đích"));
            if (!CanUseTarget)
                return new(L("Practice room closed.", "Phòng tập đã đóng."), SetupAction.Room, PracticeButtonLabel);
            if (!GameModeMatches && OfferGameMode)
                return new(SuggestedGameMode == PlaybackModes.GameForeground
                    ? L("Uses your keyboard and pointer.", "Dùng chuột và bàn phím thật.")
                    : L("Keeps your pointer free.", "Bạn vẫn dùng được chuột."),
                    SetupAction.Mode, SuggestedGameMode == PlaybackModes.GameForeground
                        ? L("Use mode 2", "Chọn chế độ 2") : L("Use mode 3", "Chọn chế độ 3"));
            if (!GameModeMatches) return new(GameModeMismatchHint);
            if (Actions.Count == 0) return SetupHint.Empty;
            if (!HasEnabledSteps)
                return new(L("All steps are skipped.", "Đã bỏ qua mọi bước."), SetupAction.Steps, L("View steps", "Xem các bước"));
            return SetupHint.Empty;
        }
    }

    private string ShortcutHelp(string label, string key, bool available) =>
        LocalizationService.Get(label) + "   " + key + (available ? "" : " (" + LocalizationService.Get("HotkeyUnavailable") + ")");

    public string RunHelp
    {
        get
        {
            if (IsPreview) return LocalizationService.Get("PreviewModeHelp");
            if (Guidance is { Visible: true } hint)
                return hint.Action == SetupAction.Mode ? GameModeMismatchHint : hint.Message;
            if (!HasTarget || Actions.Count == 0)
                return L("Choose a target and add at least one step to run.", "Chọn cửa sổ hoặc game rồi thêm ít nhất một bước để chạy.");
            return ShortcutHelp("RunStopShort", _settings?.Current.RunHotkey ?? "CTRL+SHIFT+F9", _stopAvailable)
                + Environment.NewLine + ShortcutHelp("PauseShort", _settings?.Current.PauseHotkey ?? "CTRL+SHIFT+F10", _pauseShortcutAvailable)
                + Environment.NewLine + ModeHint;
        }
    }

    public string RecordHelp
    {
        get
        {
            if (IsPreview) return LocalizationService.Get("PreviewModeHelp");
            if (Guidance is { Visible: true, Action: not SetupAction.Steps } hint)
                return hint.Action == SetupAction.Mode ? GameModeMismatchHint : hint.Message;
            if (!HasTarget) return L("Choose a window or Steam game before recording.",
                "Chọn cửa sổ hoặc game Steam trước khi ghi.");
            if (IsSteamTarget && !_steamConnected) return L($"Select {SteamConnectLabel} before recording.",
                $"Chọn {SteamConnectLabel} trước khi ghi.");
            return ShortcutHelp("RecordHotkey", _settings?.Current.RecordHotkey ?? "CTRL+SHIFT+F8", _recordShortcutAvailable)
                + Environment.NewLine + L("Only actions in the active target window are recorded.",
                    "Studio chỉ ghi thao tác khi cửa sổ đích ở phía trước.");
        }
    }

    public string CheckHelp => ScheduleError.Length > 0 ? ScheduleError : ScriptErrors.Length > 0
        ? L("Fix the script before checking.", "Sửa mã lệnh trước khi kiểm tra.")
        : Actions.Count == 0 ? L("Add or record a step first.", "Thêm hoặc ghi một bước trước.")
        : LocalizationService.Get("CheckWorkflowHelp");

    // Do not rescan a long workflow on every selection change or progress tick.
    private bool _hasEnabledSteps;
    public bool HasEnabledSteps => _hasEnabledSteps;

    private void RefreshEnabledSteps()
    {
        var any = Actions.Any(action => action.Enabled);
        if (_hasEnabledSteps == any) return;
        _hasEnabledSteps = any;
        OnPropertyChanged(nameof(HasEnabledSteps));
    }

    private void NotifyGuidance()
    {
        OnPropertyChanged(nameof(Guidance));
        OnPropertyChanged(nameof(RunHelp));
        OnPropertyChanged(nameof(RecordHelp));
        OnPropertyChanged(nameof(CheckHelp));
    }
}
