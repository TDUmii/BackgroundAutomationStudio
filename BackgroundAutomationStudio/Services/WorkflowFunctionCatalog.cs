using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Consistent binding for saved IDs, name-only DSL calls and in-progress renames.</summary>
public sealed class WorkflowFunctionCatalog
{
    private readonly Dictionary<Guid, AutomationFunction> _byId = [];
    private readonly Dictionary<string, AutomationFunction> _byName = new(StringComparer.OrdinalIgnoreCase);

    public WorkflowFunctionCatalog(IEnumerable<AutomationFunction> functions)
    {
        foreach (var function in functions)
        {
            if (function == null || string.IsNullOrWhiteSpace(function.Name) || function.Actions == null ||
                function.Id == Guid.Empty || !_byId.TryAdd(function.Id, function) ||
                !_byName.TryAdd(function.Name.Trim(), function))
                throw new InvalidOperationException(L("Each function must have a unique name and ID.", "Mỗi hàm cần có tên và mã riêng."));
        }
    }

    public AutomationFunction? Resolve(CallFunctionAction call) =>
        _byId.GetValueOrDefault(call.FunctionId) ?? _byName.GetValueOrDefault(call.FunctionName);

    /// <summary>Checks the proposed graph first. Invalid edits leave live definitions and references unchanged.</summary>
    public static void ApplyEdit(AutomationProject project, AutomationFunction function, string name,
        IEnumerable<AutomationAction> actions)
    {
        if (!project.Functions.Contains(function))
            throw new InvalidOperationException(L("This function is no longer in the project.", "Hàm này không còn trong dự án."));
        var proposed = new AutomationFunction { Id = function.Id, Name = name?.Trim() ?? string.Empty, Actions = new(actions) };
        if (string.IsNullOrWhiteSpace(proposed.Name) || proposed.Actions.Count == 0)
            throw new InvalidOperationException(L("Provide a function name and at least one step.", "Hãy nhập tên hàm và ít nhất một bước."));

        var previousName = function.Name;
        var catalog = new WorkflowFunctionCatalog(project.Functions.Select(item => item == function ? proposed : item));
        // Existing callers may still use the previous DSL name. Include it while detecting
        // both direct and indirect recursion, without touching their observable properties.
        catalog._byName.TryAdd(previousName, proposed);
        _ = WorkflowFunctionExpander.ExpandWithCatalog([new CallFunctionAction { FunctionId = proposed.Id }], catalog);

        function.Name = proposed.Name;
        function.Actions = proposed.Actions;
        RefreshReferences(project, function, previousName);
    }

    public static int RefreshReferences(AutomationProject project, AutomationFunction renamed, string previousName)
    {
        var catalog = new WorkflowFunctionCatalog(project.Functions);
        catalog._byName.TryAdd(previousName, renamed);
        var changed = 0;
        foreach (var call in project.Actions.Concat(project.Functions.SelectMany(item => item.Actions)).OfType<CallFunctionAction>())
        {
            if (catalog.Resolve(call) != renamed || (call.FunctionId == renamed.Id && call.FunctionName == renamed.Name)) continue;
            call.FunctionId = renamed.Id;
            call.FunctionName = renamed.Name;
            changed++;
        }
        return changed;
    }

    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
