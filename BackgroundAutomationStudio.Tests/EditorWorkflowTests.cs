using System.IO;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class EditorWorkflowTests
{
    [Theory]
    [InlineData("Count", "0")]
    [InlineData("Count", "-1")]
    [InlineData("Count", "1000001")]
    [InlineData("Count", "two")]
    [InlineData("Count", "1.5")]
    [InlineData("Count", "")]
    [InlineData("Duration", "+1")]
    [InlineData("Duration", "10081")]
    [InlineData("Duration", "0")]
    [InlineData("UntilTime", "24:00")]
    [InlineData("UntilTime", ":00")]
    [InlineData("UntilTime", "15:")]
    [InlineData("UntilTime", "23:60")]
    [InlineData("UntilTime", "0910")]
    public Task BadScheduleNeverRunsOrSavesStaleSettings(string mode, string draft) => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.ScriptText = "WAIT 50";
        vm.RepeatMode = mode;
        Assert.True(await vm.SaveAsync(false));
        var before = await File.ReadAllTextAsync(dialogs.Path);
        vm.ScheduleValue = draft;
        Assert.Equal(draft, vm.ScheduleValue);
        Assert.NotEmpty(vm.ScheduleError);
        Assert.True(vm.IsModified);
        Assert.False(vm.CanPlay);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.False(vm.CheckCommand.CanExecute(null));
        vm.ToggleRunFromHotkey();
        Assert.Equal(vm.ScheduleError, vm.StatusText);
        Assert.Empty(runner.Runs);
        Assert.False(await vm.SaveAsync(false));
        Assert.Equal(before, await File.ReadAllTextAsync(dialogs.Path));
        vm.RepeatMode = RepeatModes.Infinite;
        Assert.Empty(vm.ScheduleValue);
        Assert.Empty(vm.ScheduleError);
        Assert.True(vm.CanPlay);
        vm.RepeatMode = mode;
        Assert.Empty(vm.ScheduleError);
        Assert.NotEqual(draft, vm.ScheduleValue);
    });

    [Theory]
    [InlineData("Count", "1", "1")]
    [InlineData("Count", " 1000000 ", "1000000")]
    [InlineData("Duration", "10080", "10080")]
    [InlineData("UntilTime", "0:01", "00:01")]
    [InlineData("UntilTime", "23:59", "23:59")]
    public Task ScheduleRoundTripsThroughRealProjectFiles(string mode, string text, string canonical) => EditorTest.Run(async (vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.ScriptText = "KEY ENTER";
        vm.RepeatMode = mode;
        vm.ScheduleValue = text;
        Assert.Empty(vm.ScheduleError);
        Assert.True(await vm.SaveAsync(false));
        await vm.OpenAsync();
        Assert.Equal(mode, vm.RepeatMode);
        Assert.Equal(canonical, vm.ScheduleValue);
        Assert.True(vm.RunCommand.CanExecute(null));
        vm.RunCommand.Execute(null);
        Assert.Equal(mode, Assert.Single(runner.Schedules).Mode);
        Assert.False(vm.IsModified);
    });

    [Fact]
    public Task CheckInspectsOnlyWithoutTargetAndDoesNotRunAnExample() => EditorTest.Run((vm, dialogs, runner) =>
    {
        Assert.True(vm.SampleCommand.CanExecute(null));
        vm.SampleCommand.Execute(null);
        Assert.False(vm.SampleCommand.CanExecute(null));
        Assert.True(vm.CheckCommand.CanExecute(null));
        Assert.False(vm.CanPlay);
        vm.CheckCommand.Execute(null);
        Assert.False(vm.LastRunFailed);
        Assert.True(vm.IsIdle);
        Assert.NotEmpty(vm.RunSummary);
        Assert.Equal(2, vm.RunLog.Count);
        Assert.Empty(runner.Runs);
        Assert.Empty(dialogs.Errors);
        vm.ClearLogCommand.Execute(null);
        Assert.Empty(vm.RunLog);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ADisabledStepIsSkippedAndATrialNeverRepeatsTheSchedule() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.ScriptText = "WAIT 30\nKEY W\n# DISABLED KEY G\nHOLD D 350";
        vm.RepeatMode = RepeatModes.Infinite;
        vm.SelectedAction = vm.Actions[2];
        Assert.False(vm.RunStepCommand.CanExecute(null));
        vm.SelectedAction = vm.Actions[1];
        vm.RunStepCommand.Execute(null);
        Assert.Equal("W", Assert.IsType<KeyPressAction>(Assert.Single(runner.LastActions)).KeyName);
        vm.RunFromCommand.Execute(null);
        Assert.Equal(2, runner.LastActions.Count);
        Assert.Equal("D", Assert.IsType<KeyHoldAction>(runner.LastActions[1]).KeyName);
        Assert.All(runner.Schedules, x => Assert.Equal(PlaybackRunOptions.Count(1), x));
        Assert.True(vm.CanPlay);
        Assert.All(vm.Actions, x => Assert.False(x.IsCurrent));
        return Task.CompletedTask;
    });

    [Fact]
    public Task AFailureInsideACallSelectsTheRightRowWithoutLoggingTypedContent() => EditorTest.Run((vm, dialogs, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "Go";
        vm.FunctionScriptDraft = "TYPE \"sensitive fixture text\"\nKEY ENTER";
        vm.SaveFunctionCommand.Execute(null);
        Assert.Empty(vm.FunctionErrors);
        vm.ScriptText = "WAIT 10\nCALL \"Go\"\nKEY S";
        Assert.Empty(vm.ScriptErrors);
        runner.FailStep = 3;
        vm.RunCommand.Execute(null);
        Assert.True(vm.LastRunFailed);
        Assert.Same(vm.Actions[1], vm.SelectedAction);
        Assert.All(vm.Actions, x => Assert.False(x.IsCurrent));
        Assert.Contains("3", vm.RunSummary);
        Assert.Contains("Fixture action failed", vm.RunSummary);
        Assert.DoesNotContain("sensitive fixture text", JsonSerializer.Serialize(vm.RunLog));
        Assert.True(vm.RunLog[0].IsError);
        Assert.Empty(dialogs.Errors);
        Assert.True(vm.IsIdle);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheStopShortcutIsRequiredAndReRegistrationRecovers() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.ScriptText = "WAIT 10";
        vm.SetShortcutAvailability(false, true, true);
        Assert.False(vm.CanRecord);
        Assert.False(vm.CanPlay);
        Assert.True(vm.CheckCommand.CanExecute(null));
        vm.ToggleRunFromHotkey();
        Assert.Empty(runner.Runs);
        vm.SetShortcutAvailability(true, false, false);
        Assert.True(vm.CanPlay);
        Assert.True(vm.CanRecord);
        vm.ToggleRunFromHotkey();
        Assert.Single(runner.Runs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task InvalidDraftCanBeDiscardedWithoutErasingWorkflow() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "test.exe" });
        vm.ScriptText = "WAIT 120";
        var valid = vm.ScriptText;
        vm.ScriptText = "HOLD W+ 100";
        Assert.False(vm.CanPlay);
        Assert.True(vm.RestoreScriptCommand.CanExecute(null));
        vm.RestoreScriptCommand.Execute(null);
        Assert.Empty(vm.ScriptErrors);
        Assert.Equal(valid, vm.ScriptText.Trim());
        Assert.True(vm.CanPlay);
        Assert.Empty(runner.Runs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task CheckAndInvalidCoordinatesMustNotTriggerSteam() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { SteamAppId = 1, SteamTitle = "Game", LaunchOnRun = true, ScaleToClient = true,
            ReferenceClientWidth = 100, ReferenceClientHeight = 100 });
        vm.ScriptText = "CLICK 99 99";
        vm.CheckCommand.Execute(null);
        Assert.False(vm.LastRunFailed);
        vm.ScriptText = "KEY A\nCLICK 100 10";
        vm.RunCommand.Execute(null);
        Assert.True(vm.LastRunFailed);
        Assert.Contains("2", vm.RunSummary);
        Assert.False(vm.CanRecord);
        Assert.Empty(runner.Runs);
        return Task.CompletedTask;
    }, new NoSteam());

    [Fact]
    public Task CloseCancelsALaunchWaitAndReleasesTheCommands()
    {
        var steam = new NoSteam { Wait = true };
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.SetTarget(new WindowTarget { SteamAppId = 1, SteamTitle = "Game", LaunchOnRun = true });
            vm.ScriptText = "KEY SPACE";
            vm.RunCommand.Execute(null);
            Assert.True(vm.IsRunning);
            Assert.False(vm.CanEditWorkflow);
            Assert.True(vm.StopRunCommand.CanExecute(null));
            Assert.False(vm.PauseCommand.CanExecute(null));
            await vm.StopBeforeCloseAsync();
            Assert.True(steam.Cancelled);
            Assert.True(vm.CanEditWorkflow);
            Assert.Empty(runner.Runs);
            Assert.Empty(dialogs.Errors);
            Assert.False(vm.LastRunFailed);
        }, steam);
    }

    [Fact]
    public void MappedGridUsesExactlyTheCoordinatesSeenByTheRecorder()
    {
        var saved = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = 1280, ReferenceClientHeight = 720 };
        var live = new POINT(729, 311);
        var grid = CoordinateOverlayService.OverlayCoordinates(saved, 1600, 900, live, true);
        Assert.Equal((1280, 720), (grid.Width, grid.Height));
        Assert.Equal(ClientGeometry.ToReference(live, saved, 1600, 900), grid.Point);
        var outside = CoordinateOverlayService.OverlayCoordinates(saved, 1600, 900, new POINT(-100, 4), false);
        Assert.Equal(default, outside.Point);
        saved.ScaleToClient = false;
        grid = CoordinateOverlayService.OverlayCoordinates(saved, 1600, 900, live, true);
        Assert.Equal((1600, 900), (grid.Width, grid.Height));
        Assert.Equal(live, grid.Point);
    }

    private sealed class NoSteam : ISteamGameService
    {
        public bool Wait { get; init; }
        public bool Cancelled { get; private set; }
        public async Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default)
        {
            if (!Wait) throw new InvalidOperationException("Unexpected Steam library call");
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            finally { Cancelled = cancellationToken.IsCancellationRequested; }
            return [];
        }
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public bool OwnsWindow(SteamGame game, IntPtr hwnd) => throw new NotSupportedException();
    }
}
