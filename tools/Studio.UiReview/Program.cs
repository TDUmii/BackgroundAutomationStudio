using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackgroundAutomationStudio;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.ViewModels;
using BackgroundAutomationStudio.Views;

namespace Studio.UiReview;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--workflow"]) return ReviewWorkflow();
        var root = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/ui-review");
        Directory.CreateDirectory(root);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var log = new List<string>();
        File.WriteAllText(Path.Combine(root, "bindings.log"), string.Empty);
        using var listener = new TraceFile(Path.Combine(root, "bindings.log"));
        var bindings = PresentationTraceSources.DataBindingSource;
        bindings.Listeners.Add(listener);
        bindings.Switch.Level = SourceLevels.Warning;
        try
        {
            foreach (var language in new[] { "en", "vi" })
            {
                LocalizationService.Apply(language);
                var settings = new SettingsService(Path.Combine(root, "test-settings.json"));
                settings.Current.Language = language;
                var windows = new WindowManager();
                foreach (var (state, width, height) in new[]
                    { ("empty", 1280, 820), ("empty-compact", 940, 600), ("empty-small", 800, 460),
                      ("small", 800, 460), ("small-find", 800, 460), ("choose-small", 800, 460), ("linked", 940, 600), ("connected", 1060, 690),
                      ("loaded", 1280, 820), ("compact", 940, 600), ("coordinates", 1040, 680), ("find", 940, 600),
                      ("example", 1280, 820), ("example-compact", 940, 600), ("example-blocked", 940, 600), ("practice", 1240, 808),
                      ("skipped", 940, 600), ("choose", 1280, 820), ("choose-color", 940, 600),
                      ("choose-empty", 940, 600), ("script", 1060, 700), ("history", 1120, 720), ("issue", 940, 600), ("palette", 940, 600), ("functions", 1120, 720), ("invalid", 1120, 720) })
                {
                    // Start screens should show the installed default, independent of earlier review scenarios.
                    settings.Current.PlaybackMode = state.StartsWith("empty", StringComparison.Ordinal)
                        ? new AppSettings().PlaybackMode : PlaybackModes.GameForeground;
                    using var picker = new WindowPickerService(windows);
                    using var vm = new MainViewModel(windows, picker, new(windows), new BackgroundAutomationRunner(windows),
                        new(), new(), new DialogService(picker, windows), new(windows), settings: settings);
                    if (state.StartsWith("example", StringComparison.Ordinal))
                    {
                        vm.OpenGameExampleAsync().GetAwaiter().GetResult();
                        if (!vm.ExampleOpen || !vm.GameLocked || vm.Actions.Count == 0)
                            throw new InvalidOperationException("Game example did not load.");
                        if (state is "example" or "example-blocked") vm.ActiveMode = PlaybackModes.Automatic;
                        else vm.ActiveMode = PlaybackModes.GameForeground;
                    }
                    else if (state is "linked" or "connected")
                    {
                        vm.SetTarget(new WindowTarget
                        {
                            SteamAppId = 12345, SteamTitle = "Sandbox - Training arena", LaunchOnRun = false,
                            ProcessName = state == "linked" ? "" : "Sandbox.exe",
                            VerifySteamWindow = state == "linked" ? null : _ => true
                        });
                        vm.GameLocked = true;
                        vm.RefreshLanguage();
                        if (vm.CanRecord != (state == "connected") || !vm.GameLocked)
                            throw new InvalidOperationException("Unexpected Steam recording status.");
                    }
                    else if (state == "practice")
                    {
                        var example = PracticeRoomProject.Create(new WindowTarget
                        {
                            ProcessId = 41, LastKnownHwnd = 21, ProcessName = "Practice.exe", WindowClassName = "StudioFixture",
                            WindowTitle = PracticeRoomProject.WindowTitle("11111111111111111111111111111111", language == "vi")
                        }, PlaybackModes.GameBackground, language == "vi");
                        vm.SetTarget(example.Target!, markModified: false);
                        vm.ScriptText = new ScriptParser().Serialize(example.Actions);
                        vm.SelectedAction = vm.Actions[2];
                    }
                    else if (!state.StartsWith("empty", StringComparison.Ordinal))
                    {
                        vm.SetTarget(new WindowTarget
                        {
                            ProcessName = "Sandbox.exe", WindowTitle = "Sandbox - Training arena", SteamAppId = 12345,
                            SteamTitle = "Sandbox - Training arena", LaunchOnRun = true, VerifySteamWindow = _ => true,
                            RecordedWidth = 1296, RecordedHeight = 759, ReferenceClientWidth = 1280, ReferenceClientHeight = 720,
                            WindowClassName = "TestWindow", ScaleToClient = true
                        });
                        vm.ScriptText = """
                            # NOTE Wait until the training gate is open
                            WAIT_COLOR #FF8850 12 30 5000 150 APPEAR 460 533 150 14
                            HOLD SHIFT+D 700
                            # NOTE Make the jump
                            HOLD W+D 180
                            WAIT 300
                            CLICK 640 360
                            # DISABLED KEY ENTER
                            DRAG 450 380 590 460 350
                            """;
                        if (language == "vi")
                            vm.ScriptText = vm.ScriptText.Replace("Wait until the training gate is open", "Chờ cổng khu tập mở")
                                .Replace("Make the jump", "Nhảy qua vật cản");
                        vm.SelectedAction = vm.Actions.ElementAtOrDefault(1);
                        if (vm.ScriptErrors.Length > 0) throw new InvalidOperationException(vm.ScriptErrors);
                    }
                    if (state == "functions") vm.ManageFunctionsCommand.Execute(null);
                    if (state == "issue")
                    {
                        vm.ScriptText += "\nCLICK 1280 360";
                        vm.CheckCommand.Execute(null);
                        if (!vm.HasFailedRow || !vm.LastRunFailed)
                            throw new InvalidOperationException("Failed preflight did not retain an issue location.");
                    }
                    if (state == "history")
                    {
                        vm.CheckCommand.Execute(null);
                        if (!vm.HasReport || vm.LastRunFailed)
                            throw new InvalidOperationException("Offline preflight did not produce its report.");
                    }
                    if (state == "skipped") vm.ScriptText = "# DISABLED KEY W";
                    if (state == "invalid") { vm.RepeatMode = RepeatModes.UntilTime; vm.ScheduleValue = "26:33"; }
                    if (state == "script") vm.ScriptText += "\nHOLD W+ 120";
                    var shell = new MainWindow(vm, settings);
                    if (state.StartsWith("choose", StringComparison.Ordinal))
                    {
                        shell.AddActionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (state == "choose-color") shell.Picker.Query.Text = "mau";
                        if (state == "choose-empty") shell.Picker.Query.Text = "does-not-exist";
                    }
                    if (state == "coordinates")
                    {
                        shell.CoordinatesButton.IsChecked = true;
                        shell.SetupScroll.ScrollToBottom();
                    }
                    if (state is "find" or "small-find")
                    {
                        shell.FindButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (shell.FindBar.Visibility != Visibility.Visible)
                            throw new InvalidOperationException("Find bar did not open.");
                    }
                    if (state == "script") shell.ScriptTab.IsSelected = true;
                    if (state is "history" or "issue") shell.LogTab.IsSelected = true;
                    if (state == "palette") shell.BlocksButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Render(shell, root, $"{language}-{state}", width, height, log);
                    if (state is "compact" or "example-blocked")
                    {
                        var end = shell.ModePanel.TranslatePoint(new Point(0, shell.ModePanel.ActualHeight), shell.SetupScroll).Y;
                        if (end > shell.SetupScroll.ViewportHeight + 1 || shell.EngineSelector.ActualHeight < 35)
                            throw new InvalidOperationException($"The input mode or its warning is obscured in {language}-{state}.");
                    }
                    if (state == "coordinates")
                    {
                        if (shell.CoordinatesBody.Visibility != Visibility.Visible || shell.ScaleToggle.IsChecked != true ||
                            string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(shell.ScaleToggle)))
                            throw new InvalidOperationException("Missing reference size controls.");
                        shell.CoordinatesButton.IsChecked = false;
                        var mode = vm.ActiveMode;
                        shell.ModeJumpButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (vm.ActiveMode != mode || !vm.ScaleToClient || !vm.IsIdle || shell.CoordinatesBody.Visibility != Visibility.Collapsed)
                            throw new InvalidOperationException("Inspecting settings must not change them.");
                    }
                    if (shell.GuideButton.IsEnabled == state.StartsWith("choose", StringComparison.Ordinal) && state != "functions")
                        throw new InvalidOperationException("Guide access must respect the open picker.");
                    VerifySetup(shell, vm, state, language);
                    if (state is "empty-small" or "small" or "small-find")
                    {
                        if (shell.SetupColumn.ActualWidth > 290 || shell.ClearStepsButton.Visibility != Visibility.Collapsed ||
                            shell.RunButton.ActualWidth < 125 || shell.RecordButton.ActualHeight < 36 ||
                            shell.AddActionButton.ActualWidth < 90 || shell.ProjectTitleText.ActualWidth < 75 ||
                            shell.SelectWindowButton.Content is not StackPanel label ||
                            label.DesiredSize.Width > shell.SelectWindowButton.ActualWidth - 6 ||
                            (state != "empty-small" && shell.WorkflowList.ActualHeight < 75))
                            throw new InvalidOperationException($"A core control is clipped in {language}-{state}.");
                        if (state == "small")
                        {
                            var originalState = (vm.SelectedAction, vm.ScriptText, vm.ActiveMode, vm.ScheduleValue);
                            Render(shell, root, $"{language}-expanded", 1280, 820, log);
                            if (shell.SetupColumn.ActualWidth != 324 || shell.ClearStepsButton.Visibility != Visibility.Visible ||
                                originalState != (vm.SelectedAction, vm.ScriptText, vm.ActiveMode, vm.ScheduleValue))
                                throw new InvalidOperationException("Expanding a compact editor changed the document or lost tools.");
                        }
                    }
                    if (state == "loaded") VerifyStepShortcuts(shell, vm, language);
                    if (state is "connected" or "linked")
                    {
                        var expected = state == "linked" ? vm.ConnectSteamCommand : vm.StartRecordCommand;
                        if (shell.FirstStepButton.Command != expected || !shell.FirstStepButton.IsEnabled ||
                            shell.FirstStepButton.Visibility != Visibility.Visible ||
                            (shell.FirstColorButton.Visibility == Visibility.Visible) != (state == "connected") ||
                            shell.ConnectSteamButton.Visibility != Visibility.Visible || !shell.ConnectSteamButton.IsEnabled)
                            throw new InvalidOperationException("Wrong shortcut for the selected Steam game.");
                    }
                    if (state == "issue")
                    {
                        vm.SelectedAction = null;
                        shell.JumpToIssueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (!shell.VisualTab.IsSelected || vm.SelectedAction != vm.Actions.Last())
                            throw new InvalidOperationException("Failed to return from the report to the failed row.");
                    }
                }
                using var actionPicker = new WindowPickerService(windows);
                var drag = new BackgroundAutomationStudio.Models.DragAction
                {
                    StartX = 84, StartY = 120, EndX = 620, EndY = 380, Milliseconds = 850,
                    HeldKeys = "W", ContinueKeys = true, KeyChanges = [new(240, "W+D"), new(610, "W")],
                    Waypoints = [new(80, 135, 156), new(172, 179, 264), new(240, 250, 298),
                        new(380, 321, 194), new(520, 398, 138), new(610, 460, 164), new(750, 558, 335)],
                    Note = language == "vi" ? "Đổi hướng trong lúc kéo" : "Change direction while dragging"
                };
                Render(new ActionEditorWindow(drag, new WindowTarget { ProcessName = "Sandbox.exe" }, actionPicker, windows), root, $"{language}-drag", 570, 850, log);
                Render(new ActionEditorWindow(new ClickAction { ClientX = 120, ClientY = 240, HeldKeys = "SHIFT" },
                    null, actionPicker, windows), root, $"{language}-modified-click", 540, 714, log);
                var holdColor = new WaitForColorAction
                {
                    ColorHex = "#2ADD8E", MinimumPixels = 48, Tolerance = 8, TimeoutMilliseconds = 6500,
                    PollIntervalMilliseconds = 120, RegionX = 410, RegionY = 170, RegionWidth = 120, RegionHeight = 72,
                    HoldKeys = "RIGHT"
                };
                var holdEditor = new ActionEditorWindow(holdColor, new WindowTarget { ProcessName = "Sandbox.exe" }, actionPicker, windows);
                Render(holdEditor, root, $"{language}-hold-color", 578, 900, log);
                VerifyHue(holdEditor, holdColor);
                var confirmedClick = new ClickColorAction
                {
                    ColorHex = "#FFB53E", MinimumPixels = 300, Tolerance = 8, Confirmations = 3,
                    TimeoutMilliseconds = 6000, PollIntervalMilliseconds = 120, RegionX = 589, RegionY = 259,
                    RegionWidth = 58, RegionHeight = 58
                };
                var confirmEditor = new ActionEditorWindow(confirmedClick, null, actionPicker, windows);
                Render(confirmEditor, root, $"{language}-confirm", 540, 850, log);
                var countBox = FindControl<ComboBox>((FrameworkElement)confirmEditor.Content, "ScanConfirmations") ??
                    throw new InvalidOperationException("Missing visual confirmation control.");
                if (countBox.SelectedItem is not 3 || countBox.Items.Count != 5)
                    throw new InvalidOperationException("The confirmation count was not displayed.");
                countBox.SelectedItem = 4;
                if (confirmedClick.Confirmations != 4)
                    throw new InvalidOperationException("The confirmation count did not reach the draft.");
                ReviewScanOptions(language, root, log, actionPicker, windows);
                ReviewPlayback(language, root, settings, log);
                ReviewFrameTools(language, root, log);
                ReviewSteam(windows, language, root, log);
                Render(new RecordChoiceWindow(), root, $"{language}-record", 474, 210, log);
                ReviewSettings(settings.Current, language, root, log);
                ReviewGuide(language, root, log);
            }
            File.WriteAllLines(Path.Combine(root, "layout.log"), log);
            foreach (var item in log) Console.WriteLine(item);
            listener.Flush();
            var trace = Path.Combine(root, "bindings.log");
            if (File.Exists(trace) && new FileInfo(trace).Length > 0)
            {
                Console.Error.WriteLine("WPF binding warnings detected. See " + trace);
                return 1;
            }
            OfflineGuide.Write(root);
            Console.WriteLine($"UI_REVIEW_OK snapshots={log.Count} inputs=0");
            return 0;
        }
        finally { bindings.Listeners.Remove(listener); }
    }

    private static void ReviewSteam(WindowManager windows, string language, string root, List<string> log)
    {
        var steam = new SteamLibraryWindow(new SteamGameService(windows), null);
        var conflict = new SteamGame(81234, "Training arena - Duplicate", @"C:\Synthetic\Duplicate")
            { InstallIssue = SteamInstallIssue.Duplicate };
        steam.ShowTitles([
            new(12345, "Sandbox - Training arena", @"C:\Synthetic\Arena"),
            new(23456, "Neon Racing - Local Edition", @"C:\Synthetic\Race"),
            new(34567, "Tiny trains", @"C:\Synthetic\Trains"),
            new(98765, "Hành trình trên đảo", @"C:\Synthetic\Islands"),
            conflict
        ]);
        Render(steam, root, $"{language}-steam", 720, 642, log);
        steam.Search.Text = "hanh trinh tren dao";
        if (steam.Titles.SelectedItem is not SteamGame { AppId: 98765 } || !steam.Link.IsEnabled ||
            !steam.Open.IsEnabled || steam.ClearSearch.Visibility != Visibility.Visible || !steam.SelectionText.Text.Contains("98765"))
            throw new InvalidOperationException("Missing unaccented Steam selection.");
        steam.Warmup.Text = "601";
        if (steam.Link.IsEnabled || steam.Open.IsEnabled || steam.Feedback.Text != LocalizationService.Get("SteamWarmupError"))
            throw new InvalidOperationException("Invalid delay allowed a launch.");
        Render(steam, root, $"{language}-steam-delay", 534, 452, log);
        steam.Warmup.Text = "0";
        if (!steam.Link.IsEnabled || !steam.Open.IsEnabled) throw new InvalidOperationException("An explicit zero delay is valid.");
        steam.Search.Text = "123456789";
        if (steam.ShowAll.Visibility != Visibility.Visible || steam.Link.IsEnabled || steam.Open.IsEnabled ||
            steam.Titles.SelectedItem != null) throw new InvalidOperationException("Stale Steam target survived a search with no matches.");
        Render(steam, root, $"{language}-steam-search", 534, 452, log);
        Render(steam, root, $"{language}-steam-small", 534, 394, log);
        if (steam.LibraryIntro.Visibility != Visibility.Collapsed || steam.ShowAll.ActualHeight < 30 ||
            steam.EmptyState.ActualHeight < steam.EmptyState.DesiredSize.Height - 8 || steam.Open.ActualHeight < 30)
            throw new InvalidOperationException("The compact library has no room for search recovery.");
        steam.ShowAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!steam.Link.IsEnabled || steam.Titles.Items.Count != 5 || steam.Search.Text != "")
            throw new InvalidOperationException("Steam search did not reset.");
        steam.Search.Text = "81234";
        if (steam.Link.IsEnabled || steam.Open.IsEnabled || !ReferenceEquals(steam.Titles.SelectedItem, conflict) ||
            !steam.Feedback.Text.Contains("81234") || steam.Result != null)
            throw new InvalidOperationException("Conflicting install linked or lost its message.");
        Render(steam, root, $"{language}-steam-conflict", 534, 452, log);
        if (steam.LibraryIntro.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Roomy library lost the launch explanation.");
        steam.ShowTitles([]);
        if (steam.Open.IsEnabled || steam.Link.IsEnabled || steam.ShowAll.Visibility != Visibility.Collapsed ||
            steam.EmptyState.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Empty library suggests clearing a nonexistent filter.");
    }

    private static void ReviewGuide(string language, string root, List<string> log)
    {
        var settings = new AppSettings { Language = language, RunHotkey = "CTRL+ALT+F7" };
        var normal = new GuideAvailability(false, true, true, true, false, true);
        var guide = new QuickGuideWindow(settings, normal);
        Render(guide, root, $"{language}-guide", 656, 569, log);
        if (!guide.PracticeTab.IsSelected || guide.ContinueButton.Content as string != LocalizationService.Get("OpenPracticeRoom") ||
            guide.PracticeSteps.Items.Count != 3)
            throw new InvalidOperationException("Unexpected first run guide.");
        guide.SteamTab.IsSelected = true;
        Render(guide, root, $"{language}-guide-steam", 656, 569, log);
        if (guide.ContinueButton.Content as string != LocalizationService.Get("GuidePickSteam") || guide.SteamSteps.Items.Count != 3)
            throw new InvalidOperationException("Missing Steam picker shortcut.");
        guide.ShortcutTab.IsSelected = true;
        Render(guide, root, $"{language}-guide-keys", 656, 569, log);
        if (guide.GlobalKeys.Items.Count != 3 ||
            guide.GlobalKeys.Items[0] is not QuickGuideWindow.Shortcut { Keys: "CTRL+ALT+F7", Warning: Visibility.Collapsed } ||
            guide.GlobalKeys.Items[1] is not QuickGuideWindow.Shortcut { Warning: Visibility.Visible } ||
            guide.ContinueButton.Content as string != LocalizationService.Get("GuideChangeShortcuts") || guide.Requested != GuideAction.None)
            throw new InvalidOperationException("The guide did not reflect the active shortcut configuration.");
        var locked = new QuickGuideWindow(settings, normal with { CanChooseSteam = false });
        locked.SteamTab.IsSelected = true;
        Render(locked, root, $"{language}-guide-locked", 484, 369, log);
        if (locked.ContinueButton.Visibility != Visibility.Collapsed || locked.Requested != GuideAction.None)
            throw new InvalidOperationException("A pinned workflow must not offer to switch games.");
        var preview = new QuickGuideWindow(settings, normal with { IsPreview = true });
        if (preview.ContinueButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("A preview cannot launch the practice room.");
        preview.SteamTab.IsSelected = true;
        if (preview.ContinueButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("A preview cannot connect to Steam.");
        preview.ShortcutTab.IsSelected = true;
        if (preview.GlobalKeys.Items.Count != 0 || preview.ShortcutHint.Text != LocalizationService.Get("PreviewModeHelp"))
            throw new InvalidOperationException("Preview displayed inactive global shortcuts.");
    }

    private static void ReviewSettings(AppSettings settings, string language, string root, List<string> log)
    {
        var original = (settings.RunHotkey, settings.PauseHotkey, settings.RecordHotkey,
            settings.GamePressDurationMilliseconds, settings.PlaybackMode);
        var options = new SettingsWindow(settings);
        Render(options, root, $"{language}-settings", 724, 665, log);
        if (options.GeneralScroll.ScrollableHeight > 1) throw new InvalidOperationException("Default General tab requires scrolling.");
        options.InputTab.IsSelected = true;
        Render(options, root, $"{language}-modes", 724, 665, log);
        if (options.GameBackgroundRadio.ActualHeight < 40 || options.GameForegroundRadio.IsChecked != true ||
            string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetHelpText(options.Win32Radio)))
            throw new InvalidOperationException("Input modes lack selection or localized help.");
        options.RecordingTab.IsSelected = true;
        Render(options, root, $"{language}-recording-settings", 724, 665, log);
        if (options.RecordingScroll.ScrollableHeight > 1 || options.RecordDragPathBox.ActualHeight < 28)
            throw new InvalidOperationException("Recording settings require scrolling on a full-size screen.");

        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        options.GamePressDurationBox.Text = "0";
        options.HotkeyBox.Text = options.RecordHotkeyBox.Text;
        Press(options.SaveSettingsButton);
        if (!options.GeneralTab.IsSelected || options.HotkeyError.Visibility != Visibility.Visible || options.Result != null)
            throw new InvalidOperationException("A duplicate shortcut was not explained on General.");
        Render(options, root, $"{language}-shortcut-conflict", 544, 446, log);
        Press(options.ShortcutDefaults);
        if (options.HotkeyError.Visibility != Visibility.Collapsed || options.HotkeyBox.Text != new AppSettings().RunHotkey)
            throw new InvalidOperationException("Failed to restore default shortcuts.");
        Press(options.SaveSettingsButton);
        if (!options.RecordingTab.IsSelected || options.GamePressDurationError.Visibility != Visibility.Visible || options.Result != null)
            throw new InvalidOperationException("A bad tap time did not reopen the recording tab.");
        Render(options, root, $"{language}-recording-invalid", 544, 446, log);
        Render(options, root, $"{language}-settings-small", 544, 394, log);
        var errorEnd = options.GamePressDurationError.TranslatePoint(new Point(0, options.GamePressDurationError.ActualHeight),
            options.RecordingScroll).Y;
        var fieldStart = options.GamePressDurationBox.TranslatePoint(new Point(0, 0), options.RecordingScroll).Y;
        if (options.SaveSettingsButton.ActualHeight < 30 || options.RecordingScroll.ViewportHeight < 120 ||
            fieldStart < -1 || errorEnd > options.RecordingScroll.ActualHeight + 1)
            throw new InvalidOperationException($"Settings field or error clipped in {language} ({fieldStart}-{errorEnd} / {options.RecordingScroll.ActualHeight}).");
        Press(options.DefaultTap);
        if (options.GamePressDurationBox.Text != "45" || options.GamePressDurationError.Visibility != Visibility.Collapsed ||
            original != (settings.RunHotkey, settings.PauseHotkey, settings.RecordHotkey, settings.GamePressDurationMilliseconds, settings.PlaybackMode))
            throw new InvalidOperationException("Restoring a draft touched persisted settings or did not clear its error.");
    }

    private static void VerifyStepShortcuts(MainWindow shell, MainViewModel vm, string language)
    {
        static CheckBox? Toggle(DependencyObject element)
        {
            if (element is CheckBox box) return box;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                if (Toggle(VisualTreeHelper.GetChild(element, i)) is { } found) return found;
            return null;
        }

        var first = vm.Actions[0];
        var second = vm.Actions[1];
        var item = (ListBoxItem)shell.WorkflowList.ItemContainerGenerator.ContainerFromIndex(0);
        var skipped = (ListBoxItem)shell.WorkflowList.ItemContainerGenerator.ContainerFromIndex(5);
        var toggle = Toggle(item) ?? throw new InvalidOperationException("Missing workflow checkbox.");
        if (!AutomationProperties.GetName(item).StartsWith(language == "vi" ? "Bước 1," : "Step 1,") ||
            !AutomationProperties.GetName(toggle).StartsWith(language == "vi" ? "Bật bước 1," : "Enable step 1,") ||
            !AutomationProperties.GetName(skipped).EndsWith(language == "vi" ? ", bỏ qua" : ", skipped"))
            throw new InvalidOperationException("Workflow rows must identify their position and skipped state.");

        vm.SelectedAction = second;
        if (shell.HandleWorkflowShortcut(Key.Space, ModifierKeys.None, toggle, false) ||
            vm.SelectedAction != first || !second.Enabled || !first.Enabled)
            throw new InvalidOperationException("Space on a checkbox must be handled by that checkbox.");
        ((IToggleProvider)new CheckBoxAutomationPeer(toggle)).Toggle();
        if (first.Enabled || !second.Enabled) throw new InvalidOperationException("Toggled the wrong row.");
        if (!shell.HandleWorkflowShortcut(Key.Space, ModifierKeys.None, item, false) || !first.Enabled ||
            !shell.HandleWorkflowShortcut(Key.Space, ModifierKeys.None, item, true) || !first.Enabled)
            throw new InvalidOperationException("A held Space must toggle a workflow row only once.");
        if (!shell.HandleWorkflowShortcut(Key.Down, ModifierKeys.Alt, item, false) || vm.Actions[1] != first ||
            vm.SelectedAction != first || !shell.HandleWorkflowShortcut(Key.Up, ModifierKeys.Alt, null, false) ||
            vm.Actions[0] != first || vm.Actions[1] != second)
            throw new InvalidOperationException("Reordering lost the keyboard selection.");
        if (!shell.HandleWorkflowShortcut(Key.Delete, ModifierKeys.None, null, true) ||
            shell.HandleWorkflowShortcut(Key.Down, ModifierKeys.None, null, false) || vm.Actions.Count != 7)
            throw new InvalidOperationException("Repeating Delete or plain arrow navigation modified the workflow.");
    }

    private static void VerifySetup(MainWindow shell, MainViewModel vm, string state, string language)
    {
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (state.StartsWith("choose", StringComparison.Ordinal))
        {
            var picker = shell.Picker;
            var wanted = state switch { "choose-color" => 2, "choose-empty" => 0, _ => 15 };
            if (shell.ActionPickerLayer.Visibility != Visibility.Visible || shell.Workspace.IsEnabled ||
                shell.MainToolbar.IsEnabled || picker.Results.Items.Count != wanted ||
                picker.Results.SelectedIndex != (wanted == 0 ? -1 : 0) ||
                (wanted == 0) != (picker.NoResults.Visibility == Visibility.Visible) ||
                (wanted != 0 && picker.Results.ActualHeight < 170))
                throw new InvalidOperationException($"Wrong action search state for {state}.");
            var original = (vm.SelectedAction, vm.ScriptText, vm.IsModified, vm.ScheduleValue, vm.ActiveMode);
            if (wanted == 0) Press(picker.ResetSearch);
            else Press(picker.Clear);
            if (picker.Results.Items.Count != 15) throw new InvalidOperationException("Action choices were not restored.");
            picker.Filter.SelectedIndex = 2;
            if (picker.Results.Items.Count != 3) throw new InvalidOperationException("Keyboard group did not filter.");
            picker.MoveSelection(1);
            if (picker.Results.SelectedIndex != 1) throw new InvalidOperationException("Cannot navigate action choices.");
            picker.Query.Text = "giu phim";
            if (picker.Results.SelectedItem is not ActionChoice { Key: "KeyHold" }) throw new InvalidOperationException("Wrong action suggestion.");
            Press(picker.Dismiss);
            if (shell.ActionPickerLayer.Visibility == Visibility.Visible || !shell.Workspace.IsEnabled || !shell.MainToolbar.IsEnabled ||
                (vm.SelectedAction, vm.ScriptText, vm.IsModified, vm.ScheduleValue, vm.ActiveMode) != original || vm.IsRunning || vm.IsRecording)
                throw new InvalidOperationException("Dismissing actions changed the document.");
        }
        if (state.StartsWith("empty", StringComparison.Ordinal))
        {
            if (shell.PracticeButton.Command != vm.PracticeCommand || shell.SteamExampleButton.Command != vm.OpenGameExampleCommand ||
                shell.MovementExampleButton.Command != vm.SampleCommand || shell.StarterExamples.ActualHeight < (state == "empty-small" ? 135 : 160) ||
                shell.StartScroll.ScrollableHeight > 1 || shell.StarterExamples.Visibility != Visibility.Visible)
                throw new InvalidOperationException($"Starter choices do not fit in {state} ({shell.StartScroll.ScrollableHeight} DIP overflow).");
            if (vm.ActiveMode != new AppSettings().PlaybackMode) throw new InvalidOperationException("Unexpected initial mode.");
            if (state == "empty" && shell.HarborPreview.ActualHeight < 110)
                throw new InvalidOperationException("Missing full-size practice illustration.");
            if (state == "empty-compact")
            {
                Press(shell.LanguageButton);
                if (vm.EditorLanguage == language || vm.Actions.Count != 0 || vm.IsModified) throw new InvalidOperationException("Language switch edited the project.");
                Press(shell.LanguageButton);
                if (vm.EditorLanguage != language || vm.IsModified) throw new InvalidOperationException("Language did not switch back.");
            }
        }

        var fix = state switch
        {
            "invalid" => SetupAction.Schedule,
            "skipped" => SetupAction.Steps,
            "example-blocked" or "example" => SetupAction.Mode,
            "practice" => SetupAction.Room,
            "script" => SetupAction.Script,
            _ => SetupAction.None
        };
        if (fix == SetupAction.None) return;
        if (vm.Guidance.Action != fix || shell.SetupFixButton.Visibility != Visibility.Visible ||
            shell.SetupFixButton.ActualHeight < 30 || shell.SetupMessage.ActualHeight < 12 || vm.CanPlay)
            throw new InvalidOperationException($"Missing fix for {state}.");
        if (fix == SetupAction.Room) return; // The live practice window is explicitly opt-in.
        var script = vm.ScriptText;
        var dirty = vm.IsModified;
        var schedule = vm.ScheduleValue;
        if (fix == SetupAction.Script) shell.VisualTab.IsSelected = true;
        Press(shell.SetupFixButton);
        if (vm.ScriptText != script || vm.ScheduleValue != schedule || vm.IsModified != dirty || vm.IsRecording || vm.IsRunning ||
            (fix == SetupAction.Mode && (!vm.GameModeMatches || !vm.CanPlay)) ||
            (fix == SetupAction.Script && !shell.ScriptTab.IsSelected) ||
            (fix == SetupAction.Steps && (vm.SelectedAction != vm.Actions[0] || vm.SelectedAction.Enabled || vm.CanPlay)))
            throw new InvalidOperationException($"Unexpected effect of fix for {state}.");
    }

    internal static T? FindControl<T>(DependencyObject parent, string id) where T : DependencyObject
    {
        if (parent is T found && AutomationProperties.GetAutomationId(found) == id) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindControl<T>(VisualTreeHelper.GetChild(parent, i), id) is { } child) return child;
        return null;
    }

    private static void ReviewScanOptions(string language, string root, List<string> log,
        WindowPickerService picker, WindowManager windows)
    {
        var action = new WaitForColorAction { ColorHex = "#0AC6DA", Confirmations = 2 };
        var editor = new ActionEditorWindow(action, null, picker, windows, isNew: true);
        Render(editor, root, $"{language}-scan-compact", 454, 590, log);
        T Field<T>(string id) where T : FrameworkElement => FindControl<T>(editor.EditorBody, id)
            ?? throw new InvalidOperationException($"Missing scan control {id}.");
        var time = Field<ToggleButton>("TimingOptions");
        var area = Field<ToggleButton>("RegionOptions");
        var poll = Field<TextBox>("ScanInterval");
        var width = Field<TextBox>("RegionWidth");
        var height = Field<TextBox>("RegionHeight");
        if (time.IsChecked != false || area.IsChecked != false || !editor.ValidateFields() ||
            Field<Button>("TestMatch").IsEnabled ||
            !AutomationProperties.GetName(time).Contains("150 ms") || !AutomationProperties.GetName(time).Contains("2 "))
            throw new InvalidOperationException("Missing scan overview or snapshot tool unexpectedly enabled.");
        time.IsChecked = true;
        poll.SetCurrentValue(TextBox.TextProperty, "12");
        time.IsChecked = false;
        if (editor.ValidateFields() || time.IsChecked != true || area.IsChecked != false ||
            editor.ValidationPanel.Visibility != Visibility.Visible)
            throw new InvalidOperationException("A collapsed group hid an invalid interval.");
        Render(editor, root, $"{language}-scan-error", 500, 740, log);
        poll.SetCurrentValue(TextBox.TextProperty, "325");
        time.IsChecked = false;
        if (!AutomationProperties.GetName(time).Contains("325 ms") || action.PollIntervalMilliseconds != 150)
            throw new InvalidOperationException("The timing summary must reflect uncommitted edits.");
        area.IsChecked = true;
        width.SetCurrentValue(TextBox.TextProperty, "80");
        area.IsChecked = false;
        if (editor.ValidateFields() || area.IsChecked != true || action.PollIntervalMilliseconds != 325)
            throw new InvalidOperationException("A region with only one non-zero dimension was accepted.");
        height.SetCurrentValue(TextBox.TextProperty, "60");
        area.IsChecked = false;
        if (!AutomationProperties.GetName(area).Contains("80 × 60") || !editor.ValidateFields() ||
            action.RegionWidth != 80 || action.RegionHeight != 60 || action.Confirmations != 2)
            throw new InvalidOperationException("A collapsed group lost a correction.");
        Field<Button>("FullRegion").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (action.RegionWidth != 0 || action.RegionHeight != 0 || AutomationProperties.GetName(area).Contains("80 × 60"))
            throw new InvalidOperationException("Full client did not reset the region readout.");
        Field<ComboBox>("ScanConfirmations").SelectedItem = 3;
        Field<TextBox>("ScanTimeout").SetCurrentValue(TextBox.TextProperty, "250");
        if (editor.ValidateFields() || time.IsChecked != true)
            throw new InvalidOperationException("Too little time to confirm did not reveal timing options.");
        var image = new ActionEditorWindow(new WaitForImageAction(), new WindowTarget { ProcessName = "Sandbox.exe" },
            picker, windows, isNew: true);
        Render(image, root, $"{language}-scan-image", 530, 785, log);
        if (FindControl<Button>(image.EditorBody, "TestMatch") is not { IsEnabled: true } || image.ValidateFields())
            throw new InvalidOperationException("Image scan must offer a preview but require a template before saving.");
    }

    private static void VerifyHue(ActionEditorWindow editor, WaitForColorAction action)
    {
        var slider = FindControl<Slider>(editor.EditorBody, "ColorHue")
            ?? throw new InvalidOperationException("Missing color hue slider.");
        if (slider.Value != 154 || action.ColorHex != "#2ADD8E" || !editor.ValidateFields() || action.ColorHex != "#2ADD8E")
            throw new InvalidOperationException("Rendering or saving must preserve sampled colors and their actual hue.");
        action.ColorHex = "#808080";
        if (slider.Value != 0 || action.ColorHex != "#808080") throw new InvalidOperationException("Lost the sampled gray.");
        action.ColorHex = "#CC82CC";
        if (slider.Value != 300 || action.ColorHex != "#CC82CC") throw new InvalidOperationException("Lost the new tint.");
        action.ColorHex = "#CC";
        if (slider.Value != 300 || action.ColorHex != "#CC" || editor.ValidateFields())
            throw new InvalidOperationException("Partial hex input must not overwrite the color.");
        slider.SetCurrentValue(Slider.ValueProperty, 240d);
        if (action.ColorHex != "#0000FF" || !editor.ValidateFields() || action.ColorHex != "#0000FF")
            throw new InvalidOperationException("An intentional hue edit must update the exact color and RGB fields.");
    }

    // Render the real VM halfway through a run. This provider cannot resolve a
    // native window and the runner only publishes events to the view model.
    private static void ReviewPlayback(string language, string root, SettingsService settings, List<string> log)
    {
        var windows = new PreviewWindows();
        var runner = new PreviewRun();
        using var picker = new WindowPickerService(windows);
        using var vm = new MainViewModel(windows, picker, new(windows), runner,
            new(), new(), new DialogService(picker, windows), new(windows), settings: settings);
        vm.SetTarget(new WindowTarget { ProcessName = "Sandbox.exe", WindowTitle = "Sandbox", ReferenceClientWidth = 1280,
            ReferenceClientHeight = 720, ScaleToClient = true }, markModified: false);
        vm.ScriptText = "KEY R\nWAIT 200\nWAIT_COLOR #46E6A1 9 240 12000 100 APPEAR 574 120 86 36 HOLD RIGHT\n" +
            "# DRAG_POINT 500 333 227\nDRAG 150 380 510 310 1200\nWAIT 300\nCLICK 610 322";
        vm.SelectedAction = vm.Actions[0];
        var shell = new MainWindow(vm, settings);
        vm.RunCommand.Execute(null);
        try
        {
            if (!vm.IsRunning || !vm.HasPlaybackStep || vm.ActiveWorkflowRow != vm.Actions[2] ||
                !vm.Actions[2].IsCurrent || vm.PlaybackPosition != .5 || vm.SelectedAction != vm.Actions[0])
                throw new InvalidOperationException("Playback row and edit selection are inconsistent.");
            Render(shell, root, $"{language}-running", 1050, 722, log);
            if (shell.PlaybackBar.Visibility != Visibility.Visible || shell.PlaybackBar.Value != .5)
                throw new InvalidOperationException("Live position bar did not update.");
        }
        finally { runner.Stop(); }
    }

    private sealed class PreviewWindows : IWindowManager
    {
        public WindowTarget GetTarget(IntPtr handle) => throw new NotSupportedException();
        public IntPtr Resolve(WindowTarget target) => IntPtr.Zero;
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => false;
        public void Activate(IntPtr hwnd) => throw new NotSupportedException();
        public bool IsPointInsideTarget(IntPtr target, BackgroundAutomationStudio.Native.POINT point) => false;
    }

    private sealed class PreviewRun : IAutomationRunner
    {
        private readonly TaskCompletionSource _end = new();
        public bool IsRunning { get; private set; }
        public bool IsPaused => false;
        public event EventHandler<AutomationAction?>? CurrentActionChanged;
        public event EventHandler<string>? StatusChanged;
        public Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions,
            PlaybackRunOptions options, CancellationToken cancellationToken = default)
        {
            IsRunning = true;
            foreach (var action in actions.Take(3)) CurrentActionChanged?.Invoke(this, action);
            StatusChanged?.Invoke(this, LocalizationService.Get("WaitForColor"));
            return _end.Task;
        }
        public void Pause() => throw new NotSupportedException();
        public void Resume() => throw new NotSupportedException();
        public void Stop() { IsRunning = false; _end.TrySetResult(); }
    }

    private static void ReviewFrameTools(string language, string root, List<string> log)
    {
        const string fixtureId = "11111111111111111111111111111111";
        var room = new PracticeRoomWindow(language == "vi", fixtureId);
        Render(room, root, $"{language}-harbor", PracticeRoom.Width, PracticeRoom.Height, log);
        var frame = new CapturedClientFrame(File.ReadAllBytes(Path.Combine(root, $"{language}-harbor.png")),
            PracticeRoom.Width, PracticeRoom.Height, "Studio");
        var image = FramePickerSession.DecodeFrame(frame);
        var sample = PracticeRoom.Signal;
        var target = new WindowTarget { ProcessName = language == "vi" ? "Cảng Đêm" : "Night Harbor" };
        var region = new FrameSelection(new((int)sample.X - 42, (int)sample.Y - 17),
            new((int)sample.X + 41, (int)sample.Y + 16));
        foreach (var (mode, width, height) in new[] { (FramePickerMode.Template, 1000, 730), (FramePickerMode.Color, 660, 450) })
        {
            AutomationAction action = mode == FramePickerMode.Template ? new WaitForImageAction() : new WaitForColorAction();
            var picker = new FramePickerWindow(action, target, mode,
                _ => throw new InvalidOperationException("Offscreen reviews cannot request a real frame."));
            if (picker.SearchRadius.SelectedIndex != 0) throw new InvalidOperationException("Scope changed without user action.");
            var point = new BackgroundAutomationStudio.Native.POINT((int)sample.X, (int)sample.Y);
            var chosen = mode == FramePickerMode.Template ? region : new FrameSelection(point, point);
            picker.PresentFrame(frame, image, selection: chosen);
            picker.SearchRadius.SelectedIndex = mode == FramePickerMode.Template ? 2 : 1;
            Render(picker, root, $"{language}-scope-{mode.ToString().ToLowerInvariant()}", width, height, log);
            if (picker.Surface.ActualHeight < 110 || picker.Snapshot.ActualWidth <= 0 ||
                picker.SearchSize.Text.Length == 0 || !picker.AcceptButton.IsEnabled)
                throw new InvalidOperationException("Search area visualization is incomplete.");
        }
    }

    private static void Render(Window window, string root, string name, int width, int height, List<string> log)
    {
        var visual = (FrameworkElement)window.Content;
        visual.DataContext = window.DataContext;
        visual.Width = width - visual.Margin.Left - visual.Margin.Right;
        visual.Height = height - visual.Margin.Top - visual.Margin.Bottom;
        var size = new Size(width, height);
        visual.Measure(size);
        visual.Arrange(new Rect(size));
        visual.UpdateLayout();
        if (visual.ActualWidth > width + 1 || visual.ActualHeight > height + 1 ||
            visual.ActualWidth <= 0 || visual.ActualHeight <= 0)
            throw new InvalidOperationException($"Unexpected root layout for {name}.");
        if (window is RecordChoiceWindow && visual is Border { Child: FrameworkElement panel })
        {
            panel.Measure(new Size(visual.Width - 48, double.PositiveInfinity));
            if (panel.DesiredSize.Height > visual.Height - 48)
                throw new InvalidOperationException($"Recording choices clipped in {name}.");
            visual.Measure(size);
            visual.Arrange(new Rect(size));
            visual.UpdateLayout();
        }
        // Do not run the application dispatcher. The review never starts the app or registers hooks.
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
        {
            context.DrawRectangle(window.Background ?? Brushes.Black, null, new Rect(size));
            context.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
        }
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(background);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(frame));
        using var output = new MemoryStream();
        png.Save(output);
        var pixels = output.ToArray();
        File.WriteAllBytes(Path.Combine(root, name + ".png"), pixels);
        OfflineGuide.Capture(window, name, visual, width, height, pixels);
        log.Add($"{name} {width}x{height} | arranged {visual.ActualWidth:N0}x{visual.ActualHeight:N0} | {output.Length:N0} bytes");
    }

    private sealed class TraceFile(string path) : TextWriterTraceListener(path)
    {
        public override void WriteLine(string? message) { base.WriteLine(message); Flush(); }
    }
}
