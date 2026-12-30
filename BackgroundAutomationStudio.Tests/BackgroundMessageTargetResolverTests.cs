using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class BackgroundMessageTargetResolverTests
{
    [Fact]
    public void Resolve_FindsTargetChild_WhenAnotherTopLevelWindowCoversTheDesktopPoint()
    {
        var parent = IntPtr.Zero;
        var child = IntPtr.Zero;
        var cover = IntPtr.Zero;
        // WS_VISIBLE on a top-level window can activate it during creation, before a
        // later SWP_NOACTIVATE takes effect. Show the cover first and only at the back.
        const uint passive = (uint)(NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow);
        const uint show = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | 0x0040;
        try
        {
            parent = TestNative.CreateWindowEx(passive, "STATIC", "resolver-parent", TestNative.WsPopup,
                120, 120, 144, 84, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, parent);
            child = TestNative.CreateWindowEx(0, "BUTTON", "target", TestNative.WsChild | TestNative.WsVisible,
                20, 24, 100, 42, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, child);
            // WindowFromPoint intentionally skips static text and may return the control underneath.
            // Use an enabled hit-test surface, still without activation and behind the user's windows.
            cover = TestNative.CreateWindowEx(passive, "BUTTON", "resolver-cover", TestNative.WsPopup,
                120, 120, 144, 84, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, cover);
            Assert.True(NativeMethods.SetWindowPos(cover, new IntPtr(1), 0, 0, 0, 0, show)); // HWND_BOTTOM
            Assert.True(NativeMethods.SetWindowPos(parent, cover, 0, 0, 0, 0, show));
            Assert.True(NativeMethods.IsWindowVisible(cover));
            Assert.True(NativeMethods.IsWindowVisible(child));
            // Other windows can appear anywhere in the stack during a test run.
            // Check relative order of the two fixtures, not immediate adjacency.
            var owned = new List<IntPtr>(2);
            NativeMethods.EnumWindows((current, _) =>
            {
                if (current == cover || current == parent) owned.Add(current);
                return owned.Count < 2;
            }, IntPtr.Zero);
            Assert.Equal([cover, parent], owned);
            var active = NativeMethods.GetForegroundWindow();
            Assert.NotEqual(cover, active);
            Assert.NotEqual(parent, active);
            var point = new POINT(30, 34);
            Assert.True(NativeMethods.ClientToScreen(parent, ref point));
            Assert.True(NativeMethods.GetWindowRect(cover, out var bounds));
            Assert.InRange(point.X, bounds.Left, bounds.Right - 1);
            Assert.InRange(point.Y, bounds.Top, bounds.Bottom - 1);
            var desktopWindow = NativeMethods.WindowFromPoint(point);
            Assert.NotEqual(child, desktopWindow);
            Assert.NotEqual(parent, desktopWindow);

            var resolved = BackgroundMessageTargetResolver.Resolve(parent, 30, 34);

            Assert.Equal(child, resolved.Hwnd);
            Assert.Equal(10, resolved.ClientPoint.X);
            Assert.Equal(10, resolved.ClientPoint.Y);
        }
        finally
        {
            if (child != IntPtr.Zero) TestNative.DestroyWindow(child);
            if (parent != IntPtr.Zero) TestNative.DestroyWindow(parent);
            if (cover != IntPtr.Zero) TestNative.DestroyWindow(cover);
        }
    }

    private static class TestNative
    {
        public const uint WsPopup = 0x80000000;
        public const uint WsChild = 0x40000000;
        public const uint WsVisible = 0x10000000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hwnd);
    }
}
