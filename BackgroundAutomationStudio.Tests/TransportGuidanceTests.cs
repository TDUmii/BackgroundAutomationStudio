using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class TransportGuidanceTests
{
    [Fact]
    public Task TargetAndDisabledStepsRecoverWithoutRunningOrRestoringOldDrafts() =>
        EditorTest.Run((vm, dialogs, runner) =>
        {
            Assert.False(vm.Guidance.Visible);
            Assert.NotEmpty(vm.RunHelp);
            Assert.NotEmpty(vm.RecordHelp);
            vm.SampleCommand.Execute(null);
            Assert.Equal(SetupAction.Target, vm.Guidance.Action);
            Assert.False(vm.CanPlay);
            Assert.True(vm.CheckCommand.CanExecute(null));
            vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
            Assert.True(vm.CanPlay);
            vm.ScriptText = "# DISABLED KEY SPACE";
            Assert.False(vm.HasEnabledSteps);
            Assert.Equal(SetupAction.Steps, vm.Guidance.Action);
            Assert.False(vm.RunCommand.CanExecute(null));
            Assert.True(vm.StartRecordCommand.CanExecute(null));
            vm.ToggleRunFromHotkey();
            Assert.Equal(vm.Guidance.Message, vm.StatusText);
            vm.SelectedAction = Assert.Single(vm.Actions);
            vm.ToggleEnabledCommand.Execute(null);
            Assert.True(vm.CanPlay);
            Assert.False(vm.Guidance.Visible);
            vm.UndoCommand.Execute(null);
            Assert.Equal(SetupAction.Steps, vm.Guidance.Action);
            vm.RedoCommand.Execute(null);
            Assert.True(vm.RunCommand.CanExecute(null));
            vm.Actions[0].Enabled = false;
            Assert.False(vm.CanPlay);
            vm.AddActionCommand.Execute("Wait");
            Assert.True(vm.CanPlay);
            vm.DeleteCommand.Execute(null);
            Assert.False(vm.CanPlay);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            return Task.CompletedTask;
        });

    [Fact]
    public Task EachFixReevaluatesTheNextBlockerAndKeepsThePinnedProfile() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            await vm.OpenGameExampleAsync();
            Assert.Equal(SetupAction.Mode, vm.Guidance.Action);
            Assert.True(vm.Guidance.CanFix);
            Assert.Contains("2", vm.Guidance.Label);
            var original = vm.ScriptText;
            vm.SetShortcutAvailability(false, false, false);
            Assert.Equal(SetupAction.Settings, vm.Guidance.Action);
            vm.ScriptText = "HOLD W+ 120";
            Assert.Equal(SetupAction.Script, vm.Guidance.Action);
            vm.ScheduleValue = "0";
            Assert.Equal(SetupAction.Schedule, vm.Guidance.Action);
            Assert.Equal(vm.ScheduleError, vm.Guidance.Message);
            Assert.Equal(vm.ScheduleError, vm.RecordHelp);
            Assert.Equal(vm.ScheduleError, vm.CheckHelp);
            vm.ScheduleValue = "1";
            Assert.Equal(SetupAction.Script, vm.Guidance.Action);
            vm.RestoreScriptCommand.Execute(null);
            Assert.Equal(original, vm.ScriptText);
            Assert.Equal(SetupAction.Settings, vm.Guidance.Action);
            vm.SetShortcutAvailability(true, true, false);
            Assert.Equal(SetupAction.Mode, vm.Guidance.Action);
            vm.UseGameModeCommand.Execute(null);
            Assert.False(vm.Guidance.Visible);
            Assert.True(vm.GameLocked && vm.CanPlay && !vm.CanRecord);
            Assert.Contains(LocalizationService.Get("SteamOpen"), vm.RecordHelp);
            Assert.Contains(vm.ModeHint, vm.RunHelp);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
        });

    [Fact]
    public Task PreviewDisclosesEditingLimitsButKeepsScheduleAndScriptRecovery() =>
        EditorTest.Run(async (vm, _, runner) =>
        {
            await vm.OpenGameExampleAsync();
            Assert.True(vm.Guidance.Visible);
            Assert.False(vm.Guidance.CanFix);
            Assert.Equal(LocalizationService.Get("PreviewModeHelp"), vm.RunHelp);
            Assert.Equal(vm.RunHelp, vm.RecordHelp);
            vm.ScheduleValue = "";
            Assert.Equal(SetupAction.Schedule, vm.Guidance.Action);
            vm.ScheduleValue = "1";
            vm.ScriptText = "HOLD W+ 100";
            Assert.Equal(SetupAction.Script, vm.Guidance.Action);
            Assert.False(vm.CanRecord || vm.CanPlay);
            Assert.Empty(runner.Runs);
        }, settings: SettingsService.Preview());

    [Fact]
    public Task TemporaryMissingRecordShortcutDoesNotDisableTheButtonOrHideStopKey() =>
        EditorTest.Run((vm, _, _) =>
        {
            vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
            vm.ScriptText = "WAIT 300";
            vm.SetShortcutAvailability(true, false, false);
            Assert.True(vm.CanPlay && vm.CanRecord);
            Assert.Contains("CTRL+SHIFT+F9", vm.RunHelp);
            Assert.Contains(LocalizationService.Get("HotkeyUnavailable"), vm.RecordHelp);
            Assert.Contains(LocalizationService.Get("HotkeyUnavailable"), vm.RunHelp);
            vm.SetShortcutAvailability(true, true, true);
            Assert.DoesNotContain(LocalizationService.Get("HotkeyUnavailable"), vm.RunHelp);
            Assert.DoesNotContain(LocalizationService.Get("HotkeyUnavailable"), vm.RecordHelp);
            return Task.CompletedTask;
        });
}
