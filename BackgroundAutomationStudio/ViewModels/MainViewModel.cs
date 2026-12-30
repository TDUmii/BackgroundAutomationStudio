using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IWindowManager _windowManager;
    private readonly WindowPickerService _windowPicker;
    private readonly RecorderService _recorder;
    private readonly IAutomationRunner _runner;
    private readonly ScriptParser _scriptParser;
    private readonly ProjectService _projectService;
    private readonly IDialogService _dialogs;
    private readonly CoordinateOverlayService _coordinateOverlay;
    private readonly WorkflowHistory _workflowHistory = new();
    private readonly DispatcherTimer _recordTimer;
    private AutomationProject _project = new();
    private AutomationAction? _selectedAction;
    private string _scriptText = string.Empty;
    private string _scriptErrors = string.Empty;
    private string _statusText = LocalizationService.Get("Ready");
    private string _recordingTime = "00:00:00";
    private bool _isModified;
    private bool _isPicking;
    private bool _isRecording;
    private bool _isRunning;
    private bool _isPaused;
    private bool _syncingScript;
    private bool _suspendWorkflowHistory;
    private string? _projectPath;
    private string? _projectRevision;
    private string? _previewSource;
    private RecordChoice _recordChoice;
    private AutomationAction? _actionClipboard;
    private bool _isFunctionPanelOpen;
    private AutomationFunction? _selectedFunction;
    private string _functionNameDraft = string.Empty;
    private string _functionScriptDraft = string.Empty;
    private string _functionErrors = string.Empty;
    private bool _functionDraftDirty;
    private bool _loadingFunctionDraft;
    private bool _isSaving;
    private long _editRevision;
    private AutomationAction? _currentRow;

    public MainViewModel(IWindowManager windowManager, WindowPickerService windowPicker, RecorderService recorder, IAutomationRunner runner, ScriptParser scriptParser, ProjectService projectService, IDialogService dialogs, CoordinateOverlayService coordinateOverlay,
        ISteamGameService? steam = null, SettingsService? settings = null)
    {
        _windowManager = windowManager; _windowPicker = windowPicker; _recorder = recorder; _runner = runner; _scriptParser = scriptParser; _projectService = projectService; _dialogs = dialogs; _coordinateOverlay = coordinateOverlay;
        _steam = steam ?? new SteamGameService(windowManager);
        _session = new SteamTargetSession(_steam);
        _settings = settings;
        _recordTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        _recordTimer.Tick += (_, _) => RecordTick();
        _recorder.ActionRecorded += (_, _) => _recordedCount++;
        AttachCollection(_project.Actions);

        NewCommand = new AsyncRelayCommand(_ => NewAsync(), _ => IsIdle);
        OpenCommand = new AsyncRelayCommand(_ => OpenAsync(), _ => IsIdle);
        SaveCommand = new AsyncRelayCommand(_ => SaveAsync(false), _ => IsIdle);
        SaveAsCommand = new AsyncRelayCommand(_ => SaveAsync(true), _ => IsIdle);
        SelectWindowCommand = new AsyncRelayCommand(_ => SelectWindowAsync(), _ => CanChooseTarget);
        SteamCommand = new RelayCommand(_ => SelectSteam(), _ => CanChooseTarget);
        ConnectSteamCommand = new AsyncRelayCommand(_ => ConnectSteamAsync(), _ => CanConnectSteam);
        CancelSteamConnectCommand = new RelayCommand(_ => CancelSteamConnection(), _ => IsConnectingSteam);
        StartRecordCommand = new RelayCommand(_ => StartRecording(), _ => CanRecord);
        StopRecordCommand = new RelayCommand(_ => StopRecording(), _ => IsRecording);
        CancelRecordCommand = new RelayCommand(_ => CancelRecording(), _ => IsRecording);
        RunCommand = new AsyncRelayCommand(_ => PlayAsync(RunScope.Workflow), _ => CanPlay);
        RunStepCommand = new AsyncRelayCommand(_ => PlayAsync(RunScope.Selected), _ => CanPlay && SelectedAction?.Enabled == true);
        RunFromCommand = new AsyncRelayCommand(_ => PlayAsync(RunScope.FromSelection), _ => CanPlay && SelectedAction != null);
        CheckCommand = new AsyncRelayCommand(_ => PlayAsync(RunScope.Check), _ => CanEditWorkflow && ScheduleError.Length == 0 && Actions.Count > 0);
        ExportReportCommand = new AsyncRelayCommand(_ => ExportReportAsync(), _ => IsIdle && HasReport && !IsPreview);
        ClearLogCommand = new RelayCommand(_ => { SetLastReport(null); RunLog.Clear(); RunSummary = string.Empty; LastRunFailed = false; RaiseCommandStates(); }, _ => IsIdle && RunLog.Count > 0);
        RestoreScriptCommand = new RelayCommand(_ =>
        {
            SyncScriptFromVisual();
            StatusText = L("Last valid script restored.", "Đã khôi phục mã lệnh hợp lệ gần nhất.");
        }, _ => IsIdle && !string.IsNullOrEmpty(ScriptErrors));
        PracticeCommand = new AsyncRelayCommand(_ => OpenPracticeAsync(), _ => IsIdle && CanConnect);
        OpenGameExampleCommand = new AsyncRelayCommand(_ => OpenGameExampleAsync(), _ => IsIdle);
        UseGameModeCommand = new RelayCommand(_ =>
        {
            if (IsIdle && OfferGameMode) ActiveMode = SuggestedGameMode;
        }, _ => IsIdle && OfferGameMode);
        SampleCommand = new RelayCommand(_ => InsertExample(), _ => CanEditWorkflow && Actions.Count == 0);
        PauseCommand = new RelayCommand(_ => TogglePause(), _ => IsRunning && _runner.IsRunning);
        StopRunCommand = new RelayCommand(_ => StopRun(), _ => IsRunning);
        EditCommand = new RelayCommand(_ => EditSelected(), _ => SelectedAction is not null && CanEditWorkflow);
        DeleteCommand = new RelayCommand(_ => DeleteSelected(), _ => SelectedAction is not null && CanEditWorkflow);
        ClearAllCommand = new RelayCommand(_ => ClearAll(), _ => Actions.Count > 0 && CanEditWorkflow);
        UndoCommand = new RelayCommand(_ => UndoWorkflow(), _ => _workflowHistory.CanUndo && CanEditWorkflow);
        RedoCommand = new RelayCommand(_ => RedoWorkflow(), _ => _workflowHistory.CanRedo && CanEditWorkflow);
        DuplicateCommand = new RelayCommand(_ => DuplicateSelected(), _ => SelectedAction is not null && CanEditWorkflow);
        CopyCommand = new RelayCommand(_ => CopySelected(), _ => SelectedAction is not null && CanEditWorkflow);
        CutCommand = new RelayCommand(_ => CutSelected(), _ => SelectedAction is not null && CanEditWorkflow);
        PasteCommand = new RelayCommand(_ => PasteAfterSelected(), _ => _actionClipboard is not null && CanEditWorkflow);
        ToggleEnabledCommand = new RelayCommand(_ => ToggleSelectedEnabled(), _ => SelectedAction is not null && CanEditWorkflow);
        MoveUpCommand = new RelayCommand(_ => MoveSelected(-1), _ => CanMove(-1));
        MoveDownCommand = new RelayCommand(_ => MoveSelected(1), _ => CanMove(1));
        InsertAboveCommand = new RelayCommand(p => AddAction((string?)p ?? "Wait", true), _ => SelectedAction is not null && CanEditWorkflow);
        InsertBelowCommand = new RelayCommand(p => AddAction((string?)p ?? "Wait", false), _ => SelectedAction is not null && CanEditWorkflow);
        AddActionCommand = new RelayCommand(p => AddAction((string?)p ?? "Wait", null), _ => CanEditWorkflow);
        ManageFunctionsCommand = new RelayCommand(_ => OpenFunctionPanel(), _ => CanEditWorkflow);
        NewFunctionCommand = new RelayCommand(_ => NewFunction(), _ => CanEditWorkflow);
        SaveFunctionCommand = new RelayCommand(_ => SaveFunction(), _ => SelectedFunction is not null && CanEditWorkflow);
        DeleteFunctionCommand = new RelayCommand(_ => DeleteFunction(), _ => SelectedFunction is not null && CanEditWorkflow);
        CloseFunctionPanelCommand = new RelayCommand(_ => CloseFunctionPanel());
        SyncScriptFromVisual();
        _workflowHistory.Reset(Project);
    }

    public bool IsPreview => _settings?.IsPreview == true;
    public bool CanConnect => !IsPreview;
    public string EditorLanguage => LocalizationService.Language;
    public bool HasSelectedFunction => SelectedFunction != null;
    public bool IsIdle => !IsRecording && !IsRunning && !IsPicking && !_isSaving;
    public bool CanEditWorkflow => IsIdle && string.IsNullOrEmpty(ScriptErrors);
    public AutomationProject Project { get => _project; private set { if (SetProperty(ref _project, value)) { OnPropertyChanged(nameof(Actions)); OnPropertyChanged(nameof(ProjectTitle)); OnPropertyChanged(nameof(TargetSummary)); } } }
    public ObservableCollection<AutomationAction> Actions => Project.Actions;
    public ObservableCollection<AutomationFunction> Functions => Project.Functions;
    public bool IsFunctionPanelOpen { get => _isFunctionPanelOpen; set => SetProperty(ref _isFunctionPanelOpen, value); }
    public AutomationFunction? SelectedFunction { get => _selectedFunction; set { if (ReferenceEquals(_selectedFunction, value)) return; if (_selectedFunction is not null && _functionDraftDirty && !SaveFunction()) { OnPropertyChanged(); return; } if (!SetProperty(ref _selectedFunction, value)) return; OnPropertyChanged(nameof(HasSelectedFunction)); _loadingFunctionDraft = true; FunctionNameDraft = value?.Name ?? string.Empty; FunctionScriptDraft = value is null ? string.Empty : _scriptParser.Serialize(value.Actions); _loadingFunctionDraft = false; _functionDraftDirty = false; FunctionErrors = string.Empty; RaiseCommandStates(); } }
    public string FunctionNameDraft { get => _functionNameDraft; set { if (SetProperty(ref _functionNameDraft, value) && !_loadingFunctionDraft) { _functionDraftDirty = true; MarkModified(); } } }
    public string FunctionScriptDraft { get => _functionScriptDraft; set { if (SetProperty(ref _functionScriptDraft, value) && !_loadingFunctionDraft) { _functionDraftDirty = true; MarkModified(); } } }
    public string FunctionErrors { get => _functionErrors; private set => SetProperty(ref _functionErrors, value); }
    public AutomationAction? SelectedAction { get => _selectedAction; set { if (SetProperty(ref _selectedAction, value)) RaiseCommandStates(); } }
    public string ProjectTitle => (Project.Name == "Untitled Project" ? L("Untitled project", "Dự án chưa đặt tên") : Project.Name) + (IsModified ? " *" : string.Empty);
    public string TargetSummary => IsPractice ? TargetName : Project.Target is null ? LocalizationService.Get("NoTarget") : $"{Project.Target.ProcessName} - {Project.Target.WindowTitle}";
    public int RepeatCount { get => Project.RepeatCount; set { var safe = Math.Clamp(value, 1, 1_000_000); if (Project.RepeatCount == safe) return; Project.RepeatCount = safe; OnPropertyChanged(); MarkModified(); ResetScheduleDraft(); } }
    public string RepeatMode { get => RepeatModes.Normalize(Project.RepeatMode); set { var safe = RepeatModes.Normalize(value); if (Project.RepeatMode == safe) return; Project.RepeatMode = safe; OnPropertyChanged(); MarkModified(); ResetScheduleDraft(); } }
    public int RepeatDurationMinutes { get => Project.RepeatDurationMinutes; set { var safe = Math.Clamp(value, 1, 10080); if (Project.RepeatDurationMinutes == safe) return; Project.RepeatDurationMinutes = safe; OnPropertyChanged(); MarkModified(); ResetScheduleDraft(); } }
    public string StopAtTime { get => Project.StopAtTime; set { var safe = value?.Trim() ?? string.Empty; if (Project.StopAtTime == safe) return; Project.StopAtTime = safe; OnPropertyChanged(); MarkModified(); ResetScheduleDraft(); } }
    public string ScriptText
    {
        get => _scriptText;
        set
        {
            if (_syncingScript || !IsIdle || !SetProperty(ref _scriptText, value)) return;
            MarkModified();
            ApplyScript(value);
        }
    }
    public string ScriptErrors
    {
        get => _scriptErrors;
        private set { if (SetProperty(ref _scriptErrors, value)) RaiseCommandStates(); }
    }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string RecordingTime { get => _recordingTime; private set => SetProperty(ref _recordingTime, value); }
    public bool IsModified { get => _isModified; private set { if (SetProperty(ref _isModified, value)) OnPropertyChanged(nameof(ProjectTitle)); } }
    public bool IsPicking { get => _isPicking; private set { if (SetProperty(ref _isPicking, value)) RaiseCommandStates(); } }
    public bool IsRecording { get => _isRecording; private set { if (SetProperty(ref _isRecording, value)) { RaiseCommandStates(); SyncCoordinateOverlay(); } } }
    public bool IsRunning { get => _isRunning; private set { if (SetProperty(ref _isRunning, value)) { RaiseCommandStates(); SyncCoordinateOverlay(); } } }
    public bool IsPaused { get => _isPaused; private set { if (SetProperty(ref _isPaused, value)) OnPropertyChanged(nameof(PauseButtonText)); } }
    public string PauseButtonText => IsPaused ? LocalizationService.Get("Resume") : LocalizationService.Get("Pause");
    public bool HasTarget => Project.Target is not null;
    public bool ShowCoordinateMap { get => Project.ShowCoordinateMap; set { if (Project.ShowCoordinateMap == value) return; Project.ShowCoordinateMap = value; OnPropertyChanged(); MarkModified(); SyncCoordinateOverlay(); } }
    public bool ShowCoordinateGrid { get => Project.ShowCoordinateGrid; set { if (Project.ShowCoordinateGrid == value) return; Project.ShowCoordinateGrid = value; OnPropertyChanged(); MarkModified(); SyncCoordinateOverlay(); } }
    public string MarkerColor { get => Project.MarkerColor; set { var safe = value is "#FF727E" or "#55D6A0" or "#F4B860" or "#B69CFF" ? value : "#74A7FF"; if (Project.MarkerColor == safe) return; Project.MarkerColor = safe; OnPropertyChanged(); MarkModified(); SyncCoordinateOverlay(); } }
    public string MarkerShape { get => MarkerShapes.Normalize(Project.MarkerShape); set { var safe = MarkerShapes.Normalize(value); if (Project.MarkerShape == safe) return; Project.MarkerShape = safe; OnPropertyChanged(); MarkModified(); SyncCoordinateOverlay(); } }

    public ICommand NewCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand SelectWindowCommand { get; }
    public ICommand StartRecordCommand { get; }
    public ICommand StopRecordCommand { get; }
    public ICommand CancelRecordCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand StopRunCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ClearAllCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand CutCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand ToggleEnabledCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand InsertAboveCommand { get; }
    public ICommand InsertBelowCommand { get; }
    public ICommand AddActionCommand { get; }
    public ICommand ManageFunctionsCommand { get; }
    public ICommand NewFunctionCommand { get; }
    public ICommand SaveFunctionCommand { get; }
    public ICommand DeleteFunctionCommand { get; }
    public ICommand CloseFunctionPanelCommand { get; }

    public void MoveAction(int oldIndex, int newIndex)
    {
        if (!CanEditWorkflow || oldIndex < 0 || newIndex < 0 || oldIndex >= Actions.Count || newIndex >= Actions.Count || oldIndex == newIndex) return;
        Actions.Move(oldIndex, newIndex); SelectedAction = Actions[newIndex];
    }

    public void AddActionAt(string type, int insertionIndex)
    {
        if (CanEditWorkflow) AddAction(type, null, insertionIndex);
    }

    public void ToggleRunFromHotkey()
    {
        if (IsPreview) return;
        if (IsRunning) { StopRun(); return; }
        if (IsRecording) { StopRecording(); return; }
        if (IsPicking) { _pickCancellation?.Cancel(); return; }
        if (ScheduleError.Length > 0) { StatusText = ScheduleError; return; }
        if (!GameModeMatches) { StatusText = GameModeMismatchHint; return; }
        if (!_stopAvailable) { StatusText = LocalizationService.Get("HotkeyUnavailable"); return; }
        if (RunCommand.CanExecute(null)) RunCommand.Execute(null);
        else if (IsIdle) StatusText = RunHelp;
    }

    public void TogglePauseFromHotkey()
    {
        if (PauseCommand.CanExecute(null)) { TogglePause(); return; }
        StatusText = LocalizationService.Language == "vi" ? "Không có quy trình đang chạy để tạm dừng" : "No running workflow to pause";
    }

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(EditorLanguage));
        RefreshReportText();
        if (ScriptErrors.Length > 0)
            ScriptErrors = string.Join(Environment.NewLine, _scriptParser.Parse(ScriptText).Errors);
        if (FunctionErrors.Length > 0 && _functionDraftDirty)
        {
            var parsed = _scriptParser.Parse(FunctionScriptDraft);
            if (!parsed.IsValid) FunctionErrors = string.Join(Environment.NewLine, parsed.Errors);
        }
        NotifyTarget(); NotifyPractice(); NotifyScheduleDraft(); OnPropertyChanged(nameof(PauseButtonText));
        OnPropertyChanged(nameof(ProjectTitle)); OnPropertyChanged(nameof(RecordingLabel));
        if (IsIdle) StatusText = SelectionStatus;
    }

    public Task<bool> TryCloseAsync() => ConfirmContinueAsync();

    private bool ApplyPendingEdits()
    {
        if (ScheduleError.Length > 0) { StatusText = ScheduleError; return false; }
        if (!string.IsNullOrEmpty(ScriptErrors))
        {
            StatusText = L("Fix the script errors before saving or running.", "Hãy sửa lỗi mã lệnh trước khi lưu hoặc chạy.");
            return false;
        }
        if (!_functionDraftDirty || SaveFunction()) return true;
        IsFunctionPanelOpen = true;
        StatusText = L("Fix the function errors before saving or running.", "Hãy sửa lỗi trong hàm trước khi lưu hoặc chạy.");
        return false;
    }

    private void ApplyScript(string value)
    {
        var result = _scriptParser.Parse(value);
        ScriptErrors = string.Join(Environment.NewLine, result.Errors);
        if (!result.IsValid)
        {
            StatusText = L("Fix the script errors to enable playback.", "Sửa lỗi mã lệnh để có thể chạy.");
            RaiseCommandStates();
            return;
        }
        _syncingScript = true;
        try
        {
            ReplaceActions(result.Actions);
            StatusText = L("Script applied to the workflow", "Đã cập nhật quy trình từ mã lệnh");
        }
        finally { _syncingScript = false; }
    }

    private async Task NewAsync()
    {
        if (!await ConfirmContinueAsync()) return;
        LoadEditor(new AutomationProject(), null);
        StatusText = LocalizationService.Get("Ready");
    }

    private void LoadEditor(AutomationProject project, string? path, string? revision = null)
    {
        EndPractice();
        _practiceMode = PlaybackModes.GameBackground;
        ExampleOpen = false;
        // Discard the OLD function draft before WPF refreshes the selection against the new list.
        _functionDraftDirty = false;
        SelectedFunction = null;
        IsFunctionPanelOpen = false;
        DetachCollection(Actions);
        Project = project;
        AttachCollection(Actions);
        _previewSource = IsPreview ? path : null;
        _projectPath = IsPreview ? null : path;
        _projectRevision = IsPreview ? null : revision;
        SelectedAction = null;
        _currentRow = null;
        _steamConnected = false;
        LastRunFailed = false;
        SetLastReport(null);
        RunLog.Clear();
        RunSummary = string.Empty;
        _actionClipboard = null;
        SyncScriptFromVisual();
        _workflowHistory.Reset(Project);
        NotifyScheduleChanged();
        NotifyTarget();
        NotifyPractice();
        IsModified = false;
        RaiseCommandStates();
    }

    internal async Task OpenAsync(string? path = null)
    {
        if (!IsIdle || !await ConfirmContinueAsync() || !IsIdle) return;
        path ??= _dialogs.OpenProject();
        if (path is null) return;
        _isSaving = true;
        RaiseCommandStates();
        try
        {
            path = Path.GetFullPath(path);
            var (loaded, revision) = await _projectService.LoadTrackedAsync(path);
            if (!IsPreview && loaded.Target is { IsSteam: false }) _windowManager.Resolve(loaded.Target);
            // Preview edits are made on a copy. The first save always asks for a destination.
            LoadEditor(loaded, path, revision);
            StatusText = L("Opened ", "Đã mở ") + Path.GetFileName(path);
        }
        catch (Exception ex) { _dialogs.Error(L("Could not open project", "Không mở được dự án"), ex.Message); }
        finally { _isSaving = false; RaiseCommandStates(); }
    }

    internal async Task<bool> SaveAsync(bool saveAs)
    {
        if (_isSaving || !ApplyPendingEdits()) return false;
        var path = saveAs || string.IsNullOrWhiteSpace(_projectPath) ? _dialogs.SaveProject(Project.Name) : _projectPath;
        if (path is null) return false;
        var document = Project;
        var previousName = document.Name;
        var revision = _editRevision;
        _isSaving = true;
        RaiseCommandStates();
        try
        {
            path = Path.GetFullPath(path);
            if (_previewSource != null && string.Equals(_previewSource, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L("Choose another file to keep the preview source unchanged.",
                    "Hãy chọn tệp khác để giữ nguyên bản gốc đang xem trước."));
            document.Name = Path.GetFileNameWithoutExtension(path);
            var written = await _projectService.SaveTrackedAsync(document, path, saveAs ? null : _projectRevision);
            if (document != Project) return false;
            _projectPath = path;
            _projectRevision = written;
            IsModified = _editRevision != revision;
            OnPropertyChanged(nameof(ProjectTitle));
            StatusText = IsModified
                ? L("Saved an earlier revision. Save the new edits again.", "Đã lưu phiên bản trước. Hãy lưu lại các thay đổi mới.")
                : L("Saved ", "Đã lưu ") + Path.GetFileName(path);
            return !IsModified;
        }
        catch (Exception ex)
        {
            document.Name = previousName;
            OnPropertyChanged(nameof(ProjectTitle));
            _dialogs.Error(L("Could not save project", "Không lưu được dự án"), ex.Message);
            return false;
        }
        finally { _isSaving = false; RaiseCommandStates(); }
    }

    private async Task<bool> ConfirmContinueAsync()
    {
        if (_isSaving) return false;
        if (!IsModified) return true;
        var result = MessageBox.Show(Application.Current.MainWindow,
            L($"Save changes to {Project.Name} before continuing?", $"Lưu thay đổi của {Project.Name} trước khi tiếp tục?"),
            L("Unsaved changes", "Thay đổi chưa lưu"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        return result == MessageBoxResult.No || (result == MessageBoxResult.Yes && await SaveAsync(false));
    }

    private void StopRecording()
    {
        var recorded = _recorder.Stop();
        var notice = _recorder.StopReason ?? _recorder.RecordingNotice;
        _recordTimer.Stop();
        IsRecording = false;
        if (recorded.Count == 0)
        {
            StatusText = notice ?? L("Nothing captured. The previous workflow is unchanged.", "Chưa ghi được thao tác nào. Đã giữ nguyên quy trình cũ.");
            return;
        }
        ReplaceActions(_recordChoice == RecordChoice.Replace ? recorded : Actions.Concat(recorded));
        MarkModified();
        var summary = L($"Recording stopped - {recorded.Count} actions captured", $"Đã dừng ghi - nhận {recorded.Count} thao tác");
        StatusText = notice == null ? summary : $"{summary}. {notice}";
    }

    private void CancelRecording() { _recorder.Cancel(); _recordTimer.Stop(); IsRecording = false; RecordingTime = "00:00:00"; StatusText = LocalizationService.Language == "vi" ? "Đã hủy ghi - quy trình trước đó được giữ nguyên" : "Recording cancelled - previous workflow preserved"; }
    private PlaybackRunOptions CreateRunOptions()
    {
        var mode = RepeatModes.Normalize(RepeatMode);
        if (mode == RepeatModes.Count) return PlaybackRunOptions.Count(RepeatCount);
        if (mode == RepeatModes.Infinite) return new(mode, RepeatCount, TimeSpan.Zero, null);
        if (mode == RepeatModes.Duration) return new(mode, RepeatCount, TimeSpan.FromMinutes(RepeatDurationMinutes), null);
        if (!TimeSpan.TryParseExact(StopAtTime, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var clock) || clock >= TimeSpan.FromDays(1))
            throw new InvalidOperationException(LocalizationService.Language == "vi" ? "Giờ dừng không hợp lệ. Hãy nhập theo dạng HH:mm, ví dụ 23:30." : "Invalid stop time. Use HH:mm, for example 23:30.");
        return new(mode, RepeatCount, TimeSpan.Zero, PlaybackRunOptions.GetNextStopAt(clock, DateTimeOffset.Now));
    }
    private void TogglePause()
    {
        if (!_runner.IsRunning) return;
        if (!IsPaused)
        {
            _runner.Pause();
            IsPaused = true;
            Report(L("Paused", "Đang tạm dừng"));
            return;
        }

        // PauseButtonText tracks the manual gate. Releasing it cannot restore a
        // minimized window or take focus back from the user's active application.
        _runner.Resume();
        IsPaused = false;
        _showingPause = _runner.IsPaused;
        Report(!_showingPause ? L("Resumed", "Đã tiếp tục")
            : ActiveMode == PlaybackModes.GameForeground
                ? L("Waiting for the game. Return to its window to continue.",
                    "Đang chờ game. Hãy quay lại cửa sổ game để tiếp tục.")
                : L("Waiting for the target. Restore its window to continue.",
                    "Đang chờ cửa sổ đích. Hãy khôi phục cửa sổ để tiếp tục."));
    }

    private void AddAction(string type, bool? above, int? insertionIndex = null)
    {
        AutomationAction action = type switch { "Click" => new ClickAction(), "RightClick" => new RightClickAction(), "DoubleClick" => new DoubleClickAction(), "Drag" => new BackgroundAutomationStudio.Models.DragAction(), "Scroll" => new ScrollAction(), "MovePointer" => new MovePointerAction(), "WaitForImage" => new WaitForImageAction(), "ClickImage" => new ClickImageAction(), "WaitForColor" => new WaitForColorAction(), "ClickColor" => new ClickColorAction(), "CallFunction" => new CallFunctionAction(), "TypeText" => new TypeTextAction(), "KeyPress" => new KeyPressAction(), "KeyHold" => new KeyHoldAction(), _ => new WaitAction() };
        if (action is CallFunctionAction && Functions.Count == 0)
        {
            StatusText = LocalizationService.Language == "vi" ? "Hãy tạo ít nhất một hàm dùng lại trước khi thêm bước CALL" : "Create at least one reusable function before adding a CALL step";
            OpenFunctionPanel();
            if (Functions.Count == 0) NewFunction();
            return;
        }
        var edited = _dialogs.EditAction(action, IsPreview ? null : Project.Target, Functions, true); if (edited is null) return;
        var index = insertionIndex ?? (above is null || SelectedAction is null
            ? Actions.Count : Actions.IndexOf(SelectedAction) + (above.Value ? 0 : 1));
        // A palette drop should create one collection change and one undo entry.
        Actions.Insert(Math.Clamp(index, 0, Actions.Count), edited);
        SelectedAction = edited;
    }

    private void EditSelected()
    {
        if (SelectedAction is not { } original) return;
        var edited = _dialogs.EditAction(original, IsPreview ? null : Project.Target, Functions);
        if (edited is null) return;
        var index = Actions.IndexOf(original);
        if (index < 0) return;
        edited.Id = original.Id;
        Actions[index] = edited;
        SelectedAction = edited;
    }
    private void OpenFunctionPanel()
    {
        IsFunctionPanelOpen = true;
        SelectedFunction ??= Functions.FirstOrDefault();
    }

    private void NewFunction()
    {
        if (_functionDraftDirty && !SaveFunction()) return;
        var baseName = LocalizationService.Language == "vi" ? "Hàm mới" : "New function";
        var index = 1;
        var name = baseName;
        while (Functions.Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{baseName} {++index}";
        var function = new AutomationFunction { Name = name, Actions = new([new WaitAction { Milliseconds = 500 }]) };
        Functions.Add(function);
        OnPropertyChanged(nameof(Functions));
        SelectedFunction = function;
        IsFunctionPanelOpen = true;
        MarkModified(); CaptureWorkflowHistory();
    }

    private bool SaveFunction()
    {
        if (SelectedFunction is null) return true;
        var name = FunctionNameDraft.Trim();
        if (string.IsNullOrWhiteSpace(name)) { FunctionErrors = LocalizationService.Language == "vi" ? "Tên hàm không được để trống." : "Function name cannot be empty."; return false; }
        if (Functions.Any(item => item != SelectedFunction && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { FunctionErrors = LocalizationService.Language == "vi" ? "Tên hàm đã tồn tại." : "A function with this name already exists."; return false; }
        var parsed = _scriptParser.Parse(FunctionScriptDraft);
        if (!parsed.IsValid || parsed.Actions.Count == 0) { FunctionErrors = parsed.IsValid ? (LocalizationService.Language == "vi" ? "Hàm cần ít nhất một bước." : "A function needs at least one step.") : string.Join(Environment.NewLine, parsed.Errors); return false; }
        if (!string.IsNullOrEmpty(ScriptErrors))
        {
            FunctionErrors = L("Fix the main script before applying this function.", "Hãy sửa mã lệnh chính trước khi lưu hàm.");
            return false;
        }
        _suspendWorkflowHistory = true;
        try { WorkflowFunctionCatalog.ApplyEdit(Project, SelectedFunction, name, parsed.Actions); }
        catch (InvalidOperationException ex) { FunctionErrors = ex.Message; return false; }
        finally { _suspendWorkflowHistory = false; }
        FunctionErrors = string.Empty;
        _functionDraftDirty = false;
        OnPropertyChanged(nameof(Functions));
        MarkModified(); SyncScriptFromVisual(); CaptureWorkflowHistory(); SyncCoordinateOverlay();
        StatusText = LocalizationService.Language == "vi" ? $"Đã lưu hàm {name}" : $"Saved function {name}";
        return true;
    }

    private void CloseFunctionPanel()
    {
        if (_functionDraftDirty && !SaveFunction()) return;
        IsFunctionPanelOpen = false;
    }

    private void DeleteFunction()
    {
        if (SelectedFunction is null) return;
        var usedByWorkflow = Actions.OfType<CallFunctionAction>().Any(call => call.FunctionId == SelectedFunction.Id || call.FunctionName.Equals(SelectedFunction.Name, StringComparison.OrdinalIgnoreCase));
        var usedByFunction = Functions.Where(item => item != SelectedFunction).SelectMany(item => item.Actions).OfType<CallFunctionAction>().Any(call => call.FunctionId == SelectedFunction.Id || call.FunctionName.Equals(SelectedFunction.Name, StringComparison.OrdinalIgnoreCase));
        if (usedByWorkflow || usedByFunction) { FunctionErrors = LocalizationService.Language == "vi" ? "Hãy xóa các bước CALL đang dùng hàm này trước." : "Remove CALL steps that use this function first."; return; }
        var index = Functions.IndexOf(SelectedFunction);
        _functionDraftDirty = false;
        Functions.Remove(SelectedFunction);
        OnPropertyChanged(nameof(Functions));
        SelectedFunction = Functions.Count == 0 ? null : Functions[Math.Min(index, Functions.Count - 1)];
        MarkModified(); CaptureWorkflowHistory(); SyncCoordinateOverlay();
    }
    private void DeleteSelected() { if (SelectedAction is null) return; var index = Actions.IndexOf(SelectedAction); Actions.Remove(SelectedAction); SelectedAction = Actions.Count == 0 ? null : Actions[Math.Min(index, Actions.Count - 1)]; }
    private void ClearAll()
    {
        var message = LocalizationService.Language == "vi" ? "Xóa toàn bộ thao tác trong quy trình?" : "Delete every action in this workflow?";
        var title = LocalizationService.Language == "vi" ? "Xóa tất cả thao tác" : "Clear all actions";
        if (MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        ReplaceActions([]);
        MarkModified();
        StatusText = LocalizationService.Language == "vi" ? "Đã xóa toàn bộ thao tác" : "All workflow actions were cleared";
    }
    private void UndoWorkflow()
    {
        if (!ApplyPendingEdits()) return;
        if (_workflowHistory.TryUndoProject(out var snapshot))
            RestoreWorkflowSnapshot(snapshot, L("Undid workflow change", "Đã hoàn tác thay đổi"));
    }

    private void RedoWorkflow()
    {
        if (!ApplyPendingEdits()) return;
        if (_workflowHistory.TryRedoProject(out var snapshot))
            RestoreWorkflowSnapshot(snapshot, L("Redid workflow change", "Đã áp dụng lại thay đổi"));
    }

    private void RestoreWorkflowSnapshot(WorkflowSnapshot snapshot, string status)
    {
        var selectedFunction = SelectedFunction?.Id;
        _suspendWorkflowHistory = true;
        try
        {
            _functionDraftDirty = false;
            SelectedFunction = null;
            Project.Functions = new(snapshot.Functions);
            OnPropertyChanged(nameof(Functions));
            SelectedFunction = Functions.FirstOrDefault(f => f.Id == selectedFunction)
                ?? (IsFunctionPanelOpen ? Functions.FirstOrDefault() : null);
            ReplaceActions(snapshot.Actions);
            MarkModified();
            StatusText = status;
        }
        finally { _suspendWorkflowHistory = false; }
        RaiseCommandStates();
    }

    private void DuplicateSelected() { if (SelectedAction is null) return; var clone = SelectedAction.Clone(); var index = Actions.IndexOf(SelectedAction) + 1; Actions.Insert(index, clone); SelectedAction = clone; }
    private bool CopySelected()
    {
        if (SelectedAction is null) return false;
        var copy = SelectedAction.Clone();
        if (copy is CallFunctionAction call)
        {
            // A DSL call may only have a name. Pin the current definition before the
            // user can rename it, delete it or give the old name to a different function.
            var definition = new WorkflowFunctionCatalog(Functions).Resolve(call);
            if (definition == null)
            {
                _actionClipboard = null;
                RaiseCommandStates();
                StatusText = L("Select an existing function before copying this call.",
                    "Hãy chọn một hàm đang có trước khi sao chép lệnh gọi này.");
                return false;
            }
            call.FunctionId = definition.Id;
            call.FunctionName = definition.Name;
            call.AvailableFunctions = [];
        }
        _actionClipboard = copy;
        StatusText = L("Action copied", "Đã sao chép thao tác");
        RaiseCommandStates();
        return true;
    }

    private void CutSelected()
    {
        if (!CopySelected()) return;
        DeleteSelected();
        StatusText = L("Action cut - press Ctrl+V to paste", "Đã cắt thao tác - nhấn Ctrl+V để dán");
    }

    private void PasteAfterSelected()
    {
        if (_actionClipboard is null) return;
        var pasted = _actionClipboard.Clone();
        if (pasted is CallFunctionAction call)
        {
            // Never fall back to a reused name. Undo may restore the original ID,
            // so keep the clipboard even if this individual paste cannot proceed.
            var definition = Functions.FirstOrDefault(item => item.Id == call.FunctionId);
            if (definition == null)
            {
                StatusText = L("The copied function was deleted. Restore it or copy another call.",
                    "Hàm đã sao chép đã bị xóa. Hãy khôi phục hàm hoặc sao chép lệnh gọi khác.");
                return;
            }
            call.FunctionName = definition.Name;
        }
        var index = SelectedAction is null ? Actions.Count : Actions.IndexOf(SelectedAction) + 1;
        Actions.Insert(index, pasted); SelectedAction = pasted;
        StatusText = LocalizationService.Language == "vi" ? "Đã dán thao tác" : "Action pasted";
    }
    private void ToggleSelectedEnabled()
    {
        if (SelectedAction is null) return;
        SelectedAction.Enabled = !SelectedAction.Enabled;
        StatusText = LocalizationService.Language == "vi" ? (SelectedAction.Enabled ? "Đã bật thao tác" : "Đã bỏ qua thao tác") : (SelectedAction.Enabled ? "Action enabled" : "Action skipped");
    }
    private bool CanMove(int delta) => SelectedAction is not null && CanEditWorkflow && Actions.IndexOf(SelectedAction) + delta >= 0 && Actions.IndexOf(SelectedAction) + delta < Actions.Count;
    private void MoveSelected(int delta) { if (SelectedAction is not null) MoveAction(Actions.IndexOf(SelectedAction), Actions.IndexOf(SelectedAction) + delta); }

    private void ReplaceActions(IEnumerable<AutomationAction> actions)
    {
        var next = new ObservableCollection<AutomationAction>(actions);
        DetachCollection(Actions);
        Project.Actions = next;
        OnPropertyChanged(nameof(Actions));
        AttachCollection(Actions);
        SelectedAction = null;
        SyncScriptFromVisual();
        CaptureWorkflowHistory();
        SyncCoordinateOverlay();
        RaiseCommandStates();
    }
    private void AttachCollection(ObservableCollection<AutomationAction> actions)
    {
        actions.CollectionChanged += ActionsOnCollectionChanged;
        foreach (var action in actions) action.PropertyChanged += ActionOnPropertyChanged;
        RefreshEnabledSteps();
    }

    private void DetachCollection(ObservableCollection<AutomationAction> actions)
    {
        actions.CollectionChanged -= ActionsOnCollectionChanged;
        foreach (var action in actions) action.PropertyChanged -= ActionOnPropertyChanged;
    }

    private void ActionsOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (AutomationAction action in e.OldItems) action.PropertyChanged -= ActionOnPropertyChanged;
        if (e.NewItems is not null)
            foreach (AutomationAction action in e.NewItems) action.PropertyChanged += ActionOnPropertyChanged;
        RefreshEnabledSteps();
        MarkModified();
        SyncScriptFromVisual();
        CaptureWorkflowHistory();
        RaiseCommandStates();
        SyncCoordinateOverlay();
    }

    private void ActionOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendWorkflowHistory || e.PropertyName is nameof(AutomationAction.IsCurrent) or nameof(AutomationAction.Summary)) return;
        if (e.PropertyName == nameof(AutomationAction.Enabled)) RefreshEnabledSteps();
        MarkModified(); SyncScriptFromVisual(); CaptureWorkflowHistory(); SyncCoordinateOverlay();
    }
    private void SyncScriptFromVisual() { if (_syncingScript) return; _syncingScript = true; try { _scriptText = _scriptParser.Serialize(Actions); OnPropertyChanged(nameof(ScriptText)); ScriptErrors = string.Empty; } finally { _syncingScript = false; } }
    private void MarkModified()
    {
        if (_syncingScript) return;
        _editRevision++;
        ClearFailedRow();
        IsModified = true;
    }

    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
    private void CaptureWorkflowHistory() { if (!_suspendWorkflowHistory && _workflowHistory.Capture(Project)) RaiseCommandStates(); }
    private void NotifyScheduleChanged() { ResetScheduleDraft(); OnPropertyChanged(nameof(RepeatMode)); OnPropertyChanged(nameof(RepeatCount)); OnPropertyChanged(nameof(RepeatDurationMinutes)); OnPropertyChanged(nameof(StopAtTime)); OnPropertyChanged(nameof(ShowCoordinateMap)); OnPropertyChanged(nameof(ShowCoordinateGrid)); OnPropertyChanged(nameof(MarkerColor)); OnPropertyChanged(nameof(MarkerShape)); OnPropertyChanged(nameof(Functions)); SyncCoordinateOverlay(); }
    private void SyncCoordinateOverlay()
    {
        if (IsPreview || !ShowCoordinateMap || IsRecording || IsRunning)
        {
            _coordinateOverlay.Configure(false, Project.Target, [], ShowCoordinateGrid, MarkerColor, MarkerShape);
            return;
        }
        IReadOnlyList<AutomationAction> visibleActions;
        try { visibleActions = WorkflowFunctionExpander.Expand(Actions, Functions); }
        catch { visibleActions = Actions.ToList(); }
        _coordinateOverlay.Configure(true, Project.Target, visibleActions, ShowCoordinateGrid, MarkerColor, MarkerShape);
    }
    private void RaiseCommandStates()
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanEditWorkflow));
        OnPropertyChanged(nameof(CanChooseTarget));
        OnPropertyChanged(nameof(StartPrompt));
        NotifyGuidance();
        OnPropertyChanged(nameof(ShowSteamConnect));
        OnPropertyChanged(nameof(CanConnectSteam));
        OnPropertyChanged(nameof(IsConnectingSteam));
        OnPropertyChanged(nameof(CanChangeGameLock));
        OnPropertyChanged(nameof(CanRecord));
        OnPropertyChanged(nameof(CanPlay));
        foreach (var command in new ICommand[] { PracticeCommand, OpenGameExampleCommand, UseGameModeCommand, SteamCommand, ConnectSteamCommand, CancelSteamConnectCommand, CheckCommand, RunStepCommand, RunFromCommand, ExportReportCommand, ClearLogCommand, RestoreScriptCommand, SampleCommand, NewCommand, OpenCommand, SaveCommand, SaveAsCommand, SelectWindowCommand, StartRecordCommand, StopRecordCommand, CancelRecordCommand, RunCommand, PauseCommand, StopRunCommand, EditCommand, DeleteCommand, ClearAllCommand, UndoCommand, RedoCommand, DuplicateCommand, CopyCommand, CutCommand, PasteCommand, ToggleEnabledCommand, MoveUpCommand, MoveDownCommand, InsertAboveCommand, InsertBelowCommand, AddActionCommand, ManageFunctionsCommand, NewFunctionCommand, SaveFunctionCommand, DeleteFunctionCommand, CloseFunctionPanelCommand }) if (command is RelayCommand relay) relay.RaiseCanExecuteChanged(); else if (command is AsyncRelayCommand asyncRelay) asyncRelay.RaiseCanExecuteChanged(); }
    public void Dispose() { _pickCancellation?.Cancel(); StopRun(); EndPractice(); _recordTimer.Stop(); _coordinateOverlay.Dispose(); _recorder.Dispose(); _runner.Stop(); if (_runner is IDisposable disposable) disposable.Dispose(); _windowPicker.Dispose(); }
}
