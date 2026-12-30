using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using BackgroundAutomationStudio.Infrastructure;

namespace BackgroundAutomationStudio.Models;

public sealed class AutomationProject
{
    // A saved exercise keeps its coordinate system, never the child identifier,
    // caption, HWND, monitor layout or the temporary playback-mode override.
    internal AutomationProject ForStorage()
    {
        if (Target is not { IsPractice: true } room) return this;
        var copy = (AutomationProject)MemberwiseClone();
        copy.Target = new WindowTarget
        {
            IsPractice = true, ScaleToClient = room.ScaleToClient,
            ReferenceClientWidth = room.ReferenceClientWidth, ReferenceClientHeight = room.ReferenceClientHeight
        };
        return copy;
    }

    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Untitled Project";
    public WindowTarget? Target { get; set; }
    /// <summary>Optional project constraint. Opening a file never changes the active input mode.</summary>
    public GameLock? GameLock { get; set; }
    public string RepeatMode { get; set; } = RepeatModes.Count;
    public int RepeatCount { get; set; } = 1;
    public int RepeatDurationMinutes { get; set; } = 30;
    public string StopAtTime { get; set; } = "23:00";
    public bool ShowCoordinateMap { get; set; }
    public bool ShowCoordinateGrid { get; set; } = true;
    public string MarkerColor { get; set; } = "#74A7FF";
    public string MarkerShape { get; set; } = MarkerShapes.Pin;
    public ObservableCollection<AutomationAction> Actions { get; set; } = [];
    public ObservableCollection<AutomationFunction> Functions { get; set; } = [];
}

public sealed record GameLock(uint AppId, string Mode)
{
    [JsonIgnore] public bool IsValid => AppId > 0 && Mode is PlaybackModes.GameForeground or PlaybackModes.GameBackground;
    public bool Matches(WindowTarget? target, string? mode) =>
        IsValid && target?.SteamAppId == AppId && string.Equals(Mode, mode, StringComparison.Ordinal);
}

public sealed class AutomationFunction : ObservableObject
{
    private string _name = "New function";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public ObservableCollection<AutomationAction> Actions { get; set; } = [];
    public AutomationFunction Clone() => new() { Id = Id, Name = Name, Actions = new(Actions.Select(action => action.Clone())) };
}

public static class MarkerShapes
{
    public const string Pin = "Pin";
    public const string Diamond = "Diamond";
    public const string Crosshair = "Crosshair";
    public static string Normalize(string? value) => value is Diamond or Crosshair ? value : Pin;
}

public static class RepeatModes
{
    public const string Count = "Count";
    public const string Infinite = "Infinite";
    public const string Duration = "Duration";
    public const string UntilTime = "UntilTime";

    public static string Normalize(string? value) => value switch
    {
        Infinite => Infinite,
        Duration => Duration,
        UntilTime => UntilTime,
        _ => Count
    };
}

public sealed record PlaybackRunOptions(
    string Mode,
    int RepeatCount,
    TimeSpan Duration,
    DateTimeOffset? StopAt)
{
    public static PlaybackRunOptions Count(int repeatCount) =>
        new(RepeatModes.Count, Math.Clamp(repeatCount, 1, 1_000_000), TimeSpan.Zero, null);

    public static DateTimeOffset GetNextStopAt(TimeSpan clockTime, DateTimeOffset now)
    {
        var candidate = new DateTimeOffset(now.Year, now.Month, now.Day, clockTime.Hours, clockTime.Minutes, 0, now.Offset);
        return candidate <= now ? candidate.AddDays(1) : candidate;
    }
}

public sealed class WindowTarget
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPractice { get; set; }
    [JsonIgnore] internal Func<IntPtr, bool>? VerifyPracticeWindow { get; set; }
    public uint? SteamAppId { get; set; }
    public string? SteamTitle { get; set; }
    public bool LaunchOnRun { get; set; }
    public int SteamWarmupSeconds { get; set; } = 5;

    // A file can describe an AppID. Only a fresh local Steam lookup can establish a binding.
    [JsonIgnore] internal Func<IntPtr, bool>? VerifySteamWindow { get; set; }
    [JsonIgnore] public bool IsSteam => SteamAppId.HasValue;

    [JsonIgnore] internal uint WindowThreadId { get; set; }
    [JsonIgnore] internal string? ResolutionHint { get; set; }

    // Client pixels exclude title bars and resize borders. Legacy workflows keep absolute pixels.
    public int ReferenceClientWidth { get; set; }
    public int ReferenceClientHeight { get; set; }
    public bool ScaleToClient { get; set; }
    [JsonIgnore] public bool HasReferenceSize => ReferenceClientWidth > 0 && ReferenceClientHeight > 0;
    [JsonIgnore] public string ReferenceDisplay => HasReferenceSize ? $"{ReferenceClientWidth} × {ReferenceClientHeight}" : "-";
    public string ProcessName { get; set; } = string.Empty;
    // Both identifiers are recycled by Windows. A file cannot establish a live binding.
    [JsonIgnore] public int ProcessId { get; set; }
    public string WindowTitle { get; set; } = string.Empty;
    public string WindowTitleContains { get; set; } = string.Empty;
    public string WindowClassName { get; set; } = string.Empty;
    public int RecordedX { get; set; }
    public int RecordedY { get; set; }
    public int RecordedWidth { get; set; }
    public int RecordedHeight { get; set; }
    [JsonIgnore] public long LastKnownHwnd { get; set; }

    [JsonIgnore] public string HwndDisplay => LastKnownHwnd == 0 ? "Not resolved" : $"0x{LastKnownHwnd:X16}";
    [JsonIgnore] public string LayoutDisplay => RecordedWidth <= 0 ? "Not captured" : $"X {RecordedX} - Y {RecordedY} - {RecordedWidth} x {RecordedHeight}";
}
