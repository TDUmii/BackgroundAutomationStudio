using System.IO;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class EditorPersistenceTests
{
    [Fact]
    public Task InvalidScriptCannotSaveTheLastValidStepsOrLoseDraft() => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.ScriptText = "WAIT 120";
        Assert.True(await vm.SaveAsync(false));
        var lastSaved = await File.ReadAllTextAsync(dialogs.Path);
        vm.ScriptText = "HOLD W+";
        Assert.True(vm.IsModified);
        Assert.NotEmpty(vm.ScriptErrors);
        Assert.False(vm.AddActionCommand.CanExecute(null));
        Assert.False(await vm.SaveAsync(false));
        Assert.Equal(lastSaved, await File.ReadAllTextAsync(dialogs.Path));
        Assert.Equal("HOLD W+", vm.ScriptText);
        Assert.True(vm.IsModified);
        vm.ScriptText = "HOLD W+D 120";
        Assert.True(vm.CanEditWorkflow);
        Assert.True(await vm.SaveAsync(false));
        Assert.False(vm.IsModified);
        var project = await new ProjectService().LoadAsync(dialogs.Path);
        Assert.Equal("W+D", Assert.IsType<KeyHoldAction>(Assert.Single(project.Actions)).KeyName);
    });

    [Fact]
    public Task SavingAndRunningApplyFunctionDraftEvenWhenThePanelIsOpen() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        vm.Project.Target = new WindowTarget { ProcessName = "test.exe" };
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "Dash";
        vm.FunctionScriptDraft = "HOLD D 210";
        vm.ScriptText = "CALL \"Dash\"";
        Assert.True(await vm.SaveAsync(false));
        Assert.False(vm.IsModified);
        var loaded = await new ProjectService().LoadAsync(dialogs.Path);
        Assert.Equal("Dash", Assert.Single(loaded.Functions).Name);
        Assert.Equal(210, Assert.IsType<KeyHoldAction>(Assert.Single(loaded.Functions[0].Actions)).Milliseconds);
        vm.FunctionScriptDraft = "HOLD SHIFT+D 340";
        Assert.True(vm.IsModified);
        vm.RunCommand.Execute(null);
        var hold = Assert.IsType<KeyHoldAction>(Assert.Single(runner.LastActions));
        Assert.Equal(("SHIFT+D", 340), (hold.KeyName, hold.Milliseconds));
        vm.FunctionScriptDraft = "KEY ???";
        Assert.False(await vm.SaveAsync(false));
        vm.RunCommand.Execute(null);
        Assert.Single(runner.Runs);
        Assert.True(vm.IsFunctionPanelOpen);
        Assert.NotEmpty(vm.FunctionErrors);
        Assert.Empty(dialogs.Errors);
    });

    [Fact]
    public Task RenameUndoRedoRestoresNestedCallsAndFunctionsInOneStep() => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "Child";
        vm.FunctionScriptDraft = "KEY A";
        vm.SaveFunctionCommand.Execute(null);
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "Parent";
        vm.FunctionScriptDraft = "CALL \"Child\"";
        vm.SaveFunctionCommand.Execute(null);
        vm.ScriptText = "CALL \"Child\"\nCALL \"Parent\"";
        vm.SelectedFunction = vm.Functions[0];
        vm.FunctionNameDraft = "Move";
        vm.FunctionScriptDraft = "KEY B";
        vm.SaveFunctionCommand.Execute(null);
        void AssertGraph(string expectedName, string expectedKey)
        {
            Assert.Equal(expectedName, vm.Functions[0].Name);
            Assert.Equal(expectedName, Assert.IsType<CallFunctionAction>(vm.Actions[0]).FunctionName);
            Assert.Equal(expectedName, Assert.IsType<CallFunctionAction>(vm.Functions[1].Actions[0]).FunctionName);
            var resolved = WorkflowFunctionExpander.Expand(vm.Actions, vm.Functions);
            Assert.Equal(2, resolved.Count);
            Assert.All(resolved, a => Assert.Equal(expectedKey, Assert.IsType<KeyPressAction>(a).KeyName));
        }
        AssertGraph("Move", "B");
        vm.UndoCommand.Execute(null);
        AssertGraph("Child", "A");
        vm.RedoCommand.Execute(null);
        AssertGraph("Move", "B");
        Assert.True(await vm.SaveAsync(false));
        await vm.OpenAsync();
        AssertGraph("Move", "B");
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.Empty(dialogs.Errors);
    });

    [Fact]
    public Task OpeningCorruptDataLeavesTheCurrentEditorIntact() => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.ScriptText = "KEY W\nWAIT 200";
        Assert.True(await vm.SaveAsync(false));
        var before = vm.Project;
        await File.WriteAllTextAsync(dialogs.Path, """{"version":1,"actions":[null]}""");
        await vm.OpenAsync();
        Assert.Single(dialogs.Errors);
        Assert.Same(before, vm.Project);
        Assert.Equal(2, vm.Actions.Count);
        Assert.True(vm.IsIdle);
        vm.SelectedAction = vm.Actions[0];
        var id = vm.SelectedAction.Id;
        vm.EditCommand.Execute(null);
        Assert.Equal(id, vm.Actions[0].Id);
    });

    [Fact]
    public Task SaveFailuresRetainTheOriginalNameAndChanges() => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.ScriptText = "WAIT 1";
        var name = vm.Project.Name;
        dialogs.Path = Path.GetDirectoryName(dialogs.Path)!;
        Assert.False(await vm.SaveAsync(true));
        Assert.Equal(name, vm.Project.Name);
        Assert.True(vm.IsModified);
        Assert.True(vm.IsIdle);
        Assert.Single(dialogs.Errors);
    });
}

/// <summary>Runs real view-model commands on an isolated dispatcher without registering hooks or touching the desktop.</summary>
internal static class EditorTest
{
    internal static Task Run(Func<MainViewModel, Dialogs, Runner, Task> check, ISteamGameService? steam = null,
        SettingsService? settings = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                var root = Directory.CreateTempSubdirectory("studio-editor-");
                try
                {
                    var windows = new Windows(settings?.IsPreview == true);
                    var dialogs = new Dialogs { Path = Path.Combine(root.FullName, "sample.json") };
                    var runner = new Runner();
                    using (var vm = new MainViewModel(windows, new(windows), new(windows), runner,
                        new ScriptParser(), new ProjectService(), dialogs, new(windows), steam, settings))
                        await check(vm, dialogs, runner);
                    done.TrySetResult();
                }
                catch (Exception ex) { done.TrySetException(ex); }
                finally
                {
                    try { root.Delete(true); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    internal sealed class Dialogs : IDialogService
    {
        public required string Path { get; set; }
        public List<string> Errors { get; } = [];
        public WindowTarget? LastEditedTarget { get; private set; }
        public string? OpenProject() => Path;
        public string? SaveProject(string suggestedName) => Path;
        public WindowTarget? SelectSteamGame(ISteamGameService steam, WindowTarget? previous) => null;
        public RecordChoice ChooseRecordMode() => RecordChoice.Append;
        public AutomationAction? EditAction(AutomationAction action, WindowTarget? target,
            IEnumerable<AutomationFunction>? functions = null, bool isNew = false)
        {
            LastEditedTarget = target;
            return action.Clone();
        }
        public IReadOnlyList<AutomationFunction>? ManageFunctions(IEnumerable<AutomationFunction> functions,
            IEnumerable<AutomationAction> workflowActions) => throw new NotSupportedException();
        public void Info(string title, string message) { }
        public void Error(string title, string message) => Errors.Add(message);
    }

    internal sealed class Runner : IAutomationRunner
    {
        public List<IReadOnlyList<AutomationAction>> Runs { get; } = [];
        public IReadOnlyList<AutomationAction> LastActions => Runs.LastOrDefault() ?? [];
        public List<PlaybackRunOptions> Schedules { get; } = [];
        public int? FailStep { get; set; }
        public bool IsRunning => false;
        public bool IsPaused => false;
        public event EventHandler<AutomationAction?>? CurrentActionChanged;
        public event EventHandler<string>? StatusChanged;
        public Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions, PlaybackRunOptions options, CancellationToken cancellationToken = default)
        {
            Runs.Add(actions);
            Schedules.Add(options);
            for (var index = 0; index < actions.Count; index++)
            {
                CurrentActionChanged?.Invoke(this, actions[index]);
                if (FailStep == index + 1)
                {
                    CurrentActionChanged?.Invoke(this, null);
                    throw new InvalidOperationException("Fixture action failed");
                }
            }
            StatusChanged?.Invoke(this, "test");
            CurrentActionChanged?.Invoke(this, null);
            return Task.CompletedTask;
        }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
    }

    private sealed class Windows(bool rejectResolution) : IWindowManager
    {
        public WindowTarget GetTarget(IntPtr hwnd) => throw new NotSupportedException();
        public IntPtr Resolve(WindowTarget target) => rejectResolution
            ? throw new InvalidOperationException("Preview resolved a live window.") : IntPtr.Zero;
        public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new NotSupportedException();
        public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => true;
        public void Activate(IntPtr hwnd) => throw new NotSupportedException();
        public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint) => false;
    }
}
