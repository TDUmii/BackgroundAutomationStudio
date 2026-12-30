using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Practice;

public partial class PracticeRoomWindow
{
    internal static string QuietMarker(string session) => "Studio.Practice.Quiet." + session;

    // QA only. The ordinary practice room keeps its normal taskbar and activation behavior.
    // Keep the first Show off the virtual desktop. The only permitted move onto it is
    // behind the matching cover owned by the parent that launched this exact session.
    internal void PrepareQuietRoom(string session, int parentId)
    {
        var marker = QuietMarker(session);
        const long required = NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        var offscreenX = checked(NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen) - 10_000);
        var offscreenY = checked(NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen) - 10_000);
        var placed = false;
        ShowInTaskbar = ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft - 10_000;
        Top = SystemParameters.VirtualScreenTop - 10_000;
        SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(this)!;
            var hwnd = source.Handle;
            source.AddHook(PassiveOnly);
            var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64();
            // WPF can create a hidden taskbar owner when ShowInTaskbar is false.
            // The tool style already removes this HWND from the switcher and taskbar.
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlHwndParent, IntPtr.Zero);
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, new IntPtr((ex | required) & ~0x40008L));
            if ((NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64() & required) != required ||
                !NativeMethods.SetWindowPos(hwnd, new IntPtr(1), offscreenX, offscreenY, 0, 0,
                    NativeMethods.SwpNoActivate | NativeMethods.SwpNoSize | NativeMethods.SwpFrameChanged | 0x0200))
                throw new InvalidOperationException("Cannot create the passive practice surface.");
            // A fully off-screen window can stay unrendered until it is moved.
            // Bind the session to the native handle now, before the first render.
            var process = new IntPtr(Environment.ProcessId);
            if (!SetProp(hwnd, marker, process) || GetProp(hwnd, marker) != process)
                throw new InvalidOperationException("Cannot bind the practice window to its launch.");
            Closed += (_, _) => { if (!source.IsDisposed) source.RemoveHook(PassiveOnly); };
        };

        IntPtr PassiveOnly(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0021) { handled = true; return new IntPtr(4); } // MA_NOACTIVATEANDEAT
            if (message == 0x0084) { handled = true; return new IntPtr(-1); } // HTTRANSPARENT
            if (message == NativeMethods.WmSetFocus || message == NativeMethods.WmActivate && (wParam.ToInt64() & 0xffff) != 0)
            {
                handled = true;
                Dispatcher.BeginInvoke(() => Application.Current.Shutdown(3));
                return IntPtr.Zero;
            }
            if (message != 0x0046 || lParam == IntPtr.Zero) return IntPtr.Zero; // WM_WINDOWPOSCHANGING
            var pos = Marshal.PtrToStructure<QuietPosition>(lParam);
            pos.Flags |= NativeMethods.SwpNoActivate | 0x0200;
            if (!placed)
            {
                var cover = pos.After;
                if (cover != IntPtr.Zero && cover != new IntPtr(1) &&
                    (pos.Flags & (NativeMethods.SwpNoZOrder | NativeMethods.SwpNoMove)) == 0 &&
                    NativeMethods.GetWindowThreadProcessId(cover, out var owner) != 0 && owner == parentId &&
                    GetProp(cover, marker) == new IntPtr(parentId) && NativeMethods.IsWindowVisible(cover) &&
                    NativeMethods.GetWindowRect(cover, out var rect) && NativeMethods.GetWindowRect(hwnd, out var room) &&
                    (pos.Flags & NativeMethods.SwpNoSize) != 0 && pos.X >= rect.Left && pos.Y >= rect.Top &&
                    (long)pos.X + room.Width <= rect.Right && (long)pos.Y + room.Height <= rect.Bottom)
                    placed = true;
                else
                {
                    pos.X = offscreenX;
                    pos.Y = offscreenY;
                    pos.After = new IntPtr(1); // HWND_BOTTOM
                    pos.Flags &= ~(NativeMethods.SwpNoMove | NativeMethods.SwpNoZOrder);
                }
            }
            else pos.Flags |= NativeMethods.SwpNoMove | NativeMethods.SwpNoZOrder;
            Marshal.StructureToPtr(pos, lParam, false);
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QuietPosition
    {
        internal IntPtr Hwnd, After;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
}
