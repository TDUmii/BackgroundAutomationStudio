using System.Windows;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.ViewModels;
using OpenCvSharp;

namespace BackgroundAutomationStudio;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private SettingsService? _settings;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A practice child is a passive WPF target. Never create Studio settings,
        // global shortcuts, an input dispatcher, or an editor in this process.
        if (e.Args.FirstOrDefault() is PracticeActivation.Flag or PracticeActivation.QuietFlag)
        {
            try
            {
                var room = PracticeActivation.Parse(e.Args)?.Open();
                if (room == null) { Shutdown(2); return; }
                MainWindow = room;
                room.Show();
            }
            catch (Exception) when (e.Args[0] == PracticeActivation.QuietFlag)
            {
                // Never show a modal error or start the editor for an unattended QA child.
                Shutdown(2);
            }
            return;
        }
        StudioStartupOptions options;
        try { options = StudioStartupOptions.Parse(e.Args); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or System.IO.IOException)
        {
            MessageBox.Show(error.Message, "Background Automation Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(2);
            return;
        }
        try { _ = Cv2.GetVersionString(); }
        catch (Exception ex)
        {
            MessageBox.Show($"The visual matching engine could not start.\n\n{ex.Message}", "Startup failed", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _settings = options.Preview ? SettingsService.Preview(options.Language) : new SettingsService();
        _settings.Load();
        LocalizationService.Apply(_settings.Current.Language);
        var windowManager = new WindowManager();
        var picker = new WindowPickerService(windowManager);
        string ActiveMode() => _mainViewModel?.ActiveMode ?? _settings.Current.PlaybackMode;
        var recorder = new RecorderService(windowManager, ActiveMode,
            () => _settings.Current.RecordPointerPath, () => _settings.Current);
        var runner = new BackgroundAutomationRunner(windowManager, ActiveMode,
            () => _settings.Current.GamePressDurationMilliseconds);
        var dialogs = new DialogService(picker, windowManager);
        _mainViewModel = new MainViewModel(windowManager, picker, recorder, runner, new ScriptParser(),
            new ProjectService(), dialogs, new CoordinateOverlayService(windowManager), settings: _settings);
        MainWindow = new MainWindow(_mainViewModel, _settings);
        MainWindow.Show();
        if (options.ProjectPath != null) await _mainViewModel.OpenAsync(options.ProjectPath);
    }
    protected override void OnExit(ExitEventArgs e) { _mainViewModel?.Dispose(); base.OnExit(e); }
}
