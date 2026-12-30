using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using BackgroundAutomationStudio.Services;

namespace Studio.CaptureSoak;

/// <summary>Bounded-memory nearest-rank histogram. Never retain a frame or one timing per attempt.</summary>
internal sealed class Latencies
{
    private const int BinsPerMs = 10;
    private readonly int[] _bins = new int[120_001];
    private double _max;
    internal int Count { get; private set; }

    internal void Add(double elapsedMs)
    {
        var bucket = (int)Math.Clamp(Math.Round(elapsedMs * BinsPerMs), 0, _bins.Length - 1);
        _bins[bucket]++;
        _max = Math.Max(_max, elapsedMs);
        Count++;
    }

    internal double? Percentile(int percent)
    {
        if (Count == 0) return null;
        var rank = (int)Math.Ceiling(Count * (double)percent / 100);
        for (var i = 0; i < _bins.Length; i++)
            if ((rank -= _bins[i]) <= 0) return i / (double)BinsPerMs;
        throw new InvalidOperationException("Histogram is inconsistent.");
    }

    internal object Summary() => new
    {
        samples = Count, p50Ms = Percentile(50), p95Ms = Percentile(95),
        maxMs = Count == 0 ? (double?)null : Math.Round(_max, 2), over12s = _max > 12_000
    };
}

internal sealed record Resources(double workingMiB, double privateMiB, double managedMiB, int handles, int? gdi, int? user)
{
    internal static Resources Read(Process process, bool live)
    {
        process.Refresh();
        static double MiB(long bytes) => Math.Round(bytes / 1048576d, 2);
        return new Resources(MiB(process.WorkingSet64), MiB(process.PrivateMemorySize64), MiB(GC.GetTotalMemory(false)), process.HandleCount,
            live ? GetGuiResources(process.Handle, 0) : null, live ? GetGuiResources(process.Handle, 1) : null);
    }
    internal Resources Peak(Resources b) => new(Math.Max(workingMiB, b.workingMiB), Math.Max(privateMiB, b.privateMiB),
        Math.Max(managedMiB, b.managedMiB), Math.Max(handles, b.handles),
        gdi is null ? null : Math.Max(gdi.Value, b.gdi!.Value), user is null ? null : Math.Max(user.Value, b.user!.Value));

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, uint flags);
}

internal sealed class Report : IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly Options _options;
    private readonly Resources _before;
    private Resources? _afterWarmup;
    private Resources? _last;
    private Resources _peak;
    private readonly TimeSpan _cpuStart;
    private readonly Latencies _warm = new(), _verification = new(), _cancellation = new();
    private readonly Dictionary<string, int> _methods = new(), _failures = new();
    private readonly Dictionary<string, int> _fallbackReasons = new();
    private readonly Dictionary<string, int> _failureStages = new(), _presentation = new();
    private readonly Dictionary<string, int> _probeFailures = new();
    private readonly Dictionary<string, Latencies> _phaseTimes = new();
    private readonly Latencies _failedAcquisitions = new();
    private readonly bool _progress;
    private double _slowestWarmMs;
    private object? _slowestWarm;
    private int _wgcRetries, _recoveredWgcFrames;
    private readonly List<object> _firstErrors = [];
    private double? _coldMs;
    private int _resized, _failedResizes, _afterCancelSuccess, _cancelMisses, _workerProbes, _liveProbes;
    private bool _pendingRecovery;

    internal int Attempts { get; private set; }
    internal int Errors { get; private set; }
    internal bool Success => Errors == 0 && Attempts > 0 && _cancellation.Count > 0 && _afterCancelSuccess > 0 && _cancelMisses == 0;

    internal Report(Options options, bool progress = true)
    {
        _options = options;
        _progress = progress;
        _before = _peak = Resources.Read(_process, !options.Headless);
        _cpuStart = _process.TotalProcessorTime;
    }

    internal void Captured(CapturedClientFrame frame, double ms)
    {
        _methods[frame.Method] = _methods.GetValueOrDefault(frame.Method) + 1;
        if (frame.Method == "PrintWindow")
        {
            var reason = frame.FallbackReason ?? "unknown";
            _fallbackReasons[reason] = _fallbackReasons.GetValueOrDefault(reason) + 1;
        }
        _wgcRetries += frame.WgcRetries;
        if (Attempts == 0) _coldMs = Math.Round(ms, 2);
        else _warm.Add(ms);
    }

    internal void Complete(Scene scene, string? issue, double? verifyMs, CapturedClientFrame? frame,
        Measurement sample, Exception? exception = null)
    {
        Attempts++;
        if (frame is null) _failedAcquisitions.Add(sample.AcquisitionMs);
        if (sample.Trace is not null)
        {
            if (sample.Presentation is { } presentation)
                _presentation[presentation] = _presentation.GetValueOrDefault(presentation) + 1;
            Phase("settle", sample.SettleMs);
            Phase("workerQueue", sample.QueueMs);
            Phase("lastFrameWait", sample.WaitMs);
            Phase("copyAndClose", sample.CopyMs);
            Phase("encode", sample.EncodeMs);
            if (Attempts > 1 && frame is not null && sample.AcquisitionMs > _slowestWarmMs)
            {
                _slowestWarmMs = sample.AcquisitionMs;
                _slowestWarm = new { index = scene.Index, resized = scene.Resized, method = frame.Method, issue, timing = sample.Detail() };
            }
        }
        if (verifyMs is { } elapsed) _verification.Add(elapsed);
        if (scene.Resized) _resized++;
        if (issue is not null)
        {
            Errors++;
            if (scene.Resized) _failedResizes++;
            var stage = frame is null ? sample.Stage : "verification";
            _failureStages[stage] = _failureStages.GetValueOrDefault(stage) + 1;
            Record(issue, scene.Index, scene, frame, sample, stage, exception);
        }
        else
        {
            if (_pendingRecovery) _afterCancelSuccess++;
            if (frame is { Method: "Windows.Graphics.Capture", WgcRetries: > 0 }) _recoveredWgcFrames++;
        }
        _pendingRecovery = false;

        _last = Resources.Read(_process, !_options.Headless);
        _peak = _peak.Peak(_last);
        if (Attempts == 10) _afterWarmup = _last;
        if (_progress && (Attempts == 1 || Attempts % 100 == 0 || issue is not null && Errors <= 10))
            Console.Error.WriteLine($"completed={Attempts} failures={Errors} workingMiB={_last.workingMiB:0.0} handles={_last.handles}" +
                (issue is null ? "" : $" issue={issue} stage={(frame is null ? sample.Stage : "verification")} acquisitionMs={sample.AcquisitionMs:0.0}"));
    }

    private void Phase(string phase, double? ms)
    {
        if (ms is not { } value) return;
        if (!_phaseTimes.TryGetValue(phase, out var histogram)) _phaseTimes.Add(phase, histogram = new());
        histogram.Add(value);
    }

    internal void Cancellation(double elapsedMs, string? miss, bool live, double beforeCancelMs)
    {
        if (live) _liveProbes++;
        else _workerProbes++;
        if (miss is null)
        {
            _cancellation.Add(elapsedMs);
            _pendingRecovery = true;
        }
        else
        {
            _cancelMisses++;
            _probeFailures[miss] = _probeFailures.GetValueOrDefault(miss) + 1;
            Record("cancellation_failed", Attempts, probe: new
            {
                miss, live, beforeCancelMs = Math.Round(beforeCancelMs, 3), elapsedMs = Math.Round(elapsedMs, 3)
            });
        }
    }

    private void Record(string code, int index, Scene? scene = null, CapturedClientFrame? frame = null,
        Measurement? sample = null, string? stage = null, Exception? exception = null, object? probe = null)
    {
        _failures[code] = _failures.GetValueOrDefault(code) + 1;
        if (_firstErrors.Count < 10)
            _firstErrors.Add(new
            {
                index, code, observedIndex = scene?.ObservedIndex, resized = scene?.Resized,
                expectedWidth = scene?.Width, expectedHeight = scene?.Height,
                actualWidth = frame?.Width, actualHeight = frame?.Height,
                method = frame?.Method, fallback = frame?.FallbackReason ?? sample?.Trace?.Fallback,
                wgcRetries = frame?.WgcRetries, stage, timing = sample?.Detail(), probe,
                transient = (exception as VisualCaptureException)?.IsTransient,
                hresult = exception is null ? null : $"0x{exception.HResult:X8}",
                innerHresult = exception?.InnerException is { } inner ? $"0x{inner.HResult:X8}" : null
            });
    }

    internal string Serialize(string stopped, double seconds, string? fatal)
    {
        var final = Resources.Read(_process, !_options.Headless);
        _peak = _peak.Peak(final);
        var ok = Success && fatal == null && stopped != "interrupted";
        var report = new
        {
            result = ok ? "PASS" : "FAIL", stopped, fatal,
            mode = _options.Headless ? "headless-synthetic" : "live-covered-WGC",
            seed = _options.Seed, maxIterations = _options.Iterations, maxSeconds = _options.DurationSeconds,
            intervalMs = _options.IntervalMs, settleMs = _options.Headless ? 0 : _options.SettleMs,
            seconds = Math.Round(seconds, 3), attempts = Attempts, passed = Attempts - Errors, failures = Errors,
            errorPercent = Attempts == 0 ? (double?)null : Math.Round(Errors * 100d / Attempts, 4),
            resized = _resized, failedResizes = _failedResizes, methods = _methods,
            fallbackReasons = _fallbackReasons, wgcRetries = _wgcRetries, recoveredWgcFrames = _recoveredWgcFrames,
            acquisition = new { measured = _options.Headless ? "synthetic PNG encode" : "capture and PNG encode",
                coldMs = _coldMs, warm = _warm.Summary(), failed = _failedAcquisitions.Summary(), slowestWarm = _slowestWarm },
            failureStages = _failureStages, presentation = _presentation,
            phaseTimings = _phaseTimes.ToDictionary(pair => pair.Key, pair => pair.Value.Summary()),
            verification = _verification.Summary(),
            cancellation = new { syntheticWorkers = _workerProbes, liveRequests = _liveProbes, latency = _cancellation.Summary(),
                failures = _cancelMisses, failureReasons = _probeFailures,
                verifiedNextFrames = _afterCancelSuccess, awaitingNextFrameAtStop = _pendingRecovery },
            resources = new { before = _before, afterTen = _afterWarmup, lastFrame = _last, disposed = final, peak = _peak,
                cpuSeconds = Math.Round((_process.TotalProcessorTime - _cpuStart).TotalSeconds, 3) },
            errorCounts = _failures, firstErrors = _firstErrors
        };
        return JsonSerializer.Serialize(report);
    }

    public void Dispose() => _process.Dispose();
}
