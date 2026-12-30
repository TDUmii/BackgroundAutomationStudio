using System.Diagnostics;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

internal sealed partial class LiveChecks
{
    internal async Task RunQuietAsync()
    {
        Require(plan.Quiet && plan.Background && !plan.Package.InspectOnly, "quiet-background-only");
        using var parent = Process.GetCurrentProcess();
        var session = Guid.NewGuid().ToString("N");
        var title = PracticeRoomProject.WindowTitle(session, plan.Vi);
        var marker = PracticeRoomWindow.QuietMarker(session);
        var request = plan.Child(session, parent.Id, parent.StartTime.ToUniversalTime().Ticks);
        Token.ThrowIfCancellationRequested();
        using var child = Process.Start(request) ?? throw new CheckFailure("quiet-child-not-started");
        QuietCover? cover = null;
        IntPtr room = IntPtr.Zero;
        uint thread = 0;
        var clean = false;
        try
        {
            _ = child.SafeHandle;
            Require(child.Id != Environment.ProcessId && SameImage(child, plan.Package.Exe), "quiet-child-image");
            var launched = Stopwatch.GetTimestamp();
            var waitingFor = "quiet-window-not-created";
            while (room == IntPtr.Zero)
            {
                Token.ThrowIfCancellationRequested();
                Require(!child.HasExited, "quiet-child-closed-before-ready");
                Require(Stopwatch.GetElapsedTime(launched).TotalSeconds < 30, waitingFor);
                child.Refresh();
                var candidate = child.MainWindowHandle;
                if (candidate != IntPtr.Zero)
                {
                    Require(NativeMethods.GetWindowThreadProcessId(candidate, out var pid) != 0 && pid == child.Id &&
                        NativeMethods.GetForegroundWindow() != candidate, "quiet-startup-identity");
                    var tagged = QuietWindows.Tagged(candidate, marker, pid);
                    var caption = CaptionEquals(candidate, title);
                    waitingFor = !caption ? "quiet-caption-not-ready" : "quiet-session-tag-missing";
                    if (tagged && caption)
                    {
                        room = candidate;
                        thread = NativeMethods.GetWindowThreadProcessId(room, out var verifiedPid);
                        Require(thread != 0 && verifiedPid == child.Id, "quiet-startup-owner");
                        break;
                    }
                }
                await Task.Delay(40, Token);
            }
            // Let WPF's initial SizeToContent and DPI layout finish offscreen.
            await Task.Delay(150, Token);
            Require(SameImage(child, plan.Package.Exe) && !child.HasExited, "quiet-child-exited");
            var actual = new WindowManager().GetTarget(room);
            var initial = QuietWindows.Read(room, (uint)child.Id, marker);
            Require(PracticeRoomProject.MatchesLaunch(actual, child.Id, session, plan.Vi) && initial.Valid(false) &&
                initial.Thread == thread && NativeMethods.GetForegroundWindow() != room, "quiet-room-mismatch");
            var project = PracticeRoomProject.Create(actual, PlaybackModes.GameBackground, plan.Vi);
            QuietEvidence.Literal(project.Actions);
            // Only the three passive checks can demand a streak. A held gate must
            // release the key on the very first matching observation.
            foreach (var i in new[] { 1, 4, 5 })
                ((ColorScanAction)project.Actions[i]).Confirmations = plan.Confirmations;
            QuietEvidence.Literal(project.Actions, plan.Confirmations);
            cover = new QuietCover(initial.Outer, marker, stop);
            var windows = new QuietWindows(child, initial, cover, project.Target!, marker, stop);
            using var done = new CancellationTokenSource();
            var monitor = Task.Run(() => windows.WatchAsync(done.Token));
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                await Task.Delay(250, Token);
                var startFrame = await QuietEvidence.CaptureAsync(windows, Token);
                Evidence.ConfirmWitness(startFrame, background: true, complete: false);
                Console.WriteLine("PASS quiet_child=verified initial=Windows.Graphics.Capture signal=blue beacon=idle");
                for (var iteration = 1; iteration <= plan.Iterations; iteration++)
                {
                    windows.Check();
                    QuietEvidence.Literal(project.Actions, plan.Confirmations);
                    var proof = new Evidence(project.Actions);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(43));
                    var matcher = new QuietEvidence(windows, proof, project.Actions);
                    using var runner = new BackgroundAutomationRunner(windows, () => PlaybackModes.GameBackground,
                        () => 75, matcher, allowForegroundRecovery: false);
                    using var report = new PracticeReport(runner, project, plan.Engine);
                    runner.CurrentActionChanged += (_, action) =>
                    {
                        if (action == null) return;
                        windows.Check();
                        QuietEvidence.Literal(project.Actions, plan.Confirmations);
                        proof.Advance(action);
                        report.Advance();
                    };
                    var start = Stopwatch.GetTimestamp();
                    var run = runner.RunAsync(windows.Target, project.Actions, PlaybackRunOptions.Count(1), deadline.Token);
                    try { await run.WaitAsync(deadline.Token); }
                    finally
                    {
                        if (!run.IsCompleted)
                        {
                            runner.Stop();
                            await run.WaitAsync(TimeSpan.FromSeconds(3));
                        }
                    }
                    deadline.Token.ThrowIfCancellationRequested();
                    windows.Check();
                    Require(!runner.IsRunning && !runner.IsPaused, "quiet-runner-busy");
                    proof.Finish();
                    report.Verify();
                    Require(matcher.Frames == proof.Scans, "quiet-incomplete-scan-evidence");
                    var endFrame = await QuietEvidence.CaptureAsync(windows, deadline.Token);
                    Evidence.ConfirmWitness(endFrame, background: true, complete: true);
                    Console.WriteLine($"PASS quiet_iteration={iteration} steps=6 wgc_scans={proof.Scans} " +
                        $"confirmed={proof.Streak(2)},{proof.Streak(5)},{proof.Streak(6)} held={proof.Streak(3)} " +
                        $"reset=blue drive=green route=amber finish=green beacon=green elapsed_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}");
                }
                windows.Check();
                Console.WriteLine($"PASS quiet_guards={windows.Checks} fixture_activation=not-observed recovery=disabled " +
                    "cursor=not-sampled physical_keys=not-sampled input=targeted-messages-only");
            }
            finally { done.Cancel(); await monitor; }
            windows.Check();
            clean = true;
        }
        finally
        {
            // Keep the disabled cover in place until the verified child has exited.
            try
            {
                if (!child.HasExited && room != IntPtr.Zero && thread != 0 &&
                    NativeMethods.GetWindowThreadProcessId(room, out var pid) == thread && pid == child.Id &&
                    QuietWindows.Tagged(room, marker, pid) && CaptionEquals(room, title))
                {
                    NativeMethods.PostMessage(room, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { await child.WaitForExitAsync(grace.Token); }
                    catch (OperationCanceledException) when (grace.IsCancellationRequested) { }
                }
                if (!child.HasExited)
                {
                    try { child.Kill(entireProcessTree: false); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    if (clean) throw new CheckFailure("quiet-forced-shutdown");
                }
                if (clean)
                {
                    Require(child.ExitCode == 0, "quiet-unclean-exit");
                    Require(cover != null && NativeMethods.GetForegroundWindow() != cover.Handle &&
                        QuietWindows.Read(cover.Handle, (uint)Environment.ProcessId, marker).Valid(true),
                        "quiet-cover-lost-at-shutdown");
                }
            }
            finally { cover?.Dispose(); }
        }
        Token.ThrowIfCancellationRequested();
        Console.WriteLine("PASS quiet_room_exit=clean");
    }
}
