using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BackgroundAutomationStudio.ViewModels;
using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio;

public partial class MainWindow
{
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
