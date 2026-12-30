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
    private int _currentStep;
    private long _currentIteration;
    private string _runSummary = string.Empty;
    private bool _lastRunFailed;
    private bool _showingPause;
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
    public bool CanPlay => !IsPreview && CanUseTarget && GameModeMatches && CanEditWorkflow && ScheduleError.Length == 0 && _stopAvailable && HasTarget && HasEnabledSteps;
    public string RunSummary { get => _runSummary; private set => SetProperty(ref _runSummary, value); }
    public bool LastRunFailed { get => _lastRunFailed; private set => SetProperty(ref _lastRunFailed, value); }
    internal AutomationAction? ActiveWorkflowRow => _currentRow;
    public bool HasPlaybackStep => _currentRow != null && _plan is { Steps.Count: > 0 } && IsRunning;
    public double PlaybackPosition => _plan is { Steps.Count: > 0 } plan && _currentRow != null
        ? Math.Clamp((double)_currentStep / plan.Steps.Count, 0, 1) : 0;

    private void NotifyPlaybackPosition()
    {
        OnPropertyChanged(nameof(ActiveWorkflowRow));
        OnPropertyChanged(nameof(HasPlaybackStep));
        OnPropertyChanged(nameof(PlaybackPosition));
    }

    public string ActiveStepLabel => _currentStep <= 0 ? string.Empty : L($"Step {_currentStep}", $"Bước {_currentStep}");

    internal void SetShortcutAvailability(bool runAvailable, bool pauseAvailable, bool recordAvailable)
    {
        _stopAvailable = runAvailable;
        _recordShortcutAvailable = recordAvailable;
        _pauseShortcutAvailable = pauseAvailable;
        _recorder.SetRegisteredShortcuts(_settings?.Current ?? new AppSettings(),
            runAvailable, pauseAvailable, recordAvailable);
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
        _currentStep = 0;
        _currentIteration = 0;
        _lastProgressAt = 0;
        _showingPause = false;
        LastRunFailed = false;
        OnPropertyChanged(nameof(ActiveStepLabel));
        IsRunning = true;
        IsPaused = false;
        _elapsed.Restart();
        var report = new RunReportRecorder(scope switch
        {
            RunScope.Check => RunReportScope.Check,
            RunScope.FromSelection => RunReportScope.FromSelection,
            RunScope.Selected => RunReportScope.Selected,
            _ => RunReportScope.Workflow
        }, IsPreview ? Project.GameLock?.Mode ?? ActiveMode : ActiveMode, Project.Target, IsPreview);
        var source = _runner as IRunSignalSource;
        if (source != null) source.PlaybackSignal += report.Signal;
        SetLastReport(null);
        try
        {
            IEnumerable<AutomationAction> rows = scope switch
            {
                RunScope.Selected => SelectedAction is null ? [] : [SelectedAction],
                RunScope.FromSelection => SelectedAction == null ? [] : Actions.Skip(Actions.IndexOf(SelectedAction)),
                _ => Actions
            };
            var first = scope is RunScope.Selected or RunScope.FromSelection && SelectedAction != null
                ? Actions.IndexOf(SelectedAction) + 1 : 1;
            _plan = WorkflowFunctionExpander.Plan(report.TrackRows(rows, first), Functions);
            report.SetPlan(_plan, Actions);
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

            if (!check && !GameModeMatches) throw new InvalidOperationException(GameModeMismatchHint);
            report.EnterPhase(RunPhase.Attach);
            if (!check && target is { IsSteam: true })
            {
                Report(L("Connecting to Steam", "Đang kết nối Steam") + $"  -  {TargetName}");
                var profile = target;
                var connection = await _session.ConnectForPlaybackAsync(profile, mayLaunch: true,
                    seconds => StatusText = RunSummary = L($"Waiting for game startup - {seconds} s",
                        $"Đợi game khởi động - {seconds} giây"), token);
                token.ThrowIfCancellationRequested();
                report.SteamAttached(connection.LaunchRequested);
                target = connection.Target;
                SetTarget(target, markModified: !profile.HasReferenceSize && target.HasReferenceSize);
                Report(L("Connected to ", "Đã kết nối với ") + TargetName);
            }

            var hwnd = IsPreview || target == null ? IntPtr.Zero : _windowManager.Resolve(target);
            if (hwnd != IntPtr.Zero && !NativeMethods.IsIconic(hwnd))
            {
                report.EnterPhase(RunPhase.ClientPreflight);
                var size = ClientGeometry.ReadSize(hwnd);
                await InspectAsync(steps, target, size, token);
                report.BoundsChecked();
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
                    : target?.ResolutionHint ?? L("Target not connected. Live coordinates remain unchecked", "Đích chưa kết nối. Chưa kiểm tra được tọa độ thực");
                Report(L($"{steps.Count} enabled steps. {verification}. No input sent.",
                    $"{steps.Count} bước đang bật. {verification}. Chưa gửi thao tác.") +
                    (!GameModeMatches && !IsPreview ? " " + GameModeMismatchHint : ""));
                report.Finish(RunEnd.Checked);
                return;
            }

            if (target == null) return;
            if (Project.GameLock?.Matches(target, ActiveMode) == false)
                throw new InvalidOperationException(GameModeMismatchHint);
            report.EnterPhase(RunPhase.Playback);
            using (new PlaybackProgress(_recordTimer.Dispatcher, _runner, steps.Count, report, RenderProgress))
            {
                var playback = _runner.RunAsync(target, steps, options, token);
                RaiseCommandStates();
                await playback;
            }
            token.ThrowIfCancellationRequested();
            report.Finish(RunEnd.Completed);
            RunSummary = StatusText;
            AppendLog(StatusText, clearStep: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            report.Finish(RunEnd.Cancelled);
            Report(L("Stopped", "Đã dừng"));
        }
        catch (Exception ex)
        {
            report.Finish(RunEnd.Failed, ex);
            LastRunFailed = true;
            if (!IsPreview && IsSteamTarget && Project.Target is { } steam && _windowManager.Resolve(steam) == IntPtr.Zero)
            {
                _steamConnected = false;
                NotifyTarget();
            }
            if (_currentRow != null) SelectedAction = _currentRow;
            else if (report.Totals.SourceRow is int row && row > 0 && row <= Actions.Count)
                SelectedAction = Actions[row - 1];
            var detail = _currentStep == 0 ? ex.Message : $"{ActiveStepLabel} - {ex.Message}";
            Report(detail, error: true);
        }
        finally
        {
            if (source != null) source.PlaybackSignal -= report.Signal;
            report.Finish(RunEnd.NotRun);
            SetLastReport(report);
            _elapsed.Stop();
            if (_currentRow != null) _currentRow.IsCurrent = false;
            _currentRow = null;
            _plan = null;
            NotifyPlaybackPosition();
            _playCancellation = null;
            _playCompletion = null;
            IsRunning = false;
            IsPaused = false;
            completion.TrySetResult();
        }
    }

    private Task InspectAsync(IReadOnlyList<AutomationAction> steps, WindowTarget? target,
        (int Width, int Height)? size, CancellationToken token)
    {
        var mode = IsPreview ? Project.GameLock?.Mode : ActiveMode;
        var shortcuts = IsPreview ? null : _recorder.RegisteredShortcuts;
        if (steps.Count > 1000 || steps.Any(step => step is ImageScanAction))
            return Task.Run(() => WorkflowPreflight.Validate(steps, target, size, token, mode, shortcuts), token);
        WorkflowPreflight.Validate(steps, target, size, token, mode, shortcuts);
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

    private void RenderProgress(PlaybackProgress.Update update)
    {
        if (update.Step > 0 && _plan is { Steps.Count: > 0 } plan)
            ShowStep(plan, update.Step, update.Iteration);
        if (update.Inactive && _currentRow != null) _currentRow.IsCurrent = false;
        if (update.Status is { } status)
        {
            StatusText = status;
            // An automatic resume can occur in the middle of the same long
            // wait. Restore the summary now, even when no new step has started.
            if (update.Paused || _showingPause && update.Step == 0) RunSummary = status;
            _showingPause = update.Paused;
        }
    }

    private void ShowStep(WorkflowPlan plan, int step, long iteration)
    {
        if (_currentRow != null) _currentRow.IsCurrent = false;
        _currentRow = plan.SourceRows[step - 1];
        _currentRow.IsCurrent = true;
        _currentStep = step;
        _currentIteration = iteration;
        var current = plan.Steps[step - 1];
        NotifyPlaybackPosition();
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
    }

    private void StopRun()
    {
        _playCancellation?.Cancel();
        _runner.Stop();
    }

    internal async Task StopBeforeCloseAsync()
    {
        var connecting = _steamCompletion;
        _pickCancellation?.Cancel();
        if (connecting != null) await connecting.Task;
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
