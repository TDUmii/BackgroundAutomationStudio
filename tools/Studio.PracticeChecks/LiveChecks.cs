using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using Microsoft.Win32.SafeHandles;
using static Studio.PracticeChecks.Program;
using static Studio.PracticeChecks.PrivateWindows;

namespace Studio.PracticeChecks;

internal sealed partial class LiveChecks(Plan plan, CancellationTokenSource stop)
{
    private CancellationToken Token => stop.Token;

    internal async Task RunAsync()
    {
        Require(!plan.Quiet, "quiet-requires-passive-checks");
        // A live check is a deliberate desktop operation. Do not take focus while a user
        // is interacting with another program. Never inspect the original window's title.
        var prior = NativeMethods.GetForegroundWindow();
        var cursor = Cursor();
        var before = LastInput();
        await Task.Delay(2000, Token);
        Require(prior == NativeMethods.GetForegroundWindow() && Same(cursor, Cursor()) &&
                LastInput() == before && Released && !ManualInterruption, "desktop-not-idle");
        using var control = new ControlWindow(stop, plan);
        control.Show();
        var guard = control.Handle;
        var guardLost = false;
        void CheckSetup()
        {
            Token.ThrowIfCancellationRequested();
            Require(!guardLost && NativeMethods.GetForegroundWindow() == guard && Same(cursor, Cursor()) &&
                LastInput() == before && Released && !ManualInterruption, "setup-interrupted");
        }
        CheckSetup();
        control.Lost += () => guardLost = true;
        using var parent = Process.GetCurrentProcess();
        var session = Guid.NewGuid().ToString("N");
        var request = plan.Child(session, parent.Id, parent.StartTime.ToUniversalTime().Ticks);
        CheckSetup();
        using var child = Process.Start(request) ?? throw new CheckFailure("child-did-not-start");
        IntPtr room = IntPtr.Zero;
        var clean = false;
        try
        {
            _ = child.SafeHandle;
            Require(child.Id != Environment.ProcessId && SameImage(child, plan.Package.Exe), "child-image");
            var wantedTitle = PracticeRoomProject.WindowTitle(session, plan.Vi);
            var started = Stopwatch.GetTimestamp();
            while (room == IntPtr.Zero)
            {
                CheckSetup();
                Require(!child.HasExited && Stopwatch.GetElapsedTime(started).TotalSeconds < 30, "room-not-ready");
                child.Refresh();
                var candidate = child.MainWindowHandle;
                if (candidate != IntPtr.Zero && NativeMethods.IsWindowVisible(candidate) &&
                    NativeMethods.GetWindowThreadProcessId(candidate, out var pid) != 0 && pid == child.Id &&
                    Title(candidate) == wantedTitle)
                {
                    room = candidate;
                    break;
                }
                await Task.Delay(50, Token);
            }
            await Task.Delay(220, Token);
            CheckSetup();
            Require(SameImage(child, plan.Package.Exe) && !child.HasExited, "child-exited");
            var actual = new WindowManager().GetTarget(room);
            Require(PracticeRoomProject.MatchesLaunch(actual, child.Id, session, plan.Vi) &&
                actual.LastKnownHwnd == room.ToInt64() && actual.ReferenceClientWidth > 0 && actual.ReferenceClientHeight > 0 &&
                NativeMethods.GetAncestor(room, NativeMethods.GaRoot) == room, "room-identity");
            var project = PracticeRoomProject.Create(actual, plan.Engine, plan.Vi);
            var target = project.Target!;
            _ = new Evidence(project.Actions);
            var bounds = Client.Read(room);
            CheckSetup();
            if (plan.Background)
            {
                control.Cover(bounds);
                await Task.Delay(160, Token);
                CheckSetup();
                control.Arm();
            }
            else
            {
                // Activate once, while the only other focused surface is our idle guard.
                // The runner cannot recover or redirect focus if the user interrupts.
                Require(!child.HasExited && NativeMethods.GetWindowThreadProcessId(room, out var pid) != 0 &&
                    pid == child.Id && Title(room) == wantedTitle && LastInput() == before &&
                    NativeMethods.GetForegroundWindow() == guard && NativeMethods.SetForegroundWindow(room), "room-activation");
                await Task.Delay(180, Token);
                Require(NativeMethods.GetForegroundWindow() == room && Same(cursor, Cursor()) && Released &&
                    !ManualInterruption && LastInput() == before, "activation-interrupted");
            }

            var windows = new PrivateWindows(child, room, guard, target, plan.Background, cursor, stop);
            windows.Check();
            using var done = new CancellationTokenSource();
            var monitor = Task.Run(() => windows.WatchAsync(done.Token));
            try
            {
                var current = await ObserveAsync(windows, room, complete: false, Token);
                Console.WriteLine($"PASS child verified=true initial={current.Method} active={(plan.Background ? "guard" : "room")} start=blue");
                for (var iteration = 1; iteration <= plan.Iterations; iteration++)
                {
                    Token.ThrowIfCancellationRequested();
                    var proof = new Evidence(project.Actions);
                    windows.Begin(proof);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(43));
                    using var runner = new BackgroundAutomationRunner(windows, () => plan.Engine, () => 75, new ObservedMatcher(windows, proof));
                    using var report = new PracticeReport(runner, project, plan.Engine);
                    runner.CurrentActionChanged += (_, action) =>
                    {
                        if (action == null) return;
                        windows.Check();
                        proof.Advance(action);
                        report.Advance();
                    };
                    var start = Stopwatch.GetTimestamp();
                    // Production runner, in-source project and ordinary matcher. Never run
                    // an externally supplied workflow or accept a caller-supplied HWND.
                    await runner.RunAsync(target, project.Actions, PlaybackRunOptions.Count(1), deadline.Token)
                        .WaitAsync(deadline.Token);
                    deadline.Token.ThrowIfCancellationRequested();
                    Require(!runner.IsRunning && !runner.IsPaused, "runner-not-idle");
                    proof.Finish();
                    report.Verify();
                    windows.Check();
                    Require(Released && (plan.Background || windows.SawButton && windows.SawRight), "missing-input-evidence");
                    current = await ObserveAsync(windows, room, complete: true, deadline.Token);
                    Require(Released, "held-after-proof");
                    Console.WriteLine($"PASS iteration={iteration} steps={proof.ExpectedCount} scans={proof.Scans} " +
                        $"finish={current.Method} signal=green beacon=green release=verified elapsed_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}");
                }
                await windows.RestoreOnSuccessAsync(Token);
                windows.Check();
                Console.WriteLine($"PASS guards={windows.Checks} cursor={(plan.Background ? "unchanged" : "restored")} focus=retained");
            }
            finally { done.Cancel(); await monitor; }
            clean = true;
        }
        finally
        {
            control.Disarm();
            // A retained child handle, never a new PID lookup, is the only escalation target.
            if (!child.HasExited && room != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(room, out var pid) != 0 &&
                pid == child.Id && CaptionEquals(room, PracticeRoomProject.WindowTitle(session, plan.Vi)))
            {
                NativeMethods.PostMessage(room, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try { await child.WaitForExitAsync(grace.Token); }
                catch (OperationCanceledException) when (grace.IsCancellationRequested) { }
            }
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: false); }
                catch (InvalidOperationException) when (child.HasExited) { }
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(grace.Token);
                if (clean) throw new CheckFailure("forced-shutdown");
            }
            if (clean) Require(child.ExitCode == 0, "unclean-room-exit");
        }
        if (plan.Background)
            Require(!guardLost && NativeMethods.GetForegroundWindow() == guard && Same(cursor, Cursor()) && Released,
                "guard-changed-during-shutdown");
        Console.WriteLine("PASS room_exit=clean");
    }

    private async Task<CapturedClientFrame> ObserveAsync(PrivateWindows windows, IntPtr room, bool complete, CancellationToken token)
    {
        windows.CheckTarget(room);
        var frame = await WindowFrameCapture.CaptureClientAsync(room, token);
        windows.CheckTarget(room);
        Require(frame.Width == windows.Bounds.Width && frame.Height == windows.Bounds.Height, "witness-dimensions");
        Evidence.ConfirmWitness(frame, plan.Background, complete);
        return frame;
    }

    private static bool CaptionEquals(IntPtr room, string expected)
    {
        var caption = new StringBuilder(256);
        return NativeMethods.GetWindowText(room, caption, caption.Capacity) > 0 && caption.ToString() == expected;
    }

    private static bool SameImage(Process child, string exe)
    {
        var buffer = new StringBuilder(32768);
        var size = buffer.Capacity;
        return QueryImage(child.SafeHandle, 0, buffer, ref size) && size > 0 &&
            string.Equals(Path.GetFullPath(buffer.ToString(0, size)), exe, StringComparison.OrdinalIgnoreCase);
    }

    internal static uint LastInput()
    {
        var state = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        Require(GetLastInputInfo(ref state), "idle-state-unavailable");
        return state.Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { internal uint Size, Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryImage(SafeProcessHandle process, uint flags, StringBuilder buffer, ref int size);
}

/// <summary>One ordinary non-topmost guard. Its only action is emergency cancellation.</summary>
internal sealed class ControlWindow : IDisposable
{
    private readonly Window _window;
    private readonly CancellationTokenSource _stop;
    private bool _armed, _closing;
    internal IntPtr Handle { get; private set; }
    internal event Action? Lost;

    internal ControlWindow(CancellationTokenSource stop, Plan plan)
    {
        _stop = stop;
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        details.Children.Add(new TextBlock
        {
            Text = plan.Vi ? "Đang kiểm tra phòng tập" : "Checking the practice room",
            Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center
        });
        details.Children.Add(new TextBlock
        {
            Text = plan.Vi ? "Để máy ở trạng thái rảnh. Nhấn Esc để dừng." : "Leave the desktop idle. Press Esc to stop.",
            Foreground = new SolidColorBrush(Color.FromRgb(194, 212, 239)), FontSize = 14,
            Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center
        });
        _window = new Window
        {
            Title = "Studio PracticeChecks", Content = details, Width = 428, Height = 125,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = false,
            Background = new SolidColorBrush(Color.FromRgb(23, 32, 48))
        };
        _window.Deactivated += (_, _) => { Lost?.Invoke(); if (_armed) _stop.Cancel(); };
        _window.PreviewKeyDown += (_, _) => _stop.Cancel();
        _window.PreviewMouseDown += (_, _) => _stop.Cancel();
        _window.Closing += (_, _) => { if (!_closing) _stop.Cancel(); };
    }

    internal void Show()
    {
        _stop.Token.ThrowIfCancellationRequested();
        _window.Show();
        Handle = new WindowInteropHelper(_window).Handle;
        Require(Handle != IntPtr.Zero && NativeMethods.GetForegroundWindow() == Handle, "control-needs-foreground");
    }

    internal void Cover(Client bounds)
    {
        _stop.Token.ThrowIfCancellationRequested();
        Require(NativeMethods.SetWindowPos(Handle, IntPtr.Zero, bounds.X - 6, bounds.Y - 6,
            bounds.Width + 12, bounds.Height + 12, NativeMethods.SwpNoActivate), "cover-placement");
    }

    internal void Arm() => _armed = true;
    internal void Disarm() => _armed = false;
    public void Dispose()
    {
        _closing = true;
        _armed = false;
        if (_window.IsVisible) _window.Close();
    }
}
