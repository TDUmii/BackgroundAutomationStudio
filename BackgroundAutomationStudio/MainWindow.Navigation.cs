using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BackgroundAutomationStudio.ViewModels;
using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio;

public partial class MainWindow
{
    private (bool Narrow, bool Short, bool Minimal)? _compactLayout;

    private void ShellSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 940;
        var shortWindow = e.NewSize.Height < 600;
        var minimal = e.NewSize.Height < 535;
        if (_compactLayout == (narrow, shortWindow, minimal)) return;
        _compactLayout = (narrow, shortWindow, minimal);
        var compact = narrow || shortWindow;
        Workspace.Margin = compact ? new Thickness(8, 5, 8, 8) : new Thickness(16, 10, 16, 14);
        Resources["ToolbarInsets"] = new Thickness(narrow ? 8 : 14, 0, narrow ? 8 : 14, 0);
        ProjectTitleText.Margin = new Thickness(narrow ? 6 : 20, 0, narrow ? 6 : 20, 0);
        HotkeyText.MaxWidth = narrow ? 174 : 235;
        SelectWindowButton.Padding = narrow ? new Thickness(3, 9, 3, 9) : new Thickness(8, 9, 8, 9);
        SetupColumn.Width = new GridLength(narrow ? 282 : 324);
        ColumnGap.Width = new GridLength(compact ? 8 : 14);
        SetupFields.Margin = compact ? new Thickness(11, 10, 11, 10) : new Thickness(17, 16, 17, 12);
        RunControls.Padding = compact ? new Thickness(10) : new Thickness(16, 14, 16, 16);
        WorkflowHeading.Margin = compact ? new Thickness(10, 9, 10, 5) : new Thickness(18, 15, 18, 8);
        EditorTabs.Margin = compact ? new Thickness(6, 0, 6, 5) : new Thickness(12, 0, 12, 12);
        VisualToolbar.Margin = new Thickness(0, 0, 0, compact ? 3 : 10);
        // Clear all remains in Edit. Keep the selected-step controls on one line.
        ClearStepsButton.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        if (narrow)
        {
            BlocksButton.Padding = FunctionButton.Padding = new Thickness(9, 5, 9, 5);
        }
        else
        {
            BlocksButton.ClearValue(PaddingProperty);
            FunctionButton.ClearValue(PaddingProperty);
        }
        StarterHint.Visibility = StarterCaption.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        MotionDescription.Visibility = GameDescription.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        MovementExampleButton.MinHeight = SteamExampleButton.MinHeight = minimal ? 39 : 48;
        StarterHeading.FontSize = shortWindow ? 17 : 23;
        StarterHeading.Margin = new Thickness(0, 0, 0, shortWindow ? 6 : 0);
        StarterLinks.Margin = new Thickness(0, shortWindow ? 4 : 14, 0, 0);
    }

    private void GuideButton_Click(object sender, RoutedEventArgs e) => ShowGuide();

    private void ShowGuide()
    {
        if (!GuideButton.IsEnabled || PickerOpen || _workflowDrag != null || _closePromptInProgress || _allowClose ||
            DataContext is not MainViewModel { IsIdle: true, IsFunctionPanelOpen: false } vm) return;
        var guide = new QuickGuideWindow(_settings.Current, new GuideAvailability(
            _settings.IsPreview, vm.PracticeCommand.CanExecute(null), vm.SteamCommand.CanExecute(null),
            _runRegistered, _pauseRegistered, _recordRegistered)) { Owner = this };
        if (guide.ShowDialog() != true || !vm.IsIdle || !IsVisible) return;
        switch (guide.Requested)
        {
            case GuideAction.Practice when vm.PracticeCommand.CanExecute(null):
                vm.PracticeCommand.Execute(null);
                break;
            case GuideAction.Steam when vm.SteamCommand.CanExecute(null):
                vm.SteamCommand.Execute(null);
                break;
            case GuideAction.Shortcuts:
                ShowSettings(shortcuts: true);
                break;
        }
    }

    private void CoordinatesButton_Checked(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (CoordinatesButton.IsChecked == true && CoordinatesBody.IsVisible)
                CoordinatesBody.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ModeJumpButton_Click(object sender, RoutedEventArgs e) => ShowInputMode();

    private void ShowInputMode()
    {
        if (PickerOpen || DataContext is not MainViewModel { IsFunctionPanelOpen: false }) return;
        ModePanel.BringIntoView();
        if (IsActive && EngineSelector.IsEnabled) EngineSelector.Focus();
    }

    // F6 moves between regions, including out of the multiline script editor where Tab inserts text.
    // Changing focus must not execute a button, open a picker or change the input mode.
    private void MoveBetweenRegions(bool reverse)
    {
        if (!IsActive) return;
        FrameworkElement[] regions = [MainToolbar, SetupScroll, WorkflowPanel, RunControls];
        var current = Array.FindIndex(regions, region => region.IsKeyboardFocusWithin);
        if (current == -1 && reverse) current = 0;
        for (var offset = 1; offset <= regions.Length; offset++)
        {
            var index = (current + (reverse ? -offset : offset) + regions.Length) % regions.Length;
            if (FocusRegion(regions[index])) return;
        }
    }

    private bool FocusRegion(FrameworkElement region)
    {
        static bool FocusFirst(params Control[] controls)
        {
            foreach (var control in controls)
                if (control.IsVisible && control.IsEnabled && control.Focus()) return true;
            return false;
        }

        if (region == MainToolbar) return FocusFirst(FileMenuButton, LanguageButton);
        if (region == SetupScroll)
        {
            if (!FocusFirst(SelectWindowButton, CancelSteamConnectButton, ConnectSteamButton, GameLockBox,
                EngineSelector, CoordinatesButton)) return false;
            if (SelectWindowButton.IsKeyboardFocused) SetupScroll.ScrollToTop();
            return true;
        }
        if (region == RunControls)
            return FocusFirst(StopPlaybackButton, FinishRecordingButton, SetupFixButton, RunButton, RecordButton);
        if (region != WorkflowPanel) return false;
        if (ScriptTab.IsSelected) return FocusFirst(ScriptBox, ScriptTab);
        if (LogTab.IsSelected) return FocusFirst(JumpToIssueButton, ExportReportButton, LogTab);
        if (FindBar.IsVisible && FocusFirst(FindBox)) return true;
        if (WorkflowList.Items.Count == 0)
            return FocusFirst(PracticeButton, FirstStepButton, AddActionButton, VisualTab);
        var item = WorkflowList.SelectedItem ?? WorkflowList.Items[0];
        WorkflowList.ScrollIntoView(item);
        WorkflowList.UpdateLayout();
        return (WorkflowList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row && FocusFirst(row))
            || FocusFirst(AddActionButton, VisualTab);
    }
}
