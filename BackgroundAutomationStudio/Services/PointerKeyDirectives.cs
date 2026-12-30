using System.Globalization;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Collect pointer directives for exactly one instruction. Never echo the raw chord or its payload.</summary>
internal sealed class PointerKeyDirectives(ScriptParseResult result, bool vi)
{
    private const string WithKeys = "# WITH_KEYS";
    private const string DragKeys = "# DRAG_KEYS";
    private string? _initial;
    private (int Line, int Column) _withAt;
    private readonly List<(DragKeyChange Change, int Line, int Column)> _changes = [];

    public bool Read(ReadOnlySpan<char> raw, int line, int indent)
    {
        static bool Matches(ReadOnlySpan<char> text, string marker) =>
            text.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == marker.Length || char.IsWhiteSpace(text[marker.Length]));
        var initial = Matches(raw, WithKeys);
        if (!initial && !Matches(raw, DragKeys)) return false;
        var column = indent + 1;
        var args = raw[(initial ? WithKeys.Length : DragKeys.Length)..].TrimStart();
        var at = 0;
        if (!initial)
        {
            var split = args.IndexOfAny(' ', '\t');
            if (split <= 0 || !int.TryParse(args[..split], NumberStyles.None, CultureInfo.InvariantCulture, out at) ||
                at <= 0 || _changes.Count != 0 && at <= _changes[^1].Change.AtMilliseconds ||
                _changes.Count >= ProjectIntegrity.MaximumActions)
            {
                Error(line, column + raw.Length - args.Length, ScriptIssue.DragKeyTime);
                return true;
            }
            args = args[split..].TrimStart();
        }
        var clear = !initial && args.Equals("NONE", StringComparison.OrdinalIgnoreCase);
        if (!clear && (args.IsEmpty || args.Length > PointerKeyRules.MaxChordCharacters || !KeyNames.IsSupported(args.ToString())))
        {
            Error(line, column + raw.Length - args.Length, ScriptIssue.PointerKeys);
            return true;
        }
        var keys = clear ? null : KeyNames.NormalizeChord(args.ToString());
        if (!initial) _changes.Add((new DragKeyChange(at, keys), line, column));
        else if (_initial != null) Error(line, column, ScriptIssue.DuplicatePointerKeys);
        else { _initial = keys; _withAt = (line, column); }
        return true;
    }

    public void Apply(AutomationAction? action, bool invalidStatement = false)
    {
        if (!invalidStatement)
        {
            if (_initial != null)
            {
                if (action is GamePointerAction pointer) pointer.HeldKeys = _initial;
                else Error(_withAt.Line, _withAt.Column, ScriptIssue.PointerStepRequired);
            }
            if (_changes.Count > 0)
            {
                if (action is not DragAction drag)
                    Error(_changes[0].Line, _changes[0].Column, ScriptIssue.DragStepRequired);
                else
                {
                    var held = PointerKeyRules.Resolve(_initial);
                    foreach (var (change, line, column) in _changes)
                    {
                        var next = PointerKeyRules.Resolve(change.Keys);
                        if (change.AtMilliseconds >= drag.Milliseconds) Error(line, column, ScriptIssue.DragKeyTime);
                        else if (PointerKeyRules.Same(held, next)) Error(line, column, ScriptIssue.DragKeyUnchanged);
                        held = next;
                    }
                    drag.KeyChanges = _changes.Select(item => item.Change).ToArray();
                }
            }
        }
        _initial = null;
        _changes.Clear();
    }

    public static void Write(GamePointerAction pointer, List<string> lines)
    {
        if (pointer.HeldKeys != null) lines.Add($"{WithKeys} {KeyNames.NormalizeChord(pointer.HeldKeys)}");
        if (pointer.ContinueKeys) lines.Add("# CONTINUE_KEYS");
        if (pointer is not DragAction { KeyChanges: { } changes }) return;
        foreach (var change in changes)
            lines.Add($"{DragKeys} {change.AtMilliseconds} {(change.Keys == null ? "NONE" : KeyNames.NormalizeChord(change.Keys))}");
    }

    private void Error(int line, int column, ScriptIssue issue) =>
        result.Errors.Add(ScriptDiagnosticText.Create(line, column, issue, vi));
}
