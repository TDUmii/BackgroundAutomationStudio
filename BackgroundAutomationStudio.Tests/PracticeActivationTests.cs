using System.Diagnostics;
using System.IO;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class PracticeActivationTests
{
    private const string Id = "fef0c600696247f9912ffc45693e8a70";
    private static WindowTarget Target() => new()
    {
        ProcessName = "Studio.exe", WindowTitle = PracticeRoomProject.WindowTitle(Id, true),
        WindowClassName = "PrivateWindowClass", WindowThreadId = 87654,
        ProcessId = 555, LastKnownHwnd = 777, RecordedX = -650, RecordedY = 9
    };

    [Theory]
    [InlineData("en", false)]
    [InlineData("vi", true)]
    public void PassiveRoomAcceptsOnlyTheExpectedParentAndSession(string language, bool vi)
    {
        var request = new PracticeActivation(Guid.Parse(Id), 51, 1234, vi);
        var args = request.Arguments();
        Assert.Equal(new[] { "--practice-room", Id, "51", "1234", language }, args);
        Assert.Equal(request, PracticeActivation.Parse(args));
        Assert.Null(PracticeActivation.Parse(args.Skip(1).ToList()));
        Assert.Null(PracticeActivation.Parse([.. args, "--preview"]));
        Assert.Null(PracticeActivation.Parse([.. args, "--open", "foreign.json"]));
        using var self = Process.GetCurrentProcess();
        Assert.True(PracticeActivation.Create(vi).Matches(self));
        Assert.False((PracticeActivation.Create(vi) with { StartedUtc = 1234 }).Matches(self));
        Assert.Null(PracticeActivation.Parse(PracticeActivation.Create(vi).Arguments()));
    }

    [Theory]
    [InlineData(0, "--preview")]
    [InlineData(1, "00000000000000000000000000000000")]
    [InlineData(1, "Application.exe")]
    [InlineData(1, "../practice")]
    [InlineData(1, "fef0c600-6962-47f9-912f-fc45693e8a70")]
    [InlineData(2, "-1")]
    [InlineData(2, "0")]
    [InlineData(2, " 1")]
    [InlineData(2, "999999999999")]
    [InlineData(3, "0")]
    [InlineData(3, "-1")]
    [InlineData(3, "9999999999999999999")]
    [InlineData(4, "vi --open")]
    [InlineData(4, "fr")]
    public void InvalidRoomCommandCannotBecomeANormalLaunch(int index, string value)
    {
        var args = new[] { "--practice-room", Id, "51", "1234", "en" };
        args[index] = value;
        Assert.Null(PracticeActivation.Parse(args));
    }

    [Fact]
    public async Task SavedExerciseForgetsEveryTransientBindingAndNeverUsesCaptionFallback()
    {
        var original = Target();
        var project = PracticeRoomProject.Create(original, PlaybackModes.GameBackground, true);
        var target = project.Target!;
        var directory = Directory.CreateTempSubdirectory("studio-room-");
        var path = Path.Combine(directory.FullName, "exercise.json");
        try
        {
            target.VerifyPracticeWindow = _ => true;
            var storage = new ProjectService();
            await storage.SaveAsync(project, path);
            var json = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain(Id, json);
            Assert.DoesNotContain("PrivateWindowClass", json);
            Assert.DoesNotContain("Studio.exe", json);
            Assert.DoesNotContain("-650", json);
            var opened = await storage.LoadAsync(path);
            Assert.True(opened.Target!.IsPractice);
            Assert.Null(opened.Target.VerifyPracticeWindow);
            Assert.Equal(string.Empty, opened.Target.WindowTitle);
            Assert.Equal(0, opened.Target.ProcessId);
            Assert.Equal(0, opened.Target.LastKnownHwnd);
            Assert.Equal(IntPtr.Zero, new WindowManager().Resolve(opened.Target));
            Assert.NotNull(opened.Target.ResolutionHint);
            Assert.Equal(6, opened.Actions.Count);
            Assert.Equal(2, Assert.IsType<DragAction>(opened.Actions[3]).Waypoints!.Count);
            Assert.Equal("RIGHT", Assert.IsType<WaitForColorAction>(opened.Actions[2]).HoldKeys);
            Assert.Equal((720, 448), (opened.Target.ReferenceClientWidth, opened.Target.ReferenceClientHeight));
            Assert.Equal(777, target.LastKnownHwnd);
            Assert.Equal(87654u, target.WindowThreadId);
            Assert.NotNull(target.VerifyPracticeWindow);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("\"steamAppId\": 461040")]
    [InlineData("\"steamTitle\": \"Test\"")]
    [InlineData("\"launchOnRun\": true")]
    public void PracticeAndSteamIdentitiesCannotMix(string extra)
    {
        var json = "{\"version\":1,\"target\":{\"isPractice\":true," + extra + "}}";
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(Encoding.UTF8.GetBytes(json), default));
    }

    [Fact]
    public void ImportedSessionCaptionCannotSelectAnyLiveWindow()
    {
        const string json = """{"version":1,"target":{"isPractice":true,"windowTitle":"matches something","processId":33,"lastKnownHwnd":789}}""";
        var project = ProjectIntegrity.Read(Encoding.UTF8.GetBytes(json), default);
        Assert.Equal(string.Empty, project.Target!.WindowTitle);
        Assert.Equal(0, project.Target.LastKnownHwnd);
        Assert.Equal(IntPtr.Zero, new WindowManager().Resolve(project.Target));
    }

    [Fact]
    public Task PreviewCannotOpenTheTrainingWindowOrRunAnImportedExercise() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        Assert.False(vm.PracticeCommand.CanExecute(null));
        var exercise = PracticeRoomProject.Create(Target(), PlaybackModes.GameForeground, true);
        await new ProjectService().SaveAsync(exercise, dialogs.Path);
        await vm.OpenAsync(dialogs.Path);
        Assert.True(vm.IsPractice);
        Assert.False(vm.CanUseTarget);
        Assert.False(vm.CanPlay);
        Assert.False(vm.CanRecord);
        Assert.False(vm.CanChooseTarget);
        await vm.OpenPracticeAsync();
        Assert.False(vm.CanUseTarget);
        Assert.Empty(runner.Runs);
    }, settings: SettingsService.Preview("vi"));

    [Fact]
    public Task TemporaryModeNeverChangesTheUsersEngine() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        vm.ActiveMode = PlaybackModes.Win32Messages;
        await new ProjectService().SaveAsync(PracticeRoomProject.Create(Target(), PlaybackModes.GameForeground, true), dialogs.Path);
        await vm.OpenAsync(dialogs.Path);
        Assert.Equal(PlaybackModes.GameBackground, vm.ActiveMode);
        Assert.True(vm.PracticeCommand.CanExecute(null));
        Assert.False(vm.CanPlay);
        Assert.False(vm.CanChooseTarget);
        vm.ActiveMode = PlaybackModes.GameForeground;
        Assert.Equal(PlaybackModes.GameForeground, vm.ActiveMode);
        Assert.False(vm.IsModified);
        vm.NewCommand.Execute(null);
        Assert.False(vm.IsPractice);
        Assert.Equal(PlaybackModes.Win32Messages, vm.ActiveMode);
        Assert.Empty(runner.Runs);
    });
}
