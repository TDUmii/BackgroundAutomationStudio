using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class RunReportRecorderTests
{
    private const string Secret = "DO_NOT_EXPORT_private_fixture_74";
    private static WindowTarget Target() => new()
    {
        SteamAppId = 3987654321, SteamTitle = Secret, WindowClassName = Secret, WindowTitle = Secret,
        ProcessId = 81023564, LastKnownHwnd = 839177129, ProcessName = Secret, WindowTitleContains = Secret,
        ScaleToClient = true, ReferenceClientWidth = 800, ReferenceClientHeight = 450
    };

    private static RunReportRecorder Start(AutomationAction action, Clock? clock = null)
    {
        var report = new RunReportRecorder(RunReportScope.Workflow, PlaybackModes.GameForeground, Target(), false, clock);
        var plan = WorkflowFunctionExpander.Plan([action], []);
        report.SetPlan(plan, [action]);
        report.EnterPhase(RunPhase.Playback);
        return report;
    }

    private static JsonElement Read(RunReportRecorder report)
    {
        using var json = JsonDocument.Parse(report.ToJson());
        return json.RootElement.Clone();
    }

    [Fact]
    public void RecordsElapsedPhasesAndSeparatesVisualEvidenceFromInputSubmission()
    {
        var clock = new Clock();
        var report = new RunReportRecorder(RunReportScope.Workflow, PlaybackModes.GameBackground, Target(), false, clock);
        AutomationAction[] rows = [new WaitAction(), new WaitForColorAction { WaitForDisappear = true },
            new ClickImageAction(), new KeyHoldAction(), new TypeTextAction()];
        report.SetPlan(WorkflowFunctionExpander.Plan(report.TrackRows(rows), []), rows);
        clock.Advance(4);
        report.EnterPhase(RunPhase.Attach);
        clock.Advance(450);
        report.SteamAttached(false);
        report.EnterPhase(RunPhase.ClientPreflight);
        clock.Advance(13);
        report.BoundsChecked();
        report.EnterPhase(RunPhase.Playback);
        report.StepStarted(1, 1);
        report.Signal(RunSignal.InputSubmitted); // A wait is never a submission.
        clock.Advance(100);
        report.Signal(RunSignal.WaitCompleted);
        report.StepStarted(1, 2);
        clock.Advance(24);
        report.Signal(RunSignal.VisualGatePassed);
        report.StepStarted(1, 3);
        clock.Advance(30);
        report.Signal(RunSignal.VisualGatePassed);
        report.Signal(RunSignal.VisualGatePassed);
        clock.Advance(10);
        report.Signal(RunSignal.InputSubmitted);
        report.Signal(RunSignal.InputSubmitted);
        report.StepStarted(1, 4);
        clock.Advance(40);
        report.Signal(RunSignal.InputSubmitted);
        report.StepStarted(1, 5);
        report.Finish(RunEnd.Completed);

        var data = Read(report);
        Assert.Equal("gameBackground", data.GetProperty("mode").GetString());
        Assert.Equal("steam", data.GetProperty("target").GetString());
        Assert.Equal("completed", data.GetProperty("status").GetString());
        Assert.False(data.GetProperty("steamLaunchRequested").GetBoolean());
        Assert.True(data.GetProperty("liveBoundsChecked").GetBoolean());
        Assert.False(data.GetProperty("gameResponseVerified").GetBoolean());
        Assert.Equal(2, data.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.Equal(2, data.GetProperty("visualGatesPassed").GetInt32());
        Assert.Equal(671, data.GetProperty("elapsedMs").GetInt64());
        var phases = data.GetProperty("phases").EnumerateArray().ToArray();
        Assert.Equal(["preflight", "attach", "clientPreflight", "playback"], phases.Select(x => x.GetProperty("phase").GetString()));
        Assert.Equal([4L, 450L, 13L, 204L], phases.Select(x => x.GetProperty("elapsedMs").GetInt64()));
        var steps = data.GetProperty("steps");
        Assert.Equal(5, steps.GetArrayLength());
        Assert.Equal("waitCompleted", steps[0].GetProperty("status").GetString());
        Assert.Equal("waitColorGone", steps[1].GetProperty("position").GetProperty("action").GetString());
        Assert.Equal("visualGatePassed", steps[1].GetProperty("status").GetString());
        Assert.Equal("inputSubmitted", steps[2].GetProperty("status").GetString());
        Assert.Equal(40, steps[2].GetProperty("elapsedMs").GetInt64());
        Assert.True(steps[2].GetProperty("visualGatePassed").GetBoolean());
        Assert.False(steps[3].TryGetProperty("visualGatePassed", out _));
        Assert.Equal("noCompletionSignal", steps[4].GetProperty("status").GetString());
    }

    [Fact]
    public void LateFailureAfterVisualMatchCannotClaimACompletedClick()
    {
        var report = Start(new ClickColorAction());
        report.StepStarted(1, 1);
        report.Signal(RunSignal.VisualGatePassed);
        report.Finish(RunEnd.Failed, new InvalidOperationException(Secret));
        var data = Read(report);
        Assert.Equal(1, data.GetProperty("visualGatesPassed").GetInt32());
        Assert.Equal(0, data.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.Equal("failed", data.GetProperty("steps")[0].GetProperty("status").GetString());
        Assert.Equal("clickColor", data.GetProperty("stoppedAt").GetProperty("action").GetString());
        Assert.False(data.GetProperty("gameResponseVerified").GetBoolean());
    }

    [Theory]
    [InlineData(false, "visualTimeout")]
    [InlineData(true, "captureUnavailable")]
    public void UnavailableFramesAndTimeoutsAreNeverEvidenceOfDisappearance(bool unavailable, string failure)
    {
        var report = Start(new WaitForImageAction { WaitForDisappear = true });
        report.StepStarted(9, 1);
        report.Finish(RunEnd.Failed, new TimeoutException(Secret, unavailable ? new VisualCaptureException(Secret) : null));
        var data = Read(report);
        Assert.Equal(failure, data.GetProperty("failure").GetString());
        Assert.False(data.GetProperty("steps")[0].GetProperty("visualGatePassed").GetBoolean());
        Assert.Equal(0, data.GetProperty("visualGatesPassed").GetInt32());
    }

    [Theory]
    [InlineData("ScheduleReached", "scheduleReached")]
    [InlineData("PausedMidAction", "pausedMidAction")]
    [InlineData("Stopped", "cancelled")]
    public void CleanRunnerReturnCannotOverwriteAnEarlyStop(string signal, string expected)
    {
        var report = Start(new DragAction());
        report.StepStarted(4, 1);
        report.Signal(Enum.Parse<RunSignal>(signal));
        report.Signal(RunSignal.InputSubmitted);
        report.Finish(RunEnd.Completed);
        var data = Read(report);
        Assert.Equal(expected, data.GetProperty("status").GetString());
        Assert.Equal(expected, data.GetProperty("steps")[0].GetProperty("status").GetString());
        Assert.Equal(0, data.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.True(data.GetProperty("partialInputPossible").GetBoolean());
        Assert.False(data.TryGetProperty("failure", out _));
        Assert.Equal(4, data.GetProperty("stoppedAt").GetProperty("iteration").GetInt32());
    }

    [Theory]
    [InlineData(false, "interrupted")]
    [InlineData(true, "pausedMidAction")]
    public void InterruptedGestureIsDistinguishedFromACompletedHold(bool manual, string expected)
    {
        var report = Start(new KeyHoldAction());
        report.StepStarted(1, 1);
        report.Finish(RunEnd.Failed, new GameInputInterruptedException(manual));
        Assert.Equal(expected, Read(report).GetProperty("status").GetString());
    }

    [Fact]
    public void SelectedRangeReportsTheActualRootAndExpandedStepForNestedCalls()
    {
        var functions = Functions();
        AutomationAction[] workflow = [new WaitAction(), new WaitAction { Enabled = false },
            new CallFunctionAction { FunctionName = "Outer", DelayBefore = 20 }, new WaitAction()];
        var report = new RunReportRecorder(RunReportScope.FromSelection, PlaybackModes.GameForeground, Target(), false);
        var plan = WorkflowFunctionExpander.Plan(report.TrackRows(workflow.Skip(2), 3), functions);
        report.SetPlan(plan, workflow);
        Assert.IsType<TypeTextAction>(plan.Steps[3]);
        report.EnterPhase(RunPhase.Playback);
        report.StepStarted(49, 4);
        report.Finish(RunEnd.Failed, new InvalidOperationException(Secret));
        var data = Read(report);
        var spot = data.GetProperty("stoppedAt");
        Assert.Equal(49, spot.GetProperty("iteration").GetInt64());
        Assert.Equal(4, spot.GetProperty("step").GetInt32());
        Assert.Equal(3, spot.GetProperty("sourceRow").GetInt32());
        Assert.True(spot.GetProperty("viaCall").GetBoolean());
        Assert.Equal(4, spot.GetProperty("callStep").GetInt32());
        Assert.Equal("text", spot.GetProperty("action").GetString());
        Assert.DoesNotContain(Secret, report.ToJson());
    }

    [Fact]
    public void MissingNestedCallMarksTheSourceRowEvenWhenThePlannerCannotReturnAPlan()
    {
        var functions = Functions();
        functions[0].Actions.Add(new CallFunctionAction { FunctionName = Secret + "Missing" });
        var report = new RunReportRecorder(RunReportScope.Selected, PlaybackModes.Win32Messages, null, false);
        var error = Assert.Throws<InvalidOperationException>(() => WorkflowFunctionExpander.Plan(
            report.TrackRows([new CallFunctionAction { FunctionName = "Outer" }], 81), functions));
        Assert.Contains(Secret, error.Message);
        report.Finish(RunEnd.Failed, error);
        var data = Read(report);
        var spot = data.GetProperty("stoppedAt");
        Assert.Equal("preflightFailed", data.GetProperty("failure").GetString());
        Assert.Equal(81, spot.GetProperty("sourceRow").GetInt32());
        Assert.True(spot.GetProperty("viaCall").GetBoolean());
        Assert.False(spot.TryGetProperty("step", out _));
        Assert.DoesNotContain(Secret, report.ToJson());
    }

    [Fact]
    public void FailedPreflightMapsToANestedActionWithoutParsingTheError()
    {
        var report = new RunReportRecorder(RunReportScope.Check, PlaybackModes.Automatic, Target(), false);
        AutomationAction[] rows = [new WaitAction { Enabled = false }, new CallFunctionAction { FunctionName = "Outer" }];
        report.SetPlan(WorkflowFunctionExpander.Plan(report.TrackRows(rows), Functions()), rows);
        var error = new InvalidOperationException(Secret + " 8988");
        Assert.Same(error, RunReportRecorder.AtStep(error, 3));
        report.Finish(RunEnd.Failed, error);
        var data = Read(report);
        var position = data.GetProperty("stoppedAt");
        Assert.Equal("invalidStep", data.GetProperty("failure").GetString());
        Assert.Equal(2, position.GetProperty("sourceRow").GetInt32());
        Assert.Equal(3, position.GetProperty("step").GetInt32());
        Assert.Equal("text", position.GetProperty("action").GetString());
        Assert.False(position.TryGetProperty("iteration", out _));
        Assert.Empty(data.GetProperty("steps").EnumerateArray());
        Assert.DoesNotContain(Secret, report.ToJson());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckAndPreviewCannotClaimDelivery(bool preview)
    {
        var report = new RunReportRecorder(RunReportScope.Check, PlaybackModes.Automatic, Target(), preview);
        AutomationAction[] rows = [new KeyPressAction()];
        report.SetPlan(WorkflowFunctionExpander.Plan(rows, []), rows);
        report.EnterPhase(RunPhase.ClientPreflight);
        report.BoundsChecked();
        report.EnterPhase(RunPhase.Playback);
        report.StepStarted(1, 1);
        report.Signal(RunSignal.InputSubmitted);
        report.Finish(RunEnd.Checked);
        var data = Read(report);
        Assert.Equal("checked", data.GetProperty("status").GetString());
        Assert.Equal(!preview, data.GetProperty("liveBoundsChecked").GetBoolean());
        Assert.Equal(1, data.GetProperty("plannedSteps").GetInt32());
        Assert.Equal(0, data.GetProperty("stepsStarted").GetInt32());
        Assert.False(data.GetProperty("partialInputPossible").GetBoolean());
        Assert.False(data.TryGetProperty("steamLaunchRequested", out _));
    }

    [Theory]
    [InlineData(true, "cancelled", null)]
    [InlineData(false, "failed", "attachTimeout")]
    public void UserCancellationAndAnAttachTimeoutAreSeparate(bool cancelled, string expected, string? failure)
    {
        var report = new RunReportRecorder(RunReportScope.Workflow, PlaybackModes.GameForeground, Target(), false);
        report.EnterPhase(RunPhase.Attach);
        if (cancelled) report.Finish(RunEnd.Cancelled, new OperationCanceledException(Secret));
        else report.Finish(RunEnd.Failed, new TimeoutException(Secret));
        var data = Read(report);
        Assert.Equal("attach", data.GetProperty("endPhase").GetString());
        Assert.Equal(expected, data.GetProperty("status").GetString());
        Assert.Equal(failure, data.TryGetProperty("failure", out var fault) ? fault.GetString() : null);
        Assert.False(data.TryGetProperty("steamLaunchRequested", out _));
    }

    [Fact]
    public void RingDropsOldRowsButKeepsTotalsAndTheLastUnfinishedStep()
    {
        var clock = new Clock();
        var report = Start(new KeyPressAction(), clock);
        const long first = (long)int.MaxValue + 1;
        for (int i = 0; i < 10000; i++)
        {
            report.StepStarted(first + i, 1);
            clock.Advance(5);
            if (i < 9999) report.Signal(RunSignal.InputSubmitted);
        }
        report.Finish(RunEnd.Cancelled);
        var json = report.ToJson();
        var data = Read(report);
        var steps = data.GetProperty("steps");
        Assert.Equal(300, steps.GetArrayLength());
        Assert.Equal(9700, data.GetProperty("omittedSteps").GetInt32());
        Assert.Equal(9999, data.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.Equal(10000, data.GetProperty("stepsStarted").GetInt32());
        Assert.Equal(first + 9700, steps[0].GetProperty("position").GetProperty("iteration").GetInt64());
        Assert.Equal(first + 9999, data.GetProperty("stoppedAt").GetProperty("iteration").GetInt64());
        Assert.Equal("cancelled", steps[299].GetProperty("status").GetString());
        Assert.Equal(50000, data.GetProperty("elapsedMs").GetInt64());
        Assert.InRange(json.Length, 100, 180000);
        clock.Advance(10000);
        report.StepStarted(1, 1);
        report.Signal(RunSignal.InputSubmitted);
        report.Finish(RunEnd.Completed);
        Assert.Equal(json, report.ToJson());
    }

    [Fact]
    public void RedactionIsAnAllowListEvenForUnknownActionsAndUntrustedExceptions()
    {
        var path = $@"C:\Users\{Secret}\private.png";
        var bytes = Encoding.UTF8.GetBytes(Secret);
        var actionId = Guid.NewGuid();
        AutomationAction[] rows = [
            new TypeTextAction { Id = actionId, Text = path, Note = Secret },
            new KeyPressAction { KeyName = Secret },
            new DragAction { HeldKeys = Secret, KeyChanges = [new DragKeyChange(12, Secret)] },
            new ClickImageAction { TemplateName = path, TemplatePng = bytes },
            new ClickColorAction { ColorHex = "#D8EE80" },
            new UnknownAction()
        ];
        var report = new RunReportRecorder(RunReportScope.Workflow, Secret, Target(), false);
        report.SetPlan(new WorkflowPlan(rows, rows), rows);
        report.EnterPhase(RunPhase.Playback);
        for (var i = 0; i < rows.Length; i++) report.StepStarted(1, i + 1);
        var error = new InvalidOperationException(path) { Source = Secret, HelpLink = Secret };
        error.Data["text"] = Secret;
        report.Finish(RunEnd.Failed, error);
        var json = report.ToJson();
        foreach (var forbidden in new[] { Secret, "Users", "private.png", Convert.ToBase64String(bytes), actionId.ToString(),
            "3987654321", "81023564", "839177129", "D8EE80", "className", "keyName", "processId", "appId", "stackTrace" })
            Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("unspecified", Read(report).GetProperty("mode").GetString());
        Assert.Equal("unknown", Read(report).GetProperty("stoppedAt").GetProperty("action").GetString());
    }

    [Fact]
    public void JsonContractCannotContainFreeTextBlobsOrArbitraryProjectObjects()
    {
        // Guard future schema edits, including fields whose value is null in this test's other examples.
        var recorder = typeof(RunReportRecorder);
        var snapshot = recorder.GetNestedType("Snapshot", BindingFlags.NonPublic);
        Assert.NotNull(snapshot);
        var visited = new HashSet<Type>();
        Check(snapshot);
        void Check(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!visited.Add(type)) return;
            if (type == typeof(int) || type == typeof(long) || type == typeof(bool) || type.IsEnum) return;
            if (type.IsArray) { Check(type.GetElementType()!); return; }
            Assert.True(type.DeclaringType == recorder, $"Unsafe export type {type}.");
            foreach (var field in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                Check(field.PropertyType);
        }
    }

    [Fact]
    public void UntrustedExceptionGettersAreNeverInvoked()
    {
        var report = Start(new WaitAction());
        report.StepStarted(1, 1);
        report.Finish(RunEnd.Failed, new UntrustedException());
        Assert.Equal("playbackFailed", Read(report).GetProperty("failure").GetString());
    }

    [Fact]
    public void ExplicitRuntimeIndexKeepsIterationAndDoesNotTurnATimeoutIntoAValidationError()
    {
        var report = Start(new WaitForColorAction());
        report.StepStarted(73, 1);
        report.Finish(RunEnd.Failed, new TimeoutException(Secret), failedStep: 1);
        var data = Read(report);
        Assert.Equal("visualTimeout", data.GetProperty("failure").GetString());
        Assert.Equal(73, data.GetProperty("stoppedAt").GetProperty("iteration").GetInt32());
    }

    [Fact]
    public void OrdinaryWindowChecksHaveNoSteamOrPreviewSideEffects()
    {
        var report = new RunReportRecorder(RunReportScope.Workflow, PlaybackModes.Win32Messages,
            new WindowTarget { WindowTitle = Secret, ProcessName = Secret }, false);
        report.EnterPhase(RunPhase.Attach);
        report.SteamAttached(true);
        report.EnterPhase(RunPhase.ClientPreflight);
        report.BoundsChecked();
        report.Finish(RunEnd.Failed, new InvalidOperationException(Secret));
        var data = Read(report);
        Assert.Equal("window", data.GetProperty("target").GetString());
        Assert.Equal("clientPreflightFailed", data.GetProperty("failure").GetString());
        Assert.False(data.TryGetProperty("steamLaunchRequested", out _));
        Assert.True(data.GetProperty("liveBoundsChecked").GetBoolean());
        Assert.DoesNotContain(Secret, report.ToJson());
    }

    [Fact]
    public void FinishingDeliveryDoesNotProveThatTheGameReacted()
    {
        var report = Start(new TypeTextAction { Text = Secret });
        report.StepStarted(1, 1);
        report.Signal(RunSignal.InputSubmitted);
        report.Finish(RunEnd.Completed);
        var data = Read(report);
        Assert.Equal(1, data.GetProperty("inputStepsSubmitted").GetInt32());
        Assert.False(data.GetProperty("partialInputPossible").GetBoolean());
        Assert.False(data.GetProperty("gameResponseVerified").GetBoolean());
        Assert.DoesNotContain(Secret, report.ToJson());
    }

    [Fact]
    public async Task OnlyManualExportWritesACompletedReportAndAConflictLeavesOldDataIntact()
    {
        var root = Directory.CreateTempSubdirectory("studio-report-");
        var path = Path.Combine(root.FullName, "report.json");
        try
        {
            var report = Start(new WaitAction());
            Assert.False(report.IsFinished);
            await Assert.ThrowsAsync<InvalidOperationException>(() => report.SaveAsync(path));
            report.StepStarted(1, 1);
            report.Signal(RunSignal.WaitCompleted);
            report.Finish(RunEnd.Completed);
            Assert.True(report.IsFinished);
            await Assert.ThrowsAsync<ArgumentException>(() => report.SaveAsync(path + ".txt"));
            await Assert.ThrowsAsync<ArgumentException>(() => report.SaveAsync(path + ":hidden.json"));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => report.SaveAsync(path, cancel.Token));
            Assert.Empty(root.GetFiles());
            await File.WriteAllTextAsync(path, Secret);
            await Assert.ThrowsAnyAsync<IOException>(() => report.SaveAsync(path));
            Assert.Equal(Secret, await File.ReadAllTextAsync(path));
            Assert.Single(root.GetFiles());
            await report.SaveAsync(path, overwrite: true);
            Assert.Equal(report.ToJson(), await File.ReadAllTextAsync(path));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => report.SaveAsync(path, cancel.Token, overwrite: true));
            Assert.Equal(report.ToJson(), await File.ReadAllTextAsync(path));
            Assert.Single(root.GetFiles());
        }
        finally
        {
            File.Delete(path);
            root.Delete();
        }
    }

    private static AutomationFunction[] Functions() =>
    [
        new() { Name = "Outer", Actions = [new WaitAction(), new CallFunctionAction { FunctionName = Secret, DelayBefore = 10 }] },
        new() { Name = Secret, Actions = [new WaitAction { Enabled = false }, new TypeTextAction { Text = Secret }, new KeyPressAction()] }
    ];

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ticks;
        internal void Advance(long milliseconds) => _ticks += milliseconds;
    }

    private sealed class UnknownAction : AutomationAction
    {
        public override string ActionType => throw new InvalidOperationException("Do not read display strings.");
        public override string Summary => throw new InvalidOperationException("Do not read display strings.");
        public override AutomationAction Clone() => throw new InvalidOperationException("Do not copy project content.");
    }

    private sealed class UntrustedException : Exception
    {
        public override System.Collections.IDictionary Data => throw new InvalidOperationException(Secret);
        public override string Message => throw new InvalidOperationException(Secret);
        public override string? StackTrace => throw new InvalidOperationException(Secret);
    }
}
