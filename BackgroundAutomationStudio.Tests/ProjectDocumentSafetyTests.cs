using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.MiniCore;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ProjectDocumentSafetyTests
{
    [Theory]
    [InlineData("""{"version":1,"name":"Hồ sơ trò chơi","videoSettings":{"quality":3}}""")]
    [InlineData("""{"version":1,"name":"Hồ sơ trò chơi"}""")]
    [InlineData("""{"version":1,"target":{},"device":"unknown"}""")]
    [InlineData("""{"version":1,"actions":[{"$type":"keyPress","keyName":"E","when":"unlocked"}]}""")]
    [InlineData("""{"version":1,"actions":[],"gameRestriction":{"allowed":[123]}}""")]
    [InlineData("""{"version":1,"actions":[],"target":{"steamAppId":123,"requiredBranch":"test"}}""")]
    [InlineData("""{"version":1,"functions":[{"name":"App","actions":[],"ifMissing":"skip"}]}""")]
    [InlineData("""{"version":1,"actions":[],"schemaVersion":1,"steps":[]}""")]
    [InlineData("""{"version":2,"actions":[],"newField":true}""")]
    public Task OpeningUnrecognizedJsonCannotRedirectTheNextSave(string foreign) => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        vm.ScriptText = "WAIT 100";
        Assert.True(await vm.SaveAsync(false));
        var original = vm.Project;
        var path = Path.ChangeExtension(dialogs.Path, "foreign.json");
        await File.WriteAllTextAsync(path, foreign);
        var before = await File.ReadAllBytesAsync(path);
        await vm.OpenAsync(path);

        // Simulate a subsequent ordinary Save. Both destinations are synthetic fixtures.
        vm.ScriptText = "WAIT 200";
        Assert.True(await vm.SaveAsync(false));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Same(original, vm.Project);
        Assert.Single(dialogs.Errors);
        var reopened = await new ProjectService().LoadAsync(dialogs.Path);
        Assert.Equal(200, Assert.IsType<WaitAction>(Assert.Single(reopened.Actions)).Milliseconds);
        Assert.Empty(runner.Runs);
    });

    [Fact]
    public void ActualRunReportAndRecorderMiniExportAreNotStudioProjects()
    {
        var report = new RunReportRecorder(RunReportScope.Check, PlaybackModes.GameBackground, null, false);
        report.Finish(RunEnd.Checked);
        var json = report.ToJson();
        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(Encoding.UTF8.GetBytes(json), default));

        var mini = new RecorderMiniExport("Recorder Mini", DateTimeOffset.UnixEpoch, "fixture", "Mẫu",
            [new RecordedMiniStep("Key", 100, Key: "W")]);
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(JsonSerializer.SerializeToUtf8Bytes(mini), default));
    }

    [Theory]
    [InlineData("""{"Actions":[]}""")]
    [InlineData("""{"Actions":[{"$type":"wait","Milliseconds":150}]}""")]
    [InlineData("""{"Functions":[{"Name":"Tới đích","Actions":[]}]}""")]
    [InlineData("""{"Version":1,"Target":{"steamAppId":42,"steamTitle":"Đường về nhà"}}""")]
    [InlineData("""{"Version":1,"Target":{"isPractice":true,"processId":90,"lastKnownHwnd":820}}""")]
    [InlineData("""{"Version":1,"Target":{"processName":"demo.exe","windowTitle":"Mẫu","windowClassName":"Fixture"}}""")]
    public void LegacyWorkflowAndTargetOnlyDocumentsStillOpen(string json)
    {
        var restored = ProjectIntegrity.Read(Encoding.UTF8.GetBytes(json), default);
        Assert.Equal(1, restored.Version);
        Assert.InRange(restored.Actions.Count, 0, 1);
    }
}
