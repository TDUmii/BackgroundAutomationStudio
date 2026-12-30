using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Views;

public partial class SteamLibraryWindow : Window
{
    private readonly ISteamGameService _steam;
    private readonly WindowTarget? _previous;
    private IReadOnlyList<SteamGame> _games = [];
    private CancellationTokenSource? _pending;
    private bool _closed;
    public WindowTarget? Result { get; private set; }

    public SteamLibraryWindow(ISteamGameService steam, WindowTarget? previous)
    {
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
        _steam = steam;
        _previous = previous;
        if (previous?.IsSteam == true)
        {
            LaunchOnRun.IsChecked = previous.LaunchOnRun;
            Warmup.Text = previous.SteamWarmupSeconds.ToString(CultureInfo.InvariantCulture);
        }
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 32);
        UpdateButtons();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await LoadTitlesAsync();
        if (!_closed && IsActive && _pending == null) Search.Focus();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await LoadTitlesAsync();

    private async Task LoadTitlesAsync()
    {
        if (_pending != null) return;
        using var pending = Begin(L("Reading installed Steam titles...", "Đang đọc thư viện Steam trên máy..."));
        try
        {
            var games = await _steam.GetInstalledGamesAsync(pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            ShowTitles(games);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) Message(error.Message, true); }
        finally { End(); }
    }

    internal void ShowTitles(IReadOnlyList<SteamGame> games)
    {
        _games = games;
        Filter();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (Hint != null && Titles != null) Filter();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_pending != null) return;
        Search.Clear();
        if (IsActive) Search.Focus();
    }

    private void Filter()
    {
        var query = Search.Text.Trim();
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var selected = (Titles.SelectedItem as SteamGame)?.AppId ?? _previous?.SteamAppId;
        var matches = _games.Where(game => Matches(game, query)).ToList();
        Titles.ItemsSource = matches;
        Titles.SelectedItem = SuggestedTitle(matches, query, selected);
        if (Titles.SelectedItem != null) Titles.ScrollIntoView(Titles.SelectedItem);
        EmptyHint.Text = _games.Count == 0
            ? L("No installed titles found. Open Steam and check your local library, then refresh.",
                "Chưa tìm thấy ứng dụng đã cài. Hãy mở Steam, kiểm tra thư viện trên máy rồi làm mới.")
            : L("No matching title. Try a name or numeric AppID.", "Không có kết quả. Hãy thử tên game hoặc mã AppID.");
        CountLabel.Text = L($"{matches.Count} of {_games.Count}", $"{matches.Count}/{_games.Count} game");
        EmptyState.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAll.Visibility = _games.Count > 0 && matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Titles.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowSelectionHint();
        UpdateButtons();
    }

    private void ShowSelectionHint()
    {
        var game = Titles.SelectedItem as SteamGame;
        SelectionText.Text = game == null ? "" : $"{LocalizationService.Get("SteamSelected")} · {game.Name}  (AppID {game.AppId})";
        SelectionText.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
        if (game is { InstallationConflict: true }) Message(game.InstallationHint(LocalizationService.Language == "vi"), true);
        else if (!ValidDelay(Warmup.Text, out _)) Message(LocalizationService.Get("SteamWarmupError"), true);
        else Message(game == null ? "" : LocalizationService.Get("SteamSearchKeys"));
    }

    internal static bool ValidDelay(string? text, out int seconds) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds is >= 0 and <= 600;

    private void Warmup_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Warmup == null || Feedback == null || _pending != null) return;
        var valid = ValidDelay(Warmup.Text, out _);
        Warmup.SetResourceReference(BorderBrushProperty, valid ? "BorderBrush" : "DangerBrush");
        AutomationProperties.SetHelpText(Warmup, LocalizationService.Get(valid ? "SteamStartupHelp" : "SteamWarmupError"));
        ShowSelectionHint();
        UpdateButtons();
    }

    internal static SteamGame? SuggestedTitle(IReadOnlyList<SteamGame> matches, string query, uint? selected)
    {
        // Enter in the search box links the highlighted item. An exact AppID must
        // beat another title containing those digits, even if it was selected before.
        if (uint.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
            matches.FirstOrDefault(item => item.AppId == id) is { } exact) return exact;
        // Prefer an exact title over a longer title containing the same words. Never
        // skip a previously selected conflicting installation to silently pick another.
        var previous = matches.FirstOrDefault(item => item.AppId == selected);
        if (!string.IsNullOrWhiteSpace(query))
        {
            bool Exact(SteamGame game) => CultureInfo.InvariantCulture.CompareInfo.Compare(
                FoldStroke(game.Name.Trim()), FoldStroke(query.Trim()), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;
            if (previous != null && Exact(previous)) return previous;
            if (matches.FirstOrDefault(Exact) is { } title) return title;
        }
        return previous ?? matches.FirstOrDefault();
    }

    internal static bool Matches(SteamGame game, string query) =>
        query.Length == 0 || game.AppId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
        CultureInfo.InvariantCulture.CompareInfo.IndexOf(FoldStroke(game.Name), FoldStroke(query),
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private static string FoldStroke(string text) => text.Replace('Đ', 'D').Replace('đ', 'd');

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || Titles.SelectedItem == null) return;
        Titles.Focus();
        (Titles.ItemContainerGenerator.ContainerFromItem(Titles.SelectedItem) as ListBoxItem)?.Focus();
        e.Handled = true;
    }

    private void LibrarySurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Height < 445;
        LibraryIntro.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SearchRow.Margin = compact ? new Thickness(0, 10, 0, 8) : new Thickness(0, 18, 0, 12);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _pending == null)
        {
            e.Handled = true;
            Search.Focus();
            Search.SelectAll();
        }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelOrClose(); }
        else if (e.Key == Key.Enter && _pending == null && (Search.IsKeyboardFocusWithin || Titles.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            if (Link.IsEnabled) LinkSelection();
            else if (!ValidDelay(Warmup.Text, out _)) { Warmup.Focus(); Warmup.SelectAll(); }
        }
    }

    private void TitleDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Titles, source) is ListBoxItem && Link.IsEnabled)
            LinkSelection();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pending == null && Feedback != null) ShowSelectionHint();
        UpdateButtons();
    }
    private void OptionChanged(object sender, RoutedEventArgs e) => UpdateButtons();

    private WindowTarget? Profile()
    {
        if (Titles.SelectedItem is not SteamGame { InstallationConflict: false } game) return null;
        if (!ValidDelay(Warmup.Text, out var seconds))
        {
            Message(L("Use 0 to 600 whole seconds for the delay after a fresh launch.",
                "Hãy nhập số giây chờ sau khi mở game, từ 0 đến 600."), true);
            Warmup.Focus();
            Warmup.SelectAll();
            return null;
        }
        return SteamTargetSession.Select(game, _previous, LaunchOnRun.IsChecked == true, seconds);
    }

    private void LinkClick(object sender, RoutedEventArgs e) => LinkSelection();

    private void LinkSelection()
    {
        if (_pending != null || Profile() is not { } profile) return;
        if (_previous != null && _previous.SteamAppId == profile.SteamAppId &&
            string.Equals(_previous.SteamTitle, profile.SteamTitle, StringComparison.OrdinalIgnoreCase) &&
            Titles.SelectedItem is SteamGame selected &&
            _previous.VerifySteamWindow?.Invoke(new IntPtr(_previous.LastKnownHwnd)) == true &&
            _steam.OwnsWindow(selected, new IntPtr(_previous.LastKnownHwnd)))
        {
            _previous.LaunchOnRun = profile.LaunchOnRun;
            _previous.SteamWarmupSeconds = profile.SteamWarmupSeconds;
            Result = _previous;
        }
        else Result = profile;
        DialogResult = true;
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        if (_pending != null || Titles.SelectedItem is not SteamGame selected || Profile() is not { } profile) return;
        using var pending = Begin(L("Waiting for the game window. Check Steam for prompts. Cancelling leaves the game open.",
            "Đang chờ cửa sổ game. Hãy kiểm tra thông báo Steam. Dừng chờ sẽ giữ game đang mở."));
        try
        {
            var result = await new SteamTargetSession(_steam).OpenAsync(profile, selected, pending.Token,
                seconds => { if (!_closed) Message(L($"Waiting for game startup - {seconds} s",
                    $"Đợi game khởi động - {seconds} giây")); });
            pending.Token.ThrowIfCancellationRequested();
            Result = result.Target;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            if (!_closed) Message(L("Stopped waiting. An open game stays open.", "Đã dừng chờ. Game đã mở vẫn chạy."));
        }
        catch (Exception error)
        {
            if (!_closed) Message(error is TimeoutException
                ? L("Game window not ready. Check Steam and the launcher, or increase the startup delay.",
                    "Cửa sổ game chưa sẵn sàng. Kiểm tra Steam và trình khởi chạy hoặc tăng thời gian chờ.")
                : error.Message, true);
        }
        finally { End(); }
    }

    private CancellationTokenSource Begin(string message)
    {
        _pending = new();
        Message(message);
        UpdateButtons();
        return _pending;
    }

    private void End()
    {
        _pending = null;
        if (!_closed) UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (Open == null || Titles == null) return;
        var idle = _pending == null;
        Search.IsEnabled = Reload.IsEnabled = Titles.IsEnabled = Options.IsEnabled = ClearSearch.IsEnabled = ShowAll.IsEnabled = idle;
        Link.IsEnabled = Open.IsEnabled = idle && ValidDelay(Warmup.Text, out _) &&
            Titles.SelectedItem is SteamGame { InstallationConflict: false };
        // Explicit Open also uses this delay, even if future runs must not start the game.
        Warmup.IsEnabled = idle;
        Cancel.Content = LocalizationService.Get(idle ? "Cancel" : "CancelWait");
    }

    private void Message(string message, bool error = false)
    {
        Feedback.Text = message;
        Feedback.Foreground = error ? new SolidColorBrush(Color.FromRgb(255, 184, 190)) : (Brush)FindResource("TextSecondary");
    }

    private void CancelClick(object sender, RoutedEventArgs e) => CancelOrClose();
    private void CancelOrClose()
    {
        if (_pending != null) _pending.Cancel();
        else DialogResult = false;
    }

    private void OnClosed(object? sender, EventArgs e) { _closed = true; _pending?.Cancel(); }

    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
