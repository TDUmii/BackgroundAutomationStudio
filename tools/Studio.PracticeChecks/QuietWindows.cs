using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Practice;
using BackgroundAutomationStudio.Services;
using static Studio.PracticeChecks.Program;

namespace Studio.PracticeChecks;

internal readonly record struct QuietSurface(IntPtr Hwnd, uint Pid, uint Thread, IntPtr Owner, long Extended,
    bool Enabled, bool Visible, bool Minimized, bool Root, bool Tagged, Client Outer, Client Content)
{
    internal const long Passive = NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
    internal bool Valid(bool guard) =>
        Hwnd != IntPtr.Zero && Pid != 0 && Thread != 0 && Owner == IntPtr.Zero &&
        (Extended & Passive) == Passive && (Extended & 0x40008) == 0 && Enabled != guard &&
        Visible && !Minimized && Root && Tagged && Content.Width >= 320 && Content.Height >= 180 &&
        Outer.Covers(Content);

    internal static void Confirm(QuietSurface room, QuietSurface guard, IntPtr foreground,
        IntPtr aboveRoom, IntPtr belowGuard, IntPtr belowRoom, IntPtr originalTail)
    {
        Require(room.Valid(false) && guard.Valid(true) && room.Hwnd != guard.Hwnd &&
            room.Pid != guard.Pid && room.Thread != guard.Thread, "quiet-surface-identity");
        Require(foreground != room.Hwnd && foreground != guard.Hwnd, "quiet-fixture-activated");
        Require(guard.Content.Covers(room.Outer) && guard.Outer.Covers(room.Outer), "quiet-incomplete-cover");
        // An unrelated window may move anywhere above the pair. Never inspect its
        // caption, input state, surface, process or contents. Only compare handles.
        Require(aboveRoom == guard.Hwnd && belowGuard == room.Hwnd &&
            belowRoom == originalTail && belowRoom != guard.Hwnd && belowRoom != room.Hwnd, "quiet-z-order");
    }
}

/// <summary>One disabled, unowned, non-activating surface. It is never shown on top.</summary>
internal sealed class QuietCover : IDisposable
{
    internal readonly IntPtr Handle;
    internal readonly uint Thread;
    internal readonly Client Outer;
    private readonly HwndSource _source;
    private readonly CancellationTokenSource _stop;
    private readonly string _marker;
    private bool _closing;

    internal QuietCover(Client size, string marker, CancellationTokenSource stop)
    {
        _stop = stop;
        _marker = marker;
        var width = checked(size.Width + 12);
        var height = checked(size.Height + 12);
        Require(SystemParametersInfo(0x0030, 0, out var work, 0) &&
            width <= work.Width && height <= work.Height, "quiet-work-area");
        Outer = new Client(work.Right - width, work.Bottom - height, width, height);
        var args = new HwndSourceParameters("Studio practice QA", width, height)
        {
            PositionX = Outer.X, PositionY = Outer.Y, TreatAsInputRoot = false,
            WindowStyle = unchecked((int)0x88000000), // WS_POPUP | WS_DISABLED, initially hidden
            ExtendedWindowStyle = (int)QuietSurface.Passive
        };
        _source = new HwndSource(args) { SizeToContent = SizeToContent.Manual };
        try
        {
            Handle = _source.Handle;
            Thread = NativeMethods.GetWindowThreadProcessId(Handle, out var pid);
            Require(Thread != 0 && pid == Environment.ProcessId, "quiet-cover-identity");
            _source.AddHook(DoNotActivate);
            _source.RootVisual = new Border
            {
                Focusable = false, IsHitTestVisible = false,
                Background = new SolidColorBrush(Color.FromRgb(29, 34, 41)),
                Child = new TextBlock
                {
                    Text = "Studio  •  Practice QA", Foreground = Brushes.LightGray,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            stop.Token.ThrowIfCancellationRequested();
            Require(SetProp(Handle, marker, new IntPtr(Environment.ProcessId)) &&
                NativeMethods.SetWindowPos(Handle, new IntPtr(1), Outer.X, Outer.Y, width, height,
                    NativeMethods.SwpNoActivate | 0x0200 | 0x0040), "quiet-cover-placement");
        }
        catch { _source.Dispose(); throw; }
    }

    private IntPtr DoNotActivate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new IntPtr(4); }
        if (message == 0x0084) { handled = true; return new IntPtr(-1); }
        if (!_closing && (message is NativeMethods.WmSetFocus or 0x0010 ||
            message == NativeMethods.WmActivate && (wParam.ToInt64() & 0xffff) != 0))
        {
            handled = true;
            _stop.Cancel();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _closing = true;
        if (!_source.IsDisposed)
        {
            if (NativeMethods.GetWindowThreadProcessId(Handle, out var pid) == Thread && pid == Environment.ProcessId)
                RemoveProp(Handle, _marker);
            _source.Dispose();
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, out RECT rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string key, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string key);
}

internal sealed class QuietWindows : IWindowManager
{
    private const uint Next = 2, Previous = 3, Owner = 4;
    private readonly Process _child;
    private readonly CancellationTokenSource _stop;
    private readonly string _marker, _title;
    private readonly QuietSurface _room, _guard;
    private readonly IntPtr _tail;
    internal readonly WindowTarget Target;
    internal int Checks;
    internal Client Bounds => _room.Content;
    internal IntPtr Room => _room.Hwnd;

    internal static QuietSurface Read(IntPtr hwnd, uint pid, string marker)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var current);
        Require(thread != 0 && current == pid && hwnd != IntPtr.Zero, "quiet-owner-changed");
        Require(NativeMethods.GetWindowRect(hwnd, out var rect), "quiet-window-rect");
        var surface = new QuietSurface(hwnd, current, thread, GetWindow(hwnd, Owner),
            NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64(),
            IsWindowEnabled(hwnd), NativeMethods.IsWindowVisible(hwnd), NativeMethods.IsIconic(hwnd),
            NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot) == hwnd, Tagged(hwnd, marker, pid),
            new Client(rect.Left, rect.Top, rect.Width, rect.Height), Client.Read(hwnd));
        Require(NativeMethods.GetWindowThreadProcessId(hwnd, out current) == thread && current == pid, "quiet-owner-changed");
        return surface;
    }

    internal static bool Tagged(IntPtr hwnd, string marker, uint pid) =>
        pid != 0 && GetProp(hwnd, marker) == new IntPtr(pid);

    internal QuietWindows(Process child, QuietSurface initial, QuietCover cover, WindowTarget target, string marker,
        CancellationTokenSource stop)
    {
        _child = child;
        _stop = stop;
        _marker = marker;
        _title = target.WindowTitle;
        Target = target;
        Require(!child.HasExited && child.Id != Environment.ProcessId && initial.Pid == child.Id &&
            target.IsPractice && !target.IsSteam && target.LastKnownHwnd == initial.Hwnd.ToInt64() &&
            target.WindowThreadId == initial.Thread && target.ProcessId == child.Id &&
            target.ScaleToClient && target.ReferenceClientWidth == 720 && target.ReferenceClientHeight == 448,
            "quiet-incorrect-binding");
        _guard = Read(cover.Handle, (uint)Environment.ProcessId, marker);
        Require(_guard.Valid(true) && _guard.Thread == cover.Thread && _guard.Outer == cover.Outer &&
            _guard.Content == cover.Outer && NativeMethods.GetForegroundWindow() != cover.Handle, "quiet-cover-invalid");
        // Remember the tail below HWND_BOTTOM. Windows may keep its own desktop
        // surfaces there. No need to enumerate or profile any of those surfaces.
        _tail = GetWindow(cover.Handle, Next);
        if (_tail == initial.Hwnd) _tail = GetWindow(initial.Hwnd, Next);
        var room = initial.Hwnd;
        stop.Token.ThrowIfCancellationRequested();
        Require(Read(room, (uint)child.Id, marker) == initial && initial.Valid(false) &&
            PrivateWindows.Title(room) == _title && NativeMethods.GetForegroundWindow() != room &&
            (long)initial.Outer.X + initial.Outer.Width <= NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen),
            "quiet-startup-not-offscreen");
        Require(NativeMethods.SetWindowPos(room, cover.Handle, cover.Outer.X + 6, cover.Outer.Y + 6, 0, 0,
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoSize | 0x0200), "quiet-room-placement");
        _room = Read(room, (uint)child.Id, marker);
        Require(_room.Thread == initial.Thread && _room.Outer.X == cover.Outer.X + 6 &&
            _room.Outer.Y == cover.Outer.Y + 6 && _room.Outer.Width == initial.Outer.Width &&
            _room.Outer.Height == initial.Outer.Height, "quiet-room-geometry");
        Check();
    }

    internal void Check()
    {
        _stop.Token.ThrowIfCancellationRequested();
        Require(!_child.HasExited && Target.IsPractice && !Target.IsSteam && Target.ProcessId == _child.Id &&
            Target.LastKnownHwnd == Room.ToInt64() && Target.WindowThreadId == _room.Thread &&
            Target.WindowTitle == _title && Target.ScaleToClient &&
            Target.ReferenceClientWidth == 720 && Target.ReferenceClientHeight == 448, "quiet-binding-changed");
        var room = Read(Room, _room.Pid, _marker);
        var guard = Read(_guard.Hwnd, _guard.Pid, _marker);
        Require(room == _room && guard == _guard && PrivateWindows.Title(Room) == _title,
            "quiet-surface-changed");
        QuietSurface.Confirm(room, guard, NativeMethods.GetForegroundWindow(),
            GetWindow(Room, Previous), GetWindow(guard.Hwnd, Next), GetWindow(Room, Next), _tail);
        Interlocked.Increment(ref Checks);
    }

    internal async Task WatchAsync(CancellationToken done)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await timer.WaitForNextTickAsync(done).ConfigureAwait(false)) Check();
        }
        catch (OperationCanceledException) when (done.IsCancellationRequested || _stop.IsCancellationRequested) { }
        catch { _stop.Cancel(); throw; }
    }

    public IntPtr Resolve(WindowTarget target)
    {
        Require(ReferenceEquals(target, Target), "quiet-foreign-bind");
        Check();
        return Room;
    }

    public WindowTarget GetTarget(IntPtr hwnd)
    {
        Require(hwnd == Room, "quiet-foreign-window");
        Check();
        return Target;
    }

    public void Activate(IntPtr hwnd) => throw new CheckFailure("quiet-activation-forbidden");
    public bool IsPointInsideTarget(IntPtr hwnd, POINT point) => false;
    public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => Resolve(target) == hwnd;
    public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new CheckFailure("quiet-restore-forbidden");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string key);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
}
