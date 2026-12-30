using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;
using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio;

public partial class MainWindow : Window
{
    private readonly SettingsService _settings;
    private readonly GlobalHotkeyService _runHotkey = new(0xB451);
    private readonly GlobalHotkeyService _pauseHotkey = new(0xB452);
    private readonly GlobalHotkeyService _recordHotkey = new(0xB453);
    private (UIElement Owner, Point Start, AutomationAction? Row, string? Block)? _dragPress;
    private WorkflowDrag? _workflowDrag;
    private bool _allowClose; private bool _closePromptInProgress;
    private IInputElement? _functionPanelOpener;
    private Border? _blockPalette;
    private bool _blockPaletteVisible;

    public MainWindow(MainViewModel viewModel, SettingsService settings)
    {
        _settings = settings;
        InitializeComponent();
        PreviewMouseLeftButtonUp += (_, _) => _dragPress = null;
        LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(_dragPress?.Owner, e.OriginalSource)) _dragPress = null;
        };
        Deactivated += (_, _) => _dragPress = null;
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
        DataContext = viewModel;
        if (settings.IsPreview)
        {
            ShowActivated = false;
            AutomationProperties.SetAutomationId(this, "StudioPreview");
        }
        viewModel.FindResultSelected += ViewModel_FindResultSelected;
        viewModel.PropertyChanged += PlaybackViewChanged;
        Closed += (_, _) =>
        {
            viewModel.FindResultSelected -= ViewModel_FindResultSelected;
            viewModel.PropertyChanged -= PlaybackViewChanged;
            _followTimer?.Stop();
            viewModel.ClearFind();
        };
        FunctionPanel.IsVisibleChanged += FunctionPanel_IsVisibleChanged;
        AddColorActionsToMenu(viewModel);
        BuildBlockPalette(viewModel);
        UpdateBlockPaletteButton();
        Topmost = settings.Current.AlwaysOnTop;
        PinButton.Tag = Topmost;
        PinButton.ToolTip = LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow");
        AutomationProperties.SetName(PinButton, LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow"));
        UpdateHotkeyLabel();
        if (settings.IsPreview) return;
        _runHotkey.Pressed += (_, _) =>
        {
            if (viewModel.IsRunning || viewModel.IsRecording || CanStartFromShortcut())
                viewModel.ToggleRunFromHotkey();
        };
        _pauseHotkey.Pressed += (_, _) =>
        {
            if (viewModel.IsRunning) viewModel.TogglePauseFromHotkey();
        };
        _recordHotkey.Pressed += (_, _) =>
        {
            if (viewModel.IsRecording || CanStartFromShortcut()) viewModel.ToggleRecordingFromHotkey();
        };
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    // ShowDialog and native message boxes disable the owner outside WPF's IsEnabled property.
    private bool CanStartFromShortcut() => !_allowClose && !_closePromptInProgress && IsEnabled &&
        IsWindowEnabled(new WindowInteropHelper(this).Handle) &&
        !OwnedWindows.Cast<Window>().Any(window => window.IsVisible && window.ShowActivated);

    private void ViewLog_Click(object sender, RoutedEventArgs e) => LogTab.IsSelected = true;

    // Only repaint the latest row. The runner and its timing never wait for scrolling.
    private System.Windows.Threading.DispatcherTimer? _followTimer;

    private void PlaybackViewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;
        if (e.PropertyName == nameof(MainViewModel.IsRunning) && !vm.IsRunning)
        {
            _followTimer?.Stop();
            if (vm.HasFailedRow && vm.SelectedAction != null && VisualTab.IsSelected)
                WorkflowList.ScrollIntoView(vm.SelectedAction);
        }
        if (e.PropertyName == nameof(MainViewModel.ActiveWorkflowRow) && vm.ActiveWorkflowRow != null &&
            VisualTab.IsSelected && FollowPlayback.IsChecked == true)
        {
            if (_followTimer == null)
            {
                _followTimer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(110) };
                _followTimer.Tick += (_, _) =>
                {
                    _followTimer.Stop();
                    FollowActiveRow();
                };
            }
            if (!_followTimer.IsEnabled) _followTimer.Start();
        }
    }

    private void FollowActiveRow()
    {
        if (VisualTab?.IsSelected == true && FollowPlayback?.IsChecked == true &&
            DataContext is MainViewModel { IsRunning: true, ActiveWorkflowRow: { } row })
            WorkflowList.ScrollIntoView(row);
    }

    private void FollowPlayback_Checked(object sender, RoutedEventArgs e) => FollowActiveRow();

    private void JumpToIssue_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectFailedRow() is not { } row) return;
        VisualTab.IsSelected = true;
        WorkflowList.ScrollIntoView(row);
        if (!IsActive) return;
        WorkflowList.UpdateLayout();
        if (WorkflowList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item) item.Focus();
    }

    private void BuildBlockPalette(MainViewModel viewModel)
    {
        if (WorkflowList.Parent is not Grid host) return;
        if (_blockPalette is not null) host.Children.Remove(_blockPalette);
        var palette = new Border
        {
            Width = 180, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Visibility = _blockPaletteVisible ? Visibility.Visible : Visibility.Collapsed,
            Background = new SolidColorBrush(Color.FromRgb(20, 24, 30)), BorderBrush = new SolidColorBrush(Color.FromRgb(54, 62, 74)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10)
        };
        Grid.SetRow(palette, 1);
        Panel.SetZIndex(palette, 2);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = LocalizationService.Language == "vi" ? "KHỐI THAO TÁC" : "ACTION BLOCKS", Foreground = new SolidColorBrush(Color.FromRgb(135, 146, 163)), FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) });
        string? currentCategory = null;
        foreach (var block in new[]
        {
            ("Click", "Pointer", "#356FCC"), ("RightClick", "Pointer", "#356FCC"), ("DoubleClick", "Pointer", "#356FCC"),
            ("Drag", "Pointer", "#356FCC"), ("Scroll", "Pointer", "#356FCC"), ("MovePointer", "Pointer", "#356FCC"),
            ("WaitForImage", "Vision", "#7654B3"), ("ClickImage", "Vision", "#7654B3"),
            ("WaitForColor", "Vision", "#7654B3"), ("ClickColor", "Vision", "#7654B3"),
            ("TypeText", "Input", "#27835F"), ("KeyPress", "Input", "#27835F"), ("KeyHold", "Input", "#27835F"),
            ("Wait", "Flow", "#A16A24"), ("CallFunction", "Reuse", "#A14572")
        })
        {
            if (!string.Equals(currentCategory, block.Item2, StringComparison.Ordinal))
            {
                currentCategory = block.Item2;
                var categoryName = (block.Item2, LocalizationService.Language) switch
                {
                    ("Pointer", "vi") => "CHUỘT", ("Vision", "vi") => "NHẬN DIỆN", ("Input", "vi") => "BÀN PHÍM", ("Flow", "vi") => "LUỒNG", ("Reuse", "vi") => "DÙNG LẠI", _ => block.Item2.ToUpperInvariant()
                };
                stack.Children.Add(new TextBlock { Text = categoryName, Foreground = new SolidColorBrush(Color.FromRgb(175, 185, 201)), FontSize = 9, FontWeight = FontWeights.Bold, Margin = new Thickness(2, currentCategory == "Pointer" ? 0 : 7, 0, 4) });
            }
            var button = new Button { Tag = block.Item1, Content = LocalizationService.Get(block.Item1), Command = viewModel.AddActionCommand, CommandParameter = block.Item1, Background = (Brush)new BrushConverter().ConvertFromString(block.Item3)!, Foreground = Brushes.White, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 7, 8, 7), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, ToolTip = LocalizationService.Language == "vi" ? "Kéo vào quy trình hoặc nhấp để thêm" : "Drag into the workflow or click to add" };
            button.PreviewMouseLeftButtonDown += PaletteBlock_PreviewMouseLeftButtonDown;
            button.PreviewMouseMove += WorkflowList_MouseMove;
            stack.Children.Add(button);
        }
        var scroller = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroller.Resources[typeof(ScrollBar)] = FindResource("SlimScrollBar");
        palette.Child = scroller;
        _blockPalette = palette;
        host.Children.Add(palette);
        EmptyWorkflow.Margin = WorkflowList.Margin = _blockPaletteVisible ? new Thickness(palette.Width + 14, 0, 0, 0) : new Thickness(0);
    }

    private void ActionBlocksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_blockPalette is null) return;
        _blockPaletteVisible = !_blockPaletteVisible;
        _blockPalette.Visibility = _blockPaletteVisible ? Visibility.Visible : Visibility.Collapsed;
        EmptyWorkflow.Margin = WorkflowList.Margin = _blockPaletteVisible ? new Thickness(_blockPalette.Width + 14, 0, 0, 0) : new Thickness(0);
        UpdateBlockPaletteButton();
    }

    private void UpdateBlockPaletteButton()
    {
        var textKey = _blockPaletteVisible ? "HideActionBlocks" : "ShowActionBlocks";
        var helpKey = _blockPaletteVisible ? "HideActionBlocksHelp" : "ShowActionBlocksHelp";
        BlocksButton.SetResourceReference(ContentControl.ContentProperty, textKey);
        BlocksButton.SetResourceReference(FrameworkElement.ToolTipProperty, helpKey);
        AutomationProperties.SetName(BlocksButton, LocalizationService.Get(textKey));
    }

    private void PaletteBlock_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _dragPress = sender is Button { Tag: string type } button ? (button, e.GetPosition(this), null, type) : null;

    private void AddColorActionsToMenu(MainViewModel viewModel)
    {
        if (AddActionButton.ContextMenu is not { } menu) return;
        var typeTextIndex = menu.Items.OfType<MenuItem>().ToList().FindIndex(item => Equals(item.CommandParameter, "TypeText"));
        var insertAt = typeTextIndex < 0 ? menu.Items.Count : typeTextIndex;
        foreach (var (resource, parameter) in new[] { ("WaitForColor", "WaitForColor"), ("ClickColor", "ClickColor") })
        {
            var item = new MenuItem { Command = viewModel.AddActionCommand, CommandParameter = parameter };
            item.SetResourceReference(HeaderedItemsControl.HeaderProperty, resource);
            menu.Items.Insert(insertAt++, item);
        }
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is not { } menu) return;
        menu.PlacementTarget = button;
        menu.DataContext = DataContext;
        menu.Closed -= Menu_Closed;
        menu.Closed += Menu_Closed;
        menu.IsOpen = true;
        AnimateTopMenuUnderline(button, true);
    }

    private void Menu_Closed(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu { PlacementTarget: Button button })
            AnimateTopMenuUnderline(button, button.IsMouseOver || button.IsKeyboardFocusWithin);
    }

    private void TopMenuButton_MouseEnter(object sender, MouseEventArgs e) => AnimateTopMenuUnderline((Button)sender, true);
    private void TopMenuButton_MouseLeave(object sender, MouseEventArgs e)
    {
        var button = (Button)sender;
        if (button.ContextMenu?.IsOpen != true && !button.IsKeyboardFocusWithin) AnimateTopMenuUnderline(button, false);
    }
    private void TopMenuButton_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AnimateTopMenuUnderline((Button)sender, true);
    private void TopMenuButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var button = (Button)sender;
        if (button.ContextMenu?.IsOpen != true && !button.IsMouseOver) AnimateTopMenuUnderline(button, false);
    }

    private static void AnimateTopMenuUnderline(Button button, bool show)
    {
        button.ApplyTemplate();
        if (button.Template.FindName("Underline", button) is not Border underline || underline.RenderTransform is not ScaleTransform templateScale) return;
        var scale = EnsureMutableScaleTransform(templateScale);
        if (!ReferenceEquals(scale, templateScale)) underline.RenderTransform = scale;
        if (!SystemParameters.ClientAreaAnimation)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            underline.BeginAnimation(OpacityProperty, null);
            scale.ScaleX = show ? 1 : 0;
            underline.Opacity = show ? 1 : 0;
            return;
        }
        var duration = TimeSpan.FromMilliseconds(show ? 140 : 90);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(show ? 1 : 0, duration) { EasingFunction = easing });
        underline.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, duration) { EasingFunction = easing });
    }

    internal static ScaleTransform EnsureMutableScaleTransform(ScaleTransform transform) =>
        transform.IsFrozen ? transform.Clone() : transform;
    private void Window_SourceInitialized(object? sender, EventArgs e) => RegisterHotkey(true);

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.AlwaysOnTop = !Topmost;
        try { _settings.Save(_settings.Current); }
        catch (Exception error)
        {
            _settings.Current.AlwaysOnTop = Topmost;
            SettingsError(error);
            return;
        }
        Topmost = _settings.Current.AlwaysOnTop;
        PinButton.Tag = Topmost;
        PinButton.ToolTip = LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow");
        AutomationProperties.SetName(PinButton, LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow"));
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void CloseButton_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeGlyph is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Data = Geometry.Parse(maximized
            ? "M4,2 L12,2 L12,10 M2,4 L10,4 L10,12 L2,12 Z"
            : "M2,2 L12,2 L12,12 L2,12 Z");
        MaximizeButton.ToolTip = LocalizationService.Get(maximized ? "RestoreWindow" : "MaximizeWindow");
        AutomationProperties.SetName(MaximizeButton, LocalizationService.Get(maximized ? "RestoreWindow" : "MaximizeWindow"));
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => ShowSettings();
    private void HotkeyButton_Click(object sender, RoutedEventArgs e) => ShowSettings();

    private void SetupFixButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { IsIdle: true } vm) return;
        // Re-read the current blocker. The selection or schedule can change after mouse-down.
        switch (vm.Guidance.Action)
        {
            case SetupAction.Schedule:
                ScheduleField.BringIntoView();
                if (IsActive) { ScheduleField.Focus(); ScheduleField.SelectAll(); }
                break;
            case SetupAction.Script:
                ScriptTab.IsSelected = true;
                if (IsActive) ScriptBox.Focus();
                break;
            case SetupAction.Target:
                SetupScroll.ScrollToTop();
                if (IsActive) SelectWindowButton.Focus();
                break;
            case SetupAction.Steps:
                VisualTab.IsSelected = true;
                if (vm.Actions.FirstOrDefault() is not { } first) return;
                vm.SelectedAction = first;
                WorkflowList.ScrollIntoView(first);
                if (IsActive)
                {
                    WorkflowList.UpdateLayout();
                    if (WorkflowList.ItemContainerGenerator.ContainerFromItem(first) is ListBoxItem item) item.Focus();
                }
                break;
            case SetupAction.Settings:
                ShowSettings();
                break;
            case SetupAction.Mode:
                if (vm.UseGameModeCommand.CanExecute(null)) vm.UseGameModeCommand.Execute(null);
                EngineSelector.BringIntoView();
                if (IsActive) EngineSelector.Focus();
                break;
            case SetupAction.Room:
                if (vm.PracticeCommand.CanExecute(null)) vm.PracticeCommand.Execute(null);
                break;
        }
    }

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { IsIdle: true } vm) return;
        var previous = _settings.Current.Language;
        _settings.Current.Language = previous == "vi" ? "en" : "vi";
        try { _settings.Save(_settings.Current); }
        catch (Exception error)
        {
            _settings.Current.Language = previous;
            SettingsError(error);
            return;
        }
        ApplyEditorLanguage(vm);
        UpdateHotkeyLabel(_runRegistered, _pauseRegistered, _recordRegistered);
    }

    private void ApplyEditorLanguage(MainViewModel viewModel)
    {
        LocalizationService.Apply(_settings.Current.Language);
        BuildBlockPalette(viewModel);
        viewModel.RefreshLanguage();
        UpdateBlockPaletteButton();
        UpdateTitleBarTooltips();
    }

    private void ShowSettings()
    {
        if (DataContext is not MainViewModel { IsIdle: true }) return;
        var dialog = new SettingsWindow(_settings.Current) { Owner = this };
        _runHotkey.Unregister();
        _pauseHotkey.Unregister();
        _recordHotkey.Unregister();
        try
        {
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            try { _settings.Save(dialog.Result); }
            catch (Exception error) { SettingsError(error); return; }
            if (DataContext is MainViewModel vm) ApplyEditorLanguage(vm);
        }
        finally
        {
            RegisterHotkey(false);
        }
    }

    private void SettingsError(Exception error) =>
        MessageBox.Show(this, error.Message, LocalizationService.Get("SettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Error);

    private void RegisterHotkey(bool silent)
    {
        if (_settings.IsPreview)
        {
            UpdateHotkeyLabel();
            return;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        var run = _runHotkey.Register(hwnd, _settings.Current.RunHotkey);
        var pause = _pauseHotkey.Register(hwnd, _settings.Current.PauseHotkey);
        var record = _recordHotkey.Register(hwnd, _settings.Current.RecordHotkey);
        if (DataContext is MainViewModel vm) vm.SetShortcutAvailability(run, pause, record);
        UpdateHotkeyLabel(run, pause, record);
        if (!silent && (!run || !pause || !record))
            MessageBox.Show(this, HotkeyButton.ToolTip.ToString(), LocalizationService.Get("HotkeyUnavailable"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private bool _runRegistered = true, _pauseRegistered = true, _recordRegistered = true;

    private void UpdateHotkeyLabel(bool run = true, bool pause = true, bool record = true)
    {
        (_runRegistered, _pauseRegistered, _recordRegistered) = (run, pause, record);
        if (_settings.IsPreview)
        {
            HotkeyText.Text = LocalizationService.Get("PreviewMode");
            HotkeyText.Foreground = new SolidColorBrush(Color.FromRgb(255, 204, 130));
            HotkeyButton.ToolTip = LocalizationService.Get("PreviewModeHelp");
            AutomationProperties.SetName(HotkeyButton, HotkeyText.Text);
            return;
        }
        var settings = _settings.Current;
        static string Line(string label, string key, bool registered) =>
            $"{LocalizationService.Get(label)}   {key}" + (registered ? "" : $"  ({LocalizationService.Get("HotkeyUnavailable")})");
        var ready = run && pause && record;
        HotkeyText.Text = ready ? Line("RunStopShort", settings.RunHotkey, run) : LocalizationService.Get("HotkeyUnavailable");
        HotkeyText.Foreground = ready ? (Brush)FindResource("TextPrimary") : new SolidColorBrush(Color.FromRgb(255, 184, 190));
        HotkeyButton.ToolTip = string.Join(Environment.NewLine, Line("RunStopShort", settings.RunHotkey, run),
            Line("PauseShort", settings.PauseHotkey, pause), Line("RecordHotkey", settings.RecordHotkey, record));
        AutomationProperties.SetAcceleratorKey(RunButton, run ? settings.RunHotkey : "");
        AutomationProperties.SetAcceleratorKey(RecordButton, record ? settings.RecordHotkey : "");
        AutomationProperties.SetName(HotkeyButton, HotkeyButton.ToolTip.ToString());
    }

    private void UpdateTitleBarTooltips()
    {
        PinButton.ToolTip = LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow");
        MaximizeButton.ToolTip = LocalizationService.Get(WindowState == WindowState.Maximized ? "RestoreWindow" : "MaximizeWindow");
        AutomationProperties.SetName(PinButton, LocalizationService.Get(Topmost ? "UnpinWindow" : "PinWindow"));
        AutomationProperties.SetName(MaximizeButton, LocalizationService.Get(WindowState == WindowState.Maximized ? "RestoreWindow" : "MaximizeWindow"));
    }
    private void WorkflowList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource) is { } item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void WorkflowList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = (DependencyObject)e.OriginalSource;
        _dragPress = WorkflowRowForDrag(source) is { } row
            ? (WorkflowList, e.GetPosition(this), row, null) : null;
    }

    internal static AutomationAction? WorkflowRowForDrag(DependencyObject source) =>
        FindAncestor<ButtonBase>(source) == null
            ? FindAncestor<ListBoxItem>(source)?.DataContext as AutomationAction : null;

    private void WorkflowList_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragPress is not { } press || !ReferenceEquals(press.Owner, sender)) return;
        if (e.LeftButton != MouseButtonState.Pressed || !press.Owner.IsMouseCaptureWithin ||
            _workflowDrag != null || DataContext is not MainViewModel vm)
        {
            _dragPress = null;
            return;
        }
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - press.Start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - press.Start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragPress = null;
        using var drag = WorkflowDrag.Start(vm, press.Row, press.Block);
        if (drag == null) return;
        e.Handled = true;
        press.Owner.ReleaseMouseCapture();
        _workflowDrag = drag;
        try { DragDrop.DoDragDrop(press.Owner, drag.Data, drag.Effect); }
        finally { _workflowDrag = null; }
    }

    private string? DraggedProject(DragEventArgs e)
    {
        if (DataContext is not MainViewModel { IsIdle: true } || _closePromptInProgress || _allowClose ||
            (e.AllowedEffects & DragDropEffects.Copy) == 0) return null;
        return StudioStartupOptions.SingleProject(e.Data.GetData(DataFormats.FileDrop, false) as string[]);
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
        e.Handled = true;
        var accepted = DraggedProject(e) != null;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
        e.Handled = true;
        var path = DraggedProject(e);
        e.Effects = path == null ? DragDropEffects.None : DragDropEffects.Copy;
        if (path != null && DataContext is MainViewModel vm) await vm.OpenAsync(path);
    }

    private void WorkflowList_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = _workflowDrag != null && DataContext is MainViewModel vm &&
            FindAncestor<ScrollBar>((DependencyObject)e.OriginalSource) == null
            ? _workflowDrag.Accept(vm, e.Data, e.AllowedEffects) : DragDropEffects.None;
    }

    private void WorkflowList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_workflowDrag == null || DataContext is not MainViewModel vm) return;
        var source = (DependencyObject)e.OriginalSource;
        if (FindAncestor<ScrollBar>(source) != null) return;
        var item = FindAncestor<ListBoxItem>(source);
        if (item != null && item.DataContext is not AutomationAction) return;
        e.Effects = _workflowDrag.Drop(vm, e.Data, e.AllowedEffects, item?.DataContext as AutomationAction);
    }

    private void WorkflowList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource) == null ||
            FindAncestor<ButtonBase>((DependencyObject)e.OriginalSource) != null) return;
        if (DataContext is MainViewModel vm && vm.EditCommand.CanExecute(null)) vm.EditCommand.Execute(null);
    }

    private void FindButton_Click(object sender, RoutedEventArgs e) => ShowFind();

    private void ShowFind()
    {
        if (DataContext is not MainViewModel { IsIdle: true, IsFunctionPanelOpen: false }) return;
        VisualTab.IsSelected = true;
        FindBar.Visibility = Visibility.Visible;
        // Focusing an inactive preview would steal focus from the user's application.
        if (!IsActive) return;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void ViewModel_FindResultSelected(object? sender, AutomationAction action)
    {
        if (FindBar.Visibility == Visibility.Visible && VisualTab.IsSelected)
            WorkflowList.ScrollIntoView(action);
    }

    private void CloseFindButton_Click(object sender, RoutedEventArgs e) => HideFind(true);

    private void EditorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, EditorTabs)) return;
        if (e.RemovedItems.Contains(VisualTab)) HideFind(false);
        else if (e.AddedItems.Contains(VisualTab)) FollowActiveRow();
    }

    private void HideFind(bool returnFocus)
    {
        if (FindBar == null || FindBar.Visibility != Visibility.Visible) return;
        if (DataContext is MainViewModel vm) vm.ClearFind();
        FindBar.Visibility = Visibility.Collapsed;
        if (!returnFocus || !IsActive || !VisualTab.IsSelected) return;
        if (WorkflowList.SelectedItem is { } selected)
        {
            WorkflowList.ScrollIntoView(selected);
            WorkflowList.UpdateLayout();
            if (WorkflowList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem row && row.Focus()) return;
        }
        FindButton.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.Key == Key.Escape && vm.IsConnectingSteam)
        {
            vm.CancelSteamConnectCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && vm.IsFunctionPanelOpen)
        {
            vm.CloseFunctionPanelCommand.Execute(null);
            if (!vm.IsFunctionPanelOpen && _functionPanelOpener is not null) Keyboard.Focus(_functionPanelOpener);
            e.Handled = true;
            return;
        }
        if (vm.IsFunctionPanelOpen) return;
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.F && modifiers == ModifierKeys.Control && vm.IsIdle && VisualTab.IsSelected)
        {
            ShowFind();
            e.Handled = true;
            return;
        }
        if (FindBar.Visibility == Visibility.Visible && e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            HideFind(true);
            e.Handled = true;
            return;
        }
        if (FindBox.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Enter && modifiers is ModifierKeys.None or ModifierKeys.Shift)
            {
                var find = modifiers == ModifierKeys.Shift ? vm.FindPreviousCommand : vm.FindNextCommand;
                if (find.CanExecute(null)) find.Execute(null);
                e.Handled = true;
            }
            else if (modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift) &&
                e.Key is Key.Z or Key.Y)
                e.Handled = true; // Do not undo workflow changes while editing a search.
            return;
        }
        if (!WorkflowList.IsKeyboardFocusWithin) return;
        ICommand? command = e.Key switch
        {
            Key.C when modifiers == ModifierKeys.Control => vm.CopyCommand,
            Key.X when modifiers == ModifierKeys.Control => vm.CutCommand,
            Key.V when modifiers == ModifierKeys.Control => vm.PasteCommand,
            Key.D when modifiers == ModifierKeys.Control => vm.DuplicateCommand,
            Key.Space when modifiers == ModifierKeys.None => vm.ToggleEnabledCommand,
            Key.Delete when modifiers == ModifierKeys.None => vm.DeleteCommand,
            Key.Enter when modifiers == ModifierKeys.None => vm.EditCommand,
            Key.Up when modifiers == ModifierKeys.Alt => vm.MoveUpCommand,
            Key.Down when modifiers == ModifierKeys.Alt => vm.MoveDownCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true) return;
        command.Execute(null); e.Handled = true;
    }
    private void FunctionPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _functionPanelOpener = Keyboard.FocusedElement;
            Dispatcher.BeginInvoke(() => FunctionList.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (_functionPanelOpener is not null) Dispatcher.BeginInvoke(() => Keyboard.Focus(_functionPanelOpener), System.Windows.Threading.DispatcherPriority.Input);
    }
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || DataContext is not MainViewModel vm) return;
        e.Cancel = true;
        if (_closePromptInProgress) return;
        _closePromptInProgress = true;
        try
        {
            await vm.StopBeforeCloseAsync();
            if (!await vm.TryCloseAsync()) return;
            _allowClose = true;
            DisposeHotkeys();
            // Closing may run synchronously when nothing needs saving. Defer the second close.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        finally { _closePromptInProgress = false; }
    }

    private void DisposeHotkeys()
    {
        _runHotkey.Dispose();
        _pauseHotkey.Dispose();
        _recordHotkey.Dispose();
    }
    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T found) return found;
            current = current is FrameworkContentElement content ? content.Parent : VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
