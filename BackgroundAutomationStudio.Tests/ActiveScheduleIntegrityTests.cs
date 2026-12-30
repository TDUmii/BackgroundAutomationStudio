using System.IO;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ActiveScheduleIntegrityTests
{
    private static AutomationProject Read(string fields) =>
        ProjectIntegrity.Read(Encoding.UTF8.GetBytes($$"""{"actions":[],{{fields}}}"""), default);

    [Theory]
    [InlineData("\"repeatMode\":\"UntilTime\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":null")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":\"\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":\"12:\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":\"24:00\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":\"01:45:20\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"stopAtTime\":\"23:60\"")]
    [InlineData("\"repeatMode\":\"UntilTime\",\"repeatCount\":12,\"repeatDurationMinutes\":1")]
    [InlineData("\"repeatMode\":\"Duration\"")]
    [InlineData("\"repeatMode\":\"Duration\",\"repeatDurationMinutes\":0")]
    [InlineData("\"repeatMode\":\"Duration\",\"repeatDurationMinutes\":10081")]
    [InlineData("\"repeatMode\":\"Count\"")]
    [InlineData("\"repeatMode\":\"Count\",\"repeatCount\":0")]
    [InlineData("\"repeatMode\":\"Count\",\"repeatCount\":1000001")]
    public void InvalidExplicitSchedulesNeverAdoptAnUnrelatedDefault(string fields) =>
        Assert.Throws<InvalidDataException>(() => Read(fields));

    [Theory]
    [InlineData("00:00")]
    [InlineData("0:01")]
    [InlineData("9:59")]
    [InlineData("23:59")]
    public void ValidTimesPreserveTheirOriginalClockAndCaseInsensitiveFieldNames(string clock)
    {
        var project = Read($"\"RepeatMode\":\"UntilTime\",\"StopAtTime\":\"{clock}\",\"repeatCount\":0");
        Assert.Equal(RepeatModes.UntilTime, project.RepeatMode);
        Assert.Equal(clock, project.StopAtTime);
        Assert.Equal(1, project.RepeatCount);
        ProjectIntegrity.Validate(project, default, forSaving: true);
    }

    [Theory]
    [InlineData("Count", "repeatCount", 1)]
    [InlineData("Count", "repeatCount", 1000000)]
    [InlineData("Duration", "repeatDurationMinutes", 1)]
    [InlineData("Duration", "repeatDurationMinutes", 10080)]
    public void NumericLimitsMatchTheEditor(string mode, string field, int number)
    {
        var project = Read($"\"repeatMode\":\"{mode}\",\"{field}\":{number},\"stopAtTime\":\"not active\"");
        Assert.Equal(mode, project.RepeatMode);
        Assert.Equal(number, mode == RepeatModes.Count ? project.RepeatCount : project.RepeatDurationMinutes);
        Assert.Equal("23:00", project.StopAtTime);
        ProjectIntegrity.Validate(project, default, forSaving: true);
    }

    [Fact]
    public void LegacyImplicitCountsAndInactiveFieldsKeepTheirCompatibilityRules()
    {
        Assert.Equal(1, Read("\"version\":1").RepeatCount);
        Assert.Equal(1, Read("\"repeatCount\":0").RepeatCount);
        Assert.Equal(9, Read("\"RepeatCount\":9").RepeatCount);
        Assert.Equal(RepeatModes.Count, Read("\"repeatMode\":\"Other\"").RepeatMode);
        Assert.Equal(RepeatModes.Infinite, Read("\"repeatMode\":\"Infinite\",\"stopAtTime\":null").RepeatMode);
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("Duration")]
    [InlineData("UntilTime")]
    public Task InvalidActiveValueCannotReplaceAPreviouslySavedProject(string mode) =>
        EditorTest.Run(async (vm, dialogs, _) =>
        {
            vm.ScriptText = "WAIT 90";
            Assert.True(await vm.SaveAsync(false));
            var prior = await File.ReadAllBytesAsync(dialogs.Path);
            var invalid = new AutomationProject
            {
                RepeatMode = mode, RepeatCount = 0, RepeatDurationMinutes = -1, StopAtTime = "24:00"
            };
            await Assert.ThrowsAsync<InvalidDataException>(() => new ProjectService().SaveAsync(invalid, dialogs.Path));
            Assert.Equal(prior, await File.ReadAllBytesAsync(dialogs.Path));
        });

    [Fact]
    public Task OpeningAnIncompleteScheduleKeepsThePreviousEditorAndSaveDestination() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.ScriptText = "WAIT 90";
            Assert.True(await vm.SaveAsync(false));
            var imported = Path.ChangeExtension(dialogs.Path, ".incomplete.json");
            const string incomplete = """{"repeatMode":"UntilTime","actions":[{"$type":"wait","milliseconds":1}]}""";
            await File.WriteAllTextAsync(imported, incomplete);
            await vm.OpenAsync(imported);
            Assert.Single(dialogs.Errors);
            Assert.Empty(runner.Runs);
            Assert.True(vm.IsIdle);
            Assert.Equal("WAIT 90", vm.ScriptText);
            Assert.Equal(RepeatModes.Count, vm.RepeatMode);
            vm.ScriptText = "WAIT 91";
            Assert.True(await vm.SaveAsync(false));
            Assert.Equal(incomplete, await File.ReadAllTextAsync(imported));
            var saved = await new ProjectService().LoadAsync(dialogs.Path);
            Assert.Equal(91, Assert.IsType<WaitAction>(Assert.Single(saved.Actions)).Milliseconds);
        });
}
