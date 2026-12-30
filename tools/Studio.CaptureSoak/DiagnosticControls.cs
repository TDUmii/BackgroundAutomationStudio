using System.Text.Json;
using BackgroundAutomationStudio.Services;
using static BackgroundAutomationStudio.Services.CaptureStep;

namespace Studio.CaptureSoak;

/// <summary>Negative controls for the JSON path. All data is synthetic, including the clock.</summary>
internal static class DiagnosticControls
{
    internal static void Check(Options options)
    {
        if (!options.Headless) throw new InvalidOperationException();
        const string secret = "private-marker-do-not-serialize";
        const long ms = TimeSpan.TicksPerMillisecond;
        static void Require(bool passed)
        {
            if (!passed) throw new InvalidOperationException("Diagnostic control failed.");
        }
        static Measurement Sample(int? compositorMs)
        {
            var m = new Measurement(true, false)
            {
                Submitted = 10 * ms, Idle = 15 * ms, Settled = 80 * ms, Started = 82 * ms, Finished = 137 * ms
            };
            var t = m.Trace!;
            t.Mark(Request, 83 * ms);
            t.Mark(WorkerQueue, 84 * ms);
            t.Mark(WorkerStart, 86 * ms);
            t.Mark(WgcSetup, 87 * ms);
            t.Mark(WgcStart, 89 * ms);
            t.Mark(WgcWait, 94 * ms);
            t.Mark(WgcFrame, 122 * ms);
            if (compositorMs.HasValue) t.FrameTime(TimeSpan.FromMilliseconds(compositorMs.Value));
            t.Mark(WgcCopy, 123 * ms);
            t.Mark(WgcConvert, 131 * ms);
            t.Mark(Encode, 132 * ms);
            t.Mark(Complete, 136 * ms);
            t.Seal();
            return m;
        }

        Require(Sample(9).Presentation == "before_submit" && Sample(10).Presentation == "submit_to_idle" &&
            Sample(15).Presentation == "idle_to_request" && Sample(83).Presentation == "at_or_after_request" &&
            Sample(123).Presentation == "clock_inconsistent" && Sample(0).Presentation == "unavailable" &&
            Sample(null).Presentation == "unavailable");
        var stale = Sample(9);
        Require(stale.QueueMs == 2 && stale.WaitMs == 28 && stale.CopyMs == 8 && stale.EncodeMs == 4 && stale.SettleMs == 65);
        var timeout = new VisualCaptureException(secret, true, new OperationCanceledException(secret)) { Failure = CaptureFailure.Deadline };
        Require(Measurement.ErrorCode(timeout) == "capture_deadline" &&
            Measurement.ErrorCode(VisionImage.BlankFrame()) == "capture_blank_frame" &&
            Measurement.ErrorCode(CaptureTarget.Changed()) == "capture_target_changed" &&
            Measurement.ErrorCode(new FixtureViolation(secret)) == "fixture_violation");

        using var report = new Report(options, progress: false);
        using var first = new Scene(options.Seed, 0);
        using var second = new Scene(options.Seed, 1);
        var frame = first.SyntheticFrame() with { Method = "Windows.Graphics.Capture" };
        var failed = new Measurement(true, true) { Started = ms, Finished = 6002 * ms };
        failed.Trace!.Mark(WgcWait, 45 * ms);
        failed.Trace.Seal();
        failed.Trace.Mark(Complete);
        report.Complete(first, Measurement.ErrorCode(timeout), null, null, failed, timeout);
        report.Captured(frame, stale.AcquisitionMs);
        report.Complete(second, second.Check(frame, false), 1.5, frame, stale);
        report.Cancellation(0.5, "completed_before_cancel", true, 9);
        var late = Sample(120);
        report.Captured(frame, late.AcquisitionMs);
        report.Complete(second, second.Check(frame, false), 1.5, frame, late);
        var fallback = new Measurement(true, false) { Started = ms, Finished = 3002 * ms };
        fallback.Trace!.Mark(WgcWait, 10 * ms);
        fallback.Trace.ViaFallback("first-frame-timeout");
        fallback.Trace.Mark(PrintWindow, 3001 * ms);
        fallback.Trace.Seal();
        var printFailure = new VisualCaptureException(secret) { Failure = CaptureFailure.PrintFailed };
        report.Complete(first, Measurement.ErrorCode(printFailure), null, null, fallback, printFailure);

        var json = report.Serialize("iterations", 7, null);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var acquisition = root.GetProperty("acquisition");
        var errors = root.GetProperty("firstErrors");
        Require(!json.Contains(secret, StringComparison.Ordinal) && !json.Contains("Png", StringComparison.Ordinal) &&
            root.GetProperty("result").GetString() == "FAIL" && root.GetProperty("failures").GetInt32() == 4 &&
            acquisition.GetProperty("coldMs").ValueKind == JsonValueKind.Null &&
            acquisition.GetProperty("warm").GetProperty("samples").GetInt32() == 2 &&
            acquisition.GetProperty("failed").GetProperty("samples").GetInt32() == 2 &&
            acquisition.GetProperty("failed").GetProperty("maxMs").GetDouble() == 6001 &&
            errors[0].GetProperty("stage").GetString() == "wgc_wait" &&
            errors[0].GetProperty("code").GetString() == "capture_deadline" &&
            errors[1].GetProperty("code").GetString() == "stale_frame" &&
            errors[1].GetProperty("observedIndex").GetInt32() == 0 &&
            errors[1].GetProperty("timing").GetProperty("compositorFromSubmitMs").GetDouble() == -1 &&
            errors[2].GetProperty("probe").GetProperty("beforeCancelMs").GetDouble() == 9 &&
            errors[3].GetProperty("timing").GetProperty("presentation").GetString() == "at_or_after_request" &&
            errors[4].GetProperty("fallback").GetString() == "first-frame-timeout" &&
            errors[4].GetProperty("timing").GetProperty("fallbackAt").GetString() == "wgc_wait" &&
            root.GetProperty("errorCounts").GetProperty("stale_frame").GetInt32() == 2 &&
            root.GetProperty("cancellation").GetProperty("failureReasons").GetProperty("completed_before_cancel").GetInt32() == 1 &&
            root.GetProperty("presentation").GetProperty("before_submit").GetInt32() == 1);
    }
}
