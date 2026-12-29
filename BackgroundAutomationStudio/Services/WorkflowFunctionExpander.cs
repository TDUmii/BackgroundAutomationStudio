using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed record WorkflowPlan(IReadOnlyList<AutomationAction> Steps, IReadOnlyList<AutomationAction> SourceRows);

public static class WorkflowFunctionExpander
{
    // Limit traversal as well as output. A DAG of CALLs can do exponential work while
    // emitting no actions at all when its leaves are empty or disabled.
    internal const int MaximumVisitedSteps = 250_000;

    public static IReadOnlyList<AutomationAction> Expand(IEnumerable<AutomationAction> actions, IEnumerable<AutomationFunction> functions) =>
        ExpandWithCatalog(actions, new WorkflowFunctionCatalog(functions));

    public static WorkflowPlan Plan(IEnumerable<AutomationAction> actions, IEnumerable<AutomationFunction> functions)
    {
        var catalog = new WorkflowFunctionCatalog(functions);
        var steps = new PlaybackSteps();
        var rows = new List<AutomationAction>();
        var remaining = MaximumVisitedSteps;
        var stack = new HashSet<Guid>();
        foreach (var row in actions)
        {
            ExpandInto([row], catalog, steps, stack, ref remaining);
            while (rows.Count < steps.Count) rows.Add(row);
        }
        return new WorkflowPlan(steps, rows);
    }

    internal static IReadOnlyList<AutomationAction> ExpandWithCatalog(IEnumerable<AutomationAction> actions, WorkflowFunctionCatalog catalog)
    {
        var output = new PlaybackSteps();
        var remaining = MaximumVisitedSteps;
        ExpandInto(actions, catalog, output, [], ref remaining);
        return output;
    }

    private static void ExpandInto(IEnumerable<AutomationAction> actions, WorkflowFunctionCatalog catalog,
        PlaybackSteps output, HashSet<Guid> stack, ref int remaining)
    {
        if (stack.Count > 32) throw new InvalidOperationException("Function nesting is deeper than 32 levels.");
        foreach (var action in actions)
        {
            if (--remaining < 0) throw new InvalidOperationException(LocalizationService.Language == "vi"
                ? $"Quy trình vượt quá {MaximumVisitedSteps:N0} bước kể cả các lệnh CALL. Hãy dùng số lần lặp hoặc chia nhỏ quy trình."
                : $"Workflow exceeds {MaximumVisitedSteps:N0} steps including CALLs. Use the repeat schedule or split the workflow.");
            if (action == null) throw new InvalidOperationException("The workflow contains an empty step.");
            if (!action.Enabled) { output.BreakContinuity(); continue; }
            // Keep top-level instances intact so the editor can highlight the
            // exact row currently being executed. Function steps are expanded
            // below and do not have a top-level row to select.
            if (action is not CallFunctionAction call) { output.Add(action); continue; }
            // Even an empty CALL (including a nested one) separates keyboard gestures.
            output.BreakContinuity();
            if (call.DelayBefore > 0) output.Add(new WaitAction { Milliseconds = call.DelayBefore });
            var function = catalog.Resolve(call)
                ?? throw new InvalidOperationException($"Function \"{call.FunctionName}\" was not found.");
            if (!stack.Add(function.Id)) throw new InvalidOperationException($"Function cycle detected at \"{function.Name}\".");
            ExpandInto(function.Actions, catalog, output, stack, ref remaining);
            output.BreakContinuity();
            stack.Remove(function.Id);
        }
    }
}
