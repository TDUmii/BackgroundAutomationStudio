using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>One optional confirmation count, scoped to the next statement even if that statement fails.</summary>
internal struct ConfirmationDirective
{
    private const string Keyword = "CONFIRM";
    private int _line, _column, _valueColumn, _count;

    internal bool Read(ReadOnlySpan<char> raw, int line, int indent, ScriptParseResult result, bool vi)
    {
        var marker = raw[1..].TrimStart();
        if (!marker.StartsWith(Keyword, StringComparison.OrdinalIgnoreCase)) return false;
        var tail = marker[Keyword.Length..];
        // "# Confirmed by ..." is a comment. A joined number or separator such as
        // "# CONFIRM=2" is a malformed directive, never a silent one-frame scan.
        if (!tail.IsEmpty && char.IsLetter(tail[0])) return false;
        if (_line != 0)
        {
            result.Errors.Add(ScriptDiagnosticText.Create(line, indent + 1, ScriptIssue.DuplicateConfirm, vi));
            _count = 0;
            return true;
        }

        _line = line;
        _column = indent + 1;
        var args = tail.TrimStart();
        _valueColumn = _column + raw.Length - args.Length;
        if (tail.Length == args.Length || args.IsEmpty || args[0] - '0' is < 1 or > VisualConfirmation.Maximum)
            result.Errors.Add(ScriptDiagnosticText.Create(line, _valueColumn, ScriptIssue.ConfirmCount, vi));
        else if (!args[1..].TrimStart().IsEmpty)
        {
            var extra = args[1..].TrimStart();
            var column = char.IsWhiteSpace(args[1]) ? _column + raw.Length - extra.Length : _valueColumn;
            result.Errors.Add(ScriptDiagnosticText.Create(line, column, ScriptIssue.ConfirmCount, vi));
        }
        else _count = args[0] - '0';
        return true;
    }

    internal AutomationAction? Apply(AutomationAction? action, ScriptParseResult result, bool vi)
    {
        if (_line == 0) return action;
        var pending = this;
        this = default;
        if (action == null || pending._count == 0) return null;
        if (action is not VisualScanAction visual)
        {
            pending.RequireVisual(result, vi);
            return null;
        }
        visual.Confirmations = pending._count;
        try { VisualConfirmation.Validate(visual); }
        catch (InvalidOperationException)
        {
            result.Errors.Add(visual is IVisualKeyWait { HoldKeys: not null }
                ? ScriptDiagnosticText.Create(pending._line, pending._valueColumn, ScriptIssue.ConfirmHold, vi)
                : ScriptDiagnosticText.ConfirmationTimeout(pending._line, pending._valueColumn, visual, vi));
            return null;
        }
        return visual;
    }

    internal readonly void RequireVisual(ScriptParseResult result, bool vi)
    {
        if (_count != 0)
            result.Errors.Add(ScriptDiagnosticText.Create(_line, _column, ScriptIssue.ConfirmVisual, vi));
    }
}
