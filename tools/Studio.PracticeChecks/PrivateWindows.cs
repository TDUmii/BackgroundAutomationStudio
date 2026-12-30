using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

internal readonly record struct Client(int X, int Y, int Width, int Height)
{
    internal static Client Read(IntPtr hwnd)
    {
        var origin = new POINT();
        if (!NativeMethods.GetClientRect(hwnd, out var size) || !NativeMethods.ClientToScreen(hwnd, ref origin) ||
            size.Width < 320 || size.Height < 180 || size.Width > 8192 || size.Height > 8192)
            throw new CheckFailure("invalid-client");
        return new Client(origin.X, origin.Y, size.Width, size.Height);
    }

    internal bool Covers(Client room) => X <= room.X && Y <= room.Y &&
        (long)X + Width >= (long)room.X + room.Width && (long)Y + Height >= (long)room.Y + room.Height;

    internal POINT Map(PracticePoint p) => new(X + (int)Math.Round(p.X * Width / PracticeRoom.Width),
        Y + (int)Math.Round(p.Y * Height / PracticeRoom.Height));

    internal bool Near(POINT point, PracticePoint anchor, int radius = 3)
    {
        var expected = Map(anchor);
        return Math.Abs((long)point.X - expected.X) <= radius && Math.Abs((long)point.Y - expected.Y) <= radius;
    }

    internal bool OnRoute(POINT point, int radius = 5)
    {
        for (var i = 1; i < PracticeRoom.Route.Count; i++)
        {
            var a = Map(PracticeRoom.Route[i - 1]);
            var b = Map(PracticeRoom.Route[i]);
            var deltaX = (double)b.X - a.X;
            var deltaY = (double)b.Y - a.Y;
            var t = Math.Clamp(((point.X - (double)a.X) * deltaX + (point.Y - (double)a.Y) * deltaY) /
                (deltaX * deltaX + deltaY * deltaY), 0, 1);
            if (Math.Abs(point.X - (a.X + t * deltaX)) <= radius &&
                Math.Abs(point.Y - (a.Y + t * deltaY)) <= radius) return true;
        }
        return false;
    }
}

/// <summary>One retained child process and one original HWND. Never fall back to title
/// search, enumerate other windows, activate an unrelated surface or restore a layout.</summary>
internal sealed class PrivateWindows : IWindowManager
{
    private readonly Process _child;
    private readonly IntPtr _room, _guard;
    private readonly uint _thread, _guardThread;
    private readonly string _title;
    private readonly POINT _origin;
    private readonly CancellationTokenSource _stop;
    private readonly bool _background;
    private readonly WindowManager _actual = new();
    private volatile Evidence? _proof;
    private volatile bool _restoring, _repeat;
    private volatile bool _witnessedRight, _witnessedLeft;
    internal readonly Client Bounds;
    internal WindowTarget Target { get; }
    internal int Checks;
    internal bool SawRight => _witnessedRight;
    internal bool SawButton => _witnessedLeft;

    internal PrivateWindows(Process child, IntPtr room, IntPtr guard, WindowTarget target, bool background,
        POINT cursor, CancellationTokenSource stop)
    {
        _child = child;
        _room = room;
        _guard = guard;
        _title = target.WindowTitle;
        _origin = cursor;
        _background = background;
        _stop = stop;
        Target = target;
        Bounds = Client.Read(room);
        _thread = NativeMethods.GetWindowThreadProcessId(room, out var pid);
        _guardThread = NativeMethods.GetWindowThreadProcessId(guard, out var self);
        Require(pid == child.Id && _thread != 0 && self == Environment.ProcessId && _guardThread != 0 &&
            child.Id != Environment.ProcessId && Target.LastKnownHwnd == room.ToInt64() &&
            target.ProcessId == child.Id && !target.IsSteam, "bind-failed");
    }

    internal static bool Down(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
    internal static bool Released => !Down(0x52) && !Down(0x27) && !Down(1);
    internal static bool ManualInterruption => Down(0x1B) || Down(0x11) || Down(0x10) || Down(0x12) ||
        Down(0x5B) || Down(0x5C) || Down(2) || Down(4) || Down(5) || Down(6);

    internal static string Title(IntPtr hwnd)
    {
        var value = new StringBuilder(256);
        Require(NativeMethods.GetWindowText(hwnd, value, value.Capacity) > 0, "caption-missing");
        return value.ToString();
    }

    private static bool Owned(IntPtr hwnd, uint thread, int process) =>
        NativeMethods.GetWindowThreadProcessId(hwnd, out var owner) == thread && owner == process &&
        NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd);

    internal static bool Same(POINT a, POINT b) => a.X == b.X && a.Y == b.Y;
    internal static POINT Cursor() => NativeMethods.GetCursorPos(out var point) ? point : throw new CheckFailure("cursor-unavailable");

    internal void Begin(Evidence proof)
    {
        _repeat = _proof != null;
        _witnessedLeft = _witnessedRight = false;
        _proof = proof;
        Check();
        Require(Released, "keys-not-free");
    }

    internal void CheckTarget(IntPtr hwnd)
    {
        Require(hwnd == _room, "foreign-window");
        Check();
    }

    internal void Check()
    {
        _stop.Token.ThrowIfCancellationRequested();
        Require(!_child.HasExited && Owned(_room, _thread, _child.Id) && Owned(_guard, _guardThread, Environment.ProcessId)
            && Target.LastKnownHwnd == _room.ToInt64() && Target.ProcessId == _child.Id && Target.WindowTitle == _title &&
            Title(_room) == _title && Client.Read(_room) == Bounds, "identity-or-bounds-changed");
        Require(!ManualInterruption, "manual-stop");
        Require((NativeMethods.GetWindowLongPtr(_guard, NativeMethods.GwlExStyle).ToInt64() & 8) == 0, "guard-topmost");
        var foreground = _background ? _guard : _room;
        Require(NativeMethods.GetForegroundWindow() == foreground, "foreground-changed");
        var cursor = Cursor();
        if (_background)
        {
            Require(Same(cursor, _origin) && Released, "background-input-leak");
            Require(Client.Read(_guard).Covers(Bounds), "guard-not-covering");
        }
        else
        {
            var step = _proof?.Step ?? 0;
            if (Down(0x27)) { Require(step == 3, "unexpected-right"); _witnessedRight = true; }
            if (Down(0x52)) Require(step == 1, "unexpected-reset");
            if (Down(1)) { Require(step is 4 or 5, "unexpected-button"); _witnessedLeft = true; }
            Require((Same(cursor, _origin) && (!_repeat && step <= 4 || _restoring)) ||
                ((_repeat || step >= 5) && Bounds.Near(cursor, PracticeRoom.Lamp)) ||
                (step == 4 && Bounds.OnRoute(cursor)) || (step == 5 && Bounds.Near(cursor, PracticeRoom.Route[^1])),
                "unexpected-cursor-motion");
        }
        // All four corners and the center must belong to the selected surface, not just
        // have the right bounds. Check the actual in-room input and witness sites too.
        Require(SurfaceAt(new POINT(Bounds.X + 3, Bounds.Y + 3), foreground) &&
            SurfaceAt(new POINT(Bounds.X + Bounds.Width - 4, Bounds.Y + 3), foreground) &&
            SurfaceAt(new POINT(Bounds.X + 3, Bounds.Y + Bounds.Height - 4), foreground) &&
            SurfaceAt(new POINT(Bounds.X + Bounds.Width - 4, Bounds.Y + Bounds.Height - 4), foreground) &&
            SurfaceAt(new POINT(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2), foreground) &&
            SurfaceAt(Bounds.Map(PracticeRoom.Signal), foreground) && SurfaceAt(Bounds.Map(PracticeRoom.Lamp), foreground),
            "surface-not-owned");
        foreach (var point in PracticeRoom.Route)
            Require(SurfaceAt(Bounds.Map(point), foreground), "route-not-owned");
        Interlocked.Increment(ref Checks);
    }

    private static bool SurfaceAt(POINT point, IntPtr expected)
    {
        var at = NativeMethods.WindowFromPoint(point);
        return at == expected || (at != IntPtr.Zero && NativeMethods.GetAncestor(at, NativeMethods.GaRoot) == expected);
    }

    internal async Task WatchAsync(CancellationToken done)
    {
        try
        {
            using var watch = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await watch.WaitForNextTickAsync(done).ConfigureAwait(false)) Check();
        }
        catch (OperationCanceledException) when (done.IsCancellationRequested || _stop.IsCancellationRequested) { }
        catch
        {
            _stop.Cancel(); // HeldGameInput releases synchronously on its original owner.
            throw;
        }
    }

    internal async Task RestoreOnSuccessAsync(CancellationToken token)
    {
        Check();
        if (_background) return;
        Require(Released && Bounds.Near(Cursor(), PracticeRoom.Lamp), "unsafe-cursor-restore");
        var at = Cursor();
        var idle = LiveChecks.LastInput();
        await Task.Delay(220, token);
        Check();
        Require(Released && Same(at, Cursor()) && LiveChecks.LastInput() == idle, "new-input-before-restore");
        _restoring = true;
        try
        {
            token.ThrowIfCancellationRequested();
            Check();
            Require(SetCursorPos(_origin.X, _origin.Y) && Same(_origin, Cursor()), "cursor-restore-failed");
            Check();
        }
        catch { _restoring = false; throw; }
    }

    public WindowTarget GetTarget(IntPtr hwnd) { CheckTarget(hwnd); return Target; }
    public IntPtr Resolve(WindowTarget target)
    {
        Require(ReferenceEquals(Target, target), "foreign-target");
        Check();
        return _room;
    }
    public void Activate(IntPtr hwnd) => throw new CheckFailure("unexpected-activation");
    public bool IsPointInsideTarget(IntPtr hwnd, POINT point) => hwnd == _room && !_background && _actual.IsPointInsideTarget(hwnd, point);
    public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => Resolve(target) == hwnd && _actual.IsLayoutCurrent(target, hwnd);
    public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new CheckFailure("unexpected-restore");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);
}
