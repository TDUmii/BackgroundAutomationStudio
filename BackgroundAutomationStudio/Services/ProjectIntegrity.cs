using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal static class ProjectIntegrity
{
    internal const int MaximumFileBytes = 64 * 1024 * 1024;
    internal const int MaximumActions = 200_000;
    private const int MaximumFunctions = 10_000;

    // Opening a project makes its path the destination of the next ordinary Save.
    // Discarding a newer field here would erase it on save, even inside an action.
    private static readonly JsonSerializerOptions ReadOptions = new(ProjectService.JsonOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static info =>
                {
                    if (info.Type != typeof(WindowTarget)) return;
                    // Treat these known session-only names like the public [JsonIgnore]
                    // PID/HWND. No getter or setter is supplied, so file values never bind.
                    info.Properties.Add(info.CreateJsonPropertyInfo(typeof(uint), nameof(WindowTarget.WindowThreadId)));
                    info.Properties.Add(info.CreateJsonPropertyInfo(typeof(string), nameof(WindowTarget.ResolutionHint)));
                }
            }
        }
    };

    // Include nested JSON arrays and their objects in the same budget as the reader.
    internal static int EmbeddedStepCount(AutomationAction step) => step is not DragAction drag ? 0 :
        (drag.KeyChanges is { } keys ? keys.Count + 1 : 0) +
        (drag.Waypoints is { } points ? points.Count + 1 : 0);

    internal static int RemainingStepCapacity(AutomationProject project, bool append = true)
    {
        var remaining = MaximumActions;
        var retained = project.Functions.SelectMany(function => function.Actions);
        if (append) retained = retained.Concat(project.Actions);
        foreach (var step in retained)
        {
            remaining -= 1 + EmbeddedStepCount(step);
            if (remaining <= 0) return 0;
        }
        return remaining;
    }

    public static AutomationProject Read(byte[] bytes, CancellationToken token)
    {
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        try
        {
            // A small file of compact "{}" or "null" entries can otherwise materialize
            // millions of objects before the post-deserialization count check runs.
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = ProjectService.JsonOptions.MaxDepth });
            var containers = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fields = new HashSet<string>?[ProjectService.JsonOptions.MaxDepth + 1];
            var scans = new VisualFields[fields.Length];
            fields[1] = names;
            var validateRegionValue = false;
            var ticks = 0;
            while (reader.Read())
            {
                if ((++ticks & 4095) == 0) token.ThrowIfCancellationRequested();
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray or JsonTokenType.Null &&
                    ++containers > MaximumActions + 2 * MaximumFunctions + 16) throw TooManySteps();
                if (validateRegionValue)
                {
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var dimension) || dimension < 0)
                        throw Invalid("Search coordinates and sizes must be nonnegative integers.",
                            "Vị trí và kích thước vùng quét phải là số nguyên không âm.");
                    validateRegionValue = false;
                }
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    // The serializer accepts case-insensitive keys and uses the last value.
                    // Don't silently change a target, permission to launch, or an action.
                    var depth = reader.CurrentDepth + 1;
                    if (depth >= fields.Length) throw Invalid("Project nesting is too deep.", "Dự án lồng quá nhiều cấp.");
                    (fields[depth] ??= new(StringComparer.OrdinalIgnoreCase)).Clear();
                    scans[depth] = default;
                }
                else if (reader.TokenType == JsonTokenType.EndObject) scans[reader.CurrentDepth + 1].Validate();
                else if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    var keys = fields[reader.CurrentDepth]!;
                    if (keys.Count >= 128 || reader.ValueSpan.Length > 512)
                        throw Invalid("Too many or oversized project fields.", "Dự án có quá nhiều trường hoặc tên trường quá dài.");
                    var name = reader.GetString()!;
                    if (!keys.Add(name))
                        throw Invalid("Invalid or duplicate project fields.", "Dự án có trường không hợp lệ hoặc bị trùng.");
                    if (name == "$type" || name.Equals("timeoutMilliseconds", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("pollIntervalMilliseconds", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("confirmations", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("holdKeys", StringComparison.OrdinalIgnoreCase))
                        scans[reader.CurrentDepth].Observe(name, reader);
                    // Model setters clamp numeric edits for the UI. A negative rectangle in a
                    // project must never be clamped to the full-window sentinel (0, 0).
                    validateRegionValue = name.StartsWith("region", StringComparison.OrdinalIgnoreCase) &&
                        (name.Equals("regionX", StringComparison.OrdinalIgnoreCase) || name.Equals("regionY", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("regionWidth", StringComparison.OrdinalIgnoreCase) || name.Equals("regionHeight", StringComparison.OrdinalIgnoreCase));
                }
            }
            var workflow = names.Contains("actions") || names.Contains("functions");
            if (!workflow && !(names.Contains("version") && names.Contains("target")))
                throw Invalid("This file is not a Studio project.", "Tệp này không phải dự án của Studio.");
            token.ThrowIfCancellationRequested();
            var project = JsonSerializer.Deserialize<AutomationProject>(json, ReadOptions)
                ?? throw Invalid("The project file is empty.", "Tệp dự án trống.");
            if (!workflow && (project.Target is not { } profile || (!profile.IsSteam && !profile.IsPractice &&
                string.IsNullOrWhiteSpace(profile.ProcessName) && string.IsNullOrWhiteSpace(profile.WindowTitle))))
                throw Invalid("This file is not a Studio project.", "Tệp này không phải dự án của Studio.");
            project.Actions ??= [];
            project.Functions ??= [];
            foreach (var function in project.Functions)
                if (function != null) function.Actions ??= [];
            // Legacy count-only files can omit the mode and rely on the one-run default.
            // An explicit schedule must include its own active field at the root, before
            // the model's defaults or compatibility normalization can mask a missing value.
            if (names.Contains(nameof(project.RepeatMode))) ValidateActiveSchedule(project, names);
            Validate(project, token);
            Normalize(project);
            token.ThrowIfCancellationRequested();
            return project;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or FormatException)
        {
            throw new InvalidDataException(L("Invalid Studio project or unsupported fields. Check the file or use a newer Studio version.",
                "Dự án không hợp lệ hoặc chứa trường chưa hỗ trợ. Hãy kiểm tra tệp hoặc dùng phiên bản Studio mới hơn."), error);
        }
    }

    public static void Validate(AutomationProject project, CancellationToken token, bool forSaving = false)
    {
        token.ThrowIfCancellationRequested();
        if (project.Version != 1) throw Invalid($"Project version {project.Version} is not supported.",
            $"Chưa hỗ trợ phiên bản dự án {project.Version}.");
        if (project.GameLock is { } guard && (!guard.IsValid || project.Target?.SteamAppId != guard.AppId))
            throw Invalid("This workflow is locked to another Steam game or has an invalid game mode.",
                "Quy trình bị khóa theo game Steam khác hoặc có chế độ game không hợp lệ.");
        if (project.Target is { } target)
        {
            if (target.IsPractice && (target.IsSteam || target.LaunchOnRun || target.SteamTitle != null))
                throw Invalid("A practice exercise cannot launch or target a Steam game.",
                    "Bài tập không được mở hoặc điều khiển game Steam.");
            if (target.SteamAppId == 0 || target.SteamTitle is { Length: > 512 } || target.SteamTitle?.Any(char.IsControl) == true)
                throw Invalid("Invalid Steam title or AppID.", "Tên hoặc AppID của Steam không hợp lệ.");
            if (target.SteamWarmupSeconds is < 0 or > 600)
                throw Invalid("Steam startup delay must be 0 to 600 seconds.", "Thời gian chờ khởi động Steam phải từ 0 đến 600 giây.");
            if (target.ScaleToClient && (!target.HasReferenceSize || target.ReferenceClientWidth > 65535 ||
                                        target.ReferenceClientHeight > 65535))
                throw Invalid("Invalid reference client size.", "Kích thước vùng nội dung gốc không hợp lệ.");
        }
        if (project.Actions == null || project.Functions == null || project.Functions.Count > MaximumFunctions)
            throw Invalid("Missing workflow or too many functions.", "Thiếu quy trình hoặc dự án có quá nhiều hàm.");
        if (forSaving)
        {
            ValidateActiveSchedule(project);
            try { _ = new WorkflowFunctionCatalog(project.Functions); }
            catch (InvalidOperationException error) { throw new InvalidDataException(error.Message, error); }
        }
        var total = 0;
        long payload = 0;
        CheckSteps(project.Actions);
        foreach (var function in project.Functions)
        {
            if (function?.Actions == null) throw Invalid("A function is missing or empty.", "Thiếu dữ liệu hàm.");
            CheckSteps(function.Actions);
        }

        void CheckSteps(IReadOnlyCollection<AutomationAction> steps)
        {
            if (steps.Count > MaximumActions - total) throw TooManySteps();
            total += steps.Count;
            foreach (var action in steps)
            {
                token.ThrowIfCancellationRequested();
                if (action == null) throw Invalid("The project contains an empty step.", "Dự án có bước bị trống.");
                payload += action.Note.Length;
                if (action is VisualScanAction)
                {
                    try { VisualConfirmation.Validate(action); }
                    catch (InvalidOperationException error) { throw new InvalidDataException(error.Message, error); }
                }
                if (action is IVisualKeyWait { HoldKeys: { } chord })
                {
                    try { VisualKeyWait.Validate(action); }
                    catch (InvalidOperationException error) { throw new InvalidDataException(error.Message, error); }
                    payload += chord.Length;
                }
                if (action is GamePointerAction pointer)
                {
                    try { PointerKeyRules.Validate(pointer, token); }
                    catch (InvalidOperationException error) { throw new InvalidDataException(error.Message, error); }
                    payload += pointer.HeldKeys?.Length ?? 0;
                    var nested = EmbeddedStepCount(pointer);
                    if (nested > MaximumActions - total) throw TooManySteps();
                    total += nested;
                    if (pointer is DragAction { KeyChanges: { } changes })
                        foreach (var change in changes) payload += change.Keys?.Length ?? 0;
                }
                payload += action switch
                {
                    ImageScanAction image => ((image.TemplatePng.LongLength + 2) / 3) * 4 + image.TemplateName.Length,
                    TypeTextAction text => text.Text.Length,
                    CallFunctionAction call => call.FunctionName.Length,
                    KeyPressAction key => key.KeyName.Length,
                    KeyHoldAction hold => hold.KeyName.Length,
                    ColorScanAction color => color.ColorHex.Length,
                    _ => 0L
                };
                if (payload > MaximumFileBytes) throw TooLarge();
            }
        }
    }

    // Inspect opt-in scan metadata before UI setters clamp timings or supply defaults.
    // Track presence per object, including disabled actions inside reusable functions.
    private struct VisualFields
    {
        private bool _visual, _wait, _keys, _timeout, _poll;
        private int _confirmations;

        internal void Observe(string name, Utf8JsonReader lookahead)
        {
            if (name == "$type")
            {
                if (!lookahead.Read() || lookahead.TokenType != JsonTokenType.String) return;
                _wait = lookahead.ValueTextEquals("waitForColor"u8) || lookahead.ValueTextEquals("waitForImage"u8);
                _visual = _wait || lookahead.ValueTextEquals("clickColor"u8) || lookahead.ValueTextEquals("clickImage"u8);
            }
            else if (name.Equals("confirmations", StringComparison.OrdinalIgnoreCase))
            {
                if (!lookahead.Read() || lookahead.TokenType != JsonTokenType.Number ||
                    !lookahead.TryGetInt32(out _confirmations) || _confirmations is < 1 or > VisualConfirmation.Maximum)
                    throw Invalid("Confirmations must be a whole number from 1 to 5.",
                        "Số lần xác nhận phải là số nguyên từ 1 đến 5.");
            }
            else if (name.Equals("pollIntervalMilliseconds", StringComparison.OrdinalIgnoreCase))
                _poll = lookahead.Read() && lookahead.TokenType == JsonTokenType.Number &&
                    lookahead.TryGetInt32(out var poll) && poll is >= 50 and <= 10_000;
            else if (name.Equals("timeoutMilliseconds", StringComparison.OrdinalIgnoreCase))
                _timeout = lookahead.Read() && lookahead.TokenType == JsonTokenType.Number &&
                    lookahead.TryGetInt32(out var timeout) && timeout is > 0 and <= 3_600_000;
            else if (name.Equals("holdKeys", StringComparison.OrdinalIgnoreCase) && lookahead.Read() &&
                lookahead.TokenType != JsonTokenType.Null)
            {
                if (lookahead.TokenType != JsonTokenType.String || lookahead.ValueSpan.Length > 6 * PointerKeyRules.MaxChordCharacters)
                    throw Invalid("Invalid wait keys.", "Tổ hợp phím khi chờ không hợp lệ.");
                _keys = !string.IsNullOrWhiteSpace(lookahead.GetString());
            }
        }

        internal readonly void Validate()
        {
            if (_confirmations != 0 && !_visual)
                throw Invalid("Only image and color waits and clicks support confirmations.",
                    "Chỉ bước chờ hoặc nhấp theo ảnh hay màu mới hỗ trợ xác nhận.");
            if (_confirmations > 1 && (!_timeout || !_poll))
                throw Invalid("Multiple confirmations need an explicit timeout of 1 to 3600000 ms and a scan interval of 50 to 10000 ms.",
                    "Khi xác nhận nhiều lần, hãy ghi rõ thời gian chờ từ 1 đến 3600000 ms và chu kỳ quét từ 50 đến 10000 ms.");
            if (!_keys) return;
            if (!_wait) throw Invalid("Only image and color waits can use holdKeys.",
                "Chỉ bước chờ ảnh hoặc chờ màu mới được dùng holdKeys.");
            if (!_timeout) throw Invalid("A wait with held keys needs an explicit timeout from 1 to 3600000 ms.",
                "Khi giữ phím lúc chờ, hãy ghi rõ thời gian chờ từ 1 đến 3600000 mili giây.");
        }
    }

    private static bool ValidStopTime(string? value) =>
        TimeSpan.TryParseExact(value, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var time) &&
        time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);

    private static void ValidateActiveSchedule(AutomationProject project, IReadOnlySet<string>? fields = null)
    {
        bool Missing(string field) => fields != null && !fields.Contains(field);
        switch (project.RepeatMode)
        {
            case RepeatModes.Count when Missing(nameof(project.RepeatCount)) || project.RepeatCount is < 1 or > 1_000_000:
                throw Invalid("A count schedule needs 1 to 1,000,000 runs.",
                    "Lịch lặp theo số lần cần từ 1 đến 1.000.000 lượt chạy.");
            case RepeatModes.Duration when Missing(nameof(project.RepeatDurationMinutes)) ||
                                           project.RepeatDurationMinutes is < 1 or > 10_080:
                throw Invalid("A duration schedule needs 1 to 10,080 whole minutes.",
                    "Lịch lặp theo thời lượng cần từ 1 đến 10.080 phút nguyên.");
            case RepeatModes.UntilTime when Missing(nameof(project.StopAtTime)) || !ValidStopTime(project.StopAtTime):
                throw Invalid("A timed stop needs an explicit time between 00:00 and 23:59.",
                    "Lịch chạy đến giờ cần ghi rõ giờ dừng từ 00:00 đến 23:59.");
        }
    }

    private static void Normalize(AutomationProject project)
    {
        if (string.IsNullOrWhiteSpace(project.Name)) project.Name = "Untitled Project";
        if (project.Target is { } target)
        {
            if (target.IsPractice)
            {
                project.Target = project.ForStorage().Target;
            }
            else if (target.IsSteam)
            {
                target.LastKnownHwnd = 0;
                target.ProcessId = 0;
                target.SteamTitle = target.SteamTitle?.Trim();
            }
            else
            {
                target.SteamTitle = null;
                target.LaunchOnRun = false;
            }
            target.ProcessName ??= string.Empty;
            target.WindowTitle ??= string.Empty;
            target.WindowClassName ??= string.Empty;
            target.WindowTitleContains ??= target.WindowTitle;
        }

        // Older hand-edited projects may omit IDs or accidentally repeat them. A CALL with
        // an ambiguous ID is recoverable by its unique displayed name, never by list order.
        var functionIds = new HashSet<Guid>();
        var duplicateIds = new HashSet<Guid>();
        var names = new Dictionary<string, (Guid OriginalId, AutomationFunction Function)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < project.Functions.Count; i++)
        {
            var function = project.Functions[i];
            var originalId = function.Id;
            if (function.Id == Guid.Empty || !functionIds.Add(function.Id))
            {
                if (function.Id != Guid.Empty) duplicateIds.Add(function.Id);
                function.Id = Guid.NewGuid();
                functionIds.Add(function.Id);
            }
            function.Name = string.IsNullOrWhiteSpace(function.Name) ? $"Function {i + 1}" : function.Name.Trim();
            if (!names.TryAdd(function.Name, (originalId, function))) throw Invalid("Function names must be unique.", "Tên các hàm phải khác nhau.");
        }
        var catalog = new WorkflowFunctionCatalog(project.Functions);
        var actionIds = new HashSet<Guid>();
        foreach (var action in project.Actions.Concat(project.Functions.SelectMany(item => item.Actions)))
        {
            if (action.Id == Guid.Empty || !actionIds.Add(action.Id))
            {
                action.Id = Guid.NewGuid();
                actionIds.Add(action.Id);
            }
            if (action is not CallFunctionAction call) continue;
            if (duplicateIds.Contains(call.FunctionId))
            {
                if (!names.TryGetValue(call.FunctionName, out var match) || match.OriginalId != call.FunctionId)
                    throw Invalid("A CALL has an ambiguous function ID.", "Lệnh CALL tham chiếu đến mã hàm bị trùng.");
                call.FunctionId = match.Function.Id;
            }
            // Playback resolves by ID first. The row label and name-only DSL must
            // point to that same definition before an unrelated edit reparses it.
            if (catalog.Resolve(call) is { } definition)
            {
                call.FunctionId = definition.Id;
                call.FunctionName = definition.Name;
            }
        }

        project.MarkerShape = MarkerShapes.Normalize(project.MarkerShape);
        if (project.MarkerColor is not { Length: 7 } color || color[0] != '#' || !color.AsSpan(1).ContainsOnlyHexDigits())
            project.MarkerColor = "#74A7FF";
        project.RepeatMode = RepeatModes.Normalize(project.RepeatMode);
        project.RepeatCount = Math.Clamp(project.RepeatCount, 1, 1_000_000);
        project.RepeatDurationMinutes = Math.Clamp(project.RepeatDurationMinutes, 1, 10080);
        if (!ValidStopTime(project.StopAtTime)) project.StopAtTime = "23:00";
    }

    private static bool ContainsOnlyHexDigits(this ReadOnlySpan<char> text)
    {
        foreach (var character in text) if (!char.IsAsciiHexDigit(character)) return false;
        return true;
    }

    public static InvalidDataException TooLarge() => Invalid("This project exceeds 64 MiB. Split the workflow or use smaller templates.",
        "Dự án vượt quá 64 MiB. Hãy chia nhỏ quy trình hoặc dùng ảnh mẫu nhỏ hơn.");
    private static InvalidDataException TooManySteps() => Invalid($"A project can contain at most {MaximumActions:N0} steps.",
        $"Dự án hỗ trợ tối đa {MaximumActions:N0} bước.");
    private static InvalidDataException Invalid(string en, string vi) => new(L(en, vi));
    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
