using System.Windows;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Views;

internal enum GuideAction { None, Practice, Steam, Shortcuts }

internal readonly record struct GuideAvailability(
    bool IsPreview, bool CanPractice, bool CanChooseSteam, bool Run, bool Pause, bool Record);

public partial class QuickGuideWindow : Window
{
    internal sealed record Instruction(int Number, string Title, string Detail);
    internal sealed record Shortcut(string Keys, string Description, bool Available = true)
    {
        public Visibility Warning => Available ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly GuideAvailability _availability;
    internal GuideAction Requested { get; private set; }

    internal QuickGuideWindow(AppSettings settings, GuideAvailability availability)
    {
        _availability = availability;
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;

        PracticeSteps.ItemsSource = new Instruction[]
        {
            new(1, L("Open Night Harbor", "Mở Cảng Đêm"),
                L("Choose File → Practice · Night Harbor. Studio opens a training window with six editable steps. No Steam account is needed.",
                  "Chọn Tệp → Phòng tập · Cảng Đêm. Studio mở một cửa sổ tập riêng kèm sáu bước có thể sửa. Bạn không cần tài khoản Steam.")),
            new(2, L("Check the steps, then run once", "Kiểm tra rồi chạy một lượt"),
                L("Leave mode 3 selected to keep your mouse free. Choose Check workflow, then Run workflow. The last step looks for the green finish light.",
                  "Giữ chế độ 3 để vẫn dùng được chuột. Chọn Kiểm tra rồi Chạy quy trình. Bước cuối sẽ tìm đèn xanh lá báo hoàn tất.")),
            new(3, L("Try one change", "Thử sửa một bước"),
                L("Double-click a step to edit it. If the run stops, open the run log to find the step that needs attention. Ctrl+Z undoes your last edit.",
                  "Nhấp đúp để sửa một bước, nhấn Ctrl+Z để hoàn tác. Nếu quy trình dừng giữa chừng, mở Nhật ký chạy để tìm bước gặp lỗi."))
        };
        SteamSteps.ItemsSource = new Instruction[]
        {
            new(1, L("Choose an installed game", "Chọn game đã cài"),
                L("Click Steam and search by title or App ID. Choose “Link only” to save your choice or “Open & connect” to start the game now.",
                  "Bấm Steam rồi tìm theo tên hoặc App ID. Bấm “Chỉ chọn game” để lưu vào dự án hoặc “Mở và kết nối” để mở game ngay.")),
            new(2, L("Pick how to control the game", "Chọn cách điều khiển"),
                L("Mode 3 keeps your mouse free, but some games ignore it. Mode 2 brings the game forward and uses the real keyboard and pointer. Switching windows interrupts held input.",
                  "Ở chế độ 3, bạn vẫn dùng được chuột nhưng một số game sẽ bỏ qua thao tác nền. Chế độ 2 đưa game lên trước và dùng chuột, bàn phím thật. Đổi cửa sổ sẽ ngắt thao tác đang giữ.")),
            new(3, L("Test a single step first", "Thử một bước trước"),
                L("Connect the game before recording. Use Ctrl+K to add a step, select it and choose Run step. Check the result in the game before repeating.",
                  "Kết nối game trước khi ghi. Dùng Ctrl+K để thêm bước, chọn bước đó rồi bấm Thử bước này. Xem kết quả trong game trước khi lặp.")),
        };
        ModeNote.Text = !availability.CanChooseSteam && !availability.IsPreview
            ? L("If Steam is hidden, uncheck the game lock in Target window or open a new project to leave the practice room.",
                "Nếu không thấy Steam, bỏ ghim game trong Cửa sổ đích hoặc tạo dự án mới để rời phòng tập.")
            : L("To launch the game yourself, clear “Launch on Run if closed”. Only automate games where it is allowed.",
                "Bỏ chọn “Mở game khi chạy nếu đang đóng” nếu muốn tự mở game. Chỉ dùng tự động hóa ở game cho phép.");

        GlobalKeys.ItemsSource = availability.IsPreview ? Array.Empty<Shortcut>() : new Shortcut[]
        {
            new(settings.RunHotkey, LocalizationService.Get("RunStopShort"), availability.Run),
            new(settings.PauseHotkey, L("Pause / resume", "Tạm dừng / tiếp tục"), availability.Pause),
            new(settings.RecordHotkey, LocalizationService.Get("RecordHotkey"), availability.Record)
        };
        ShortcutHint.Text = availability.IsPreview ? LocalizationService.Get("PreviewModeHelp")
            : L("Close this guide before using global shortcuts. Change a busy shortcut in Settings → General.",
                "Đóng hướng dẫn trước khi dùng phím tắt toàn hệ thống. Đổi phím đang bận trong Cài đặt → Chung.");
        EditorKeys.ItemsSource = new Shortcut[]
        {
            new("Ctrl+K", L("Find and add an action", "Tìm và thêm thao tác")),
            new("Ctrl+F", L("Find a step in the Steps tab", "Tìm bước trong thẻ Các bước")),
            new("Enter / Shift+Enter", L("Next / previous search result", "Kết quả tìm sau / trước")),
            new("F6 / Shift+F6", L("Next / previous area", "Đến vùng tiếp theo / trước đó")),
            new("Enter", L("Edit the selected step", "Sửa bước đang chọn")),
            new("Space", L("Skip or enable the selected step", "Bỏ qua hoặc bật bước đang chọn")),
            new("Alt+↑ / Alt+↓", L("Move a step up / down", "Đưa bước lên / xuống")),
            new("Ctrl+D", L("Duplicate the selected step", "Nhân bản bước đang chọn")),
            new("Ctrl+Z / Ctrl+Y", L("Undo / redo", "Hoàn tác / làm lại")),
            new("Ctrl+S", L("Save the project", "Lưu dự án")),
            new("F1 / Esc", L("Open / close this guide", "Mở / đóng hướng dẫn này"))
        };
        Topics.SelectionChanged += (_, e) => { if (e.OriginalSource == Topics) UpdateChoice(); };
        UpdateChoice();
        Loaded += (_, _) => PracticeTab.Focus();
    }

    private GuideAction CurrentChoice
    {
        get
        {
            if (ShortcutTab.IsSelected) return GuideAction.Shortcuts;
            if (_availability.IsPreview) return GuideAction.None;
            if (PracticeTab.IsSelected && _availability.CanPractice) return GuideAction.Practice;
            if (SteamTab.IsSelected && _availability.CanChooseSteam) return GuideAction.Steam;
            return GuideAction.None;
        }
    }

    private void UpdateChoice()
    {
        var choice = CurrentChoice;
        ContinueButton.Visibility = choice == GuideAction.None ? Visibility.Collapsed : Visibility.Visible;
        ContinueButton.Content = choice switch
        {
            GuideAction.Shortcuts => LocalizationService.Get("GuideChangeShortcuts"),
            GuideAction.Practice => LocalizationService.Get("OpenPracticeRoom"),
            GuideAction.Steam => LocalizationService.Get("GuidePickSteam"),
            _ => ""
        };
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentChoice == GuideAction.None) return;
        Requested = CurrentChoice;
        DialogResult = true;
    }
}
