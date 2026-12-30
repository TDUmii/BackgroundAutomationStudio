using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal sealed partial class RunReportRecorder
{
    // The complete wire contract. Only numbers, booleans, fixed enums and arrays of those values.
    // Never serialize a project, a target, an action, an exception, a localized message or RunLog.
    private enum Engine { Unspecified, Automatic, GameForeground, GameBackground, UiAutomation, Win32Messages }
    private enum TargetKind { None, Window, Steam, Practice }
    private enum Fault
    {
        PreflightFailed, InvalidStep, AttachFailed, AttachTimeout, ClientPreflightFailed,
        CaptureUnavailable, VisualTimeout, TargetInterrupted, PlaybackFailed
    }
    private enum StepEnd
    {
        NoCompletionSignal, WaitCompleted, VisualGatePassed, InputSubmitted, Cancelled, ScheduleReached,
        PausedMidAction, Interrupted, Failed
    }
    private enum ActionKind : byte
    {
        Unknown, Call, Wait, Text, KeyPress, KeyHold, Click, RightClick, DoubleClick, Drag, Scroll, MovePointer,
        WaitImage, WaitImageGone, ClickImage, WaitColor, WaitColorGone, ClickColor,
        HoldImage, HoldImageGone, HoldColor, HoldColorGone
    }
    private readonly record struct Slot(int SourceRow, int CallStep, ActionKind Action);
    private readonly record struct Position(long? Iteration, int? Step, int? SourceRow, bool ViaCall, int? CallStep, ActionKind Action);
    private readonly record struct PhaseTime(RunPhase Phase, long StartMs, long ElapsedMs);
    private readonly record struct Step(Position Position, long StartMs, long ElapsedMs, StepEnd Status, bool? VisualGatePassed);
    private sealed record Snapshot(
        int SchemaVersion, RunReportScope Scope, Engine Mode, TargetKind Target, bool Preview, bool ScaledCoordinates,
        bool? SteamLaunchRequested, bool LiveBoundsChecked, RunEnd Status, long ElapsedMs, RunPhase EndPhase,
        Fault? Failure, Position? StoppedAt, int PlannedSteps, long StepsStarted, long InputStepsSubmitted,
        bool PartialInputPossible, long VisualGatesPassed, bool GameResponseVerified, long OmittedSteps,
        PhaseTime[] Phases, Step[] Steps);

    private static ActionKind Kind(AutomationAction action) => action switch
    {
        CallFunctionAction => ActionKind.Call,
        WaitAction => ActionKind.Wait,
        TypeTextAction => ActionKind.Text,
        KeyPressAction => ActionKind.KeyPress,
        KeyHoldAction => ActionKind.KeyHold,
        ClickAction => ActionKind.Click,
        RightClickAction => ActionKind.RightClick,
        DoubleClickAction => ActionKind.DoubleClick,
        DragAction => ActionKind.Drag,
        ScrollAction => ActionKind.Scroll,
        MovePointerAction => ActionKind.MovePointer,
        WaitForImageAction { HoldKeys: not null } held => held.WaitForDisappear ? ActionKind.HoldImageGone : ActionKind.HoldImage,
        WaitForColorAction { HoldKeys: not null } held => held.WaitForDisappear ? ActionKind.HoldColorGone : ActionKind.HoldColor,
        WaitForImageAction wait => wait.WaitForDisappear ? ActionKind.WaitImageGone : ActionKind.WaitImage,
        ClickImageAction => ActionKind.ClickImage,
        WaitForColorAction wait => wait.WaitForDisappear ? ActionKind.WaitColorGone : ActionKind.WaitColor,
        ClickColorAction => ActionKind.ClickColor,
        _ => ActionKind.Unknown
    };

    private static bool IsHeldWait(ActionKind action) => action is ActionKind.HoldImage or ActionKind.HoldImageGone
        or ActionKind.HoldColor or ActionKind.HoldColorGone;

    private static bool IsVisual(ActionKind action) => IsHeldWait(action) || action is ActionKind.WaitImage or ActionKind.WaitImageGone
        or ActionKind.ClickImage or ActionKind.WaitColor or ActionKind.WaitColorGone or ActionKind.ClickColor;

    private static bool UsesInput(ActionKind action) => action is ActionKind.Text or ActionKind.KeyPress or ActionKind.KeyHold
        or ActionKind.Click or ActionKind.RightClick or ActionKind.DoubleClick or ActionKind.Drag or ActionKind.Scroll
        or ActionKind.MovePointer or ActionKind.ClickImage or ActionKind.ClickColor;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        WriteIndented = true
    };

    private Snapshot Completed()
    {
        lock (_gate) return _finished ?? throw new InvalidOperationException("No finished run report is available.");
    }

    internal string ToJson() => JsonSerializer.Serialize(Completed(), Json);

    // Called only by an explicit export action. Refuse to clobber a project or another report by default.
    internal async Task SaveAsync(string path, CancellationToken token = default, bool overwrite = false)
    {
        token.ThrowIfCancellationRequested();
        var report = Completed();
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .json file.", nameof(path));
        var destination = Path.GetFullPath(path);
        if (!char.IsAsciiLetter(destination[0]) || destination[1] != ':' || destination.AsSpan(2).Contains(':') ||
            new DriveInfo(Path.GetPathRoot(destination)!).DriveType == DriveType.Network)
            throw new ArgumentException("Choose a local .json file.", nameof(path));
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                created = true;
                await JsonSerializer.SerializeAsync(stream, report, Json, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}
