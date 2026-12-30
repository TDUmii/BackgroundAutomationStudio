using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _original;
    private (TabItem Tab, TextBlock Error)? _lastError;
    public AppSettings? Result { get; private set; }

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        SettingsTabs.SizeChanged += (_, _) =>
        {
            if (_lastError is { } current && current.Tab.IsSelected && current.Error.Visibility == Visibility.Visible)
                current.Error.BringIntoView();
        };
        _original = settings;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 36);
        RecordHotkeyBox.Text = settings.RecordHotkey;
        HotkeyBox.Text = settings.RunHotkey;
        PauseHotkeyBox.Text = settings.PauseHotkey;
        GamePressDurationBox.Text = AppSettings.NormalizeGamePressDuration(settings.GamePressDurationMilliseconds).ToString();
        RecordPointerPathBox.IsChecked = settings.RecordPointerPath;
        RecordDragPathBox.IsChecked = settings.RecordDragPath;
        if (settings.Language == "vi") VietnameseRadio.IsChecked = true; else EnglishRadio.IsChecked = true;
        switch (PlaybackModes.Normalize(settings.PlaybackMode))
        {
            case PlaybackModes.UiAutomation: UiAutomationRadio.IsChecked = true; break;
            case PlaybackModes.Win32Messages: Win32Radio.IsChecked = true; break;
            case PlaybackModes.GameForeground: GameForegroundRadio.IsChecked = true; break;
            case PlaybackModes.GameBackground: GameBackgroundRadio.IsChecked = true; break;
            default: AutomaticRadio.IsChecked = true; break;
        }
        ClearShortcutErrors();
    }

    internal void ShowShortcuts()
    {
        GeneralTab.IsSelected = true;
        HotkeyBox.BringIntoView();
        if (IsActive) HotkeyBox.Focus();
    }

    private void ClearShortcutErrors()
    {
        foreach (var (box, error) in new[] { (RecordHotkeyBox, RecordHotkeyError), (HotkeyBox, HotkeyError), (PauseHotkeyBox, PauseHotkeyError) })
        {
            error.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(box, LocalizationService.Get("SettingsShortcutHelp"));
        }
        ShortcutStatus.Visibility = Visibility.Collapsed;
    }

    private void RestoreShortcut_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        RecordHotkeyBox.Text = defaults.RecordHotkey;
        HotkeyBox.Text = defaults.RunHotkey;
        PauseHotkeyBox.Text = defaults.PauseHotkey;
        ClearShortcutErrors();
        ShortcutStatus.Text = LocalizationService.Get("ShortcutRestoreResult");
        ShortcutStatus.Visibility = Visibility.Visible;
        ShortcutStatus.BringIntoView();
    }

    private void DefaultTap_Click(object sender, RoutedEventArgs e)
    {
        GamePressDurationBox.Text = AppSettings.DefaultGamePressDurationMilliseconds.ToString();
        GamePressDurationBox.SelectAll();
        if (IsActive) GamePressDurationBox.Focus();
    }

    private void TapTime_Changed(object sender, TextChangedEventArgs e)
    {
        if (GamePressDurationError == null) return;
        GamePressDurationError.Visibility = Visibility.Collapsed;
        AutomationProperties.SetHelpText(GamePressDurationBox, LocalizationService.Get("GamePressDurationHelp"));
    }

    private void ShowError(TabItem tab, TextBox box, TextBlock error, string message)
    {
        tab.IsSelected = true;
        _lastError = (tab, error);
        error.Text = message;
        AutomationProperties.SetHelpText(box, message);
        error.Visibility = Visibility.Visible;
        SettingsTabs.UpdateLayout();
        if (IsActive) { box.Focus(); box.SelectAll(); }
        error.BringIntoView();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (key == Key.Tab)
        {
            e.Handled = true;
            var direction = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next;
            (sender as UIElement)?.MoveFocus(new TraversalRequest(direction));
            return;
        }
        if (key == Key.Escape) return;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        var text = HotkeyParser.FromKeyEvent(key, Keyboard.Modifiers);
        if (!string.IsNullOrEmpty(text) && sender is TextBox box)
        {
            box.Text = text;
            ClearShortcutErrors();
            ValidateShortcuts(box);
        }
        else if (sender is TextBox invalid)
        {
            // Keep the old binding until the operator types a supported combination.
            ClearShortcutErrors();
            var message = (LocalizationService.Language == "vi" ? "Đã giữ phím cũ. " : "Previous shortcut kept. ") +
                LocalizationService.Get("SettingsShortcutHelp");
            var error = invalid == RecordHotkeyBox ? RecordHotkeyError : invalid == HotkeyBox ? HotkeyError : PauseHotkeyError;
            ShowError(GeneralTab, invalid, error, message);
        }
    }

    private bool ValidateShortcuts(TextBox? changed = null)
    {
        var items = new[] { (RecordHotkeyBox, RecordHotkeyError), (HotkeyBox, HotkeyError), (PauseHotkeyBox, PauseHotkeyError) };
        // During capture identify the field the user actually changed, even when it is the first row.
        if (changed != null)
        {
            var other = items.FirstOrDefault(pair => pair.Item1 != changed &&
                HotkeyParser.SameShortcut(pair.Item1.Text, changed.Text));
            if (other.Item1 != null)
            {
                var row = items.Single(pair => pair.Item1 == changed);
                var label = AutomationProperties.GetName(other.Item1);
                ShowError(GeneralTab, changed, row.Item2, LocalizationService.Language == "vi"
                    ? $"Trùng với “{label}”. Hãy chọn phím khác." : $"Already used by “{label}”. Choose another shortcut.");
                return false;
            }
        }
        var seen = new HashSet<(uint, uint)>();
        foreach (var (box, error) in items)
        {
            var ok = HotkeyParser.TryParse(box.Text, out var modifiers, out var key);
            if (ok && seen.Add((modifiers, key))) continue;
            ShowError(GeneralTab, box, error, LocalizationService.Get(ok ? "ShortcutDuplicate" : "SettingsShortcutHelp"));
            return false;
        }
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ClearShortcutErrors();
        if (!ValidateShortcuts()) return;
        if (!int.TryParse(GamePressDurationBox.Text.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var gamePressDuration) ||
            gamePressDuration < AppSettings.MinimumGamePressDurationMilliseconds ||
            gamePressDuration > AppSettings.MaximumGamePressDurationMilliseconds)
        {
            ShowError(RecordingTab, GamePressDurationBox, GamePressDurationError,
                LocalizationService.Language == "vi" ? "Nhập số nguyên từ 10 đến 1.000 mili giây." : "Enter 10 to 1,000 whole milliseconds.");
            return;
        }
        Result = new AppSettings
        {
            Language = VietnameseRadio.IsChecked == true ? "vi" : "en",
            RecordHotkey = RecordHotkeyBox.Text,
            RunHotkey = HotkeyBox.Text,
            PauseHotkey = PauseHotkeyBox.Text,
            AlwaysOnTop = _original.AlwaysOnTop,
            RecordPointerPath = RecordPointerPathBox.IsChecked == true,
            RecordDragPath = RecordDragPathBox.IsChecked == true,
            GamePressDurationMilliseconds = gamePressDuration,
            PlaybackMode = UiAutomationRadio.IsChecked == true ? PlaybackModes.UiAutomation
                : Win32Radio.IsChecked == true ? PlaybackModes.Win32Messages
                : GameForegroundRadio.IsChecked == true ? PlaybackModes.GameForeground
                : GameBackgroundRadio.IsChecked == true ? PlaybackModes.GameBackground
                : PlaybackModes.Automatic
        };
        DialogResult = true;
    }
}
