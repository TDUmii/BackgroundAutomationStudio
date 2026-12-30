using System.Windows.Input;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    private PracticeSession? _practice;
    private DispatcherTimer? _practiceMonitor;
    private string _practiceMode = PlaybackModes.GameBackground;
    public ICommand PracticeCommand { get; }
    public bool IsPractice => Project.Target?.IsPractice == true;
    public bool CanUseTarget => !IsPractice || _practice != null;
    public string PracticeButtonLabel => IsPractice
        ? L("Reopen room", "Mở lại phòng tập")
        : L("Practice room", "Phòng tập");

    private void NotifyPractice()
    {
        OnPropertyChanged(nameof(IsPractice));
        OnPropertyChanged(nameof(CanUseTarget));
        OnPropertyChanged(nameof(PracticeButtonLabel));
        OnPropertyChanged(nameof(TargetName));
        OnPropertyChanged(nameof(TargetDetail));
        NotifyMode();
    }

    private void EndPractice()
    {
        if (_practiceMonitor != null)
        {
            _practiceMonitor.Stop();
            _practiceMonitor.Tick -= PracticeTick;
            _practiceMonitor = null;
        }
        if (Project.Target is { IsPractice: true } previous) previous.VerifyPracticeWindow = null;
        _practice?.Dispose();
        _practice = null;
    }

    private void PracticeTick(object? sender, EventArgs args)
    {
        if (!IsPractice || _practice == null || _practice.IsAvailable) return;
        if (IsRunning) StopRun();
        if (IsRecording) StopRecording();
        EndPractice();
        if (Project.Target is { } room)
        {
            room.LastKnownHwnd = 0;
            room.ProcessId = 0;
            room.WindowThreadId = 0;
        }
        NotifyTarget();
        NotifyPractice();
        StatusText = L("Practice room closed. Reopen it to keep using these steps.",
            "Phòng tập đã đóng. Mở lại để dùng tiếp các bước này.");
    }

    internal async Task OpenPracticeAsync()
    {
        if (!IsIdle || IsPreview) return;
        var reconnect = IsPractice;
        if (reconnect)
        {
            if (!ApplyPendingEdits()) return;
        }
        else if (!await ConfirmContinueAsync()) return;
        if (!IsIdle) return;

        using var start = new CancellationTokenSource();
        _pickCancellation = start;
        IsPicking = true;
        var vi = EditorLanguage == "vi";
        PracticeSession? candidate = null;
        StatusText = L("Opening Night Harbor…", "Đang mở Cảng Đêm…");
        try
        {
            candidate = await PracticeSession.LaunchAsync(_windowManager, vi, start.Token);
            start.Token.ThrowIfCancellationRequested();
            var exercise = PracticeRoomProject.Create(candidate.Target, PlaybackModes.GameBackground, vi);
            var target = exercise.Target!;
            target.VerifyPracticeWindow = candidate.Verify;
            if (reconnect)
            {
                var old = Project.Target!;
                if (old.HasReferenceSize)
                {
                    target.ReferenceClientWidth = old.ReferenceClientWidth;
                    target.ReferenceClientHeight = old.ReferenceClientHeight;
                    target.ScaleToClient = old.ScaleToClient;
                }
                EndPractice();
                Project.Target = target;
            }
            else LoadEditor(exercise, null);
            _practice = candidate;
            candidate = null;
            _practiceMonitor = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _practiceMonitor.Tick += PracticeTick;
            _practiceMonitor.Start();
            NotifyTarget();
            NotifyPractice();
            StatusText = reconnect
                ? L("Room reconnected. Your steps are unchanged.", "Đã nối lại phòng tập và giữ nguyên các bước.")
                : L("Night Harbor is ready. Review the six steps, then press Run.",
                    "Cảng Đêm đã sẵn sàng. Xem sáu bước rồi nhấn Chạy quy trình.");
        }
        catch (OperationCanceledException) when (start.IsCancellationRequested)
        {
            StatusText = L("Practice cancelled", "Đã hủy mở phòng tập");
        }
        catch (Exception error)
        {
            StatusText = L("Could not open practice", "Không mở được phòng tập");
            _dialogs.Error(StatusText, error.Message);
        }
        finally
        {
            candidate?.Dispose();
            _pickCancellation = null;
            IsPicking = false;
        }
    }
}
