namespace BackgroundAutomationStudio.Models;

public sealed record ScriptError(int Line, string Message)
{
    /// <summary>One-based UTF-16 position in the original line, including indentation and directives.</summary>
    public int Column { get; init; } = 1;
    internal bool Vietnamese { get; init; }
    public override string ToString() => Vietnamese ? $"Dòng {Line}, cột {Column}: {Message}" : $"Line {Line}: {Message}";
}

public sealed class ScriptParseResult
{
    public List<AutomationAction> Actions { get; } = [];
    public List<ScriptError> Errors { get; } = [];
    public bool IsValid => Errors.Count == 0;
}
