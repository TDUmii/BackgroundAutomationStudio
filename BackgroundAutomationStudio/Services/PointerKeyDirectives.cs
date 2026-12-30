using System.Globalization;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Collect pointer directives for exactly one instruction. Never echo the raw chord or its payload.</summary>
internal sealed class PointerKeyDirectives(ScriptParseResult result, bool vi)
{
    private const string WithKeys = "# WITH_KEYS";
    private const string DragKeys = "# DRAG_KEYS";
    private const string DragPoint = "# DRAG_POINT";
    private string? _initial;
    private (int Line, int Column) _withAt;
    private readonly List<(DragKeyChange Change, int Line, int Column)> _changes = [];
    private readonly List<(DragWaypoint Point, int Line, int Column)> _points = [];

    public bool Read(ReadOnlySpan<char> raw, int line, int indent)
    {
        static bool Matches(ReadOnlySpan<char> text, string marker) =>
            text.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == marker.Length || char.IsWhiteSpace(text[marker.Length]));
        if (Matches(raw, DragPoint))
        {
            ReadWaypoint(raw, line, indent);
            return true;
        }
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

    private void ReadWaypoint(ReadOnlySpan<char> raw, int line, int indent)
    {
        if (_points.Count >= DragPath.MaximumWaypoints)
        {
            Error(line, indent + 1, ScriptIssue.DragPointLimit);
            return;
        }
        var fields = raw[DragPoint.Length..];
        Span<int> values = stackalloc int[3];
        for (var i = 0; i < values.Length; i++)
        {
            fields = fields.TrimStart();
            var column = indent + raw.Length - fields.Length + 1;
            var end = fields.IndexOfAny(' ', '\t');
            if (end < 0) end = fields.Length;
            if (!int.TryParse(fields[..end], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
            {
                Error(line, column, ScriptIssue.DragPointArguments);
                return;
            }
            if (i == 0 && (values[0] <= 0 || _points.Count > 0 && values[0] <= _points[^1].Point.AtMilliseconds))
            {
                Error(line, column, ScriptIssue.DragPointTime);
                return;
            }
            fields = fields[end..];
        }
        if (!fields.TrimStart().IsEmpty)
        {
            Error(line, indent + raw.Length - fields.TrimStart().Length + 1, ScriptIssue.DragPointArguments);
            return;
        }
        _points.Add((new DragWaypoint(values[0], values[1], values[2]), line, indent + 1));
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
            if (_points.Count != 0)
            {
                if (action is not DragAction path)
                    Error(_points[0].Line, _points[0].Column, ScriptIssue.DragPointRequired);
                else
                {
                    foreach (var (point, line, column) in _points)
                        if (point.AtMilliseconds >= path.Milliseconds) Error(line, column, ScriptIssue.DragPointTime);
                    path.Waypoints = _points.Select(item => item.Point).ToArray();
                }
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
        _points.Clear();
    }

    public static void Write(GamePointerAction pointer, List<string> lines)
    {
        if (pointer.HeldKeys != null) lines.Add($"{WithKeys} {KeyNames.NormalizeChord(pointer.HeldKeys)}");
        if (pointer.ContinueKeys) lines.Add("# CONTINUE_KEYS");
        if (pointer is DragAction { Waypoints: { } points })
            foreach (var point in points)
                lines.Add(FormattableString.Invariant($"{DragPoint} {point.AtMilliseconds} {point.ClientX} {point.ClientY}"));
        if (pointer is not DragAction { KeyChanges: { } changes }) return;
        foreach (var change in changes)
            lines.Add($"{DragKeys} {change.AtMilliseconds} {(change.Keys == null ? "NONE" : KeyNames.NormalizeChord(change.Keys))}");
    }

    private void Error(int line, int column, ScriptIssue issue) =>
        result.Errors.Add(ScriptDiagnosticText.Create(line, column, issue, vi));
}
