using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace Studio.GameProbe;

/// <summary>Explicit local integration test for the real Steam service, capture path and Studio runner.</summary>
internal static class Program
{
    private const string StopShortcut = "CTRL+SHIFT+F9";
    private const string Usage = """
        Studio.GameProbe --list
        Studio.GameProbe APPID [--launch] [--wait MS] [--before NEW.png]
            [--run STEPS.txt | --project PROJECT.json] [--mode foreground|background]
            [--press MS] [--after MS] [--check-only]
            [--capture NEW.png] [--timeout SECONDS] [--reference WIDTHxHEIGHT] [--cover]

        Default: inspect a running game without sending input. --launch requests Steam startup only
        if the title is installed and not running. --run or --project requires an explicit mode.
        Both run once. Project launch preferences cannot override a missing --launch flag.
        --check-only validates the steps and profile offline. It does not connect, capture or register a hotkey.
        Foreground mode takes the real keyboard and pointer. Ctrl+Shift+F9 stops the test.
        --cover puts a small local test window over the target before the test.
        Use a private offline test screen. No script or screenshot is uploaded.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [] or ["--help"] or ["-h"]) { Console.WriteLine(Usage); return 0; }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var code = 1;
        dispatcher.InvokeAsync(async () =>
        {
            try { await RunAsync(args, stop); code = 0; }
            catch (OperationCanceledException) { Console.Error.WriteLine("STOPPED by user or time limit."); code = 2; }
            catch (Exception error) { Console.Error.WriteLine($"{error.GetType().Name}: {error.Message}"); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
        });
        Dispatcher.Run();
        return code;
    }

    private static async Task RunAsync(string[] args, CancellationTokenSource stop)
    {
        var windows = new WindowManager();
        var service = new SteamGameService(windows);
        if (args is ["--list"])
        {
            foreach (var app in await service.GetInstalledGamesAsync(stop.Token))
                Console.WriteLine($"{app.AppId}\t{app.Name}");
            return;
        }
        if (!uint.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
            throw new ArgumentException(Usage);

        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--launch" or "--cover" or "--wait" or "--before" or "--run" or "--project" or "--check-only" or "--mode" or "--press" or
                "--after" or "--capture" or "--timeout" or "--reference")) throw new ArgumentException(Usage);
            var value = key is "--launch" or "--cover" or "--check-only" ? "true" : ++i < args.Length ? args[i] : throw new ArgumentException(Usage);
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--") || !flags.TryAdd(key, value))
                throw new ArgumentException(Usage);
        }
        int Number(string key, int fallback, int minimum, int maximum)
        {
            if (!flags.TryGetValue(key, out var value)) return fallback;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
                n >= minimum && n <= maximum) return n;
            throw new ArgumentException($"{key} must be {minimum}..{maximum}.");
        }
        var timeout = Number("--timeout", 120, 1, 900);
        var wait = Number("--wait", 0, 0, 120_000);
        var after = Number("--after", 0, 0, 120_000);
        var press = Number("--press", 65, 10, 1000);
        var scriptPath = flags.GetValueOrDefault("--run");
        var projectPath = flags.GetValueOrDefault("--project");
        var check = flags.ContainsKey("--check-only");
        var run = scriptPath != null || projectPath != null;
        if (scriptPath != null && projectPath != null || projectPath != null && flags.ContainsKey("--reference") ||
            check && (!run || flags.Keys.Any(key => key is not ("--project" or "--run" or "--mode" or "--timeout" or "--check-only"))))
            throw new ArgumentException(Usage);
        var mode = flags.GetValueOrDefault("--mode") switch
        {
            "foreground" when run => PlaybackModes.GameForeground,
            "background" when run => PlaybackModes.GameBackground,
            null when !run => null,
            _ => throw new ArgumentException("Use --run or --project with --mode. " + Usage)
        };
        var reference = flags.GetValueOrDefault("--reference")?.Split('x');
        var width = 0;
        var height = 0;
        if (reference != null && (reference.Length != 2 || !int.TryParse(reference[0], out width) ||
            !int.TryParse(reference[1], out height) || width is < 1 or > 65535 || height is < 1 or > 65535)) throw new ArgumentException(Usage);
        var beforePath = flags.GetValueOrDefault("--before");
        var capturePath = flags.GetValueOrDefault("--capture");
        if (beforePath != null && capturePath != null &&
            Path.GetFullPath(beforePath).Equals(Path.GetFullPath(capturePath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose two different screenshot paths.");
        foreach (var path in new[] { beforePath, capturePath }.OfType<string>())
        {
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || File.Exists(path))
                throw new IOException("Screenshots require a new .png path.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        }

        stop.CancelAfter(TimeSpan.FromSeconds(timeout));
        var token = stop.Token;
        var timer = Stopwatch.StartNew();
        void Log(string line) => Console.WriteLine($"[{timer.ElapsedMilliseconds,6} ms] {line}");
        var profile = new WindowTarget { SteamAppId = id, LaunchOnRun = flags.ContainsKey("--launch"),
            SteamWarmupSeconds = 0, ReferenceClientWidth = width, ReferenceClientHeight = height, ScaleToClient = reference != null };
        IReadOnlyList<AutomationAction>? actions = null;
        if (projectPath != null)
        {
            var project = await new ProjectService().LoadAsync(projectPath, token);
            if (project.Target is not { IsSteam: true } saved || saved.SteamAppId != id)
                throw new InvalidDataException("Select the same Steam AppID as the project.");
            if (project.GameLock?.Matches(saved, mode) == false)
                throw new InvalidDataException("The requested mode differs from the project game lock.");
            profile = saved;
            profile.LaunchOnRun &= flags.ContainsKey("--launch");
            actions = WorkflowFunctionExpander.Plan(project.Actions, project.Functions).Steps;
        }
        else if (scriptPath != null)
        {
            if (new FileInfo(scriptPath).Length > ProjectIntegrity.MaximumFileBytes) throw ProjectIntegrity.TooLarge();
            var parsed = new ScriptParser().Parse(await File.ReadAllTextAsync(scriptPath, token));
            if (!parsed.IsValid) throw new InvalidDataException(string.Join(Environment.NewLine, parsed.Errors));
            actions = WorkflowFunctionExpander.Plan(parsed.Actions, []).Steps;
        }
        // An offline rehearsal must reject the same reserved stop chord as a live run.
        // GameProbe owns only this shortcut. Studio's configurable recording and pause
        // shortcuts do not apply to this independent command line tool.
        var reserved = new StudioShortcuts(new AppSettings { RunHotkey = StopShortcut }, pause: false, record: false);
        if (actions != null) WorkflowPreflight.Validate(actions, profile, null, token, mode, reserved);
        if (check)
        {
            Log($"OFFLINE_CHECK_OK AppID={id} steps={actions!.Count} mode={mode} inputs=0");
            return;
        }
        using var sink = new HwndSource(new HwndSourceParameters("Studio.GameProbe.Stop")
            { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 });
        using var hotkey = new GlobalHotkeyService();
        if (run)
        {
            hotkey.Pressed += (_, _) => stop.Cancel();
            if (!hotkey.Register(sink.Handle, StopShortcut))
                throw new InvalidOperationException("Cannot register Ctrl+Shift+F9. Close Studio or the conflicting program before a live test.");
            Log($"Emergency stop: Ctrl+Shift+F9. Mode: {mode}.");
        }

        var session = new SteamTargetSession(service);
        var result = await session.ConnectForPlaybackAsync(profile, flags.ContainsKey("--launch"),
            seconds => Log($"Steam startup delay: {seconds} s"), token);
        var target = result.Target;
        var hwnd = new IntPtr(target.LastKnownHwnd);
        Log($"App {id} | {(result.LaunchRequested ? "Steam launch requested" : "attached")} | {target.ProcessName} | {target.ReferenceClientWidth}x{target.ReferenceClientHeight}");
        void CheckTarget()
        {
            token.ThrowIfCancellationRequested();
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != target.ProcessId || target.VerifySteamWindow?.Invoke(hwnd) != true || windows.Resolve(target) != hwnd)
                throw new InvalidOperationException("The selected game window changed. No further input will be sent.");
        }
        async Task CaptureAsync(string? path)
        {
            if (path == null) return;
            CheckTarget();
            var frame = await WindowFrameCapture.CaptureClientAsync(hwnd, token);
            CheckTarget();
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await stream.WriteAsync(frame.Png, token);
            Log($"Frame {Path.GetFileName(path)} | {frame.Width}x{frame.Height} | {frame.Method} | {frame.Png.Length:N0} bytes");
            if (frame.FallbackReason is { } reason) Log($"Capture fallback: {reason}");
        }

        await Task.Delay(wait, token);
        CheckTarget();
        using var cover = flags.ContainsKey("--cover") ? new TestCover() : null;
        if (cover != null)
        {
            await Task.Delay(500, token);
            if (!cover.IsForeground) throw new InvalidOperationException("Could not focus the test window. No steps were run.");
        }
        Log($"Game foreground: {NativeMethods.GetForegroundWindow() == hwnd}");
        await CaptureAsync(beforePath);
        if (actions != null)
        {
            CheckTarget();
            WorkflowPreflight.Validate(actions, target, ClientGeometry.ReadSize(hwnd), token, mode, reserved);
            using var runner = new BackgroundAutomationRunner(windows, () => mode!, () => press);
            runner.StatusChanged += (_, text) => Log(text);
            var index = 0;
            runner.CurrentActionChanged += (_, step) =>
            {
                if (step == null) return;
                CheckTarget();
                Log($"Step {++index}/{actions.Count}: {step.ActionType}");
            };
            await runner.RunAsync(target, actions, PlaybackRunOptions.Count(1), token);
            token.ThrowIfCancellationRequested();
        }
        await Task.Delay(after, token);
        if (cover != null && mode != PlaybackModes.GameForeground && !cover.IsForeground)
            throw new InvalidOperationException("Background test lost focus on the cover.");
        Log($"Game foreground: {NativeMethods.GetForegroundWindow() == hwnd}");
        await CaptureAsync(capturePath);
        Log("Probe completed. Verify the expected game state independently.");
    }

    private sealed class TestCover : IDisposable
    {
        private readonly Window _window = new()
        {
            Width = 460, Height = 230, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Title = "Studio - focus test", Content = new TextBlock
            {
                Text = "Studio is testing window focus.\nCtrl+Shift+F9 stops playback.",
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 17
            }
        };
        public TestCover() { _window.Show(); _window.Activate(); }
        public bool IsForeground => NativeMethods.GetForegroundWindow() == new WindowInteropHelper(_window).Handle;
        public void Dispose() => _window.Close();
    }
}
