using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed record RunEntry(string Time, string Step, string Message, bool IsError = false);

public sealed partial class MainViewModel
{
    private enum RunScope { Workflow, Selected, FromSelection, Check }
    private CancellationTokenSource? _playCancellation;
    private TaskCompletionSource? _playCompletion;
    private WorkflowPlan? _plan;
    private int _planIndex;
    private int _currentStep;
    private int _currentIteration;
    private string _runSummary = string.Empty;
    private bool _lastRunFailed;
    private bool _stopAvailable = true;
    private long _lastProgressAt;
    private readonly Stopwatch _elapsed = new();

    public ICommand RunStepCommand { get; }
    public ICommand RunFromCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand RestoreScriptCommand { get; }
    public ICommand SampleCommand { get; }
    public ObservableCollection<RunEntry> RunLog { get; } = [];
    public bool CanPlay => !IsPreview && CanEditWorkflow && ScheduleError.Length == 0 && _stopAvailable && HasTarget && Actions.Count != 0;
    public string RunSummary { get => _runSummary; private set => SetProperty(ref _runSummary, value); }
    public bool LastRunFailed { get => _lastRunFailed; private set => SetProperty(ref _lastRunFailed, value); }
    public string ActiveStepLabel => _currentStep <= 0 ? string.Empty : L($"Step {_currentStep}", $"Bước {_currentStep}");

    internal void SetShortcutAvailability(bool runAvailable, bool pauseAvailable, bool recordAvailable)
    {
        _stopAvailable = runAvailable;
        if (!runAvailable)
            StatusText = L("Run/Stop is unavailable. Pick a free shortcut in Settings before starting.",
                "Phím Chạy/Dừng đang bận. Hãy đổi phím trong Cài đặt trước khi chạy.");
        else if (!pauseAvailable || !recordAvailable)
            StatusText = L("A shortcut is unavailable. Open Settings to change it.",
                "Có phím tắt đang bận. Mở Cài đặt để thay đổi.");
        RaiseCommandStates();
    }

    private async Task PlayAsync(RunScope scope)
    {
        if (!IsIdle || !ApplyPendingEdits()) return;
        var check = scope == RunScope.Check;
        if (!check && (!CanPlay || Project.Target == null)) return;

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        _playCompletion = completion;
        _playCancellation = cancel;
        var token = cancel.Token;
        _currentStep = _currentIteration = _planIndex = 0;
        _lastProgressAt = 0;
        LastRunFailed = false;
        OnPropertyChanged(nameof(ActiveStepLabel));
        IsRunning = true;
        IsPaused = false;
        _elapsed.Restart();
        try
        {
            IEnumerable<AutomationAction> rows = scope switch
            {
                RunScope.Selected => SelectedAction is null ? [] : [SelectedAction],
                RunScope.FromSelection => SelectedAction == null ? [] : Actions.Skip(Actions.IndexOf(SelectedAction)),
                _ => Actions
            };
            _plan = WorkflowFunctionExpander.Plan(rows, Functions);
            var steps = _plan.Steps;
            var options = scope is RunScope.Workflow or RunScope.Check ? CreateRunOptions() : PlaybackRunOptions.Count(1);
            var target = Project.Target;
            var header = scope switch
            {
                RunScope.Check => L("Checking without input", "Kiểm tra không gửi thao tác"),
                RunScope.Selected => L("Single step", "Thử một bước"),
                RunScope.FromSelection => L("From selection", "Chạy từ bước đã chọn"),
                _ => L("Workflow", "Quy trình")
            };
            Report($"{header}  -  {ModeLabel}", clearStep: true);
            await InspectAsync(steps, target, null, token);

            if (!check && target is { IsSteam: true })
            {
                Report(L("Connecting to Steam", "Đang kết nối Steam") + $"  -  {TargetName}");
                var connection = await _session.ConnectAsync(target, mayLaunch: true, token);
                token.ThrowIfCancellationRequested();
                var profile = target;
                if (connection.LaunchRequested && profile.SteamWarmupSeconds != 0)
                {
                    for (var seconds = profile.SteamWarmupSeconds; seconds > 0; seconds--)
                    {
                        StatusText = RunSummary = L($"Waiting for game startup - {seconds} s", $"Đợi game khởi động - {seconds} giây");
                        await Task.Delay(1000, token);
                    }
                    // A splash can resize in place or give way to another game window. Keep the
                    // saved reference only. Never promote the splash size to a durable profile.
                    connection = await _session.ConnectAsync(profile, mayLaunch: false, token);
                    token.ThrowIfCancellationRequested();
                }
                target = connection.Target;
                SetTarget(target, markModified: !profile.HasReferenceSize && target.HasReferenceSize);
                Report(L("Connected to ", "Đã kết nối với ") + TargetName);
            }

            var hwnd = IsPreview || target == null ? IntPtr.Zero : _windowManager.Resolve(target);
            if (hwnd != IntPtr.Zero && !NativeMethods.IsIconic(hwnd))
            {
                var size = ClientGeometry.ReadSize(hwnd);
                await InspectAsync(steps, target, size, token);
                if (target is { HasReferenceSize: true, ScaleToClient: false } &&
                    (target.ReferenceClientWidth, target.ReferenceClientHeight) != size)
                    Report(L($"Target is {size.Width} × {size.Height}. Absolute pixels are active.",
                        $"Cửa sổ là {size.Width} × {size.Height}. Đang dùng tọa độ gốc."));
            }
            token.ThrowIfCancellationRequested();
            if (check)
            {
                var verification = hwnd != IntPtr.Zero && !NativeMethods.IsIconic(hwnd)
                    ? L("Current client bounds checked", "Đã kiểm tra kích thước cửa sổ đích")
                    : L("Target not connected. Live coordinates remain unchecked", "Đích chưa kết nối. Chưa kiểm tra được tọa độ thực");
                Report(L($"{steps.Count} enabled steps. {verification}. No input sent.",
                    $"{steps.Count} bước đang bật. {verification}. Chưa gửi thao tác."));
                return;
            }

            if (target == null) return;
            var playback = _runner.RunAsync(target, steps, options, token);
            RaiseCommandStates();
            await playback;
            token.ThrowIfCancellationRequested();
            RunSummary = StatusText;
            AppendLog(StatusText, clearStep: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Report(L("Stopped", "Đã dừng"));
        }
        catch (Exception ex)
        {
            LastRunFailed = true;
            if (!IsPreview && IsSteamTarget && Project.Target is { } steam && _windowManager.Resolve(steam) == IntPtr.Zero)
            {
                _steamConnected = false;
                NotifyTarget();
            }
            if (_currentRow != null) SelectedAction = _currentRow;
            var detail = _currentStep == 0 ? ex.Message : $"{ActiveStepLabel} - {ex.Message}";
            Report(detail, error: true);
        }
        finally
        {
            _elapsed.Stop();
            if (_currentRow != null) _currentRow.IsCurrent = false;
            _currentRow = null;
            _plan = null;
            _playCancellation = null;
            _playCompletion = null;
            IsRunning = false;
            IsPaused = false;
            completion.TrySetResult();
        }
    }

    private static Task InspectAsync(IReadOnlyList<AutomationAction> steps, WindowTarget? target,
        (int Width, int Height)? size, CancellationToken token)
    {
        if (steps.Count > 1000 || steps.Any(step => step is ImageScanAction))
            return Task.Run(() => WorkflowPreflight.Validate(steps, target, size, token), token);
        WorkflowPreflight.Validate(steps, target, size, token);
        return Task.CompletedTask;
    }

    private void Report(string message, bool error = false, bool clearStep = false)
    {
        StatusText = RunSummary = message;
        AppendLog(message, error, clearStep);
    }

    private void AppendLog(string message, bool error = false, bool clearStep = false)
    {
        // Keep only a compact local session history. Never include typed text, template data or screenshots.
        var step = clearStep || _currentStep <= 0 ? string.Empty : $"{_currentIteration} / {_currentStep}";
        var entry = new RunEntry(DateTime.Now.ToString("HH:mm:ss"), step, message, error);
        if (RunLog.Count == 300) RunLog.RemoveAt(RunLog.Count - 1);
        RunLog.Insert(0, entry);
    }

    private void RunnerStatusChanged(object? sender, string status) => _recordTimer.Dispatcher.Invoke(() =>
    {
        StatusText = status;
        if (_runner.IsPaused) RunSummary = status;
    });

    private void RunnerOnCurrentActionChanged(object? sender, AutomationAction? current) => _recordTimer.Dispatcher.Invoke(() =>
    {
        if (_currentRow != null) _currentRow.IsCurrent = false;
        if (current == null || _plan is not { Steps.Count: > 0 } plan) return;
        if (_planIndex == 0) _currentIteration++;
        _currentRow = plan.SourceRows[_planIndex];
        _currentRow.IsCurrent = true;
        _currentStep = _planIndex + 1;
        _planIndex = _currentStep % plan.Steps.Count;
        OnPropertyChanged(nameof(ActiveStepLabel));
        var name = Infrastructure.ActionTypeLocalizationConverter.Translate(current.ActionType);
        RunSummary = L($"Run {_currentIteration} - step {_currentStep}/{plan.Steps.Count} - {name}",
            $"Lượt {_currentIteration} - bước {_currentStep}/{plan.Steps.Count} - {name}");
        var now = _elapsed.ElapsedMilliseconds;
        if (_currentStep == 1 || now - _lastProgressAt >= 70 || current is ImageScanAction or ColorScanAction)
        {
            _lastProgressAt = now;
            AppendLog(name);
        }
    });

    private void StopRun()
    {
        _playCancellation?.Cancel();
        _runner.Stop();
    }

    internal async Task StopBeforeCloseAsync()
    {
        _pickCancellation?.Cancel();
        if (IsRecording) StopRecording();
        var completion = _playCompletion;
        if (completion == null) return;
        StopRun();
        await completion.Task;
    }

    private void InsertExample()
    {
        if (Actions.Count != 0 || !CanEditWorkflow) return;
        ReplaceActions([
            new WaitAction { Milliseconds = 1000, Note = L("Wait for the test scene", "Đợi màn hình thử sẵn sàng") },
            new KeyHoldAction { KeyName = "W", Milliseconds = 300, Note = L("Walk forward", "Đi thẳng") },
            new KeyHoldAction { KeyName = "W+D", Milliseconds = 350, ContinueKeys = true, Note = L("Add D without releasing W", "Nhấn thêm D khi vẫn giữ W") },
            new KeyHoldAction { KeyName = "W", Milliseconds = 200, ContinueKeys = true, Note = L("Release D and keep walking", "Nhả D và tiếp tục đi thẳng") },
            new WaitAction { Milliseconds = 200 },
            new KeyPressAction { KeyName = "SPACE", Note = L("Jump once", "Nhảy một lần") }
        ]);
        MarkModified();
        StatusText = LocalizationService.Get("RunOnceHelp");
    }
}
