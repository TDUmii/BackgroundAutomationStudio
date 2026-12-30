using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ProjectOpeningTests
{
    [Fact]
    public void EmptyInvocationKeepsTheNormalStudio()
    {
        Assert.Equal(new StudioStartupOptions(), StudioStartupOptions.Parse([]));
    }

    [Fact]
    public void PathCanAppearBeforeOrAfterOptions()
    {
        const string file = "Đường đi 1.JSON";
        var path = Path.GetFullPath(file);
        Assert.Equal(new StudioStartupOptions(path), StudioStartupOptions.Parse([file]));
        Assert.Equal(new StudioStartupOptions(path), StudioStartupOptions.Parse(["--open", file]));
        var expected = new StudioStartupOptions(path, true, "vi");
        Assert.Equal(expected, StudioStartupOptions.Parse(["--preview", "--language", "VI", file]));
        Assert.Equal(expected, StudioStartupOptions.Parse([file, "--language", "vi", "--preview"]));
        Assert.Equal(expected, StudioStartupOptions.Parse(["--language", "vi", "--open", file, "--preview"]));
        Assert.Equal(new StudioStartupOptions(null, true), StudioStartupOptions.Parse(["--preview"]));
    }

    [Theory]
    [InlineData("--run")]
    [InlineData("--play test.json")]
    [InlineData("--preview --preview")]
    [InlineData("--preview --language")]
    [InlineData("--language en")]
    [InlineData("--preview --language fr")]
    [InlineData("--preview --language en --language vi")]
    [InlineData("--open")]
    [InlineData("--open --preview")]
    [InlineData("--preview a.json b.json")]
    [InlineData("test.bat")]
    [InlineData("test.png")]
    [InlineData(".json")]
    [InlineData("test.json.exe")]
    [InlineData("--open --drop.json")]
    [InlineData("test.json --run")]
    public void InvalidInvocationNeverTurnsIntoAPlaybackOrSecondOpen(string args)
    {
        Assert.Throws<ArgumentException>(() => StudioStartupOptions.Parse(args.Split(' ')));
    }

    [Fact]
    public void OnlyASingleJsonFileCanBeDropped()
    {
        Assert.Null(StudioStartupOptions.SingleProject(null));
        Assert.Null(StudioStartupOptions.SingleProject([]));
        Assert.Null(StudioStartupOptions.SingleProject(["abc.png"]));
        Assert.Null(StudioStartupOptions.SingleProject(["abc.json", "b.json"]));
        Assert.Null(StudioStartupOptions.SingleProject(["abc\0bad.json"]));
        Assert.Null(StudioStartupOptions.SingleProject([@"C:\data\.json"]));
        Assert.Equal(@"C:\data\bài tập.JSON", StudioStartupOptions.SingleProject([@"C:\data\bài tập.JSON"]));
    }

    [Fact]
    public void PreviewSettingsAreIsolatedAndNormalized()
    {
        var first = SettingsService.Preview("VI");
        Assert.True(first.IsPreview);
        Assert.Equal("vi", first.Current.Language);
        first.Save(new AppSettings { Language = "vi", GamePressDurationMilliseconds = -15, AlwaysOnTop = true });
        first.Load();
        Assert.True(first.Current.AlwaysOnTop);
        Assert.Equal(AppSettings.MinimumGamePressDurationMilliseconds, first.Current.GamePressDurationMilliseconds);
        var second = SettingsService.Preview();
        Assert.Equal("en", second.Current.Language);
        Assert.False(second.Current.AlwaysOnTop);
        Assert.False(new SettingsService().IsPreview);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PreviewOpensACopyWithAllLiveOperationsDisabled(bool steam) => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        var original = Path.ChangeExtension(dialogs.Path, "original.json");
        var service = new ProjectService();
        var project = new AutomationProject
        {
            Name = "Test fixture",
            Target = new WindowTarget { SteamAppId = steam ? 123u : null, ProcessName = "fixture", LaunchOnRun = true },
            ShowCoordinateMap = true,
            Actions = [new KeyPressAction { KeyName = "ENTER" }]
        };
        await service.SaveAsync(project, original);
        var before = await File.ReadAllBytesAsync(original);
        await vm.OpenAsync(original);
        Assert.Empty(dialogs.Errors);
        Assert.True(vm.IsPreview);
        Assert.False(vm.CanConnect);
        Assert.False(vm.IsModified);
        Assert.Equal(project.Name, vm.ProjectTitle);
        Assert.Equal(steam, vm.IsSteamTarget);
        Assert.True(vm.ShowCoordinateMap);
        Assert.Empty(runner.Runs);
        vm.SelectedAction = Assert.Single(vm.Actions);
        foreach (var command in new[] { vm.RunCommand, vm.RunStepCommand, vm.RunFromCommand, vm.StartRecordCommand,
                     vm.SteamCommand, vm.SelectWindowCommand })
        {
            Assert.False(command.CanExecute(null));
            command.Execute(null);
        }
        vm.ToggleRecordingFromHotkey();
        vm.ToggleRunFromHotkey();
        Assert.True(vm.IsIdle);
        Assert.Empty(runner.Runs);
        Assert.Empty(dialogs.Errors);
        Assert.True(vm.CheckCommand.CanExecute(null));
        vm.CheckCommand.Execute(null);
        Assert.NotEmpty(vm.RunLog);
        Assert.False(vm.LastRunFailed);
        Assert.Empty(runner.Runs);
        vm.EditCommand.Execute(null);
        Assert.Null(dialogs.LastEditedTarget);
        vm.ScriptText = "WAIT 345";
        Assert.True(vm.IsModified);
        Assert.True(await vm.SaveAsync(false));
        Assert.False(vm.IsModified);
        Assert.Equal(before, await File.ReadAllBytesAsync(original));
        Assert.Equal(345, Assert.IsType<WaitAction>(Assert.Single((await service.LoadAsync(dialogs.Path)).Actions)).Milliseconds);
    }, settings: SettingsService.Preview());

    [Fact]
    public Task DirectOpenInNormalModeUsesTheOriginalPathAndNeverStartsTheGame() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        var path = Path.ChangeExtension(dialogs.Path, "project.json");
        var service = new ProjectService();
        await service.SaveAsync(new AutomationProject
        {
            Target = new WindowTarget { SteamAppId = 123, LaunchOnRun = true },
            Actions = [new WaitAction { Milliseconds = 123 }]
        }, path);
        await vm.OpenAsync(path);
        Assert.True(vm.CanPlay);
        Assert.True(vm.IsIdle);
        Assert.True(vm.IsSteamTarget);
        Assert.Empty(runner.Runs);
        vm.ScriptText = "WAIT 100";
        Assert.True(await vm.SaveAsync(false));
        Assert.False(File.Exists(dialogs.Path));
        Assert.Equal(100, Assert.IsType<WaitAction>(Assert.Single((await service.LoadAsync(path)).Actions)).Milliseconds);
        Assert.Empty(runner.Runs);
    });
}
