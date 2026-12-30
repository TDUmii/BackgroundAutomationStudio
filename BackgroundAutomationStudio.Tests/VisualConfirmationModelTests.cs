using System.Text.Json;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualConfirmationModelTests
{
    private static VisualScanAction Create(int kind) => kind switch
    {
        0 => new WaitForColorAction(),
        1 => new ClickColorAction(),
        2 => new WaitForImageAction(),
        _ => new ClickImageAction()
    };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CloningScalingHistoryAndJsonKeepTheChosenEvidence(int kind)
    {
        var step = Create(kind);
        var target = new WindowTarget { ReferenceClientWidth = 800, ReferenceClientHeight = 600, ScaleToClient = true };
        var project = new AutomationProject { Target = target, Actions = [step] };
        var original = JsonSerializer.Serialize(project, ProjectService.JsonOptions);
        Assert.DoesNotContain("confirmations", original);
        var history = new WorkflowHistory();
        history.Reset(project);
        step.Confirmations = 3;
        Assert.True(history.Capture(project));
        Assert.Equal(3, Assert.IsAssignableFrom<VisualScanAction>(step.Clone()).Confirmations);
        Assert.Equal(3, Assert.IsAssignableFrom<VisualScanAction>(ClientGeometry.Adapt(step, target, 1600, 1200)).Confirmations);
        Assert.True(history.TryUndo(out var before));
        Assert.Equal(1, Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(before)).Confirmations);
        Assert.True(history.TryRedo(out var after));
        Assert.Equal(3, Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(after)).Confirmations);
        var json = JsonSerializer.Serialize(project, ProjectService.JsonOptions);
        Assert.Contains("\"confirmations\": 3", json);
        var copy = JsonSerializer.Deserialize<AutomationProject>(json, ProjectService.JsonOptions)!;
        Assert.Equal(3, Assert.IsAssignableFrom<VisualScanAction>(Assert.Single(copy.Actions)).Confirmations);
        step.Confirmations = 1;
        Assert.Equal(original, JsonSerializer.Serialize(project, ProjectService.JsonOptions));
    }

    [Fact]
    public void LocalizedSummaryAndFindRevealOnlyOptedInScans()
    {
        var action = new WaitForColorAction { Confirmations = 3 };
        AutomationAction[] rows = [new WaitForColorAction(), action, new ClickImageAction { Confirmations = 4 }];
        Assert.Contains("3 lần", ActionPresentation.Describe(action, true));
        Assert.Contains("3 checks", ActionPresentation.Describe(action, false));
        Assert.Equal([1], WorkflowFind.Search("3 lan lien tiep", rows, []).Rows);
        Assert.Equal([1, 2], WorkflowFind.Search("confirm", rows, []).Rows);
        Assert.Equal([2], WorkflowFind.Search("confirm 4", rows, []).Rows);
    }

    [Fact]
    public void EditorChoicesAndValidatorUseTheSameRange()
    {
        Assert.Equal([1, 2, 3, 4, 5], ActionEditorWindow.ConfirmationChoices);
        foreach (var count in ActionEditorWindow.ConfirmationChoices)
            VisualConfirmation.Validate(new ClickColorAction { Confirmations = count });
    }

    [Theory]
    [InlineData(0, 5000, 100)]
    [InlineData(6, 5000, 100)]
    [InlineData(5, 400, 100)]
    [InlineData(3, 0, 150)]
    [InlineData(2, 100, 100)]
    public void InvalidCountsAndInsufficientTimeAreRejectedBeforePlayback(int count, int timeout, int poll)
    {
        var action = new ClickColorAction
        {
            Confirmations = count, TimeoutMilliseconds = timeout, PollIntervalMilliseconds = poll
        };
        Assert.Equal(count, action.Confirmations);
        Assert.Throws<InvalidOperationException>(() => VisualConfirmation.Validate(action));
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([new WaitAction(), action], null, null));
    }

    [Fact]
    public void LegacySingleScanMayHaveNoTimeoutAndHeldWaitMayNotDelayRelease()
    {
        VisualConfirmation.Validate(new WaitForColorAction { Confirmations = 1, TimeoutMilliseconds = 0 });
        VisualConfirmation.Validate(new ClickColorAction { Confirmations = 5, TimeoutMilliseconds = 401, PollIntervalMilliseconds = 100 });
        VisualConfirmation.Validate(new WaitForImageAction { Confirmations = 1, HoldKeys = "RIGHT" });
        Assert.Throws<InvalidOperationException>(() =>
            VisualConfirmation.Validate(new WaitForImageAction { Confirmations = 2, HoldKeys = "RIGHT" }));
        Assert.Throws<InvalidOperationException>(() =>
            VisualConfirmation.Validate(new WaitForColorAction { Confirmations = 2, HoldKeys = "W" }));
    }
}
