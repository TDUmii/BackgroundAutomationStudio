using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Controls;

/// <summary>Searches a fixed catalog; never reads project data or executes input.</summary>
public partial class ActionChooser : UserControl
{
    internal event Action<string?>? Finished;
    private bool _loading;

    public ActionChooser()
    {
        InitializeComponent();
    }

    internal void Reset()
    {
        _loading = true;
        try
        {
            Query.Clear();
            Filter.Items.Clear();
            foreach (var group in Enum.GetValues<ActionGroup>())
                Filter.Items.Add(new ComboBoxItem { Tag = group, Content = ActionCatalog.GroupName(group) });
            Filter.SelectedIndex = 0;
        }
        finally { _loading = false; }
        RefreshResults();
    }

    internal void FocusSearch()
    {
        if (Window.GetWindow(this)?.IsActive != true) return;
        Query.Focus();
        Query.SelectAll();
    }

    private void Query_Changed(object sender, TextChangedEventArgs e) => RefreshResults();
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => RefreshResults();

    private void RefreshResults()
    {
        if (_loading || ResultCount == null || Filter.SelectedItem is not ComboBoxItem { Tag: ActionGroup group }) return;
        var matches = ActionCatalog.Search(Query.Text, group);
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Query.Text.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.ItemsSource = matches;
        Results.SelectedIndex = matches.Count == 0 ? -1 : 0;
        Results.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoResults.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Count != 0) Results.ScrollIntoView(matches[0]);
        ResultCount.Text = LocalizationService.Language == "vi" ? $"{matches.Count} thao tác" :
            matches.Count == 1 ? "1 action" : $"{matches.Count} actions";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        FocusSearch();
    }

    private void ResetSearch_Click(object sender, RoutedEventArgs e)
    {
        Reset();
        FocusSearch();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(null);

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ActionChoice choice } && Results.Items.Contains(choice))
            Finished?.Invoke(choice.Key);
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (Filter.IsDropDownOpen) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Finished?.Invoke(null);
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.K or Key.F)
        {
            e.Handled = true;
            FocusSearch();
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || !(Query.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!e.IsRepeat && Results.SelectedItem is ActionChoice selected) Finished?.Invoke(selected.Key);
            return;
        }
        if (Query.IsKeyboardFocusWithin && e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            MoveSelection(e.Key == Key.Down ? 1 : -1);
        }
    }

    internal void MoveSelection(int direction)
    {
        if (Results.Items.Count == 0) return;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + direction, 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }
}
