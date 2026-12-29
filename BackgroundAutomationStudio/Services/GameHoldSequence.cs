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
    internal readonly record struct Segment(KeyHoldAction Row, ushort[] Keys);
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
        static Segment Resolve(KeyHoldAction row) => new(row,
            GameInputDispatcher.ResolveChord(row.KeyName).Select(KeyNames.PhysicalKey).ToArray());

        if (steps[start] is not KeyHoldAction { Enabled: true } first) return null;
        List<Segment>? segments = null;
        for (var i = start + 1; i < steps.Count && steps.CanFollow(i) &&
            steps[i] is KeyHoldAction { Enabled: true, ContinueKeys: true, DelayBefore: 0 } next; i++)
        {
            token.ThrowIfCancellationRequested();
            var previous = segments == null ? Resolve(first) : segments[^1];
            var current = Resolve(next);
            if (!SharesChangedKeys(previous.Keys, current.Keys)) break;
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
        Func<bool> ready, Func<CancellationToken, Task> waitUntilReady, Action<KeyHoldAction> reportNext,
        BindKey bind, CancellationToken token, Func<ushort, bool>? isDown = null, Action? verifyRecipient = null)
    {
        var index = 0;
        var reported = 0;
        var remaining = TimeSpan.FromMilliseconds(parts[0].Row.Milliseconds);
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
                    Transition(held, parts[index].Keys, bind, isDown, token);
                    remaining = await HoldAsync(held, remaining, index + 1 == parts.Count, ready, token);
                    if (remaining > TimeSpan.Zero) break;
                    if (++index == parts.Count) break;
                    remaining = TimeSpan.FromMilliseconds(parts[index].Row.Milliseconds);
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
        Func<bool> ready, CancellationToken token)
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
