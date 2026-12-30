using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;
using static Studio.CaptureSoak.Measurement;

namespace Studio.CaptureSoak;

internal sealed record Options(bool Headless, int Seed, int Iterations, int DurationSeconds, int IntervalMs, int SettleMs)
{
    internal const string Usage = """
        Studio.CaptureSoak --headless [--iterations N] [--duration SECONDS]
        Studio.CaptureSoak --iterations N [--duration SECONDS] [--seed N] [--interval MS] [--settle MS]
        Studio.CaptureSoak --duration SECONDS [--seed N] [--interval MS] [--settle MS]

        Live mode creates two small non-activating WPF windows behind normal windows.
        It reads only its own covered client area. No input is sent or recorded.
        --headless never creates windows and does not exercise Windows Graphics Capture.
        Stops at the first limit or Ctrl+C. Progress goes to stderr, final JSON to stdout.
        Bounds: 1..1000000 attempts, 1..86400 seconds, 0..60000 ms interval, 1..5000 ms settle.
        """;

    internal static Options Parse(string[] args)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        var headless = false;
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key == "--headless" && !headless) { headless = true; continue; }
            if (key is not ("--seed" or "--iterations" or "--duration" or "--interval" or "--settle") ||
                ++i >= args.Length || !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                !values.TryAdd(key, value)) throw new ArgumentException(Usage);
        }

        int Number(string key, int fallback, int min, int max)
        {
            var value = values.GetValueOrDefault(key, fallback);
            if (value < min || value > max) throw new ArgumentException($"{key} expects a whole number from {min} to {max}.");
            return value;
        }
        if (!headless && !values.ContainsKey("--iterations") && !values.ContainsKey("--duration")) throw new ArgumentException(Usage);
        return new Options(headless, Number("--seed", 20261229, 0, int.MaxValue),
            Number("--iterations", values.ContainsKey("--duration") ? 1_000_000 : 100, 1, 1_000_000),
            Number("--duration", 86_400, 1, 86_400), Number("--interval", headless ? 0 : 180, 0, 60_000),
            Number("--settle", 65, 1, 5000));
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [] or ["--help"] or ["-h"]) { Console.WriteLine(Options.Usage); return 0; }
        Options options;
        try { options = Options.Parse(args); }
        catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 2; }

        using var interrupt = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; interrupt.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (options.Headless) return RunAsync(options, interrupt.Token).GetAwaiter().GetResult();
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                Console.Error.WriteLine("A live soak requires Windows 10 build 19041 or newer.");
                return 2;
            }
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var code = 1;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try { code = await RunAsync(options, interrupt.Token); }
                catch (Exception ex) { Console.Error.WriteLine(ErrorCode(ex)); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
            return code;
        }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    private static async Task<int> RunAsync(Options options, CancellationToken interrupt)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(interrupt);
        budget.CancelAfter(TimeSpan.FromSeconds(options.DurationSeconds));
        var token = budget.Token;
        using var report = new Report(options);
        var run = Stopwatch.StartNew();
        var reason = "iterations";
        string? fatal = null;
        try
        {
            if (options.Headless)
            {
                Scene.CheckOracle(options.Seed);
                DiagnosticControls.Check(options);
                var sample = new Latencies();
                for (var i = 1; i <= 100; i++) sample.Add(i);
                if (sample.Percentile(50) != 50 || sample.Percentile(95) != 95)
                    throw new InvalidOperationException("Percentile check failed.");
            }

            // Probe the bounded worker first. It never initializes a capture device, preserving
            // the first measured acquisition as the cold WGC call in live mode.
            await ProbeCancellationAsync(null, report, token);
            token.ThrowIfCancellationRequested();
            using var windows = options.Headless ? null : new CoveredWindows();
            for (var i = 0; i < options.Iterations; i++)
            {
                token.ThrowIfCancellationRequested();
                using var scene = new Scene(options.Seed, i);
                var afterProbe = i % 128 == 1;
                var sample = new Measurement(windows is not null, afterProbe);
                if (windows is not null) await windows.PaintAsync(scene, options.SettleMs, token, sample);
                if (afterProbe) await ProbeCancellationAsync(windows, report, token);

                CapturedClientFrame? frame = null;
                string? issue;
                double? verifyMs = null;
                Exception? failure = null;
                try
                {
                    sample.Started = CaptureTrace.Now;
                    frame = windows is null ? scene.SyntheticFrame() : await windows.CaptureAsync(token, sample.Trace);
                    sample.Finish();
                    token.ThrowIfCancellationRequested();
                    report.Captured(frame, sample.AcquisitionMs);
                    var check = Stopwatch.GetTimestamp();
                    issue = scene.Check(frame, options.Headless);
                    verifyMs = Stopwatch.GetElapsedTime(check).TotalMilliseconds;
                }
                catch (Exception ex) when (ex is not FixtureViolation and not OperationCanceledException and not OutOfMemoryException)
                {
                    sample.Finish();
                    issue = ErrorCode(ex);
                    failure = ex;
                }
                report.Complete(scene, issue, verifyMs, frame, sample, failure);
                if (i + 1 < options.Iterations && options.IntervalMs > 0) await Task.Delay(options.IntervalMs, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            reason = interrupt.IsCancellationRequested ? "interrupted" : "duration";
        }
        catch (Exception ex)
        {
            reason = "aborted";
            fatal = ErrorCode(ex);
            Console.Error.WriteLine($"Stopped safely: {fatal}");
        }

        Console.WriteLine(report.Serialize(reason, run.Elapsed.TotalSeconds, fatal));
        if (reason == "interrupted") return 130;
        return fatal is null && report.Success ? 0 : 1;
    }

    private static async Task ProbeCancellationAsync(CoveredWindows? windows, Report report, CancellationToken token)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = Stopwatch.GetTimestamp();
        var pending = windows is null ? BusyWorkerAsync() : (Task)windows.CaptureAsync(cancel.Token);
        if (windows is null) await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
        else await Task.Delay(4, token);
        var started = Stopwatch.GetTimestamp();
        var completedBeforeCancel = pending.IsCompleted;
        cancel.Cancel();
        string? miss = completedBeforeCancel ? "completed_before_cancel" : "completed_after_cancel";
        try { await pending.WaitAsync(TimeSpan.FromSeconds(2), token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && cancel.IsCancellationRequested)
        {
            miss = completedBeforeCancel ? "cancelled_before_probe" : null;
        }
        catch (TimeoutException) { miss = "did_not_stop"; }
        token.ThrowIfCancellationRequested();
        report.Cancellation(Stopwatch.GetElapsedTime(started).TotalMilliseconds, miss, windows is not null,
            Stopwatch.GetElapsedTime(requested, started).TotalMilliseconds);
        if (windows is not null) windows.AssertCovered();

        async Task BusyWorkerAsync()
        {
            using var captured = await WindowFrameCapture.RunBoundedAsync(async ct =>
            {
                entered.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new CapturedPixels(new Mat(), "Synthetic");
            }, TimeSpan.FromSeconds(6), cancel.Token);
        }
    }
}
