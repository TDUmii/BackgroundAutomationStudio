using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

/// <summary>Verify the editor's report against the separately observed six-step board.
/// The submitted input count on its own must never claim that the game reacted.</summary>
internal sealed class PracticeReport : IDisposable
{
    private readonly IRunSignalSource _signals;
    private readonly RunReportRecorder _report;
    private int _step;

    public PracticeReport(BackgroundAutomationRunner runner, AutomationProject project, string engine)
    {
        _signals = runner;
        _report = new(RunReportScope.Workflow, engine, project.Target, preview: false);
        var plan = WorkflowFunctionExpander.Plan(project.Actions, project.Functions);
        _report.SetPlan(plan, project.Actions);
        _report.EnterPhase(RunPhase.Playback);
        _signals.PlaybackSignal += _report.Signal;
    }

    public void Advance() => _report.StepStarted(1, ++_step);

    public void Verify()
    {
        _report.Finish(RunEnd.Completed);
        Require(_report.Totals is
        {
            End: RunEnd.Completed, Planned: 6, Started: 6, Submitted: 4, Matched: 4,
            PartialInput: false, Omitted: 0
        }, "report-step-totals");
        using var document = JsonDocument.Parse(_report.ToJson());
        var snapshot = document.RootElement;
        Require(snapshot.GetProperty("target").GetString() == "practice" &&
            !snapshot.GetProperty("gameResponseVerified").GetBoolean(), "report-target-and-scope");
        var steps = snapshot.GetProperty("steps").EnumerateArray().ToArray();
        Require(steps.Length == 6, "report-complete-history");
        for (var i = 0; i < steps.Length; i++)
        {
            var expected = i is 1 or 5 ? "visualGatePassed" : "inputSubmitted";
            var position = steps[i].GetProperty("position");
            Require(steps[i].GetProperty("status").GetString() == expected &&
                position.GetProperty("step").GetInt32() == i + 1 &&
                position.GetProperty("sourceRow").GetInt32() == i + 1, "report-step-position-and-status");
            var visual = steps[i].TryGetProperty("visualGatePassed", out var value);
            Require(visual == (i is 1 or 2 or 4 or 5) && (!visual || value.GetBoolean()), "report-gate-status");
        }
        Console.WriteLine("PASS report steps=6 submitted=4 matched=4 partial=false gameResponseVerified=false");
    }

    public void Dispose() => _signals.PlaybackSignal -= _report.Signal;
}
