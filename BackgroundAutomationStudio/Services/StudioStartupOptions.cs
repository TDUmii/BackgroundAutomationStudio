using System.IO;

namespace BackgroundAutomationStudio.Services;

/// <summary>Opening a document is always separate from executing its workflow.</summary>
internal sealed record StudioStartupOptions(string? ProjectPath = null, bool Preview = false, string? Language = null)
{
    public static StudioStartupOptions Parse(IReadOnlyList<string> args)
    {
        var preview = false;
        string? language = null, path = null;
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--preview" when !preview:
                    preview = true;
                    break;
                case "--language" when language is null && index + 1 < args.Count:
                    language = args[++index].ToLowerInvariant();
                    if (language is not ("en" or "vi")) throw Usage();
                    break;
                case "--open" when path is null && index + 1 < args.Count:
                    path = args[++index];
                    if (!IsProjectPath(path)) throw Usage();
                    break;
                case var value when path is null && IsProjectPath(value):
                    path = value;
                    break;
                default:
                    throw Usage();
            }
        }
        if (!preview && language is not null) throw Usage();
        return new(path is null ? null : Path.GetFullPath(path), preview, language);
    }

    public static bool IsProjectPath(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-') && !value.Contains('\0') &&
        value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileNameWithoutExtension(value).Length != 0;

    public static string? SingleProject(string[]? paths) =>
        paths is [var path] && IsProjectPath(path) ? path : null;

    private static ArgumentException Usage() => new(
        "Open one Studio project (.json). To inspect it without shortcuts or playback, use --preview.\n" +
        "Mỗi lần chỉ mở một dự án Studio (.json). Dùng --preview để xem khi đã tắt phím tắt và phát lại.\n\n" +
        "BackgroundAutomationStudio.exe [--preview [--language vi|en]] [--open] \"project.json\"");
}
