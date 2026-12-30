using System.Globalization;
using System.Text;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Matches only visible workflow rows. No script, expanded CALL body, summary or template is read.</summary>
internal static class WorkflowFind
{
    internal readonly record struct Result(int[] Rows, bool InvalidRow = false)
    {
        // A negative BinarySearch result encodes the insertion point between hits.
        internal int Move(int selected, int steps)
        {
            if (Rows.Length == 0 || steps == 0) return -1;
            var index = Array.BinarySearch(Rows, selected);
            var start = index >= 0 ? index : ~index - (steps > 0 ? 1 : 0);
            var next = ((long)start + steps) % Rows.Length;
            return Rows[(int)(next < 0 ? next + Rows.Length : next)];
        }
    }

    internal static Result Search(string query, IReadOnlyList<AutomationAction> rows,
        IReadOnlyList<AutomationFunction> functions, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var term = query.Trim();
        if (term.Length == 0 || CultureInfo.InvariantCulture.CompareInfo.Compare(term, "", Options) == 0) return new([]);
        if (term[0] == '#')
        {
            // Never silently clamp a bad row. A six-digit numeric color can also be
            // searched without '#' when the same number is a valid one-based row.
            if (term.Length > 1 && term[1] is >= '1' and <= '9' && term.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 &&
                int.TryParse(term.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= rows.Count)
                return new([number - 1]);
            if (term.Length != 7 || !term.Skip(1).All(char.IsAsciiHexDigit)) return new([], InvalidRow: true);
        }

        var foldedTerm = FoldShort(term);
        if (foldedTerm.Length == 0) return new([]);
        term = FoldStroke(term);
        bool Contains(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (Ascii.IsValid(text)) return text.Contains(foldedTerm, StringComparison.OrdinalIgnoreCase);
            if (text.Length <= 512) return FoldShort(text).Contains(foldedTerm, StringComparison.OrdinalIgnoreCase);
            return CultureInfo.InvariantCulture.CompareInfo.IndexOf(FoldStroke(text), term, Options) >= 0;
        }

        var names = new Dictionary<Guid, string>();
        foreach (var function in functions)
        {
            token.ThrowIfCancellationRequested();
            if (function.Id != Guid.Empty) names.TryAdd(function.Id, function.Name);
        }
        var types = new Dictionary<string, bool>(StringComparer.Ordinal);
        var matches = new List<int>();
        for (var i = 0; i < rows.Count; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            var row = rows[i];
            var type = row.ActionType;
            if (!types.TryGetValue(type, out var hit))
                types[type] = hit = Contains(type) || Contains(OtherLabels(type));
            if (hit || Contains(row.Note) || MatchesValue(row)) matches.Add(i);
        }
        token.ThrowIfCancellationRequested();
        return new(matches.ToArray());

        bool MatchesValue(AutomationAction row)
        {
            // Explicit allow-list. TypeTextAction.Text and ImageScanAction.TemplateName
            // can contain private data. Summary and ToString() are not search fields.
            if (row is IVisualKeyWait visual && Contains(visual.HoldKeys)) return true;
            if (row is VisualScanAction { Confirmations: > 1 } scan &&
                Contains($"CONFIRM {scan.Confirmations} · {scan.Confirmations} checks · {scan.Confirmations} lần liên tiếp")) return true;
            switch (row)
            {
                case KeyPressAction key: return Contains(key.KeyName);
                case KeyHoldAction hold: return Contains(hold.KeyName);
                case ColorScanAction color: return Contains(color.ColorHex);
                case CallFunctionAction call:
                    return Contains(call.FunctionName) || Contains(names.GetValueOrDefault(call.FunctionId));
                case GamePointerAction pointer:
                    if (Contains(pointer.HeldKeys)) return true;
                    if (pointer is DragAction { IsStationary: true } && Contains("Hold left button · Giữ chuột trái")) return true;
                    if (pointer is DragAction { KeyChanges: { } changes })
                        foreach (var change in changes)
                        {
                            token.ThrowIfCancellationRequested();
                            if (Contains(change.Keys)) return true;
                        }
                    break;
            }
            return false;
        }
    }

    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
    private static string FoldStroke(string text) => text.Replace('đ', 'd').Replace('Đ', 'D');

    private static string FoldShort(string text)
    {
        if (Ascii.IsValid(text)) return text;
        string decomposed;
        try { decomposed = text.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { return FoldStroke(text); } // A pending UTF-16 surrogate while typing.
        Span<char> result = decomposed.Length <= 1536 ? stackalloc char[decomposed.Length] : new char[decomposed.Length];
        var length = 0;
        foreach (var ch in decomposed)
        {
            if (char.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            result[length++] = ch switch { 'đ' => 'd', 'Đ' => 'D', _ => ch };
        }
        return new string(result[..length]);
    }

    // Search either UI language without switching global application resources.
    // Most English captions already match ActionType.
    private static string OtherLabels(string type) => type switch
    {
        "Click" => "Nhấp trái", "Right Click" => "Nhấp phải", "Double Click" => "Nhấp đúp",
        "Drag" => "Kéo chuột", "Scroll" => "Cuộn chuột · Mouse scroll", "Move Pointer" => "Di chuyển con trỏ",
        "Type Text" => "Nhập văn bản", "Key Press" => "Nhấn phím", "Hold Key" => "Giữ phím",
        "Wait" => "Chờ", "Call Function" => "Gọi hàm",
        "Wait for Image" => "Chờ hình ảnh", "Wait for Color" => "Chờ màu",
        "Click Image" => "Nhấp hình ảnh khớp · Click matched image",
        "Click Color" => "Nhấp màu khớp · Click matched color",
        _ => ""
    };
}
