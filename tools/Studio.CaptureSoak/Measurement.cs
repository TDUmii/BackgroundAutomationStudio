using System.Runtime.InteropServices;
using System.Text.Json;
using BackgroundAutomationStudio.Services;
using static BackgroundAutomationStudio.Services.CaptureStep;

namespace Studio.CaptureSoak;

/// <summary>One attempt. Report only relative times and fixed tags, never raw QPC or window data.</summary>
internal sealed class Measurement(bool live, bool afterProbe)
{
    internal CaptureTrace? Trace { get; } = live ? new() : null;
    internal long? Submitted, Idle, Settled;
    internal long Started, Finished;

    internal static string Tag(Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    internal string Stage => Trace is null ? "synthetic" : Tag(Trace.Step);
    internal double AcquisitionMs => (Finished - Started) / (double)TimeSpan.TicksPerMillisecond;

    internal void Finish()
    {
        if (Finished != 0) return;
        Finished = CaptureTrace.Now;
        Trace?.Seal();
    }

    internal static string ErrorCode(Exception ex) => ex switch
    {
        FixtureViolation v => v.Message switch
        {
            "no_work_area" or "cover_placement" or "target_placement" or "target_became_foreground" or
            "fixture_became_foreground" or "fixture_bounds" or "cover_not_above_target" or
            "fixture_identity" or "unexpected_window_style" => v.Message,
            _ => "fixture_violation"
        },
        VisualCaptureException e => "capture_" + Tag(e.Failure),
        _ when CaptureAttempt.Denied(ex) => "capture_denied",
        OperationCanceledException => "cancelled",
        TimeoutException => "timeout",
        COMException => "com_error",
        OpenCvSharp.OpenCVException => "opencv_error",
        _ => "unexpected_error"
    };

    // SystemRelativeTime describes a compositor frame, not proof that a particular WPF
    // bitmap reached that frame. The embedded sequence marker remains the oracle.
    internal string? Presentation
    {
        get
        {
            if (Trace?[WgcFrame] is not { } read) return null;
            if (Trace.FrameTicks is not { } stamp) return "unavailable";
            if (stamp > read) return "clock_inconsistent";
            if (stamp < Submitted) return "before_submit";
            if (stamp < Idle) return "submit_to_idle";
            if (stamp < Trace[Request]) return "idle_to_request";
            return "at_or_after_request";
        }
    }

    private static double? Ms(long? from, long? to) =>
        from is { } a && to is { } b ? Math.Round((b - a) / (double)TimeSpan.TicksPerMillisecond, 3) : null;

    internal double? QueueMs => Ms(Trace?[WorkerQueue], Trace?[WorkerStart]);
    internal double? SettleMs => Ms(Idle, Settled);
    internal double? WaitMs => Ms(Trace?[WgcWait], Trace?[WgcFrame]);
    internal double? CopyMs => Ms(Trace?[WgcCopy], Trace?[WgcConvert]);
    internal double? EncodeMs => Ms(Trace?[Encode], Trace?[Complete]);

    internal object Detail() => new
    {
        afterProbe, acquisitionMs = Math.Round(AcquisitionMs, 3),
        stage = Stage, stageMsAtReturn = Trace is null ? null : Ms(Trace[Trace.Step], Finished),
        wgcAttempts = Trace?.WgcAttempts, fallback = Trace?.Fallback,
        fallbackAt = Trace?.FallbackAt is { } via ? Tag(via) : null, presentation = Presentation,
        submitToIdleMs = Ms(Submitted, Idle), settleMs = SettleMs, settledToRequestMs = Ms(Settled, Trace?[Request]),
        queueMs = QueueMs, requestToLastWgcStartMs = Ms(Trace?[Request], Trace?[WgcStart]),
        startCaptureMs = Ms(Trace?[WgcStart], Trace?[WgcWait]), frameWaitMs = WaitMs,
        compositorFromSubmitMs = Ms(Submitted, Trace?.FrameTicks),
        compositorFromRequestMs = Ms(Trace?[Request], Trace?.FrameTicks),
        compositorToReadMs = Ms(Trace?.FrameTicks, Trace?[WgcFrame]),
        copyAndCloseMs = CopyMs, encodeMs = EncodeMs, returnToCallerMs = Ms(Trace?[Complete], Finished)
    };
}
