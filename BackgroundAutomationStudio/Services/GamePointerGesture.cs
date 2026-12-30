using System.Diagnostics;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Bound to one checked client and one mouse recipient. All callbacks are synchronous.</summary>
internal sealed record GamePointerGesture(GamePointerAction Action,
    Action<int, int, bool> Move, Action<int, int> Verify, Action<bool, bool> Down, Action<bool> Up, Action<int> Wheel,
    int PressMilliseconds, int DoubleClickMilliseconds, int SettleMilliseconds = 0, Action? CheckDragWindow = null)
{
    internal delegate GamePointerGesture Bind(GamePointerAction row, HeldGameInput held);

    public async Task PlayAsync(HeldGameInput held, Action<ushort[]> updateKeys, CancellationToken token, bool final)
    {
        try
        {
            var (x, y) = Start(Action);
            held.Send(() => Move(x, y, false));
            if (Action is MovePointerAction) return;
            if (SettleMilliseconds > 0) await DelayAsync(SettleMilliseconds, held, token).ConfigureAwait(false);
            if (Action is ScrollAction scroll)
            {
                held.RequireReady();
                Verify(x, y);
                held.Send(() => Wheel(scroll.Delta));
                return;
            }
            var twice = Action is DoubleClickAction;
            var right = Action is RightClickAction;
            var cadence = Math.Max(1, DoubleClickMilliseconds);
            var press = twice ? GameInputDispatcher.GetDoubleClickPressDuration(PressMilliseconds, cadence) : PressMilliseconds;
            long firstDown = 0;
            for (var i = 0; i < (twice ? 2 : 1); i++)
            {
                held.RequireReady();
                Verify(x, y);
                if (i != 0 && Stopwatch.GetElapsedTime(firstDown).TotalMilliseconds >= cadence)
                    throw new InvalidOperationException(LocalizationService.Language == "vi"
                        ? "Đã dừng vì quá thời gian nhấp đúp." : "Stopped because the double-click interval expired.");
                firstDown = Stopwatch.GetTimestamp();
                var second = i != 0;
                held.PressButton(() => Down(right, second), () => Up(right), right);
                if (Action is DragAction drag)
                    await DragAsync(drag, held, updateKeys, token).ConfigureAwait(false);
                else await DelayAsync(press, held, token).ConfigureAwait(false);
                held.ReleaseButton();
                if (twice && i == 0)
                    await DelayAsync(GameInputDispatcher.GetDoubleClickGapDuration(cadence), held, token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Never wait for a UI continuation before releasing an interrupted gesture.
            held.Release();
            throw;
        }
        finally
        {
            // A busy editor must not extend a key hold after the last mouse-up.
            if (final) held.Release();
        }
    }

    private async Task DragAsync(DragAction drag, HeldGameInput held, Action<ushort[]> updateKeys, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var playback = new DragPlayback(drag);
        void DragTo(int x, int y) => held.Send(() => Move(x, y, true));
        void ChangeKeys(ushort[] keys)
        {
            // A single delayed tick can cross both a corner and a key change.
            // The target may have moved or resized in response to the corner.
            CheckDragWindow?.Invoke();
            held.RequireReady();
            updateKeys(keys);
        }
        while (!playback.Complete)
        {
            held.RequireReady();
            // A stationary part of a stroke emits no movement, but it may outlast
            // a resize. Keep validating the bound client throughout the dwell.
            CheckDragWindow?.Invoke();
            var elapsed = (int)Math.Min(drag.Milliseconds, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            playback.Advance(elapsed, DragTo, ChangeKeys, held.RequireReady);
            if (!playback.Complete)
                await Task.Delay(Math.Clamp(playback.Due - elapsed, 1, 10), token).ConfigureAwait(false);
        }
        CheckDragWindow?.Invoke();
    }

    private static async Task DelayAsync(int milliseconds, HeldGameInput held, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            held.RequireReady();
            var left = milliseconds - Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (left <= 0) return;
            await Task.Delay(Math.Clamp((int)Math.Ceiling(left), 1, 10), token).ConfigureAwait(false);
        }
    }

    public static (int X, int Y) Start(GamePointerAction action) => action switch
    {
        DragAction drag => (drag.StartX, drag.StartY),
        PointerAction pointer => (pointer.ClientX, pointer.ClientY),
        _ => throw new InvalidOperationException("Unsupported pointer gesture.")
    };

    // MK_SHIFT and MK_CONTROL travel with every posted mouse edge, including button-up.
    internal static int ModifierFlags(HeldGameInput held) =>
        (held.OwnsKey(0xA0) || held.OwnsKey(0xA1) ? 0x0004 : 0) |
        (held.OwnsKey(0xA2) || held.OwnsKey(0xA3) ? 0x0008 : 0);
}
