using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    private readonly ISteamGameService _steam;
    private readonly SteamTargetSession _session;
    private readonly SettingsService? _settings;
    private string _editorMode = PlaybackModes.Automatic;
    private CancellationTokenSource? _pickCancellation;
    private bool _steamConnected;

    private TaskCompletionSource? _steamCompletion;
    public ICommand SteamCommand { get; }
    public ICommand ConnectSteamCommand { get; }
    public ICommand CancelSteamConnectCommand { get; }
    public bool IsConnectingSteam => _steamCompletion != null;
    public bool ShowSteamConnect => CanConnect && IsSteamTarget;
    public string SteamConnectLabel => _steamConnected ? L("Reconnect game", "Kết nối lại game") : LocalizationService.Get("SteamOpen");
    private string SelectionStatus => !HasTarget ? LocalizationService.Get("Ready") :
        IsPreview ? L("Editing a copy", "Đang sửa bản sao") :
        IsPractice ? TargetDetail :
        !IsSteamTarget ? L("Target selected", "Đã chọn cửa sổ đích") :
        _steamConnected ? L("Connected to ", "Đã kết nối với ") + TargetName :
        LaunchOnRun ? L("Game linked. Run opens the game if needed.", "Đã chọn game. Studio sẽ mở game khi chạy nếu cần.") :
        L("Game linked. Connect before recording or open the game yourself before Run.",
            "Đã chọn game. Kết nối trước khi ghi hoặc tự mở game trước khi chạy.");
    public bool CanConnectSteam => ShowSteamConnect && IsIdle &&
        (Project.GameLock == null || Project.GameLock.AppId == Project.Target!.SteamAppId);
    public bool IsSteamTarget => Project.Target?.IsSteam == true;
    public bool HasReferenceSize => Project.Target?.HasReferenceSize == true;
    public bool CanRecord => !IsPreview && CanUseTarget && GameModeMatches && CanEditWorkflow && _stopAvailable && ScheduleError.Length == 0 && HasTarget && (!IsSteamTarget || _steamConnected);
    public string TargetHandle => Project.Target is { LastKnownHwnd: not 0 } t
        ? t.HwndDisplay : L("Window not connected", "Chưa kết nối cửa sổ");
    public string TargetLayout => Project.Target is { RecordedWidth: > 0 } t
        ? t.LayoutDisplay : LocalizationService.Get("NotCaptured");
    public string TargetName => IsPractice ? L("Night Harbor", "Cảng Đêm") : Project.Target is { } target
        ? (target.IsSteam ? (string.IsNullOrWhiteSpace(target.SteamTitle) ? $"Steam {target.SteamAppId}" : target.SteamTitle)
            : string.IsNullOrWhiteSpace(target.WindowTitle) ? target.ProcessName : target.WindowTitle)
        : LocalizationService.Get("NoTarget");
    public string TargetDetail => Project.Target switch
    {
        null => LocalizationService.Get("TargetHelp"),
        { IsPractice: true } => _practice == null ? L("Room closed", "Phòng tập đã đóng")
            : L("Local practice · 720 × 448", "Phòng tập trên máy · 720 × 448"),
        { IsSteam: true } steam when !_steamConnected =>
            $"Steam {steam.SteamAppId}  -  " + (steam.LaunchOnRun ? L("Opens on Run", "Mở khi chạy") : L("Connect to record", "Kết nối để ghi")),
        { IsSteam: true } steam => $"Steam {steam.SteamAppId}  -  {steam.ProcessName}",
        { } target => target.ProcessName
    };

    public bool LaunchOnRun
    {
        get => IsSteamTarget && Project.Target!.LaunchOnRun;
        set
        {
            if (!IsIdle || Project.Target is not { IsSteam: true } target || target.LaunchOnRun == value) return;
            target.LaunchOnRun = value;
            OnPropertyChanged(); OnPropertyChanged(nameof(TargetDetail)); MarkModified();
            StatusText = SelectionStatus;
        }
    }

    public bool ScaleToClient
    {
        get => Project.Target?.ScaleToClient == true;
        set
        {
            if (!IsIdle || Project.Target is not { HasReferenceSize: true } target || target.ScaleToClient == value) return;
            target.ScaleToClient = value;
            OnPropertyChanged(); MarkModified(); SyncCoordinateOverlay();
        }
    }

    public string ActiveMode
    {
        get => IsPractice ? _practiceMode : PlaybackModes.Normalize(_settings?.Current.PlaybackMode ?? _editorMode);
        set
        {
            if (!IsIdle || string.IsNullOrEmpty(value)) return;
            var next = PlaybackModes.Normalize(value);
            if (ActiveMode == next) return;
            if (IsPractice) _practiceMode = next;
            else if (_settings is null) _editorMode = next;
            else
            {
                var old = _settings.Current.PlaybackMode;
                _settings.Current.PlaybackMode = next;
                try { _settings.Save(_settings.Current); }
                catch (Exception error)
                {
                    _settings.Current.PlaybackMode = old;
                    _dialogs.Error(L("Could not save the engine", "Không lưu được chế độ điều khiển"), error.Message);
                }
            }
            NotifyMode();
        }
    }

    public string ModeLabel => $"{PlaybackModes.GetIndex(ActiveMode)} - {LocalizationService.Get(PlaybackModes.GetResourceKey(ActiveMode))}";
    public string ModeHint => !GameModeMatches ? GameModeMismatchHint : ActiveMode switch
    {
        PlaybackModes.GameForeground => L("Uses the real pointer and keyboard. Switching away interrupts held input.",
            "Dùng chuột và bàn phím thật. Đổi cửa sổ sẽ ngắt thao tác đang giữ."),
        PlaybackModes.GameBackground => L("Keeps your pointer free. Some games ignore background input.",
            "Bạn vẫn dùng chuột được. Một số game bỏ qua thao tác nền."),
        PlaybackModes.UiAutomation => L("Modern controls may take focus and interrupt typing.",
            "Điều khiển hiện đại có thể giành tiêu điểm khi bạn đang gõ."),
        _ when IsSteamTarget => LocalizationService.Get("TryGameMode"),
        PlaybackModes.Win32Messages => L("Sends classic window messages without moving your pointer.",
            "Gửi thông điệp Win32 và giữ nguyên con trỏ."),
        _ => L("Keeps focus and the pointer free for other applications.",
            "Bạn có thể tiếp tục dùng chuột và bàn phím ở ứng dụng khác.")
    };

    private void NotifyMode()
    {
        OnPropertyChanged(nameof(ActiveMode));
        OnPropertyChanged(nameof(ModeLabel));
        NotifyGameProfile();
        RaiseCommandStates();
    }

    private void NotifyTarget()
    {
        OnPropertyChanged(nameof(Project));
        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(TargetSummary));
        OnPropertyChanged(nameof(TargetName));
        OnPropertyChanged(nameof(TargetDetail));
        OnPropertyChanged(nameof(TargetHandle));
        OnPropertyChanged(nameof(TargetLayout));
        OnPropertyChanged(nameof(IsSteamTarget));
        OnPropertyChanged(nameof(SteamConnectLabel));
        OnPropertyChanged(nameof(LaunchOnRun));
        OnPropertyChanged(nameof(HasReferenceSize));
        OnPropertyChanged(nameof(ScaleToClient));
        NotifyGameProfile();
        RaiseCommandStates();
        SyncCoordinateOverlay();
    }

    internal void SetTarget(WindowTarget target, bool markModified = true)
    {
        if (Project.GameLock is { } guard && guard.AppId != target.SteamAppId)
            throw new InvalidOperationException(L("Unlock the game before changing targets.", "Hãy bỏ ghim game trước khi đổi đích."));
        var leavingPractice = IsPractice && !target.IsPractice;
        if (leavingPractice) EndPractice();
        _steamConnected = target.IsSteam && target.VerifySteamWindow != null;
        Project.Target = target;
        if (leavingPractice) NotifyPractice();
        if (markModified) MarkModified();
        NotifyTarget();
    }

    private void CancelSteamConnection()
    {
        if (IsConnectingSteam) _pickCancellation?.Cancel();
    }

    // An explicit Open can connect a zero-step or locked project without starting
    // playback, changing its input mode, or enabling automatic launches on later runs.
    internal async Task ConnectSteamAsync()
    {
        if (!CanConnectSteam || Project.Target is not { IsSteam: true } profile) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pending = new CancellationTokenSource();
        _pickCancellation = pending;
        _steamCompletion = completion;
        IsPicking = true;
        StatusText = L("Waiting for the game window. Stopping the wait leaves the game open.",
            "Đang chờ cửa sổ game. Dừng chờ sẽ giữ game đang mở.");
        try
        {
            var connection = await _session.OpenProfileAsync(profile,
                seconds => StatusText = L($"Waiting for game startup - {seconds} s",
                    $"Đợi game khởi động - {seconds} giây"), pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Project.Target, profile)) return;
            var target = connection.Target;
            SetTarget(target, markModified: !profile.HasReferenceSize && target.HasReferenceSize);
            StatusText = !GameModeMatches ? GameModeMismatchHint :
                _stopAvailable && ScheduleError.Length == 0 && ScriptErrors.Length == 0 ? L("Connected. Press Record to start a new recording.", "Đã kết nối. Nhấn Ghi để bắt đầu ghi thao tác.")
                : L("Connected to ", "Đã kết nối với ") + TargetName;
        }
        catch (Exception) when (pending.IsCancellationRequested)
        {
            StatusText = L("Stopped waiting. An open game stays open.", "Đã dừng chờ. Game đã mở vẫn chạy.");
        }
        catch (Exception error)
        {
            _steamConnected = false;
            NotifyTarget();
            StatusText = L("Could not connect to the game.", "Không kết nối được với game.");
            _dialogs.Error(LocalizationService.Get("SteamLibrary"), error.Message);
        }
        finally
        {
            _steamCompletion = null;
            _pickCancellation = null;
            IsPicking = false;
            completion.TrySetResult();
        }
    }

    private void SelectSteam()
    {
        if (!CanChooseTarget) return;
        IsPicking = true;
        try
        {
            var selected = _dialogs.SelectSteamGame(_steam, Project.Target);
            if (selected == null) return;
            SetTarget(selected);
            StatusText = SelectionStatus;
        }
        catch (Exception ex) { _dialogs.Error(LocalizationService.Get("SteamLibrary"), ex.Message); }
        finally { IsPicking = false; }
    }

    private async Task SelectWindowAsync()
    {
        if (!CanChooseTarget) return;
        var owner = Application.Current.MainWindow;
        var hwnd = new WindowInteropHelper(owner).Handle;
        using var pick = new CancellationTokenSource();
        _pickCancellation = pick;
        IsPicking = true;
        StatusText = L("Click a target window. Escape cancels.", "Nhấp cửa sổ đích. Nhấn Esc để hủy.");
        var opacity = owner.Opacity;
        try
        {
            owner.Opacity = .32;
            var target = await _windowPicker.PickWindowAsync(hwnd, pick.Token);
            if (target == null || pick.IsCancellationRequested) return;
            if (Project.Target is { HasReferenceSize: true } existing && Actions.Count > 0 &&
                string.Equals(existing.ProcessName, target.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.WindowClassName, target.WindowClassName, StringComparison.Ordinal))
            {
                target.ReferenceClientWidth = existing.ReferenceClientWidth;
                target.ReferenceClientHeight = existing.ReferenceClientHeight;
                target.ScaleToClient = existing.ScaleToClient;
            }
            SetTarget(target);
            StatusText = L("Target selected", "Đã chọn cửa sổ đích");
        }
        catch (OperationCanceledException) { StatusText = L("Selection cancelled", "Đã hủy chọn cửa sổ"); }
        catch (Exception ex)
        {
            owner.Opacity = opacity;
            _dialogs.Error(L("Could not select the window", "Không chọn được cửa sổ"), ex.Message);
        }
        finally
        {
            owner.Opacity = opacity;
            _pickCancellation = null;
            IsPicking = false;
        }
    }

    private void RecordTick()
    {
        _recorder.CheckTarget();
        if (!_recorder.IsRecording)
        {
            StopRecording();
            return;
        }
        RecordingTime = _recorder.Elapsed.ToString(@"hh\:mm\:ss");
        OnPropertyChanged(nameof(RecordingLabel));
        OnPropertyChanged(nameof(RecordedCount));
    }

    private int _recordedCount;
    public int RecordedCount => _recordedCount;
    public string RecordingLabel => LocalizationService.Get(_recorder.IsTargetFocused ? "Recording" : "RecordingPaused");

    public void ToggleRecordingFromHotkey()
    {
        if (IsPreview) return;
        if (IsRecording) StopRecording();
        else if (StartRecordCommand.CanExecute(null)) StartRecording();
        else if (IsIdle) StatusText = L("Connect a target before recording.", "Hãy kết nối cửa sổ đích trước khi ghi.");
    }

    private void StartRecording()
    {
        if (Project.Target is not { } target || !CanRecord || !ApplyPendingEdits()) return;
        _recordChoice = Actions.Count == 0 ? RecordChoice.Replace : _dialogs.ChooseRecordMode();
        if (_recordChoice == RecordChoice.Cancel) return;
        var hwnd = _windowManager.Resolve(target);
        if (hwnd == IntPtr.Zero)
        {
            _steamConnected = false;
            NotifyTarget();
            _dialogs.Error(L("Target not found", "Không tìm thấy cửa sổ đích"),
                target.ResolutionHint ?? L("Open the target or reconnect through Steam before recording.", "Hãy mở cửa sổ đích hoặc kết nối lại qua Steam trước khi ghi."));
            return;
        }
        try
        {
            var remainingSteps = ProjectIntegrity.RemainingStepCapacity(Project, _recordChoice == RecordChoice.Append);
            if (_recordChoice == RecordChoice.Replace && Actions.Count == 0 && Functions.Count == 0)
            {
                var live = _windowManager.GetTarget(hwnd);
                target.RecordedX = live.RecordedX; target.RecordedY = live.RecordedY;
                target.RecordedWidth = live.RecordedWidth; target.RecordedHeight = live.RecordedHeight;
                target.ReferenceClientWidth = live.ReferenceClientWidth;
                target.ReferenceClientHeight = live.ReferenceClientHeight;
                NotifyTarget();
            }
            if (NativeMethods.GetForegroundWindow() != hwnd) _windowManager.Activate(hwnd);
            _recordedCount = 0;
            _recorder.Start(hwnd, target, remainingSteps);
            IsRecording = true;
            RecordingTime = "00:00:00";
            _recordTimer.Start();
            RecordTick();
            if (IsRecording) StatusText = (_recorder.WillRecordPointerPath, _recorder.WillRecordDragPath) switch
            {
                (true, true) => L("Recording pointer motion and timed drags in the active target", "Đang ghi cả di chuyển và đường kéo chuột trong cửa sổ đích"),
                (true, _) => L("Recording pointer movement in the active target", "Đang ghi đường đi chuột trong cửa sổ đích"),
                (_, true) => L("Recording timed drags in the active target", "Đang ghi đường kéo theo thời gian trong cửa sổ đích"),
                _ => L("Recording only in the active target", "Chỉ ghi khi cửa sổ đích đang hoạt động")
            };
        }
        catch (Exception ex)
        {
            _recorder.Cancel();
            _recordTimer.Stop();
            IsRecording = false;
            _dialogs.Error(L("Could not start recording", "Không thể ghi thao tác"), ex.Message);
        }
    }
}
