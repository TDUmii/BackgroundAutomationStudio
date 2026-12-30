using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Tests;

public sealed class WorkflowStartTests
{
    [Fact]
    public Task EmptyPromptAdaptsToConnectionAndNeverPlaysOrRecordsOnItsOwn() =>
        EditorTest.Run((vm, dialogs, runner) =>
        {
            Assert.True(vm.StartPrompt.Examples);
            Assert.False(vm.StartPrompt.HasCommand);
            vm.ActiveMode = PlaybackModes.GameForeground;
            var target = new WindowTarget { SteamAppId = 4321, SteamTitle = "Fixture" };
            vm.SetTarget(target);
            vm.GameLocked = true;
            vm.RefreshLanguage();
            var linkedStatus = vm.StatusText;
            Assert.NotEqual(LocalizationService.Get("Ready"), linkedStatus);
            Assert.Equal(LocalizationService.Get("SteamOpen"), vm.SteamConnectLabel);
            var link = vm.StartPrompt;
            Assert.Same(vm.ConnectSteamCommand, link.Command);
            Assert.False(link.OfferColorWait || link.Examples);
            target.VerifySteamWindow = _ => true;
            vm.SetTarget(target);
            Assert.Same(vm.StartRecordCommand, vm.StartPrompt.Command);
            Assert.True(vm.StartPrompt.OfferColorWait);
            vm.RefreshLanguage();
            Assert.NotEqual(linkedStatus, vm.StatusText);
            Assert.NotEqual(LocalizationService.Get("SteamOpen"), vm.SteamConnectLabel);
            vm.ActiveMode = PlaybackModes.Automatic;
            Assert.Same(vm.UseGameModeCommand, vm.StartPrompt.Command);
            vm.StartPrompt.Command!.Execute(null);
            Assert.Same(vm.StartRecordCommand, vm.StartPrompt.Command);
            Assert.False(vm.IsRecording);
            vm.SetShortcutAvailability(false, true, true);
            Assert.False(vm.StartPrompt.HasCommand);
            vm.SetShortcutAvailability(true, true, true);
            vm.AddActionCommand.Execute("WaitForColor");
            Assert.IsType<WaitForColorAction>(Assert.Single(vm.Actions));
            Assert.Same(WorkflowStartPrompt.Hidden, vm.StartPrompt);
            Assert.Same(target, dialogs.LastEditedTarget);
            vm.UndoCommand.Execute(null);
            Assert.Same(vm.StartRecordCommand, vm.StartPrompt.Command);
            Assert.Empty(runner.Runs);
            return Task.CompletedTask;
        });

    [Fact]
    public Task PreviewNeverOffersALiveShortcut() =>
        EditorTest.Run((vm, dialogs, runner) =>
        {
            vm.SetTarget(new WindowTarget { SteamAppId = 1234, SteamTitle = "Fixture" });
            Assert.Same(vm.SampleCommand, vm.StartPrompt.Command);
            Assert.False(vm.StartPrompt.Examples || vm.StartPrompt.OfferColorWait);
            vm.StartPrompt.Command!.Execute(null);
            Assert.NotEmpty(vm.Actions);
            Assert.False(vm.CanRecord || vm.CanPlay);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            return Task.CompletedTask;
        }, settings: SettingsService.Preview());
}
