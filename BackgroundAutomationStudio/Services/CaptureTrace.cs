using System.Diagnostics;

namespace BackgroundAutomationStudio.Services;

// Machine-readable reasons are independent of the current UI language and exception text.
internal enum CaptureFailure
{
    Unknown, Deadline, BackendCancelled, ClientUnavailable, TargetChanged, CaptureDenied,
    BlankFrame, InvalidWgcSize, WgcContentSize, ClientCrop, SurfaceFormat, InvalidPlane,
    PrintBusy, PrintFailed
}

internal enum CaptureStep
{
    Request, WorkerQueue, WorkerStart, Target, Screen, WgcDevice, WgcSetup, WgcStart,
    WgcWait, WgcFrame, WgcCopy, WgcConvert, WgcValidate, Fallback, PrintWindow, Encode, Complete
}

/// <summary>
/// Optional one-request QA timeline. Never stores the window, pixels, error text or user data.
/// Seal before reporting. A native worker may still be draining after a caller timeout.
/// All marks use QPC in 100 ns units, matching Direct3D11CaptureFrame.SystemRelativeTime.
/// </summary>
internal sealed class CaptureTrace
{
    private readonly long?[] _marks = new long?[(int)CaptureStep.Complete + 1];
    private bool _sealed;

    internal CaptureStep Step { get; private set; }
    internal int WgcAttempts { get; private set; }
    internal long? FrameTicks { get; private set; }
    internal string? Fallback { get; private set; }
    internal CaptureStep? FallbackAt { get; private set; }
    internal long? this[CaptureStep step] => _marks[(int)step];
    internal static long Now => Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp()).Ticks;

    internal void Mark(CaptureStep step, long? at = null)
    {
        lock (_marks)
        {
            if (_sealed) return;
            if (step == CaptureStep.WgcSetup)
            {
                // Only the last WGC attempt contributes attempt-local timestamps.
                WgcAttempts++;
                _marks[(int)CaptureStep.WgcStart] = _marks[(int)CaptureStep.WgcWait] = null;
            }
            Step = step;
            _marks[(int)step] = at ?? Now;
        }
    }

    internal void FrameTime(TimeSpan time)
    {
        lock (_marks)
            if (!_sealed && time.Ticks > 0) FrameTicks = time.Ticks;
    }

    internal void ViaFallback(string reason)
    {
        lock (_marks)
        {
            if (_sealed) return;
            Fallback = reason;
            FallbackAt = Step;
            Step = CaptureStep.Fallback;
            _marks[(int)Step] = Now;
        }
    }

    internal void Seal()
    {
        lock (_marks) _sealed = true;
    }
}
