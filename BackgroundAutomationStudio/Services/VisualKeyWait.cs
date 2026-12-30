using System.Diagnostics;
using BackgroundAutomationStudio.Models;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Services;

/// <summary>A single, non-resumable game gesture. No input is sent until an actual frame
/// shows that a wait is unsatisfied. The game and keyboard recipient stay pinned throughout.</summary>
internal static class VisualKeyWait
{
    internal sealed record Delivery(GameHoldSequence.BindKey Bind, Action Verify, Func<ushort, bool>? IsDown = null)
    {
        internal bool Pressed { get; set; }
        internal Action? Started { get; init; }
    }

    // Limit abandoned native matchers as well as capture workers. A timed-out matcher never
    // gets to dispatch input or make another request, even if its native call returns later.
    private static readonly SemaphoreSlim ScanSlots = new(2, 2);
    internal static readonly TimeSpan ScanLimit = TimeSpan.FromSeconds(6);

    internal static void Validate(AutomationAction action, string? playbackMode = null)
    {
        if (action is not IVisualKeyWait { HoldKeys: { } chord } wait) return;
        if (playbackMode != null && !PlaybackModes.IsGame(playbackMode))
            throw new InvalidOperationException(L("Holding keys while waiting for an image or color requires game mode 2 or 3.",
                "Để giữ phím khi chờ ảnh hoặc màu, hãy chọn chế độ game 2 hoặc 3."));
        if (wait.TimeoutMilliseconds <= wait.PollIntervalMilliseconds)
            throw new InvalidOperationException(L("When holding keys, the timeout must exceed the scan interval.",
                "Khi giữ phím, thời gian chờ phải lớn hơn chu kỳ quét."));
        Resolve(chord);
    }

    private static ushort[] Resolve(string chord)
    {
        if (chord.Length > PointerKeyRules.MaxChordCharacters || chord.Any(char.IsControl) || !KeyNames.TryResolve(chord, out var keys))
            throw new InvalidOperationException(L("Enter one valid chord without duplicate keys, such as SHIFT+W.",
                "Hãy nhập một tổ hợp phím hợp lệ, không trùng phím, chẳng hạn SHIFT+W."));
        for (var i = 0; i < keys.Length; i++) keys[i] = KeyNames.PhysicalKey(keys[i]);
        return keys;
    }

    internal static async Task PlayAsync(IVisualKeyWait wait, string timeoutMessage, Func<CancellationToken, VisualMatchResult?> scan,
        Func<bool> ready, InputPause pause, Delivery delivery, CancellationToken token, TimeSpan? scanLimit = null,
        VisualWaitEvidence? evidence = null)
    {
        token.ThrowIfCancellationRequested();
        var keys = Resolve(wait.HoldKeys ?? string.Empty);
        var poll = TimeSpan.FromMilliseconds(wait.PollIntervalMilliseconds);
        var timeout = TimeSpan.FromMilliseconds(wait.TimeoutMilliseconds);
        var disappear = wait.WaitForDisappear;
        var blindLimit = scanLimit ?? ScanLimit;
        if (timeout <= poll || poll <= TimeSpan.Zero || blindLimit <= TimeSpan.Zero)
            throw new InvalidOperationException(L("Set a positive timeout longer than the scan interval.",
                "Hãy đặt thời gian chờ dương và lớn hơn chu kỳ quét."));

        var started = Stopwatch.GetTimestamp();
        TimeSpan Remaining() => timeout - Stopwatch.GetElapsedTime(started);
        // Do not pass this token to a matcher. A native worker that ignores Stop, or a slow
        // cancellation handler registered by that worker, must never keep a key held.
        using var cutoff = CancellationTokenSource.CreateLinkedTokenSource(token);
        cutoff.CancelAfter(timeout);
        var inputToken = cutoff.Token;
        Exception? failure = null;
        Exception? unavailable = null;
        CancellationTokenSource? worker = null;
        Task<VisualMatchResult?>? pending = null;
        var watchingScan = false;
        var epoch = pause.Epoch;
        var held = new HeldGameInput(inputToken, pause, ReadyForInput);

        bool ReadyForInput()
        {
            if (Remaining() <= TimeSpan.Zero) throw Timeout();
            delivery.Verify();
            var available = ready();
            // A focus check or recipient lookup can overlap Pause/Resume or a deadline.
            inputToken.ThrowIfCancellationRequested();
            if (!pause.IsSet || pause.Epoch != epoch) throw new GameInputInterruptedException(true);
            if (Remaining() <= TimeSpan.Zero) throw Timeout();
            return available;
        }

        TimeoutException Timeout() => new(watchingScan && Remaining() > TimeSpan.Zero
            ? L("Visual scanning stopped responding. The key hold was interrupted.",
                "Quá thời gian nhận diện. Đã dừng thao tác giữ phím.")
            : unavailable == null ? evidence?.Explain(timeoutMessage) ?? timeoutMessage : $"{timeoutMessage} {unavailable.Message}", unavailable);

        void Verify()
        {
            held.RequireReady();
            if (held.Started && delivery.IsDown != null && GameHoldSequence.Busy(keys, held, delivery.IsDown))
                throw new InvalidOperationException(L("Another modifier was pressed during the visual wait. Playback stopped.",
                    "Có phím bổ trợ khác được nhấn khi chờ nhận diện. Đã dừng quy trình."));
        }

        async Task DelayAsync(TimeSpan duration)
        {
            var before = Stopwatch.GetTimestamp();
            while (true)
            {
                Verify();
                var left = duration - Stopwatch.GetElapsedTime(before);
                if (left <= TimeSpan.Zero) return;
                await Task.Delay(Math.Clamp((int)Math.Ceiling(left.TotalMilliseconds), 1, 10), inputToken).ConfigureAwait(false);
            }
        }

        async Task<VisualMatchResult?> ObserveAsync()
        {
            Verify();
            if (!ScanSlots.Wait(0))
                throw new VisualCaptureException(L("Previous visual scans are still finishing. Try again shortly.",
                    "Các lượt nhận diện trước vẫn đang kết thúc. Hãy thử lại sau giây lát."));
            worker = new CancellationTokenSource();
            var workerToken = worker.Token;
            var begin = Stopwatch.GetTimestamp();
            watchingScan = held.Started && Remaining() > blindLimit;
            if (watchingScan) cutoff.CancelAfter(blindLimit);
            pending = Task.Run(() =>
            {
                try
                {
                    workerToken.ThrowIfCancellationRequested();
                    inputToken.ThrowIfCancellationRequested();
                    if (held.Paused) throw new GameInputInterruptedException(true);
                    return scan(workerToken);
                }
                finally { ScanSlots.Release(); }
            });
            while (!pending.IsCompleted)
            {
                await Task.WhenAny(pending, Task.Delay(10, inputToken)).ConfigureAwait(false);
                Verify();
                if (watchingScan && Stopwatch.GetElapsedTime(begin) >= blindLimit) throw Timeout();
            }
            Verify();
            if (watchingScan && Stopwatch.GetElapsedTime(begin) >= blindLimit) throw Timeout();
            try { return await pending.ConfigureAwait(false); }
            finally
            {
                pending = null;
                worker.Dispose();
                worker = null;
                if (watchingScan)
                {
                    inputToken.ThrowIfCancellationRequested();
                    var left = Remaining();
                    if (left <= TimeSpan.Zero) throw Timeout();
                    cutoff.CancelAfter(left);
                    watchingScan = false;
                }
            }
        }

        try
        {
            var busyAt = 0L;
            while (true)
            {
                Verify();
                VisualMatchResult? match;
                try { match = await ObserveAsync().ConfigureAwait(false); }
                catch (VisualCaptureException ex) when (ex.IsTransient && !held.Started && pending == null)
                {
                    // A failed pre-check never authorizes a key-down, or proves disappearance.
                    unavailable = ex;
                    evidence?.Observe(null);
                    await DelayAsync(poll).ConfigureAwait(false);
                    continue;
                }
                Verify();
                evidence?.Observe(match);
                if (match == null)
                {
                    unavailable = CaptureTarget.Changed();
                    if (held.Started) throw unavailable;
                    await DelayAsync(poll).ConfigureAwait(false);
                    continue;
                }
                unavailable = null;
                if (match.Found != disappear) break;
                if (!held.Started)
                {
                    if (delivery.IsDown != null && GameHoldSequence.Busy(keys, null, delivery.IsDown))
                    {
                        // Release of a physical Run shortcut may change the screen. Always
                        // check again before the first down instead of reusing this result.
                        if (busyAt == 0) busyAt = Stopwatch.GetTimestamp();
                        if (Stopwatch.GetElapsedTime(busyAt) >= TimeSpan.FromSeconds(3))
                            throw new InvalidOperationException(L("Release the required keys and modifiers before running.",
                                "Hãy nhả các phím cần dùng và phím bổ trợ trước khi chạy."));
                        await DelayAsync(poll).ConfigureAwait(false);
                        continue;
                    }
                    if (Remaining() <= poll) throw Timeout();
                    Verify();
                    try { GameHoldSequence.Transition(held, keys, delivery.Bind, delivery.IsDown, inputToken); }
                    finally
                    {
                        delivery.Pressed = held.Started;
                        if (delivery.Pressed) delivery.Started?.Invoke();
                    }
                    Verify();
                }
                await DelayAsync(poll).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (inputToken.IsCancellationRequested && !token.IsCancellationRequested)
        {
            var expired = Timeout();
            failure = expired;
            throw expired;
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            // Unwind input first, independently of the UI dispatcher and the scan's lifetime.
            held.Release();
            try { held.Finish(failure); }
            finally
            {
                if (worker != null && pending != null) _ = CancelAndObserveAsync(worker, pending);
                else worker?.Dispose();
            }
        }
        // Releasing a key and querying the recipient or foreground window can all run
        // callbacks. Do not credit a visual gate interrupted during any of these calls.
        void ConfirmCompletion()
        {
            token.ThrowIfCancellationRequested();
            if (inputToken.IsCancellationRequested || Remaining() <= TimeSpan.Zero) throw Timeout();
            if (held.Paused) throw new GameInputInterruptedException(true);
        }
        ConfirmCompletion();
        delivery.Verify();
        ConfirmCompletion();
        var available = ready();
        ConfirmCompletion();
        if (!available) throw new GameInputInterruptedException(false);
    }

    private static async Task CancelAndObserveAsync(CancellationTokenSource stop, Task pending)
    {
        using (stop)
        {
            try { await stop.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { /* The gesture is already stopped. */ }
            try { await pending.ConfigureAwait(false); }
            catch (Exception) when (pending.IsFaulted || pending.IsCanceled) { /* Late frames are never consumed. */ }
        }
    }
}
