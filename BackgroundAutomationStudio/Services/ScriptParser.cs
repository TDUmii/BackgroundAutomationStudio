using System.Globalization;
using System.Text;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed class ScriptParser
{
    public ScriptParseResult Parse(string? script) => Parse(script, LocalizationService.Language);

    internal ScriptParseResult Parse(string? script, string language)
    {
        var vi = string.Equals(language, "vi", StringComparison.OrdinalIgnoreCase);
        var result = new ScriptParseResult();
        var pointerKeys = new PointerKeyDirectives(result, vi);
        var confirmation = new ConfirmationDirective();
        var pendingNote = string.Empty;
        var pendingDelay = 0;
        var delayLine = 0;
        var delayColumn = 0;
        var continueLine = 0;
        var continueColumn = 0;
        var line = 0;
        Span<Field> fields = stackalloc Field[12]; // Largest grammar is CLICK_COLOR. Reuse per statement.
        foreach (var source in script.AsSpan().EnumerateLines())
        {
            line++;
            var trimmed = source.TrimStart();
            var first = source.Length - trimmed.Length;
            var raw = trimmed.TrimEnd();
            if (raw.IsEmpty) continue;
            if (raw.StartsWith("# NOTE ", StringComparison.OrdinalIgnoreCase))
            {
                pendingNote = raw[7..].Trim().ToString();
                continue;
            }
            if (raw.StartsWith("# DELAY ", StringComparison.OrdinalIgnoreCase) || raw.Equals("# DELAY", StringComparison.OrdinalIgnoreCase))
            {
                var duration = raw[7..].TrimStart();
                if (delayLine != 0)
                    result.Errors.Add(ScriptDiagnosticText.Create(line, first + 1, ScriptIssue.DuplicateDelay, vi));
                else if (!int.TryParse(duration, NumberStyles.None, CultureInfo.InvariantCulture, out pendingDelay))
                    result.Errors.Add(ScriptDiagnosticText.Create(line, first + raw.Length - duration.Length + 1, ScriptIssue.InvalidDelay, vi));
                else { delayLine = line; delayColumn = first + 1; }
                continue;
            }

            if (raw[0] == '#' && (confirmation.Read(raw, line, first, result, vi) || pointerKeys.Read(raw, line, first))) continue;
            const string marker = "# CONTINUE_KEYS";
            if (raw.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
                (raw.Length == marker.Length || char.IsWhiteSpace(raw[marker.Length])))
            {
                if (raw.Length != marker.Length)
                    result.Errors.Add(ScriptDiagnosticText.Create(line, first + raw.Length - raw[marker.Length..].TrimStart().Length + 1, ScriptIssue.ContinueArgument, vi));
                else if (continueLine != 0)
                    result.Errors.Add(ScriptDiagnosticText.Create(line, first + 1, ScriptIssue.DuplicateContinue, vi));
                else { continueLine = line; continueColumn = first + 1; }
                continue;
            }
            var disabled = raw.StartsWith("# DISABLED ", StringComparison.OrdinalIgnoreCase);
            if (raw[0] == '#' && !disabled) continue;
            if (disabled)
            {
                var content = raw[11..].TrimStart();
                first += raw.Length - content.Length;
                raw = content;
            }

            var statement = new Statement(raw, first, line, vi, result, fields);
            var action = statement.Read();
            pointerKeys.Apply(action, invalidStatement: action == null);
            action = confirmation.Apply(action, result, vi);
            if (action is not null)
            {
                action.Enabled = !disabled;
                action.Note = pendingNote;
                action.DelayBefore = pendingDelay;
                if (continueLine != 0)
                {
                    if (action is KeyHoldAction hold) hold.ContinueKeys = true;
                    else if (action is GamePointerAction { HeldKeys: not null } pointer) pointer.ContinueKeys = true;
                    else result.Errors.Add(ScriptDiagnosticText.Create(continueLine, continueColumn, ScriptIssue.ContinueRequiresHold, vi));
                }
                result.Actions.Add(action);
            }
            pendingNote = string.Empty;
            delayLine = pendingDelay = 0;
            continueLine = 0;
        }
        if (delayLine != 0) result.Errors.Add(ScriptDiagnosticText.Create(delayLine, delayColumn, ScriptIssue.MissingStep, vi));
        pointerKeys.Apply(null);
        confirmation.RequireVisual(result, vi);
        if (continueLine != 0) result.Errors.Add(ScriptDiagnosticText.Create(continueLine, continueColumn, ScriptIssue.ContinueRequiresHold, vi));
        return result;
    }

    public string Serialize(IEnumerable<AutomationAction> actions)
    {
        var lines = new List<string>();
        foreach (var action in actions)
        {
            // The delay belongs to this action, including when that action is disabled.
            if (action.DelayBefore > 0) lines.Add($"# DELAY {action.DelayBefore}");
            if (action is KeyHoldAction { ContinueKeys: true }) lines.Add("# CONTINUE_KEYS");
            if (action is GamePointerAction pointer) PointerKeyDirectives.Write(pointer, lines);
            if (action is VisualScanAction visual)
            {
                VisualConfirmation.Validate(visual);
                if (visual.Confirmations > 1) lines.Add($"# CONFIRM {visual.Confirmations}");
            }
            // Match EnumerateLines above, including FF, NEL and the Unicode line/paragraph
            // separators. No fragment of a note or bare token can become another command.
            if (!string.IsNullOrWhiteSpace(action.Note)) lines.Add($"# NOTE {action.Note.ReplaceLineEndings(" ")}");
            var line = action switch
            {
                ClickAction a => $"CLICK {a.ClientX} {a.ClientY}",
                RightClickAction a => $"RIGHT_CLICK {a.ClientX} {a.ClientY}",
                DoubleClickAction a => $"DOUBLE_CLICK {a.ClientX} {a.ClientY}",
                TypeTextAction a => $"TYPE \"{Escape(a.Text)}\"",
                KeyPressAction a => $"KEY {a.KeyName.ReplaceLineEndings(" ").ToUpperInvariant()}",
                KeyHoldAction a => $"HOLD {a.KeyName.ReplaceLineEndings(" ").ToUpperInvariant()} {a.Milliseconds}",
                DragAction a => $"DRAG {a.StartX} {a.StartY} {a.EndX} {a.EndY} {a.Milliseconds}",
                ScrollAction a => $"SCROLL {a.ClientX} {a.ClientY} {a.Delta}",
                MovePointerAction a => $"MOVE {a.ClientX} {a.ClientY}",
                CallFunctionAction a => $"CALL \"{Escape(a.FunctionName)}\"",
                WaitAction a => $"WAIT {a.Milliseconds}",
                WaitForImageAction a => $"WAIT_IMAGE {a.SimilarityPercent} {a.TimeoutMilliseconds} {a.PollIntervalMilliseconds} {(a.WaitForDisappear ? "DISAPPEAR" : "APPEAR")} {a.RegionX} {a.RegionY} {a.RegionWidth} {a.RegionHeight}{WaitKeys(a)} \"{Escape(a.TemplateName)}\" {Convert.ToBase64String(a.TemplatePng)}",
                ClickImageAction a => $"CLICK_IMAGE {a.SimilarityPercent} {a.TimeoutMilliseconds} {a.PollIntervalMilliseconds} {(a.RightClick ? "RIGHT" : "LEFT")} {a.OffsetX} {a.OffsetY} {a.RegionX} {a.RegionY} {a.RegionWidth} {a.RegionHeight} \"{Escape(a.TemplateName)}\" {Convert.ToBase64String(a.TemplatePng)}",
                WaitForColorAction a => $"WAIT_COLOR {a.ColorHex.ReplaceLineEndings(" ")} {a.Tolerance} {a.MinimumPixels} {a.TimeoutMilliseconds} {a.PollIntervalMilliseconds} {(a.WaitForDisappear ? "DISAPPEAR" : "APPEAR")} {a.RegionX} {a.RegionY} {a.RegionWidth} {a.RegionHeight}{WaitKeys(a)}",
                ClickColorAction a => $"CLICK_COLOR {a.ColorHex.ReplaceLineEndings(" ")} {a.Tolerance} {a.MinimumPixels} {a.TimeoutMilliseconds} {a.PollIntervalMilliseconds} {(a.RightClick ? "RIGHT" : "LEFT")} {a.OffsetX} {a.OffsetY} {a.RegionX} {a.RegionY} {a.RegionWidth} {a.RegionHeight}",
                _ => throw new InvalidOperationException(LocalizationService.Language == "vi"
                    ? $"Chưa hỗ trợ thao tác {action.GetType().Name}." : $"Unsupported action {action.GetType().Name}.")
            };
            lines.Add(action.Enabled ? line : $"# DISABLED {line}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string WaitKeys(AutomationAction action)
    {
        if (action is not IVisualKeyWait { HoldKeys: { } chord }) return string.Empty;
        VisualKeyWait.Validate(action);
        return $" HOLD {KeyNames.NormalizeChord(chord)}";
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\f", "\\f")
        .Replace("\u0085", "\\u0085").Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029");

    /// <summary>Token positions refer to the original source, not normalized whitespace or decoded strings.</summary>
    private readonly record struct Field(int Start, int Length);

    private ref struct Statement
    {
        private readonly ReadOnlySpan<char> text;
        private readonly int indent;
        private readonly int line;
        private readonly bool vietnamese;
        private readonly ScriptParseResult result;
        private readonly Span<Field> _fields;
        private int _cursor;

        internal Statement(ReadOnlySpan<char> source, int first, int lineNumber, bool vi, ScriptParseResult output, Span<Field> fields)
        {
            text = source;
            indent = first;
            line = lineNumber;
            vietnamese = vi;
            result = output;
            _fields = fields;
        }

        private ReadOnlySpan<char> FieldText(int index) => text.Slice(_fields[index].Start, _fields[index].Length);

        private AutomationAction? Fail(ScriptIssue issue, int position, ReadOnlySpan<char> identifier = default)
        {
            result.Errors.Add(ScriptDiagnosticText.Create(line, indent + position + 1, issue, vietnamese, identifier));
            return null;
        }

        private AutomationAction? InvalidField(ScriptIssue issue, int field) => Fail(issue, _fields[field].Start);

        private void SkipSpace()
        {
            while (_cursor < text.Length && char.IsWhiteSpace(text[_cursor])) _cursor++;
        }

        private Field Word()
        {
            var start = _cursor;
            while (_cursor < text.Length && !char.IsWhiteSpace(text[_cursor])) _cursor++;
            var field = new Field(start, _cursor - start);
            SkipSpace();
            return field;
        }

        private bool Fields(int count, ScriptIssue issue, bool allowTail = false)
        {
            for (var i = 0; i < count; i++)
            {
                _fields[i] = Word();
                if (_fields[i].Length != 0) continue;
                Fail(issue, _cursor);
                return false;
            }
            if (allowTail || _cursor == text.Length) return true;
            Fail(issue, _cursor);
            return false;
        }

        private static bool Number(ReadOnlySpan<char> source, out int value) =>
            int.TryParse(source, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

        internal AutomationAction? Read()
        {
            var token = Word();
            var name = text.Slice(token.Start, token.Length);
            if (name.Length > 32) return Fail(ScriptIssue.UnknownCommand, 0);
            var command = name.ToString().ToUpperInvariant();
            return command switch
            {
                "CLICK" => Point<ClickAction>(),
                "RIGHT_CLICK" => Point<RightClickAction>(),
                "DOUBLE_CLICK" => Point<DoubleClickAction>(),
                "MOVE" => Point<MovePointerAction>(),
                "WAIT" => Wait(),
                "KEY" => Key(hold: false),
                "HOLD" => Key(hold: true),
                "DRAG" => Drag(),
                "SCROLL" => Scroll(),
                "CALL" => QuotedAction(call: true),
                "TYPE" => QuotedAction(call: false),
                "WAIT_IMAGE" => Image(click: false),
                "CLICK_IMAGE" => Image(click: true),
                "WAIT_COLOR" => Color(click: false),
                "CLICK_COLOR" => Color(click: true),
                _ => Fail(ScriptIssue.UnknownCommand, 0, name)
            };
        }

        private AutomationAction? Point<T>() where T : PointerAction, new()
        {
            if (!Fields(2, ScriptIssue.PointArguments)) return null;
            if (!Number(FieldText(0), out var x)) return InvalidField(ScriptIssue.XCoordinate, 0);
            if (!Number(FieldText(1), out var y)) return InvalidField(ScriptIssue.YCoordinate, 1);
            if (x < 0 || y < 0)
                return InvalidField(typeof(T) == typeof(MovePointerAction) ? ScriptIssue.NegativeMove : ScriptIssue.NegativePointer, x < 0 ? 0 : 1);
            return new T { ClientX = x, ClientY = y };
        }

        private AutomationAction? Wait()
        {
            if (!Number(text.Slice(_cursor), out var ms)) return Fail(ScriptIssue.WaitNumber, _cursor);
            return ms < 0 ? Fail(ScriptIssue.NegativeWait, _cursor) : new WaitAction { Milliseconds = ms };
        }

        private AutomationAction? Key(bool hold)
        {
            var args = text.Slice(_cursor);
            var split = hold ? args.LastIndexOfAny(' ', '\t') : args.Length;
            if (hold && split <= 0) return Fail(ScriptIssue.HoldArguments, text.Length);
            var chord = args[..split].TrimEnd();
            if (chord.IsEmpty) return Fail(ScriptIssue.KeyRequired, _cursor);
            var names = new StringBuilder();
            var offset = 0;
            while (offset <= chord.Length)
            {
                var rest = chord[offset..];
                var separator = rest.IndexOf('+');
                var part = separator < 0 ? rest : rest[..separator];
                var key = part.Trim();
                var start = _cursor + offset + part.Length - part.TrimStart().Length;
                if (key.IsEmpty || key.Length > 32)
                    return Fail(ScriptIssue.UnsupportedKey, start, chord);
                if (names.Length > 0) names.Append('+');
                names.Append(key);
                if (!KeyNames.IsSupported(names.ToString())) return Fail(ScriptIssue.UnsupportedKey, start, chord);
                if (separator < 0) break;
                offset += separator + 1;
            }
            var normalized = names.ToString().ToUpperInvariant();
            if (!hold) return new KeyPressAction { KeyName = normalized };
            if (!Number(args[(split + 1)..], out var ms) || ms <= 0) return Fail(ScriptIssue.HoldDuration, _cursor + split + 1);
            return new KeyHoldAction { KeyName = normalized, Milliseconds = ms };
        }

        private AutomationAction? Drag()
        {
            if (!Fields(5, ScriptIssue.DragArguments)) return null;
            Span<int> values = stackalloc int[5];
            for (var i = 0; i < values.Length; i++)
            {
                if (!Number(FieldText(i), out values[i])) return InvalidField(ScriptIssue.DragNumbers, i);
                if (i < 4 && values[i] < 0) return InvalidField(ScriptIssue.DragCoordinates, i);
            }
            if (values[4] <= 0) return InvalidField(ScriptIssue.DragDuration, 4);
            return new DragAction { StartX = values[0], StartY = values[1], EndX = values[2], EndY = values[3], Milliseconds = values[4] };
        }

        private AutomationAction? Scroll()
        {
            if (!Fields(3, ScriptIssue.ScrollArguments)) return null;
            Span<int> values = stackalloc int[3];
            for (var i = 0; i < values.Length; i++)
            {
                if (!Number(FieldText(i), out values[i])) return InvalidField(ScriptIssue.ScrollNumbers, i);
                if (i < 2 && values[i] < 0) return InvalidField(ScriptIssue.ScrollCoordinates, i);
            }
            if (values[2] is 0 or < -12000 or > 12000) return InvalidField(ScriptIssue.WheelDelta, 2);
            return new ScrollAction { ClientX = values[0], ClientY = values[1], Delta = values[2] };
        }

        private AutomationAction? QuotedAction(bool call)
        {
            var problem = call ? ScriptIssue.FunctionQuotes : ScriptIssue.TextQuotes;
            var start = _cursor;
            if (!ReadQuoted(problem, false, out var value)) return null;
            SkipSpace();
            if (_cursor != text.Length) return Fail(problem, _cursor);
            if (!call) return new TypeTextAction { Text = value };
            if (string.IsNullOrWhiteSpace(value)) return Fail(ScriptIssue.FunctionRequired, start + 1);
            return new CallFunctionAction { FunctionName = value.Trim() };
        }

        private bool ReadQuoted(ScriptIssue syntax, bool image, out string value)
        {
            value = string.Empty;
            if (_cursor == text.Length || text[_cursor] != '"') { Fail(syntax, _cursor); return false; }
            _cursor++;
            var start = _cursor;
            StringBuilder? builder = null;
            while (_cursor < text.Length)
            {
                var ch = text[_cursor++];
                if (ch == '"')
                {
                    var count = _cursor - 1 - start;
                    value = builder is null ? text.Slice(start, count).ToString() : builder.Append(text.Slice(start, count)).ToString();
                    return true;
                }
                if (ch != '\\') continue;
                var slash = _cursor - 1;
                if (_cursor == text.Length)
                {
                    Fail(image ? ScriptIssue.ImageNameEscape : ScriptIssue.IncompleteEscape, slash);
                    return false;
                }
                char? escaped = text[_cursor++] switch
                {
                    '\\' => '\\', '"' => '"', 'n' => '\n', 'r' => '\r', 't' => '\t',
                    'f' => '\f', 'u' => ReadLineSeparator(), _ => null
                };
                if (!escaped.HasValue)
                {
                    Fail(image ? ScriptIssue.ImageNameEscape : ScriptIssue.UnknownEscape, slash);
                    return false;
                }
                (builder ??= new StringBuilder()).Append(text.Slice(start, slash - start)).Append(escaped.Value);
                start = _cursor;
            }
            Fail(syntax, _cursor);
            return false;
        }

        // Only decode the additional separators written by Escape. Do not reinterpret
        // unrelated text such as an unsupported Unicode escape in a hand-edited script.
        private char? ReadLineSeparator()
        {
            if (text.Length - _cursor < 4) return null;
            char? separator = text.Slice(_cursor, 4) switch
            {
                "0085" => '\u0085', "2028" => '\u2028', "2029" => '\u2029', _ => null
            };
            if (separator.HasValue) _cursor += 4;
            return separator;
        }

        private AutomationAction? Image(bool click)
        {
            var syntax = click ? ScriptIssue.ClickImageArguments : ScriptIssue.WaitImageArguments;
            var regionStart = click ? 6 : 4;
            if (!Fields(regionStart + 4, syntax, allowTail: true)) return null;
            if (!Number(FieldText(0), out var similarity)) return InvalidField(ScriptIssue.ImageNumbers, 0);
            if (similarity is < 1 or > 100) return InvalidField(ScriptIssue.Similarity, 0);
            if (!Timing(1, ScriptIssue.ImageNumbers, out var timeout, out var poll)) return null;
            if (!Mode(3, click, syntax, out var alternate)) return null;
            var offsetX = 0;
            var offsetY = 0;
            if (click && !Offsets(4, ScriptIssue.ImageOffset, out offsetX, out offsetY)) return null;
            if (!Region(regionStart, true, out var area)) return null;
            string? keys = null;
            if (!click && !ReadWaitKeys(true, timeout, poll, out keys)) return null;
            if (!ReadQuoted(syntax, true, out var name)) return null;
            if (_cursor < text.Length && !char.IsWhiteSpace(text[_cursor])) return Fail(syntax, _cursor);
            SkipSpace();
            if (!ImageData(out var bytes)) return null;

            ImageScanAction action = click
                ? new ClickImageAction { RightClick = alternate, OffsetX = offsetX, OffsetY = offsetY }
                : new WaitForImageAction { WaitForDisappear = alternate, HoldKeys = keys };
            action.SimilarityPercent = similarity;
            action.TimeoutMilliseconds = timeout;
            action.PollIntervalMilliseconds = poll;
            (action.RegionX, action.RegionY, action.RegionWidth, action.RegionHeight) = area;
            action.TemplateName = name;
            action.TemplatePng = bytes;
            return action;
        }

        private bool ImageData(out byte[] png)
        {
            png = [];
            var payload = text.Slice(_cursor);
            const int limit = FramePickerSession.MaxTemplateBytes;
            if (payload.Length > (limit + 2) / 3 * 4)
            {
                Fail(ScriptIssue.ImageTooLarge, _cursor);
                return false;
            }
            var padding = 0;
            for (var i = 0; i < payload.Length; i++)
            {
                var c = payload[i];
                if (c == '=' && i >= payload.Length - 2) { padding++; continue; }
                if (padding != 0 || !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/'))
                {
                    Fail(ScriptIssue.ImageBase64, _cursor + i);
                    return false;
                }
            }
            if (payload.Length == 0 || payload.Length % 4 != 0)
            {
                Fail(ScriptIssue.ImageBase64, _cursor + payload.Length);
                return false;
            }
            var length = payload.Length / 4 * 3 - padding;
            if (length > limit) { Fail(ScriptIssue.ImageTooLarge, _cursor); return false; }
            png = new byte[length];
            if (Convert.TryFromBase64Chars(payload, png, out var written) && written == length) return true;
            Fail(ScriptIssue.ImageBase64, _cursor);
            return false;
        }

        private AutomationAction? Color(bool click)
        {
            var regionStart = click ? 8 : 6;
            if (!Fields(regionStart + 4, click ? ScriptIssue.ClickColorArguments : ScriptIssue.WaitColorArguments, allowTail: !click)) return null;
            if (FieldText(0).Length is not (6 or 7) || !ColorScanAction.TryParseColor(FieldText(0).ToString(), out _, out _, out _))
                return InvalidField(ScriptIssue.ColorFormat, 0);
            if (!Number(FieldText(1), out var tolerance)) return InvalidField(ScriptIssue.ColorNumbers, 1);
            if (tolerance is < 0 or > 255) return InvalidField(ScriptIssue.ToleranceBounds, 1);
            if (!Number(FieldText(2), out var minimum)) return InvalidField(ScriptIssue.ColorNumbers, 2);
            if (minimum is < 1 or > 1_000_000) return InvalidField(ScriptIssue.AreaBounds, 2);
            if (!Timing(3, ScriptIssue.ColorNumbers, out var timeout, out var poll)) return null;
            if (!Mode(5, click, click ? ScriptIssue.ColorButton : ScriptIssue.ColorMode, out var alternate)) return null;
            var offsetX = 0;
            var offsetY = 0;
            if (click && !Offsets(6, ScriptIssue.ColorOffset, out offsetX, out offsetY)) return null;
            if (!Region(regionStart, false, out var area)) return null;
            string? keys = null;
            if (!click && !ReadWaitKeys(false, timeout, poll, out keys)) return null;

            ColorScanAction action = click
                ? new ClickColorAction { RightClick = alternate, OffsetX = offsetX, OffsetY = offsetY }
                : new WaitForColorAction { WaitForDisappear = alternate, HoldKeys = keys };
            action.ColorHex = FieldText(0).ToString();
            action.Tolerance = tolerance;
            action.MinimumPixels = minimum;
            action.TimeoutMilliseconds = timeout;
            action.PollIntervalMilliseconds = poll;
            (action.RegionX, action.RegionY, action.RegionWidth, action.RegionHeight) = area;
            return action;
        }

        private bool ReadWaitKeys(bool image, int timeout, int poll, out string? keys)
        {
            keys = null;
            if (_cursor == text.Length || image && text[_cursor] == '"') return true;
            var marker = Word();
            if (!text.Slice(marker.Start, marker.Length).Equals("HOLD", StringComparison.OrdinalIgnoreCase))
            {
                Fail(image ? ScriptIssue.WaitImageArguments : ScriptIssue.WaitColorArguments, marker.Start);
                return false;
            }
            var tail = text[_cursor..];
            var end = image ? tail.IndexOf('"') : tail.Length;
            if (end < 0 || image && end > 0 && !char.IsWhiteSpace(tail[end - 1]))
            {
                Fail(ScriptIssue.WaitImageArguments, _cursor + (end < 0 ? tail.Length : end));
                return false;
            }
            var chord = tail[..end].TrimEnd();
            if (chord.Length is 0 or > PointerKeyRules.MaxChordCharacters || !KeyNames.IsSupported(chord.ToString()))
            {
                Fail(ScriptIssue.WaitHoldKeys, _cursor);
                return false;
            }
            if (timeout <= poll)
            {
                InvalidField(ScriptIssue.WaitHoldTimeout, image ? 1 : 3);
                return false;
            }
            keys = KeyNames.NormalizeChord(chord.ToString());
            _cursor += end;
            return true;
        }

        private bool Mode(int index, bool click, ScriptIssue issue, out bool alternate)
        {
            var mode = FieldText(index);
            alternate = mode.Equals(click ? "RIGHT" : "DISAPPEAR", StringComparison.OrdinalIgnoreCase);
            if (alternate || mode.Equals(click ? "LEFT" : "APPEAR", StringComparison.OrdinalIgnoreCase)) return true;
            InvalidField(issue, index);
            return false;
        }

        private bool Timing(int index, ScriptIssue issue, out int timeout, out int poll)
        {
            poll = 0;
            if (!Number(FieldText(index), out timeout)) InvalidField(issue, index);
            else if (timeout is < 0 or > 3_600_000) InvalidField(ScriptIssue.TimeoutBounds, index);
            else if (!Number(FieldText(index + 1), out poll)) InvalidField(issue, index + 1);
            else if (poll is < 50 or > 10_000) InvalidField(ScriptIssue.PollBounds, index + 1);
            else return true;
            return false;
        }

        private bool Offsets(int index, ScriptIssue issue, out int x, out int y)
        {
            y = 0;
            if (!Number(FieldText(index), out x)) InvalidField(issue, index);
            else if (x is < -10_000 or > 10_000) InvalidField(ScriptIssue.OffsetBounds, index);
            else if (!Number(FieldText(index + 1), out y)) InvalidField(issue, index + 1);
            else if (y is < -10_000 or > 10_000) InvalidField(ScriptIssue.OffsetBounds, index + 1);
            else return true;
            return false;
        }

        private bool Region(int index, bool image, out (int X, int Y, int Width, int Height) area)
        {
            area = default;
            Span<int> values = stackalloc int[4];
            for (var i = 0; i < values.Length; i++)
            {
                if (!Number(FieldText(index + i), out values[i]))
                {
                    InvalidField(image ? ScriptIssue.ImageNumbers : ScriptIssue.ColorNumbers, index + i);
                    return false;
                }
                if (values[i] < 0)
                {
                    InvalidField(image ? ScriptIssue.ImageTiming : ScriptIssue.ColorBounds, index + i);
                    return false;
                }
            }
            if (values[2] == 0 ^ values[3] == 0)
            {
                InvalidField(image ? ScriptIssue.ImageRegion : ScriptIssue.ColorRegion, index + (values[2] == 0 ? 2 : 3));
                return false;
            }
            area = (values[0], values[1], values[2], values[3]);
            return true;
        }
    }
}
