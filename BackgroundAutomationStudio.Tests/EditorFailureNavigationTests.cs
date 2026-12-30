using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class EditorFailureNavigationTests
{
    [Fact]
    public Task JumpBackUsesTheOriginalCallAndCannotRunASelectedStep() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { SteamAppId = 42, ReferenceClientWidth = 100, ReferenceClientHeight = 50, ScaleToClient = true });
        vm.NewFunctionCommand.Execute(null);
        vm.FunctionNameDraft = "StepTest";
        vm.FunctionScriptDraft = "WAIT 10\nCLICK 100 10";
        vm.SaveFunctionCommand.Execute(null);
        vm.ScriptText = "# DISABLED WAIT 1\n# DISABLED WAIT 2\nWAIT 50\nCALL \"StepTest\"";
        vm.CheckCommand.Execute(null);
        Assert.True(vm.HasFailedRow);
        var failed = vm.Actions[3];
        Assert.Contains("4", vm.ReportDetail);
        Assert.Contains("3", vm.ReportDetail);
        vm.SelectedAction = vm.Actions[0];
        Assert.Same(failed, vm.SelectFailedRow());
        Assert.Same(failed, vm.SelectedAction);
        Assert.Empty(runner.Runs);
        var saved = vm.LastReportJson;
        vm.ScriptText = "WAIT 1\nWAIT 2\nWAIT 3";
        Assert.False(vm.HasFailedRow);
        Assert.Null(vm.SelectFailedRow());
        Assert.Equal(saved, vm.LastReportJson);
        Assert.False(vm.HasPlaybackStep);
        Assert.Equal(0, vm.PlaybackPosition);
        return Task.CompletedTask;
    });

    [Fact]
    public Task RunFailureNavigationIsClearedByReorderAndLogReset() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "Fixture.exe" });
        vm.ScriptText = "WAIT 1\nWAIT 2\nWAIT 3";
        runner.FailStep = 2;
        vm.RunCommand.Execute(null);
        Assert.True(vm.HasFailedRow);
        Assert.Same(vm.Actions[1], vm.SelectFailedRow());
        vm.MoveDownCommand.Execute(null);
        Assert.False(vm.HasFailedRow);
        Assert.Null(vm.SelectFailedRow());
        vm.RunCommand.Execute(null);
        Assert.True(vm.HasFailedRow);
        vm.ClearLogCommand.Execute(null);
        Assert.False(vm.HasFailedRow);
        Assert.Null(vm.SelectFailedRow());
        Assert.False(vm.HasPlaybackStep);
        Assert.Equal(0, vm.PlaybackPosition);
        Assert.Equal(2, runner.Runs.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FreshCheckReplacesAnIssueEvenIfTheDocumentDidNotChange() => EditorTest.Run((vm, _, runner) =>
    {
        vm.SetTarget(new WindowTarget { ProcessName = "Fixture.exe" });
        vm.ScriptText = "WAIT 10\nWAIT 15";
        runner.FailStep = 1;
        vm.RunCommand.Execute(null);
        Assert.True(vm.HasFailedRow);
        vm.CheckCommand.Execute(null);
        Assert.False(vm.LastRunFailed);
        Assert.False(vm.HasFailedRow);
        Assert.Null(vm.SelectFailedRow());
        Assert.Single(runner.Runs);
        return Task.CompletedTask;
    });
}
