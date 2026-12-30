using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

[Collection("Shared Studio language")]
public sealed class EditorPauseStateTests
{
    private sealed class NoWindows : IWindowManager
    {
        public WindowTarget GetTarget(IntPtr hwnd) => throw new NotSupportedException();
        public IntPtr Resolve(WindowTarget target) => IntPtr.Zero;
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => true;
        public void Activate(IntPtr hwnd) => throw new NotSupportedException();
        public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint) => false;
    }

    // Model independent focus and manual gates without any window handles or native input.
    private sealed class TwoGates : IAutomationRunner
    {
        private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _manual, _missing;
        public bool IsRunning { get; private set; }
        public bool IsPaused => _manual || _missing;
        public event EventHandler<AutomationAction?>? CurrentActionChanged;
        public event EventHandler<string>? StatusChanged;

        public async Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions,
            PlaybackRunOptions options, CancellationToken cancellationToken = default)
        {
            IsRunning = true;
            CurrentActionChanged?.Invoke(this, Assert.Single(actions));
            try { await _end.Task.WaitAsync(cancellationToken); }
            finally { IsRunning = false; CurrentActionChanged?.Invoke(this, null); }
        }

        internal void TargetAvailable(bool available)
        {
            _missing = !available;
            StatusChanged?.Invoke(this, available ? "target ready" : "return to target");
        }

        public void Pause() { _manual = true; StatusChanged?.Invoke(this, "paused"); }
        public void Resume() { _manual = false; StatusChanged?.Invoke(this, "resuming"); }
        public void Stop() => _end.TrySetResult();
    }

    [Theory]
    [InlineData("en", PlaybackModes.GameForeground, "Return to its window", "Resumed")]
    [InlineData("vi", PlaybackModes.GameForeground, "quay lại cửa sổ game", "Đã tiếp tục")]
    [InlineData("en", PlaybackModes.GameBackground, "Restore its window", "Resumed")]
    [InlineData("vi", PlaybackModes.GameBackground, "khôi phục cửa sổ", "Đã tiếp tục")]
    public Task ManualResumeCannotClearAnAutomaticPause(string language, string mode, string goal, string resumed) =>
        EditorTest.Run(async (_, dialogs, _) =>
        {
            var previous = LocalizationService.Language;
            var windows = new NoWindows();
            var runner = new TwoGates();
            using var vm = new MainViewModel(windows, new(windows), new(windows), runner,
                new ScriptParser(), new ProjectService(), dialogs, new(windows));
            try
            {
                LocalizationService.Apply(language);
                vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
                vm.ActiveMode = mode;
                vm.ScriptText = "WAIT 60000";
                vm.RunCommand.Execute(null);
                Assert.True(vm.IsRunning);
                runner.TargetAvailable(false);
                Assert.Equal("return to target", vm.RunSummary);
                vm.TogglePauseFromHotkey();
                Assert.True(vm.IsPaused);
                vm.PauseCommand.Execute(null);
                Assert.False(vm.IsPaused); // manual gate open
                Assert.True(runner.IsPaused); // automatic gate still closed
                Assert.Contains(goal, vm.StatusText);
                Assert.Equal(vm.StatusText, vm.RunSummary);
                Assert.Equal(vm.StatusText, vm.RunLog[0].Message);
                runner.TargetAvailable(true);
                Assert.Equal("target ready", vm.StatusText);
                Assert.Equal(vm.StatusText, vm.RunSummary);
                vm.TogglePauseFromHotkey();
                vm.TogglePauseFromHotkey();
                Assert.False(runner.IsPaused);
                Assert.Equal(resumed, vm.StatusText);
                Assert.Equal(resumed, vm.RunSummary);
                runner.TargetAvailable(false);
                runner.TargetAvailable(true);
                Assert.Equal("target ready", vm.RunSummary);
            }
            finally
            {
                await vm.StopBeforeCloseAsync();
                LocalizationService.Apply(previous);
            }
        });
}
