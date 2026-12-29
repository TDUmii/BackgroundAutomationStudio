using System.Globalization;
using System.IO;
using System.Text.Json;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal static class ProjectIntegrity
{
    internal const int MaximumFileBytes = 64 * 1024 * 1024;
    internal const int MaximumActions = 200_000;
    private const int MaximumFunctions = 10_000;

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
            var ticks = 0;
            while (reader.Read())
            {
                if ((++ticks & 4095) == 0) token.ThrowIfCancellationRequested();
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray or JsonTokenType.Null &&
                    ++containers > MaximumActions + 2 * MaximumFunctions + 16) throw TooManySteps();
                if (reader is { TokenType: JsonTokenType.PropertyName, CurrentDepth: 1 } &&
                    (names.Count > 128 || reader.ValueSpan.Length > 512 || !names.Add(reader.GetString()!)))
                    throw Invalid("Invalid or duplicate project fields.", "Dự án có trường không hợp lệ hoặc bị trùng.");
            }
            if (!names.Contains("version") && !names.Contains("actions") && !names.Contains("functions"))
                throw Invalid("This file is not a Studio project.", "Tệp này không phải dự án của Studio.");
            token.ThrowIfCancellationRequested();
            var project = JsonSerializer.Deserialize<AutomationProject>(json, ProjectService.JsonOptions)
                ?? throw Invalid("The project file is empty.", "Tệp dự án trống.");
            project.Actions ??= [];
            project.Functions ??= [];
            foreach (var function in project.Functions)
                if (function != null) function.Actions ??= [];
            Validate(project, token);
            Normalize(project);
            token.ThrowIfCancellationRequested();
            return project;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or FormatException)
        {
            throw new InvalidDataException(L("Invalid project JSON or unsupported action. Check the project file.",
                "Dữ liệu JSON không hợp lệ hoặc có thao tác chưa hỗ trợ. Hãy kiểm tra tệp dự án."), error);
        }
    }

    public static void Validate(AutomationProject project, CancellationToken token, bool forSaving = false)
    {
        token.ThrowIfCancellationRequested();
        if (project.Version != 1) throw Invalid($"Project version {project.Version} is not supported.",
            $"Chưa hỗ trợ phiên bản dự án {project.Version}.");
        if (project.Actions == null || project.Functions == null || project.Functions.Count > MaximumFunctions)
            throw Invalid("Missing workflow or too many functions.", "Thiếu quy trình hoặc dự án có quá nhiều hàm.");
        if (forSaving)
        {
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

    private static void Normalize(AutomationProject project)
    {
        if (string.IsNullOrWhiteSpace(project.Name)) project.Name = "Untitled Project";
        if (project.Target is { } target)
        {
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
        var actionIds = new HashSet<Guid>();
        foreach (var action in project.Actions.Concat(project.Functions.SelectMany(item => item.Actions)))
        {
            if (action.Id == Guid.Empty || !actionIds.Add(action.Id))
            {
                action.Id = Guid.NewGuid();
                actionIds.Add(action.Id);
            }
            if (action is not CallFunctionAction call || !duplicateIds.Contains(call.FunctionId)) continue;
            if (!names.TryGetValue(call.FunctionName, out var match) || match.OriginalId != call.FunctionId)
                throw Invalid("A CALL has an ambiguous function ID.", "Lệnh CALL tham chiếu đến mã hàm bị trùng.");
            call.FunctionId = match.Function.Id;
        }

        project.MarkerShape = MarkerShapes.Normalize(project.MarkerShape);
        if (project.MarkerColor is not { Length: 7 } color || color[0] != '#' || !color.AsSpan(1).ContainsOnlyHexDigits())
            project.MarkerColor = "#74A7FF";
        project.RepeatMode = RepeatModes.Normalize(project.RepeatMode);
        project.RepeatCount = Math.Clamp(project.RepeatCount, 1, 1_000_000);
        project.RepeatDurationMinutes = Math.Clamp(project.RepeatDurationMinutes, 1, 10080);
        if (!TimeSpan.TryParseExact(project.StopAtTime, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var time) ||
            time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) project.StopAtTime = "23:00";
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
