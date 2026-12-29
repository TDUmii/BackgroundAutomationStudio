using System.Windows;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Views;

public partial class RecordChoiceWindow : Window
{
    public RecordChoice Result { get; private set; } = RecordChoice.Cancel;

    public RecordChoiceWindow()
    {
        InitializeComponent();
        WindowAppearance.EnableDarkTitleBar(this);
    }

    private void AppendClick(object sender, RoutedEventArgs e) => Choose(RecordChoice.Append);
    private void ReplaceClick(object sender, RoutedEventArgs e) => Choose(RecordChoice.Replace);

    private void Choose(RecordChoice choice)
    {
        Result = choice;
        DialogResult = true;
    }
}
