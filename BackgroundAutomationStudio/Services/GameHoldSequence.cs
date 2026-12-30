using System.Diagnostics;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Flattening a CALL or skipping a disabled row must not splice two gestures together.
/// The boundaries belong to occurrences in a plan, never to the editor's mutable rows.
/// </summary>
internal sealed class PlaybackSteps : List<AutomationAction>
{
    private HashSet<int>? _breaks;
    public void BreakContinuity() => (_breaks ??= []).Add(Count);
    public bool CanFollow(int index) => index > 0 && _breaks?.Contains(index) != true;

    public static PlaybackSteps Enabled(IReadOnlyList<AutomationAction> source, CancellationToken token)
    {
        var result = new PlaybackSteps { Capacity = source.Count };
        for (var i = 0; i < source.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i > 0 && source is PlaybackSteps plan && !plan.CanFollow(i)) result.BreakContinuity();
            if (source[i].Enabled) result.Add(source[i]);
            else result.BreakContinuity();
        }
        return result;
    }
}

/// <summary>
/// Each row describes the complete set of keys for that interval. A run can therefore
/// begin at any row. Only a marked, overlapping change within one gesture retains keys.
/// </summary>
internal static class GameHoldSequence
{
    internal readonly record struct Segment(AutomationAction Row, ushort[] Keys, ushort[] EndKeys)
    {
        internal TimeSpan Duration => Row is KeyHoldAction hold ? TimeSpan.FromMilliseconds(hold.Milliseconds) : TimeSpan.Zero;
    }
    internal delegate (Action Down, Action Up) BindKey(HeldGameInput held, ushort key);

    // Check each physical side separately. A synthetic LSHIFT must not hide a user's RSHIFT.
    private static readonly ushort[] Modifiers = [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    internal static bool SharesChangedKeys(ushort[] previous, ushort[] next)
    {
        var shared = 0;
        foreach (var key in next)
            if (previous.AsSpan().Contains(key)) shared++;
        return shared != 0 && (shared != previous.Length || shared != next.Length);
    }

    internal static IReadOnlyList<Segment>? Read(PlaybackSteps steps, int start, CancellationToken token)
    {
        static Segment Resolve(AutomationAction row, CancellationToken ct)
        {
            if (row is GamePointerAction pointer) PointerKeyRules.Validate(pointer, ct);
            var keys = row is KeyHoldAction hold
                ? GameInputDispatcher.ResolveChord(hold.KeyName).Select(KeyNames.PhysicalKey).ToArray()
                : PointerKeyRules.Resolve(((GamePointerAction)row).HeldKeys);
            var end = row is DragAction { KeyChanges: { Count: > 0 } changes } ? PointerKeyRules.Resolve(changes[^1].Keys) : keys;
            return new Segment(row, keys, end);
        }

        var first = steps[start];
        if (!first.Enabled || first is not (KeyHoldAction or GamePointerAction { HasGameGesture: true })) return null;
        // A standalone modified click/drag still needs one shared input owner, even if
        // there are no keyboard-only rows on either side.
        List<Segment>? segments = first is GamePointerAction ? new List<Segment> { Resolve(first, token) } : null;
        for (var i = start + 1; i < steps.Count && steps.CanFollow(i); i++)
        {
            token.ThrowIfCancellationRequested();
            var next = steps[i];
            if (!next.Enabled || next.DelayBefore != 0 ||
                next is not (KeyHoldAction { ContinueKeys: true } or GamePointerAction { ContinueKeys: true, HeldKeys: not null })) break;
            var previous = segments == null ? Resolve(first, token) : segments[^1];
            var current = Resolve(next, token);
            var compatible = previous.Row is KeyHoldAction && next is KeyHoldAction
                ? SharesChangedKeys(previous.EndKeys, current.Keys)
                : PointerKeyRules.Share(previous.EndKeys, current.Keys);
            if (!compatible) break;
            (segments ??= [previous]).Add(current);
        }
        return segments;
    }

    internal static bool Busy(ushort[] wanted, HeldGameInput? held, Func<ushort, bool> isDown)
    {
        foreach (var key in Modifiers)
            if (held?.OwnsKey(key) != true && isDown(key)) return true;
        foreach (var key in wanted)
            if (held?.OwnsKey(key) != true && isDown(key)) return true;
        return false;
    }

    private static InvalidOperationException BusyError() => new(LocalizationService.Language == "vi"
        ? "Một phím cần dùng đang được giữ. Studio đã dừng để tránh nhả phím của bạn."
        : "A required key is already held. Studio stopped to avoid releasing your key.");

    internal static void Transition(HeldGameInput held, ushort[] wanted, BindKey bind,
        Func<ushort, bool>? isDown, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Never wait for a physical key while continuing to hold other keys in the game.
        if (isDown != null && Busy(wanted, held, isDown)) throw BusyError();
        held.ReleaseRemoved(wanted);
        foreach (var key in wanted)
        {
            token.ThrowIfCancellationRequested();
            if (held.OwnsKey(key)) continue;
            var (down, up) = bind(held, key);
            if (isDown?.Invoke(key) == true) throw BusyError();
            held.Press(down, up, KeyNames.FromVirtualKey(key), key);
        }
    }

    internal static async Task PlayAsync(IReadOnlyList<Segment> parts, InputPause pause,
        Func<bool> ready, Func<CancellationToken, Task> waitUntilReady, Action<AutomationAction> reportNext,
        BindKey bind, CancellationToken token, Func<ushort, bool>? isDown = null, Action? verifyRecipient = null,
        GamePointerGesture.Bind? bindPointer = null)
    {
        var index = 0;
        var reported = 0;
        var remaining = parts[0].Duration;
        while (index < parts.Count)
        {
            // Initial entry or an explicit Resume. Let the Run/Resume shortcut come up.
            var blocked = TimeSpan.Zero;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                await waitUntilReady(token);
                token.ThrowIfCancellationRequested();
                if (pause.IsSet && ready() && (isDown == null || !Busy(parts[index].Keys, null, isDown))) break;
                if (blocked >= TimeSpan.FromSeconds(3)) throw BusyError();
                var before = Stopwatch.GetTimestamp();
                await Task.Delay(15, token);
                blocked += Stopwatch.GetElapsedTime(before);
            }

            var held = new HeldGameInput(token, pause, ready);
            Exception? error = null;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (held.Paused) break;
                    if (reported != index)
                    {
                        // Once per source row. Don't advance the UI while paused or repeat
                        // the notification if Pause/Resume was requested from a subscriber.
                        reportNext(parts[index].Row);
                        reported = index;
                        token.ThrowIfCancellationRequested();
                        if (held.Paused) break;
                    }
                    if (!ready()) throw new GameInputInterruptedException(held.Paused);
                    verifyRecipient?.Invoke();
                    var pointer = parts[index].Row is GamePointerAction row
                        ? bindPointer?.Invoke(row, held) ?? throw new InvalidOperationException("Missing game pointer delivery.")
                        : null;
                    Transition(held, parts[index].Keys, bind, isDown, token);
                    // Shared keys remain down between segments. A stalled editor must
                    // not extend a hold or suspend focus checks at the next boundary.
                    if (pointer != null)
                    {
                        await pointer.PlayAsync(held, keys =>
                        {
                            verifyRecipient?.Invoke();
                            Transition(held, keys, bind, isDown, token);
                        }, token, final: index + 1 == parts.Count).ConfigureAwait(false);
                    }
                    else remaining = await HoldAsync(held, remaining, index + 1 == parts.Count,
                        ready, verifyRecipient, token).ConfigureAwait(false);
                    if (remaining > TimeSpan.Zero) break;
                    if (++index == parts.Count) break;
                    remaining = parts[index].Duration;
                }
            }
            catch (GameInputInterruptedException) when (!held.Started && held.Paused)
            {
                token.ThrowIfCancellationRequested();
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally { held.Finish(error); }
        }
        token.ThrowIfCancellationRequested();
    }

    private static async Task<TimeSpan> HoldAsync(HeldGameInput held, TimeSpan duration, bool final,
        Func<bool> ready, Action? verifyRecipient, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (held.Paused || !ready())
            {
                if (!held.Paused)
                {
                    // Release on the timer continuation even if the UI cannot yet
                    // resume PlayAsync to deliver the status or exception.
                    held.Release();
                    throw new GameInputInterruptedException(false);
                }
                return held.RemainingAfterPause(started, duration);
            }
            // A focused child can change while its top-level game stays available.
            // Detect that before counting the current hold or reporting the next row.
            verifyRecipient?.Invoke();
            token.ThrowIfCancellationRequested();
            if (held.Paused) return held.RemainingAfterPause(started, duration);
            var left = (duration - Stopwatch.GetElapsedTime(started)).TotalMilliseconds;
            if (left <= 0)
            {
                if (final) held.Release();
                return TimeSpan.Zero;
            }
            await Task.Delay(Math.Clamp((int)Math.Ceiling(left), 1, 10), token).ConfigureAwait(false);
        }
    }
}
