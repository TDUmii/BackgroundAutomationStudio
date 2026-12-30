using System.Diagnostics;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using BackgroundAutomationStudio.Services;

namespace Studio.DesktopChecks;

internal static class Program
{
    private const string Usage = """
        Studio.DesktopChecks [--self-test | --headless | --live [--recorder | --covered-capture | --visual-keys]]
        Default and --headless check the verifier only. No windows, captures or input.
        --live creates two test windows and exercises the real Studio runner and capture path.
        --live --recorder runs only the recorder checks. It installs temporary recording hooks,
        sends test keystrokes and performs three mouse drags inside the private test window.
        --live --covered-capture checks cold and warm covered captures only. No input is sent.
        --live --visual-keys runs held color/image waits using real arrow keys and a covered receiver.
        Leave the desktop idle. Escape, Ctrl+Shift+F7 or Ctrl+C stops the live check.
        This tool accepts no window handle, project, script or external target.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--help"] or ["-h"]) { Console.WriteLine(Usage); return 0; }
        if (args is not ([] or ["--self-test"] or ["--headless"] or ["--live"] or
            ["--live", "--recorder" or "--covered-capture" or "--visual-keys"]))
        {
            Console.Error.WriteLine(Usage);
            return 64;
        }
        try { Evidence.SelfTest(); }
        catch (Exception error) { Console.Error.WriteLine($"SELF_TEST_FAILED {error.Message}"); return 1; }
        if (args is not ["--live", ..])
        {
            Console.WriteLine("DESKTOP_CHECKS_OK mode=self-test desktop_activity=none");
            return 0;
        }

        var recorder = args is ["--live", "--recorder"];
        var captureOnly = args is ["--live", "--covered-capture"];
        var visualKeys = args is ["--live", "--visual-keys"];
        var mode = recorder ? "recorder" : captureOnly ? "covered-capture" : visualKeys ? "visual-keys" : "live";
        Console.WriteLine("LIVE CHECKS on two private windows. Stop with Escape, Ctrl+Shift+F7 or Ctrl+C.");
        if (recorder) Console.WriteLine("RECORDER real hooks, temporary test hotkeys and three mouse drags. Keep the desktop idle.");
        if (captureOnly) Console.WriteLine("CAPTURE ONLY cold and warm covered WGC frames. No input is sent.");
        if (visualKeys) Console.WriteLine("VISUAL KEYS real UP+RIGHT, receiver-driven color and image changes, no pointer input.");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Console.CancelKeyPress += (_, args) => { args.Cancel = true; stop.Cancel(); };
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var result = 1;
        dispatcher.InvokeAsync(async () =>
        {
            var timer = Stopwatch.StartNew();
            try
            {
                using var sink = new HwndSource(new HwndSourceParameters("Studio.DesktopChecks.Stop")
                    { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 });
                using var hotkey = new GlobalHotkeyService();
                hotkey.Pressed += (_, _) => stop.Cancel();
                if (!hotkey.Register(sink.Handle, "CTRL+SHIFT+F7"))
                    throw new InvalidOperationException("Ctrl+Shift+F7 is already in use. No live input started.");
                var checks = new LiveChecks(stop);
                await checks.RunAsync(recorder ? sink.Handle : null, captureOnly, visualKeys);
                Console.WriteLine($"DESKTOP_CHECKS_OK mode={mode} passed={checks.Passed} elapsed_ms={timer.ElapsedMilliseconds}");
                result = 0;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("DESKTOP_CHECKS_STOPPED Emergency stop, deadline, ownership or focus guard.");
                result = 2;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"DESKTOP_CHECKS_FAILED {error.GetType().Name} {error.Message}");
            }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
        });
        Dispatcher.Run();
        return result;
    }
}
