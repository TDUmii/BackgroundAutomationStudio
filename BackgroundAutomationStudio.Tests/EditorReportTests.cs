using System.IO;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class EditorReportTests
{
    private static JsonElement Read(string? json)
    {
        Assert.NotNull(json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public Task CheckExportsOnlyItsOwnAggregateAndNeverClobbersTheOpenProject() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.ScriptText = "# NOTE private alpha\nTYPE \"private beta\"\nKEY Y";
            Assert.True(await vm.SaveAsync(true));
            var project = await File.ReadAllBytesAsync(dialogs.Path);
            vm.CheckCommand.Execute(null);
            Assert.True(vm.HasReport);
            Assert.True(vm.ExportReportCommand.CanExecute(null));
            Assert.Empty(runner.Runs);
            var report = Read(vm.LastReportJson);
            Assert.Equal("checked", report.GetProperty("status").GetString());
            Assert.Equal(2, report.GetProperty("plannedSteps").GetInt32());
            Assert.Equal(0, report.GetProperty("inputStepsSubmitted").GetInt32());
            Assert.False(report.GetProperty("gameResponseVerified").GetBoolean());
            Assert.DoesNotContain("private", vm.LastReportJson!);
            Assert.False(await vm.ExportReportAsync(dialogs.Path, overwrite: true));
            Assert.Single(dialogs.Errors);
            Assert.Equal(project, await File.ReadAllBytesAsync(dialogs.Path));
            var other = Path.Combine(Path.GetDirectoryName(dialogs.Path)!, "report.json");
            Assert.True(await vm.ExportReportAsync(other));
            Assert.Equal(vm.LastReportJson, await File.ReadAllTextAsync(other));
            Assert.False(vm.IsModified);
            vm.ClearLogCommand.Execute(null);
            Assert.False(vm.HasReport);
            Assert.False(vm.ExportReportCommand.CanExecute(null));
            Assert.Null(vm.LastReportJson);
            Assert.False(await vm.ExportReportAsync(other));
        });

    [Fact]
    public Task PreviewNeverWritesTheRunReportOrStartsPlayback() => EditorTest.Run(async (vm, dialogs, runner) =>
    {
        vm.ScriptText = "WAIT 1";
        vm.CheckCommand.Execute(null);
        Assert.True(vm.HasReport);
        Assert.True(Read(vm.LastReportJson).GetProperty("preview").GetBoolean());
        Assert.False(vm.ExportReportCommand.CanExecute(null));
        Assert.False(await vm.ExportReportAsync(dialogs.Path));
        Assert.False(File.Exists(dialogs.Path));
        Assert.Empty(runner.Runs);
    }, settings: SettingsService.Preview("en"));

    [Fact]
    public Task InvalidExpandedCoordinateLocatesTheCallWithoutReportingNames() =>
        EditorTest.Run((vm, _, runner) =>
        {
            vm.SetTarget(new WindowTarget { SteamAppId = 22, SteamTitle = "private title",
                ReferenceClientWidth = 80, ReferenceClientHeight = 90, ScaleToClient = true });
            vm.NewFunctionCommand.Execute(null);
            vm.FunctionNameDraft = "PrivateRoutine";
            vm.FunctionScriptDraft = "KEY ENTER\nCLICK 80 5";
            vm.SaveFunctionCommand.Execute(null);
            vm.ScriptText = "# DISABLED WAIT 1\nWAIT 1\nCALL \"PrivateRoutine\"";
            Assert.Empty(vm.ScriptErrors);
            vm.CheckCommand.Execute(null);
            Assert.True(vm.LastRunFailed);
            Assert.Same(vm.Actions[2], vm.SelectedAction);
            var report = Read(vm.LastReportJson);
            Assert.Equal("invalidStep", report.GetProperty("failure").GetString());
            var stopped = report.GetProperty("stoppedAt");
            Assert.Equal(3, stopped.GetProperty("step").GetInt32());
            Assert.Equal(3, stopped.GetProperty("sourceRow").GetInt32());
            Assert.Equal(2, stopped.GetProperty("callStep").GetInt32());
            Assert.DoesNotContain("private", vm.LastReportJson!, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(runner.Runs);
            return Task.CompletedTask;
        });

    [Fact]
    public Task TrialUsesOriginalRowAfterSkippedStepsAndANewDocumentClearsItsReport() =>
        EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.SetTarget(new WindowTarget { ProcessName = "local.exe" });
            vm.ScriptText = "WAIT 10\n# DISABLED KEY X\nWAIT 20\nHOLD W 45";
            Assert.True(await vm.SaveAsync(true));
            vm.SelectedAction = vm.Actions[2];
            runner.FailStep = 2;
            vm.RunFromCommand.Execute(null);
            var report = Read(vm.LastReportJson);
            Assert.Equal("fromSelection", report.GetProperty("scope").GetString());
            Assert.Equal(4, report.GetProperty("stoppedAt").GetProperty("sourceRow").GetInt32());
            Assert.Equal(2, report.GetProperty("stepsStarted").GetInt32());
            Assert.False(vm.IsModified);
            await vm.OpenAsync(dialogs.Path);
            Assert.Null(vm.LastReportJson);
            Assert.False(vm.HasReport);
        });

    [Theory]
    [InlineData(false, true, 0, false)]
    [InlineData(true, true, 1, false)]
    [InlineData(true, false, 0, true)]
    [InlineData(false, false, 0, false)]
    public void HeldWaitCountsInputOnlyIfKeysWereActuallyHeld(bool pressed, bool passed, int sent, bool partial)
    {
        var row = new WaitForColorAction { HoldKeys = "RIGHT" };
        var report = new RunReportRecorder(RunReportScope.Workflow, PlaybackModes.GameBackground,
            new WindowTarget { IsPractice = true }, false);
        report.SetPlan(WorkflowFunctionExpander.Plan([row], []), [row]);
        report.EnterPhase(RunPhase.Playback);
        report.StepStarted(1, 1);
        if (pressed) report.Signal(RunSignal.HoldStarted);
        if (passed) report.Signal(RunSignal.VisualGatePassed);
        report.Finish(passed ? RunEnd.Completed : RunEnd.Failed);
        var json = Read(report.ToJson());
        Assert.Equal("practice", json.GetProperty("target").GetString());
        Assert.Equal(sent, report.Totals.Submitted);
        Assert.Equal(passed ? 1L : 0L, report.Totals.Matched);
        Assert.Equal(partial, report.Totals.PartialInput);
        Assert.DoesNotContain("RIGHT", report.ToJson());
    }
}
