using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class ReleaseInputProgressTests
{
    private sealed class StalledContext : SynchronizationContext
    {
        internal readonly TaskCompletionSource Posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback d, object? state)
        {
            Posted.TrySetResult();
            _ = Resume.Task.ContinueWith(_ => d(state), TaskScheduler.Default);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedKeysReleaseBeforeAnUnresponsiveEditorCanRepaint(bool pointerFirst)
    {
        var editor = new StalledContext();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var steps = new PlaybackSteps
        {
            pointerFirst ? new ClickAction { HeldKeys = "W" } : new KeyHoldAction { KeyName = "W", Milliseconds = 45 },
            new KeyHoldAction { KeyName = "W+D", ContinueKeys = true, Milliseconds = 10 }
        };
        var parts = GameHoldSequence.Read(steps, 0, default)!;
        Assert.Equal(2, parts.Count);
        Task play;
        var saved = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(editor);
            play = GameHoldSequence.PlayAsync(parts, new InputPause(), () => true, _ => Task.CompletedTask,
                _ => events.Enqueue("next"), (_, key) => (() => events.Enqueue("+" + (char)key), () =>
                {
                    events.Enqueue("-" + (char)key);
                    if (key == 'W') released.TrySetResult();
                }), stop.Token, bindPointer: (action, _) => new GamePointerGesture(action,
                    (_, _, _) => events.Enqueue("move"), (_, _) => { }, (_, _) => events.Enqueue("down"),
                    _ => events.Enqueue("up"), _ => { }, 45, 500));
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }

        bool priorToPaint;
        try
        {
            var first = await Task.WhenAny(released.Task, editor.Posted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            priorToPaint = ReferenceEquals(first, released.Task);
        }
        finally { editor.Resume.TrySetResult(); }
        await play.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(pointerFirst ? new[] { "+W", "move", "down", "up", "next", "+D", "-D", "-W" }
            : new[] { "+W", "next", "+D", "-D", "-W" }, events);
        Assert.True(priorToPaint, "A linked movement key was still held when playback asked the UI to continue.");
    }

    private sealed class Windows : IWindowManager
    {
        public WindowTarget GetTarget(IntPtr hwnd) => throw new NotSupportedException();
        public IntPtr Resolve(WindowTarget target) => IntPtr.Zero;
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => true;
        public void Activate(IntPtr hwnd) => throw new NotSupportedException();
        public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint) => false;
    }

    private sealed class Worker : IAutomationRunner, IRunSignalSource, IDisposable
    {
        public bool IsRunning => false;
        public bool IsPaused => false;
        public event EventHandler<AutomationAction?>? CurrentActionChanged;
        public event EventHandler<string>? StatusChanged;
        public event Action<RunSignal>? PlaybackSignal;
        internal readonly ManualResetEventSlim Done = new();
        internal Action? Late;
        internal bool Fail;
        internal int Iterations = 1;

        public Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions, PlaybackRunOptions options,
            CancellationToken cancellationToken = default)
        {
            Done.Reset();
            return Task.Factory.StartNew(() =>
            {
                try
                {
                    Late?.Invoke();
                    var action = CurrentActionChanged;
                    var status = StatusChanged;
                    Late = () => { action?.Invoke(this, actions[0]); status?.Invoke(this, "outdated"); };
                    for (var iteration = 0; iteration < Iterations; iteration++)
                        for (var step = 0; step < actions.Count; step++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            action?.Invoke(this, actions[step]);
                            status?.Invoke(this, "progress");
                            if (Fail && step == 2) throw new InvalidOperationException("input fixture failed");
                            PlaybackSignal?.Invoke(RunSignal.InputSubmitted);
                        }
                    status?.Invoke(this, "complete");
                }
                finally { CurrentActionChanged?.Invoke(this, null); Done.Set(); }
            }, cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() => Done.Dispose();
    }

    [Fact]
    public Task RenderingCanStallWithoutBlockingEventsOrLosingReportOrder() => EditorTest.Run(async (_, dialogs, _) =>
    {
        var thread = Environment.CurrentManagedThreadId;
        var windows = new Windows();
        var worker = new Worker { Iterations = 150 };
        using var vm = new MainViewModel(windows, new(windows), new(windows), worker,
            new ScriptParser(), new ProjectService(), dialogs, new(windows));
        vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
        vm.ActiveMode = PlaybackModes.GameForeground;
        vm.ScriptText = "# DISABLED KEY F1\nHOLD W 40\n# CONTINUE_KEYS\nHOLD W+D 40\n# CONTINUE_KEYS\nHOLD W 40";
        Assert.Empty(vm.ScriptErrors);
        int paints = 0;
        var stale = false;
        vm.PropertyChanged += (_, args) =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            if (args.PropertyName == nameof(vm.StatusText)) stale |= vm.StatusText == "outdated";
            if (args.PropertyName == nameof(vm.ActiveStepLabel)) paints++;
        };
        var dispatcher = Dispatcher.CurrentDispatcher;
        int queued = 0;
        void CountPosted(object? sender, DispatcherHookEventArgs args)
        {
            if (args.Operation.Priority == DispatcherPriority.Background) Interlocked.Increment(ref queued);
        }

        bool finishedWithoutPaint;
        dispatcher.Hooks.OperationPosted += CountPosted;
        try
        {
            vm.RunCommand.Execute(null);
            using (dispatcher.DisableProcessing())
                finishedWithoutPaint = worker.Done.Wait(TimeSpan.FromSeconds(5));
        }
        finally { dispatcher.Hooks.OperationPosted -= CountPosted; }
        // The async command releases its own guard one dispatcher turn after
        // PlayAsync can publish IsRunning=false. Wait for the real rerun affordance.
        while (!vm.RunCommand.CanExecute(null)) await Task.Delay(5);
        Assert.Equal(1, queued);
        Assert.True(finishedWithoutPaint, "Runner callbacks blocked while the editor was not pumping its dispatcher.");
        Assert.True(paints <= 3, $"The editor repainted {paints} times after a burst of 450 action updates.");
        Assert.Equal("complete", vm.StatusText);
        Assert.False(vm.LastRunFailed);
        using (var doc = JsonDocument.Parse(vm.LastReportJson!))
        {
            var snapshot = doc.RootElement;
            Assert.Equal(450, snapshot.GetProperty("stepsStarted").GetInt32());
            Assert.Equal(450, snapshot.GetProperty("inputStepsSubmitted").GetInt32());
            Assert.Equal(150, snapshot.GetProperty("omittedSteps").GetInt32());
            var last = snapshot.GetProperty("steps")[299].GetProperty("position");
            Assert.Equal(150, last.GetProperty("iteration").GetInt32());
            Assert.Equal(3, last.GetProperty("step").GetInt32());
            Assert.Equal(4, last.GetProperty("sourceRow").GetInt32());
        }

        worker.Fail = true;
        vm.RunCommand.Execute(null);
        using (Dispatcher.CurrentDispatcher.DisableProcessing())
            finishedWithoutPaint = worker.Done.Wait(TimeSpan.FromSeconds(5));
        while (!vm.RunCommand.CanExecute(null)) await Task.Delay(5);
        Assert.True(finishedWithoutPaint);
        Assert.True(vm.LastRunFailed);
        Assert.Same(vm.Actions[3], vm.SelectedAction);
        Assert.All(vm.Actions, action => Assert.False(action.IsCurrent));
        Assert.Contains("input fixture failed", vm.StatusText);
        Assert.False(stale);
        using var failed = JsonDocument.Parse(vm.LastReportJson!);
        Assert.Equal(3, failed.RootElement.GetProperty("stepsStarted").GetInt32());
        Assert.Equal(2, failed.RootElement.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.Equal(4, failed.RootElement.GetProperty("stoppedAt").GetProperty("sourceRow").GetInt32());

        var final = vm.StatusText;
        worker.Late?.Invoke();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(final, vm.StatusText);
        Assert.False(stale);
        Assert.Empty(dialogs.Errors);
    });
}
