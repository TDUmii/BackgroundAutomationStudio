using System.IO;
using System.Windows.Input;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    private RunReportRecorder? _inProgressReport;
    private RunReportRecorder? _lastReport;
    public ICommand ExportReportCommand { get; }
    public bool HasReport => _lastReport?.IsFinished == true;
    internal string? LastReportJson => _lastReport?.ToJson();

    public string ReportTitle
    {
        get
        {
            if (_lastReport?.Totals is not { } run) return string.Empty;
            var result = run.End switch
            {
                RunEnd.Completed => L("Playback complete", "Đã phát xong"),
                RunEnd.Checked => L("Checked without input", "Kiểm tra không gửi thao tác"),
                RunEnd.Cancelled => L("Stopped", "Đã dừng"),
                RunEnd.Failed => L("Failed", "Có lỗi"),
                RunEnd.ScheduleReached => L("Scheduled stop", "Đã đến lịch dừng"),
                RunEnd.PausedMidAction => L("Paused during input", "Đã ngắt khi tạm dừng"),
                RunEnd.Interrupted => L("Input interrupted", "Thao tác bị ngắt"),
                _ => L("Did not run", "Chưa chạy")
            };
            var elapsed = run.ElapsedMs < 1000 ? $"{run.ElapsedMs:N0} ms" : $"{run.ElapsedMs / 1000d:N1} s";
            return $"{result}   ·   {elapsed}";
        }
    }

    public string ReportDetail
    {
        get
        {
            if (_lastReport?.Totals is not { } run) return string.Empty;
            var rows = run.End == RunEnd.Checked
                ? L($"{run.Planned:N0} enabled steps", $"{run.Planned:N0} bước đang bật")
                : L($"{run.Started:N0} steps started", $"Đã bắt đầu {run.Started:N0} bước");
            var detail = L($"{rows}   ·   {run.Submitted:N0} input steps sent   ·   {run.Matched:N0} visual checks passed",
                $"{rows}   ·   Đã gửi {run.Submitted:N0} bước   ·   Đạt {run.Matched:N0} điều kiện hình ảnh");
            if (run.SourceRow is { } line) detail += L($"   ·   Row {line}", $"   ·   Dòng {line}");
            if (run.PartialInput) detail += L(". Some input may have been sent before stopping.",
                ". Một phần thao tác có thể đã gửi trước khi dừng.");
            if (run.Omitted > 0) detail += L($" Export contains the last {RunReportRecorder.Capacity} steps.",
                $" Tệp xuất giữ {RunReportRecorder.Capacity} bước gần nhất.");
            return detail;
        }
    }

    private void SetLastReport(RunReportRecorder? report)
    {
        _lastReport = report;
        OnPropertyChanged(nameof(HasReport));
        RefreshReportText();
    }

    private void RefreshReportText()
    {
        OnPropertyChanged(nameof(ReportTitle));
        OnPropertyChanged(nameof(ReportDetail));
    }

    internal async Task<bool> ExportReportAsync(string? destination = null, bool overwrite = false)
    {
        if (IsPreview || !IsIdle || _lastReport is not { IsFinished: true } report) return false;
        if (destination == null)
        {
            destination = _dialogs.SaveRunReport();
            if (destination == null || !IsIdle || _lastReport != report) return false;
            // SaveFileDialog requests explicit confirmation when a file already exists.
            overwrite = File.Exists(destination);
        }
        try
        {
            var path = Path.GetFullPath(destination);
            if (_projectPath != null && string.Equals(Path.GetFullPath(_projectPath), path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L("Choose a different file. This is the open project.",
                    "Hãy chọn tệp khác. Đây là dự án đang mở."));
            await report.SaveAsync(path, overwrite: overwrite);
            if (_lastReport == report) StatusText = L("Run report saved on this computer.", "Đã lưu báo cáo trên máy này.");
            return true;
        }
        catch (Exception ex)
        {
            _dialogs.Error(LocalizationService.Get("ExportReport"), ex.Message);
            return false;
        }
    }
}
