using System.IO;
using System.Text.Json;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string? _path;

    internal bool IsPreview => _path is null;
    private SettingsService(AppSettings transient) => Current = transient;
    internal static SettingsService Preview(string? language = null)
    {
        var settings = new AppSettings { Language = language ?? "en" };
        Normalize(settings);
        return new SettingsService(settings);
    }

    public SettingsService() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BackgroundAutomationStudio", "settings.json")) { }

    internal SettingsService(string path) => _path = Path.GetFullPath(path);

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        if (_path == null) return;
        try
        {
            if (File.Exists(_path)) Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new();
        }
        catch { Current = new(); }
        Normalize(Current);
    }

    internal static void Normalize(AppSettings settings)
    {
        settings.Language = string.Equals(settings.Language, "vi", StringComparison.OrdinalIgnoreCase) ? "vi" : "en";
        var used = new HashSet<(uint, uint)>();
        string Shortcut(string? preferred, string fallback)
        {
            foreach (var value in new[] { preferred, fallback, "CTRL+SHIFT+F9", "CTRL+SHIFT+F10", "CTRL+SHIFT+F8" })
                if (HotkeyParser.TryParse(value, out var modifiers, out var key) && used.Add((modifiers, key)))
                    return value!.Trim().ToUpperInvariant();
            throw new InvalidOperationException("No default shortcut available.");
        }
        settings.RunHotkey = Shortcut(settings.RunHotkey, "CTRL+SHIFT+F9");
        settings.PauseHotkey = Shortcut(settings.PauseHotkey, "CTRL+SHIFT+F10");
        settings.RecordHotkey = Shortcut(settings.RecordHotkey, "CTRL+SHIFT+F8");
        settings.PlaybackMode = PlaybackModes.Normalize(settings.PlaybackMode);
        settings.GamePressDurationMilliseconds = AppSettings.NormalizeGamePressDuration(settings.GamePressDurationMilliseconds);
    }

    public void Save(AppSettings settings)
    {
        Normalize(settings);
        if (_path == null) { Current = settings; return; }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            File.Move(temp, _path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        Current = settings;
    }
}
