using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using BackgroundAutomationStudio;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.ViewModels;

namespace Studio.UiReview;

internal static partial class Program
{
    // WPF queues startup as soon as Application is constructed. Use a plain
    // Application and only the styles embedded at build time, never App.OnStartup.
    private static ResourceDictionary ReadStyles()
    {
        using var source = typeof(Program).Assembly.GetManifestResourceStream("Review.App.xaml")!;
        var app = XElement.Load(source);
        var ns = app.Name.Namespace;
        var styles = app.Element(ns + "Application.Resources")!;
        var dictionary = new XElement(ns + "ResourceDictionary",
            app.Attributes().Where(a => a.IsNamespaceDeclaration), styles.Nodes());
        using var reader = dictionary.CreateReader();
        return (ResourceDictionary)XamlReader.Load(reader);
    }

    private static int ReviewWorkflow()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ReadStyles() };
        var frame = new DispatcherFrame();
        int code = 1;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                foreach (var language in new[] { "en", "vi" })
                    await ExerciseWorkflow(language);
                Console.WriteLine("OFFSCREEN_WORKFLOW_OK languages=en,vi windows_shown=0 inputs=0");
                code = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
        return code;
    }

    private static async Task ExerciseWorkflow(string language)
    {
        LocalizationService.Apply(language);
        var settings = SettingsService.Preview(language);
        var windows = new PreviewWindows();
        using var picker = new WindowPickerService(windows);
        using var vm = new MainViewModel(windows, picker, new(windows), new PreviewRun(),
            new(), new(), new NoDialogs(), new(windows), settings: settings);
        var shell = new MainWindow(vm, settings);
        shell.SourceInitialized += (_, _) => throw new InvalidOperationException("Preview created a native window.");
        var visual = (FrameworkElement)shell.Content;
        visual.DataContext = vm;
        var fixture = Path.GetTempFileName();
        try
        {
            const string source = """
                {"version":1,"name":"Preview","repeatMode":"Count","repeatCount":3,
                 "target":{"steamAppId":48321,"steamTitle":"Orbital Racers","launchOnRun":true,
                           "referenceClientWidth":800,"referenceClientHeight":450,"scaleToClient":true},
                 "actions":[{"$type":"wait","milliseconds":137},{"$type":"wait","milliseconds":283}]}
                """;
            await File.WriteAllTextAsync(fixture, source);
            await vm.OpenAsync(fixture);
            var original = vm.ScriptText;
            Require(vm.Actions.Count == 2 && !vm.IsModified && vm.Project.Target?.SteamAppId == 48321, "fixture");
            foreach (var (width, height) in new[] { (1280, 820), (956, 616), (800, 460) })
            {
                var size = new Size(width, height);
                visual.Width = width - visual.Margin.Left - visual.Margin.Right;
                visual.Height = height - visual.Margin.Top - visual.Margin.Bottom;
                visual.Measure(size);
                visual.Arrange(new Rect(size));
                visual.UpdateLayout();
                Guard();
                await Invoke(shell.LanguageButton);
                Require(vm.EditorLanguage != language, "switch language");
                await Invoke(shell.LanguageButton);
                Require(vm.EditorLanguage == language, "restore language");
                await Invoke(shell.AddActionButton);
                Require(!shell.Workspace.IsEnabled && !shell.LanguageButton.IsEnabled, "picker interlocks");
                Edit(shell.Picker.Query, "giu phim");
                Require(shell.Picker.Results.SelectedItem is ActionChoice { Key: "KeyHold" }, "unaccented lookup");
                Edit(shell.Picker.Query, "WAIT_COLOR");
                Require(shell.Picker.Results.SelectedItem is ActionChoice { Key: "WaitForColor" }, "command lookup");
                Edit(shell.Picker.Query, "no-such-action-97");
                Require(shell.Picker.Results.Items.Count == 0, "no suggestions");
                await Invoke(shell.Picker.ResetSearch);
                Require(shell.Picker.Results.Items.Count == 15, "restore suggestions");
                await Invoke(shell.Picker.Dismiss);
                Require(shell.Workspace.IsEnabled && shell.LanguageButton.IsEnabled, "restore editor");

                await Invoke(shell.BlocksButton);
                Require(Name(shell.BlocksButton) == (language == "vi" ? "Ẩn bảng khối" : "Hide blocks") &&
                    shell.WorkflowList.Margin.Left > 0, "show blocks");
                await Invoke(shell.BlocksButton);
                Require(Name(shell.BlocksButton) == (language == "vi" ? "Mở bảng khối" : "Show blocks") &&
                    shell.WorkflowList.Margin.Left == 0, "hide blocks");
                await Invoke(shell.CheckButton);
                Require(vm.HasReport && !vm.LastRunFailed, "preview Check");
                shell.LogTab.IsSelected = true;
                shell.VisualTab.IsSelected = true;
                await Invoke(shell.FindButton);
                Require(shell.FindBar.Visibility == Visibility.Visible && shell.FindBox.Text == "", "open Find");
                Edit(shell.FindBox, "#2");
                await Invoke(shell.FindNextButton);
                await SearchDone();
                Require(vm.SelectedAction == vm.Actions[1] && vm.FindStatus == "1/1 · #2", "find #2");
                Edit(shell.FindBox, "cho");
                await SearchDone();
                await Invoke(shell.FindNextButton);
                Require(vm.SelectedAction == vm.Actions[0], "wrap forward");
                await Invoke(shell.FindPreviousButton);
                Require(vm.SelectedAction == vm.Actions[1], "wrap backward");
                Edit(shell.FindBox, "no-such-step");
                await SearchDone();
                Require(!shell.FindNextButton.IsEnabled && !shell.FindPreviousButton.IsEnabled &&
                    vm.SelectedAction == vm.Actions[1], "empty results preserve selection");
                await Invoke(shell.CloseFindButton);
                Require(shell.FindBar.Visibility == Visibility.Collapsed && vm.FindText == "" &&
                    !vm.IsModified && vm.ScriptText == original && !shell.UndoButton.IsEnabled, "document unchanged");
                Guard();
                Console.WriteLine($"PASS {language} {width}x{height} language chooser blocks check find #2 wrap empty clean");
            }
            shell.ScriptTab.IsSelected = true;
            var changed = original.TrimEnd() + "\n# NOTE Đích cuối\nWAIT 421";
            Edit(shell.ScriptBox, changed);
            shell.VisualTab.IsSelected = true;
            await Invoke(shell.FindButton);
            Edit(shell.FindBox, "#1");
            Edit(shell.FindBox, "dich cuoi");
            await Invoke(shell.FindNextButton);
            await SearchDone();
            Require(vm.Actions.Count == 3 && vm.SelectedAction == vm.Actions[2] && vm.IsModified, "latest search");
            Edit(shell.FindBox, "#0");
            await SearchDone();
            Require(!shell.FindNextButton.IsEnabled && vm.SelectedAction == vm.Actions[2], "invalid row");
            await Invoke(shell.CloseFindButton);
            await Invoke(shell.UndoButton);
            Require(vm.Actions.Count == 2 && vm.ScriptText == original, "one undo restores original");
            await Invoke(shell.RedoButton);
            Require(vm.Actions.Count == 3 && vm.Actions[2].Note == "Đích cuối", "redo restores note");
            Require(await File.ReadAllTextAsync(fixture) == source, "source unchanged");
            Guard();
            Console.WriteLine($"PASS {language} superseded query unaccented note invalid row undo redo source unchanged");
        }
        finally { File.Delete(fixture); }

        void Guard()
        {
            Require(vm.IsPreview && !vm.IsRunning && !vm.IsRecording && !shell.RunButton.IsEnabled &&
                !shell.RecordButton.IsEnabled && !shell.SteamButton.IsEnabled && !shell.SelectWindowButton.IsEnabled &&
                !shell.IsVisible && !shell.IsActive && new WindowInteropHelper(shell).Handle == IntPtr.Zero, "isolation");
        }

        async Task Invoke(Button button)
        {
            Guard();
            Require(button.IsEnabled, button.Name + " enabled");
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            await Dispatcher.Yield(DispatcherPriority.Background);
            visual.UpdateLayout();
            Guard();
        }

        static string Name(Button button) => new ButtonAutomationPeer(button).GetName();

        void Edit(TextBox box, string text)
        {
            Guard();
            var value = (IValueProvider)new TextBoxAutomationPeer(box);
            Require(box.IsEnabled && !value.IsReadOnly, box.Name + " editable");
            value.SetValue(text);
            Require(value.Value.ReplaceLineEndings("\n").TrimEnd('\n') ==
                text.ReplaceLineEndings("\n").TrimEnd('\n'), box.Name + " readback");
        }

        async Task SearchDone()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (vm.IsFinding) await Task.Delay(10, limit.Token);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Require(vm.FindText == shell.FindBox.Text && vm.FindStatus == shell.FindStatusText.Text, "find binding");
        }

        static void Require(bool passed, string operation)
        {
            if (!passed) throw new InvalidOperationException("Offscreen workflow failed at " + operation + ".");
        }
    }

    private sealed class NoDialogs : IDialogService
    {
        public string? OpenProject() => throw new NotSupportedException();
        public string? SaveProject(string suggestedName) => throw new NotSupportedException();
        public WindowTarget? SelectSteamGame(ISteamGameService steam, WindowTarget? previous) => throw new NotSupportedException();
        public RecordChoice ChooseRecordMode() => throw new NotSupportedException();
        public AutomationAction? EditAction(AutomationAction action, WindowTarget? target,
            IEnumerable<AutomationFunction>? functions = null, bool isNew = false) => throw new NotSupportedException();
        public IReadOnlyList<AutomationFunction>? ManageFunctions(IEnumerable<AutomationFunction> functions,
            IEnumerable<AutomationAction> workflowActions) => throw new NotSupportedException();
        public void Info(string title, string message) => throw new InvalidOperationException(title + " " + message);
        public void Error(string title, string message) => throw new InvalidOperationException(title + " " + message);
    }
}
