namespace BackgroundAutomationStudio.Models;

public sealed class AppSettings
{
    public const int DefaultGamePressDurationMilliseconds = 45;
    public const int MinimumGamePressDurationMilliseconds = 10;
    public const int MaximumGamePressDurationMilliseconds = 1000;

    public string Language { get; set; } = "en";
    public string RunHotkey { get; set; } = "CTRL+SHIFT+F9";
    public string RecordHotkey { get; set; } = "CTRL+SHIFT+F8";
    public string PauseHotkey { get; set; } = "CTRL+SHIFT+F10";
    public string PlaybackMode { get; set; } = PlaybackModes.Automatic;
    public int GamePressDurationMilliseconds { get; set; } = DefaultGamePressDurationMilliseconds;
    public bool RecordPointerPath { get; set; }
    /// <summary>Opt in to timed drag paths in either game mode, independently of hover recording.</summary>
    public bool RecordDragPath { get; set; }
    public bool AlwaysOnTop { get; set; }

    public static int NormalizeGamePressDuration(int value) =>
        Math.Clamp(value, MinimumGamePressDurationMilliseconds, MaximumGamePressDurationMilliseconds);
}

public static class PlaybackModes
{
    public const string Automatic = "Automatic";
    public const string UiAutomation = "UiAutomationUnsafe";
    public const string Win32Messages = "Win32Messages";
    public const string GameForeground = "GameForeground";
    public const string GameBackground = "GameBackgroundExperimental";

    public static bool IsGame(string? value) => Normalize(value) is GameForeground or GameBackground;

    public static int GetIndex(string? value) => Normalize(value) switch
    {
        GameForeground => 2,
        GameBackground => 3,
        UiAutomation => 4,
        Win32Messages => 5,
        _ => 1
    };

    public static string GetResourceKey(string? value) => Normalize(value) switch
    {
        GameForeground => "GameForegroundModeName",
        GameBackground => "GameBackgroundModeName",
        UiAutomation => "UiAutomationModeName",
        Win32Messages => "Win32ModeName",
        _ => "AutomaticModeName"
    };

    public static string Normalize(string? value) => value switch
    {
        UiAutomation => UiAutomation,
        Win32Messages => Win32Messages,
        GameForeground => GameForeground,
        GameBackground => GameBackground,
        _ => Automatic
    };
}
