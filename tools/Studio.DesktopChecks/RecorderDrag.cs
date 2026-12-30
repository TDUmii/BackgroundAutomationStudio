using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    private async Task<(POINT Original, POINT Restore)> PositionForDragAsync()
    {
        _windows.Check();
        Require(_target.Foreground && !Down(1) && !Down(2) && !Down(4), "Release the mouse before the drag check.");
        Require(NativeMethods.GetCursorPos(out var original), "Cannot read the pointer position.");
        // Put the fixture under the old pointer position. Both the drag and the return
        // movement can then use Studio's normal hit-testing against the *same* owned HWND.
        var monitor = MonitorFromPoint(original, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        Require(monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) && info.Bounds.Width >= Width && info.Bounds.Height >= Height,
            "The pointer must be on a monitor large enough for the 520x300 test fixture.");
        var left = Math.Clamp(original.X - Width / 2, info.Bounds.Left, info.Bounds.Right - Width);
        var top = Math.Clamp(original.Y - Height / 2, info.Bounds.Top, info.Bounds.Bottom - Height);
        Require(NativeMethods.SetWindowPos(_target.Handle, IntPtr.Zero, left, top, Width, Height,
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder), "Could not position the private test window.");
        await Task.Delay(160, Token);
        var restore = original;
        Require(NativeMethods.GetCursorPos(out var current) && SamePoint(current, original) &&
            NativeMethods.ScreenToClient(_target.Handle, ref restore) && NativeMethods.WindowFromPoint(original) == _target.Handle &&
            NativeMethods.GetClientRect(_target.Handle, out var rect) && rect.Width == Width && rect.Height == Height,
            "Pointer or fixture changed before the drag. No drag sent.");
        return (original, restore);
    }

    private async Task RestoreAfterDragAsync(POINT original, POINT restore, POINT end)
    {
        // Never counteract a user takeover. The return movement is allowed only when
        // both the endpoint and saved point still belong to the same owned client.
        var liveOrigin = restore;
        if (!Token.IsCancellationRequested && _target.Ready && _target.Foreground && !Down(1) &&
            NativeMethods.GetCursorPos(out var at) && SamePoint(at, end) &&
            NativeMethods.ClientToScreen(_target.Handle, ref liveOrigin) && SamePoint(liveOrigin, original) &&
            NativeMethods.WindowFromPoint(end) == _target.Handle && NativeMethods.WindowFromPoint(original) == _target.Handle)
            await SendOwnedAsync(_target, new MovePointerAction { ClientX = restore.X, ClientY = restore.Y });
    }

    private async Task RecordDragAsync(bool withKeys)
    {
        var (original, restore) = await PositionForDragAsync();
        const int startX = 96, startY = 110, endX = 406, endY = 208;
        var end = new POINT(endX, endY);
        Require(NativeMethods.ClientToScreen(_target.Handle, ref end), "Unable to verify the drag endpoint.");
        var settings = new AppSettings { PlaybackMode = PlaybackModes.GameForeground, RecordPointerPath = true };
        using var recorder = NewRecorder(settings);
        var reference = new WindowTarget { ScaleToClient = true, ReferenceClientWidth = Width * 2, ReferenceClientHeight = Height * 2 };
        Start(recorder, _target, reference);
        IReadOnlyList<AutomationAction> steps;
        try
        {
            Require(recorder.WillRecordPointerPath, "Pointer path recording was not enabled for the private fixture.");
            // Session geometry must remain immutable, including if the UI changes its model.
            reference.ScaleToClient = false;
            settings.RecordPointerPath = false;
            await SendOwnedAsync(_target, new DragAction
            {
                StartX = startX, StartY = startY, EndX = endX, EndY = endY, Milliseconds = 330,
                HeldKeys = withKeys ? "UP" : null,
                KeyChanges = withKeys ? new DragKeyChange[] { new(90, "UP+RIGHT"), new(225, "UP") } : null
            });
            steps = Finish(recorder);
        }
        finally
        {
            recorder.Cancel();
            await RestoreAfterDragAsync(original, restore, end);
        }
        Require(NativeMethods.GetCursorPos(out var current) && SamePoint(current, original) && !Down(1),
            "The physical cursor or mouse button did not return to its original state.");
        var buttons = _events.Where(e => e.Button).ToArray();
        Require(buttons is
            [
                { Cover: false, Message: NativeMethods.WmLButtonDown, X: startX, Y: startY },
                { Cover: false, Message: NativeMethods.WmLButtonUp, X: endX, Y: endY }
            ], "The fixture did not receive exactly the expected physical drag.");
        var gestures = steps.Where(step => step is not WaitAction && (!withKeys || step is not KeyHoldAction)).ToArray();
        Require(gestures is
            [
                MovePointerAction { ClientX: startX * 2, ClientY: startY * 2 },
                DragAction { StartX: startX * 2, StartY: startY * 2, EndX: endX * 2, EndY: endY * 2, Milliseconds: >= 200 }
            ], $"Expected one approach and one scaled drag. Observed {gestures.Length} gestures.");
        var drag = (DragAction)gestures[1];
        if (withKeys)
        {
            VerifyMovementDrag();
            Require(drag is { HeldKeys: "UP", ContinueKeys: true, KeyChanges: [
                { Keys: "UP+RIGHT", AtMilliseconds: > 0 }, { Keys: "UP", AtMilliseconds: > 0 }] } &&
                drag.KeyChanges[0].AtMilliseconds < drag.KeyChanges[1].AtMilliseconds &&
                drag.KeyChanges[1].AtMilliseconds < drag.Milliseconds, "Recorder lost a key transition inside the physical drag.");
            Console.WriteLine("  Recorded UP / UP+RIGHT / UP without an intermediate mouse-up.");
        }
        Console.WriteLine($"  Mouse drag (96,110)-(406,208) stored as ({drag.StartX},{drag.StartY})-({drag.EndX},{drag.EndY}) duration_ms={drag.Milliseconds} cursor_restored=true");
    }

    private static bool SamePoint(POINT a, POINT b) => a.X == b.X && a.Y == b.Y;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RECT Bounds, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
