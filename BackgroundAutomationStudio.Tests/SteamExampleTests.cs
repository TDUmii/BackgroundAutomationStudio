using System.IO;
using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamExampleTests
{
    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void EmbeddedExampleIsAPortableGuardedSingleRun(string language)
    {
        var example = StudioExamples.PicoParkClassic(language);
        var target = Assert.IsType<WindowTarget>(example.Target);
        Assert.Equal((461040u, PlaybackModes.GameForeground), (example.GameLock!.AppId, example.GameLock.Mode));
        Assert.True(example.GameLock.Matches(target, PlaybackModes.GameForeground));
        Assert.Equal((1280, 720, true), (target.ReferenceClientWidth, target.ReferenceClientHeight, target.ScaleToClient));
        Assert.Equal("PICO PARK:Classic Edition", target.SteamTitle);
        Assert.True(target.LaunchOnRun);
        Assert.Equal(0, target.LastKnownHwnd);
        Assert.Equal(0, target.ProcessId);
        Assert.Null(target.VerifySteamWindow);
        Assert.Equal((RepeatModes.Count, 1), (example.RepeatMode, example.RepeatCount));
        Assert.Empty(example.Functions);
        Assert.Equal(54, example.Actions.Count);
        Assert.Equal(28, example.Actions.OfType<WaitForColorAction>().Count());
        // Confirm stable title and result screens without changing movement timing.
        for (var i = 0; i < example.Actions.Count; i++)
        {
            if (i is 0 or 1 or 2 or 52 or 53)
                Assert.Equal(3, Assert.IsType<WaitForColorAction>(example.Actions[i]).Confirmations);
            else if (example.Actions[i] is VisualScanAction check)
                Assert.Equal(1, check.Confirmations);
        }
        Assert.Equal(12, example.Actions.Count(step => step.Note.Length > 0));
        Assert.StartsWith(language == "vi" ? "Chờ" : "Wait", example.Actions[0].Note);
        Assert.All(example.Actions, step => Assert.True(step is WaitForColorAction or KeyHoldAction or WaitAction));
        var steps = WorkflowFunctionExpander.Plan(example.Actions, example.Functions).Steps;
        Assert.Equal(example.Actions.Count, steps.Count);
        Assert.Equal("#FF864D", Assert.IsType<WaitForColorAction>(steps[0]).ColorHex);
        Assert.Equal("#E0E000", Assert.IsType<WaitForColorAction>(steps[^1]).ColorHex);
        Assert.All(steps.OfType<WaitForColorAction>(), color =>
        {
            Assert.True(color.TimeoutMilliseconds > 0);
            Assert.False(color.UsesFullClient);
            Assert.False(color.WaitForDisappear);
        });
        WorkflowPreflight.Validate(steps, target, (1280, 720));
        var parser = new ScriptParser();
        var script = parser.Serialize(steps);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Errors));
        Assert.Equal(script, parser.Serialize(parsed.Actions));
        Assert.DoesNotContain("TYPE ", script);
    }

    [Fact]
    public void TwoExampleCopiesDoNotShareMutableActionsOrIds()
    {
        var first = StudioExamples.PicoParkClassic("vi");
        var second = StudioExamples.PicoParkClassic("vi");
        first.Actions[0].Enabled = false;
        first.Target!.LaunchOnRun = false;
        Assert.True(second.Actions[0].Enabled);
        Assert.True(second.Target!.LaunchOnRun);
        Assert.NotEqual(first.Actions[0].Id, second.Actions[0].Id);
    }

    [Theory]
    [InlineData(0u, PlaybackModes.GameForeground)]
    [InlineData(11u, PlaybackModes.Automatic)]
    [InlineData(11u, PlaybackModes.UiAutomation)]
    [InlineData(11u, PlaybackModes.Win32Messages)]
    [InlineData(11u, "gameforeground")]
    [InlineData(11u, "")]
    [InlineData(11u, null)]
    [InlineData(12u, PlaybackModes.GameForeground)]
    [InlineData(12u, PlaybackModes.GameBackground)]
    public void InvalidOrMismatchedLocksAreRejectedBeforeOpeningOrSaving(uint id, string? mode)
    {
        var project = new AutomationProject
        {
            Target = new WindowTarget { SteamAppId = 11 },
            GameLock = new GameLock(id, mode!)
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, ProjectService.JsonOptions);
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(bytes, default));
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Validate(project, default, true));
    }

    [Fact]
    public void MissingTargetCannotBeReplacedByDesktopTitleMatching()
    {
        const string json = """
            {"version":1,"gameLock":{"appId":12,"mode":"GameForeground"},"target":{"windowTitle":"Fake game"}}
            """;
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(Encoding.UTF8.GetBytes(json), default));
        Assert.False(new GameLock(12, PlaybackModes.GameForeground).Matches(null, PlaybackModes.GameForeground));
    }

    [Fact]
    public Task EmbeddedExampleRequiresExplicitGameModeAndCannotBeAccidentallyRetargeted() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            Assert.Equal(PlaybackModes.Automatic, vm.ActiveMode);
            await vm.OpenGameExampleAsync();
            Assert.Empty(dialogs.Errors);
            Assert.True(vm.ExampleOpen);
            Assert.False(vm.IsModified);
            Assert.True(vm.GameLocked);
            Assert.False(vm.CanChooseTarget);
            Assert.False(vm.CanPlay);
            Assert.False(vm.CanRecord);
            Assert.True(vm.OfferGameMode);
            Assert.Equal(PlaybackModes.Automatic, vm.ActiveMode);
            Assert.False(vm.SteamCommand.CanExecute(null));
            Assert.False(vm.SelectWindowCommand.CanExecute(null));
            Assert.Throws<InvalidOperationException>(() => vm.SetTarget(new WindowTarget { SteamAppId = 99 }));
            Assert.Throws<InvalidOperationException>(() => vm.SetTarget(new WindowTarget { ProcessName = "other" }));
            vm.SelectedAction = vm.Actions[4];
            vm.ToggleRunFromHotkey();
            vm.RunStepCommand.Execute(null);
            vm.RunFromCommand.Execute(null);
            Assert.Empty(runner.Runs);
            vm.CheckCommand.Execute(null);
            Assert.False(vm.LastRunFailed);
            Assert.Contains("54", vm.RunSummary);
            Assert.True(vm.UseGameModeCommand.CanExecute(null));
            vm.UseGameModeCommand.Execute(null);
            Assert.True(vm.GameModeMatches);
            Assert.Equal(PlaybackModes.GameForeground, vm.ActiveMode);
            Assert.False(vm.OfferGameMode);
            Assert.True(vm.CanPlay);
            Assert.True(vm.RunStepCommand.CanExecute(null));
            Assert.True(await vm.SaveAsync(false));
            Assert.True(File.Exists(dialogs.Path));
            Assert.Empty(runner.Runs);
            vm.ActiveMode = PlaybackModes.GameBackground;
            Assert.False(vm.CanPlay);
            await vm.OpenAsync(dialogs.Path);
            Assert.False(vm.ExampleOpen);
            Assert.True(vm.GameLocked);
            Assert.False(vm.CanPlay);
            Assert.Equal(PlaybackModes.GameBackground, vm.ActiveMode);
            vm.GameLocked = false;
            Assert.True(vm.IsModified);
            Assert.True(vm.CanChooseTarget);
            Assert.True(vm.CanPlay);
            Assert.Empty(runner.Runs);
        });

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public Task UsersCanBindTheirOwnGameAndMode(string mode) => EditorTest.Run(async (vm, dialogs, _) =>
    {
        vm.SetTarget(new WindowTarget { SteamAppId = 44 });
        vm.GameLocked = true;
        Assert.False(vm.GameLocked);
        vm.ActiveMode = mode;
        vm.GameLocked = true;
        Assert.Equal(new GameLock(44, mode), vm.Project.GameLock);
        Assert.True(vm.GameModeMatches);
        Assert.True(await vm.SaveAsync(false));
        Assert.Equal(vm.Project.GameLock, (await new ProjectService().LoadAsync(dialogs.Path)).GameLock);
        vm.ActiveMode = PlaybackModes.Automatic;
        Assert.False(vm.GameModeMatches);
        vm.UseGameModeCommand.Execute(null);
        Assert.Equal(mode, vm.ActiveMode);
        Assert.True(vm.GameModeMatches);
    });

    [Fact]
    public Task ExampleInPreviewNeverOffersLiveControl() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        await vm.OpenGameExampleAsync();
        Assert.False(vm.OfferGameMode);
        vm.UseGameModeCommand.Execute(null);
        Assert.Equal(PlaybackModes.Automatic, vm.ActiveMode);
        vm.ActiveMode = PlaybackModes.GameForeground;
        Assert.False(vm.CanPlay);
        Assert.False(vm.CanRecord);
        vm.CheckCommand.Execute(null);
        Assert.False(vm.LastRunFailed);
        Assert.Empty(dialogs.Errors);
        Assert.Empty(runner.Runs);
    }, settings: SettingsService.Preview());
}
