using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;
using Microsoft.Win32;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Views;

public partial class ActionEditorWindow : Window
{
    private readonly WindowTarget? _target;
    private readonly IWindowManager _windowManager;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closed;
    private readonly PointerGestureDraft? _gesture;
    public AutomationAction Action { get; }
    public static IReadOnlyList<int> ConfirmationChoices { get; } =
        Array.AsReadOnly(Enumerable.Range(1, VisualConfirmation.Maximum).ToArray());

    public ActionEditorWindow(AutomationAction action, WindowTarget? target, WindowPickerService picker, IWindowManager windowManager, bool isNew = false)
    {
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        Action = action;
        _target = target;
        _windowManager = windowManager;
        // DialogService still shares its picker with other dialogs. This editor does not install
        // a hook or forward the selection click into the game.
        Resources["HasFrameTarget"] = target != null;
        var noFrame = L("Select a target window in Studio to enable snapshot tools.",
            "Chọn cửa sổ đích trong Studio để dùng công cụ chụp ảnh.");
        Resources["NoFrameHelp"] = noFrame;
        if (action is VisualScanAction or GamePointerAction)
        {
            EditorHint.Text = target is null ? noFrame
                : action is VisualScanAction
                    ? L("Test a match on a snapshot without clicking the target.",
                        "Kiểm tra kết quả trên ảnh chụp mà không nhấp vào cửa sổ đích.")
                    : L("Pick points on a snapshot without moving the pointer in the target.",
                        "Chọn điểm trên ảnh chụp mà không di chuyển chuột trong cửa sổ đích.");
        }
        else if (isNew)
            EditorHint.Text = L("Save to add this step to the workflow.", "Bấm Lưu thao tác để thêm bước này vào quy trình.");
        Resources["ConfirmScanLabel"] = L("Checks in a row", "Số lần liên tiếp");
        Resources["ConfirmScanHelp"] = action is ClickImageAction or ClickColorAction
            ? L("Use 2 or more to ignore flashes. The center must stay within 4 px of the first match on each axis.",
                "Chọn từ 2 lần để bỏ qua tín hiệu lóe lên. Tâm mục tiêu chỉ được lệch tối đa 4 px mỗi trục so với lần đầu.")
            : L("Use 2 or more to ignore flashes. Keep 1 when holding keys so they release on the first match.",
                "Chọn từ 2 lần để bỏ qua tín hiệu lóe lên. Khi giữ phím, chọn 1 để nhả ngay khi đạt điều kiện.");
        Resources["FramePickPoint"] = L("Pick from window", "Chọn trên ảnh chụp");
        Resources["FramePickDrag"] = L("Pick both endpoints from the window", "Chọn hai đầu đường kéo trên ảnh chụp");
        Resources["FrameDragPath"] = L("Drag path", "Đường kéo");
        Resources["FrameKeyList"] = L("Common keys and combinations", "Các phím và tổ hợp thường dùng");
        Resources["FrameCrop"] = L("Crop from window", "Cắt ảnh từ cửa sổ");
        Resources["FrameSampleColor"] = L("Sample from window", "Lấy màu từ cửa sổ");
        Resources["FramePickRegion"] = L("Draw region", "Vẽ vùng quét");
        Resources["FrameFullRegion"] = L("Full client", "Toàn cửa sổ");
        Resources["FrameTestMatch"] = L("Test match", "Kiểm tra kết quả");
        Resources["FrameSafeHelp"] = L("Pick or preview a point on a snapshot without clicking the target.",
            "Chọn hoặc xem trước điểm trên ảnh chụp mà không nhấp vào cửa sổ đích.");
        Resources["FrameChordHelp"] = L("Type a key or combine keys with +, such as SHIFT+W or W+D.",
            "Nhập một phím hoặc ghép các phím bằng dấu +, ví dụ SHIFT+W hoặc W+D.");
        Resources["FrameRegionX"] = L("Search region X", "Tọa độ X của vùng quét");
        Resources["FrameRegionY"] = L("Search region Y", "Tọa độ Y của vùng quét");
        Resources["FrameRegionWidth"] = L("Search region width", "Chiều rộng vùng quét");
        Resources["FrameRegionHeight"] = L("Search region height", "Chiều cao vùng quét");
        Resources["FrameRed"] = L("Red channel", "Kênh đỏ");
        Resources["FrameGreen"] = L("Green channel", "Kênh lục");
        Resources["FrameBlue"] = L("Blue channel", "Kênh lam");
        var preferredHeight = action switch
        {
            ImageScanAction or ColorScanAction => 832,
            Models.DragAction => 844,
            GamePointerAction => 738,
            KeyHoldAction => 662,
            _ => 560
        };
        Height = Math.Min(preferredHeight, SystemParameters.WorkArea.Height - 24);
        if (action is GamePointerAction pointer)
        {
            _gesture = new PointerGestureDraft(pointer);
            PointerOptions.DataContext = _gesture;
            PointerOptions.Visibility = Visibility.Visible;
            if (_gesture.SupportsChanges) DragChangesPanel.Visibility = Visibility.Visible;
        }
        DataContext = Action;
        if (action is Models.DragAction drag) InitializeDragPreview(drag);
    }

    private void AddDragChange_Click(object sender, RoutedEventArgs e)
    {
        if (_gesture == null || Action is not Models.DragAction drag) return;
        ClearError();
        var input = FindVisualChildren<TextBox>(EditorBody).FirstOrDefault(field =>
            field.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path == "Milliseconds");
        var duration = input == null ? drag.Milliseconds : int.TryParse(input.Text, out var number) ? number : 0;
        if (duration <= 1)
        {
            ShowError(L("Use a drag longer than 1 ms before adding key changes.",
                "Đặt thời lượng kéo lớn hơn 1 ms trước khi thêm mốc đổi phím."));
            input?.BringIntoView();
            input?.Focus();
            return;
        }
        try { FocusChange(_gesture.Add(duration), keys: true); }
        catch (InvalidOperationException error) { ShowError(error.Message); }
    }

    private void RemoveDragChange_Click(object sender, RoutedEventArgs e)
    {
        if (_gesture == null || sender is not Button { DataContext: PointerGestureDraft.Change change }) return;
        ClearError();
        _gesture.Changes.Remove(change);
        AddChangeButton.Focus();
    }

    private void FocusChange(PointerGestureDraft.Change change, bool keys)
    {
        DragChangesList.ScrollIntoView(change);
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || DragChangesList.ItemContainerGenerator.ContainerFromItem(change) is not ListBoxItem item) return;
            var fields = FindVisualChildren<TextBox>(item);
            var box = keys ? fields.LastOrDefault() : fields.FirstOrDefault();
            box?.BringIntoView();
            box?.Focus();
            box?.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveButton.IsEnabled || !ValidateFields()) return;
        if (Action is ImageScanAction image)
        {
            var token = _lifetime.Token;
            SetBusy(true);
            try
            {
                await Task.Run(() => FramePickerSession.ValidateTemplate(image.TemplatePng), token).WaitAsync(token);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { if (!_closed) ShowError(ex.Message); return; }
            finally { if (!_closed) SetBusy(false); }
        }
        if (!_closed) DialogResult = true;
    }

    private T? FindField<T>(string id) where T : FrameworkElement =>
        FindVisualChildren<T>(EditorBody).FirstOrDefault(field => AutomationProperties.GetAutomationId(field) == id);

    private void RevealField(FrameworkElement? field)
    {
        if (field == null) return;
        var panel = AutomationProperties.GetAutomationId(field) switch
        {
            "ScanConfirmations" or "ScanInterval" or "ScanTimeout" => "TimingOptions",
            "RegionX" or "RegionY" or "RegionWidth" or "RegionHeight" => "RegionOptions",
            _ => null
        };
        if (panel != null && FindField<ToggleButton>(panel) is { IsChecked: not true } toggle)
        {
            toggle.IsChecked = true;
            EditorBody.UpdateLayout();
        }
        field.BringIntoView();
        if (IsActive) field.Focus();
        if (field is TextBox text) text.SelectAll();
    }

    internal bool ValidateFields()
    {
        ClearError();
        if (Action is ColorScanAction { HasValidColor: false })
        {
            RevealField(FindField<TextBox>("ColorHex"));
            return ShowError(L("Enter a valid target color as #RRGGBB or sample one from the window.",
                "Nhập màu hợp lệ theo dạng #RRGGBB hoặc lấy mẫu từ cửa sổ."));
        }
        TextBox? first = null;
        foreach (var field in FindVisualChildren<TextBox>(EditorBody))
        {
            if (AutomationProperties.GetAutomationId(field) == "VisualHoldKeys")
                field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (field.Tag is not string tag) continue;
            var rule = FrameNumberRule.For(tag);
            field.ClearValue(BorderBrushProperty);
            field.ClearValue(ToolTipProperty);
            if (!rule.Accepts(field.Text))
            {
                field.BorderBrush = (Brush)FindResource("DangerBrush");
                field.ToolTip = rule.Message;
                first ??= field;
            }
            else if (!IsRgbChannel(field)) field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
        if (first is not null)
        {
            RevealField(first);
            return ShowError($"{AutomationProperties.GetName(first)}. {first.ToolTip}");
        }
        if (Action is VisualScanAction)
        {
            try { VisualConfirmation.Validate(Action); }
            catch (InvalidOperationException invalidCount)
            {
                if (Action is VisualScanAction { Confirmations: >= 2 and <= VisualConfirmation.Maximum } &&
                    Action is not IVisualKeyWait { HoldKeys: not null })
                    RevealField(FindField<TextBox>("ScanTimeout"));
                else
                    RevealField(FindField<ComboBox>("ScanConfirmations"));
                return ShowError(invalidCount.Message);
            }
        }
        if (Action is IVisualKeyWait)
        {
            try { VisualKeyWait.Validate(Action); }
            catch (InvalidOperationException invalidWait)
            {
                var timing = Action is VisualScanAction scan && scan.TimeoutMilliseconds <= scan.PollIntervalMilliseconds;
                RevealField(FindField<TextBox>(timing ? "ScanTimeout" : "VisualHoldKeys"));
                return ShowError(invalidWait.Message);
            }
        }
        if (Action is Models.DragAction drag && !CommitDragPath(drag)) return false;
        CommitRgbChannels();
        foreach (var combo in FindVisualChildren<ComboBox>(EditorBody))
            combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        if (Action is GamePointerAction pointer && _gesture != null && !_gesture.Apply(pointer, out var error, out var row))
        {
            if (row >= 0) FocusChange(_gesture.Changes[row], keys: false);
            else { PointerKeysBox.BringIntoView(); PointerKeysBox.Focus(); PointerKeysBox.SelectAll(); }
            return ShowError(error);
        }
        if (Action is ImageScanAction { HasTemplate: false })
        {
            RevealField(FindField<Button>("ChoosePng"));
            return ShowError(L("Crop an image from the target window or choose a PNG file.",
                "Hãy cắt ảnh từ cửa sổ đích hoặc chọn một tệp PNG."));
        }
        if (Action is VisualScanAction region && (region.RegionWidth == 0 ^ region.RegionHeight == 0))
        {
            RevealField(FindField<TextBox>(region.RegionWidth == 0 ? "RegionWidth" : "RegionHeight"));
            return ShowError(L("Set both W and H or choose Full client.", "Hãy đặt cả W và H hoặc chọn Toàn cửa sổ."));
        }
        var key = Action switch { KeyPressAction press => press.KeyName, KeyHoldAction hold => hold.KeyName, _ => null };
        if (key is not null && !KeyNames.IsSupported(key))
        {
            RevealField(FindField<ComboBox>("KeyChord"));
            return ShowError(L("Enter a supported key or chord, for example W or SHIFT+W.",
                "Hãy nhập tên phím hoặc tổ hợp hợp lệ, ví dụ W hoặc SHIFT+W."));
        }
        return true;
    }

    private static bool IsRgbChannel(TextBox field) =>
        field.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path is "Red" or "Green" or "Blue";

    private void RgbChannel_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (!_closed && sender is TextBox channel && channel.GetBindingExpression(TextBox.TextProperty)?.IsDirty == true)
            CommitRgbChannels();
    }

    private void CommitRgbChannels()
    {
        if (Action is not ColorScanAction color) return;
        // One channel setter refreshes all three bindings. Read the entire pending triple first
        // so a second valid edit cannot silently clamp or erase an invalid first channel.
        var channels = FindVisualChildren<TextBox>(EditorBody).Where(IsRgbChannel).ToArray();
        if (channels.Length == 3 && byte.TryParse(channels[0].Text, out var r) &&
            byte.TryParse(channels[1].Text, out var g) && byte.TryParse(channels[2].Text, out var b))
            color.ColorHex = $"#{r:X2}{g:X2}{b:X2}";
    }

    private void OpenFrame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<FramePickerMode>(tag, out var mode)) return;
        ClearError();
        if (mode == FramePickerMode.Preview && !ValidateFields()) return;
        if (_target is null)
        {
            ShowError(L("Select a target window in Studio first.", "Hãy chọn cửa sổ đích trong Studio trước."));
            return;
        }

        try
        {
            var hwnd = _windowManager.Resolve(_target);
            if (hwnd == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == Environment.ProcessId)
                throw TargetUnavailable();

            void VerifyTarget()
            {
                if (_windowManager.Resolve(_target) != hwnd || NativeMethods.GetWindowThreadProcessId(hwnd, out var current) == 0 || current != pid)
                    throw TargetUnavailable();
            }

            async Task<CapturedClientFrame> Capture(CancellationToken token)
            {
                VerifyTarget();
                var frame = await WindowFrameCapture.CaptureClientAsync(hwnd, token);
                token.ThrowIfCancellationRequested();
                VerifyTarget();
                return frame;
            }

            var picker = new FramePickerWindow(Action, _target, mode, Capture) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                if (mode == FramePickerMode.Region || picker.AppliedSearchArea) RefreshEdits("RegionX", "RegionY", "RegionWidth", "RegionHeight");
                if (mode == FramePickerMode.Point) RefreshEdits("ClientX", "ClientY");
                if (mode == FramePickerMode.Drag)
                {
                    RefreshEdits("StartX", "StartY", "EndX", "EndY");
                    RefreshDragPreview();
                }
                if (mode == FramePickerMode.Color) RefreshEdits("ColorHex", "Red", "Green", "Blue");
            }
        }
        catch (Exception ex) { if (!_closed) ShowError(ex.Message); }
    }

    private static InvalidOperationException TargetUnavailable() => new(L(
        "The selected window is unavailable. Reopen it from Steam or select the target again in Studio.",
        "Cửa sổ đã chọn không còn khả dụng. Hãy mở lại từ Steam hoặc chọn lại cửa sổ đích trong Studio."));

    private void FullRegion_Click(object sender, RoutedEventArgs e)
    {
        FramePickerSession.SetRegion(Action, Int32Rect.Empty);
        RefreshEdits("RegionX", "RegionY", "RegionWidth", "RegionHeight");
        ClearError();
    }

    private void RefreshEdits(params string[] properties)
    {
        foreach (var box in FindVisualChildren<TextBox>(EditorBody))
        {
            var binding = box.GetBindingExpression(TextBox.TextProperty);
            if (binding is null || !properties.Contains(binding.ParentBinding.Path?.Path)) continue;
            binding.UpdateTarget();
            box.ClearValue(BorderBrushProperty);
            box.ClearValue(ToolTipProperty);
        }
    }

    private async void ChooseTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (Action is not ImageScanAction image || _closed) return;
        var dialog = new OpenFileDialog { Title = LocalizationService.Get("ChoosePng"), Filter = "PNG (*.png)|*.png", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        ClearError();
        var token = _lifetime.Token;
        SetBusy(true);
        try
        {
            var bytes = await FramePickerSession.ReadTemplateAsync(dialog.FileName, token);
            token.ThrowIfCancellationRequested();
            image.TemplateName = Path.GetFileName(dialog.FileName);
            image.TemplatePng = bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closed) ShowError(ex.Message); }
        finally { if (!_closed) SetBusy(false); }
    }

    private void ClearTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (Action is not ImageScanAction image) return;
        ClearError();
        image.TemplateName = string.Empty;
        image.TemplatePng = [];
    }

    private void SetBusy(bool busy)
    {
        SaveButton.IsEnabled = EditorBody.IsEnabled = !busy;
        Processing.Text = busy ? L("Checking PNG...", "Đang kiểm tra ảnh PNG...") : string.Empty;
    }

    private bool ShowError(string message)
    {
        ValidationText.Text = message;
        ValidationPanel.Visibility = Visibility.Visible;
        // The message consumes viewport height. Recheck visibility after the new layout is measured.
        if (IsActive && EditorBody.IsKeyboardFocusWithin &&
            System.Windows.Input.Keyboard.FocusedElement is FrameworkElement field)
        {
            UpdateLayout();
            field.BringIntoView();
        }
        return false;
    }

    private void ClearError() => ValidationPanel.Visibility = Visibility.Collapsed;

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }
}

internal readonly record struct FrameNumberRule(int Minimum, int Maximum, bool ExcludeZero = false)
{
    internal bool Accepts(string value) => int.TryParse(value, out var parsed) && parsed >= Minimum && parsed <= Maximum && (!ExcludeZero || parsed != 0);

    internal string Message => ExcludeZero
        ? L("Use a non-zero integer from -12000 to 12000.", "Nhập số nguyên từ -12000 đến 12000, khác 0.")
        : L($"Use a whole number from {Minimum} to {Maximum}.", $"Nhập số nguyên từ {Minimum} đến {Maximum}.");

    internal static FrameNumberRule For(string tag) => tag switch
    {
        "PositiveInteger" => new(1, int.MaxValue),
        "NonZeroInteger" => new(-12000, 12000, true),
        "Offset" => new(-10_000, 10_000),
        "Channel" => new(0, 255),
        "Minimum" => new(1, 1_000_000),
        "Similarity" => new(1, 100),
        "Poll" => new(50, 10_000),
        "Timeout" => new(0, 3_600_000),
        _ => new(0, int.MaxValue)
    };
}

public sealed class FrameTemplatePreviewConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not byte[] bytes || !FramePickerSession.ValidPngHeader(bytes)) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = Math.Min(300, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or FormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
