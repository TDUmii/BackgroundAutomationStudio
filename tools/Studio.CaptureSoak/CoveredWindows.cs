using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace Studio.CaptureSoak;

internal sealed class FixtureViolation(string reason) : Exception(reason);

/// <summary>Two unowned, disabled, non-activating WPF surfaces at the bottom of the normal z-order.</summary>
internal sealed class CoveredWindows : IDisposable
{
    private const int DisabledPopup = unchecked((int)0x88000000);
    private const int NoActivateTool = 0x08000080;
    private const uint ShowNoActivate = 0x0040 | NativeMethods.SwpNoActivate | 0x0200;
    private static readonly IntPtr Bottom = new(1);
    private const int CoverWidth = Scene.MaxWidth + 8, CoverHeight = Scene.MaxHeight + 8;
    private readonly HwndSource _cover;
    private readonly HwndSource _target;
    private readonly Image _surface;
    private readonly int _x;
    private readonly int _y;
    private int _width;
    private int _height;

    internal CoveredWindows()
    {
        // Work area coordinates are physical pixels under the same PerMonitorV2 manifest as Studio.
        if (!SystemParametersInfo(0x0030, 0, out var work, 0) || work.Width < CoverWidth + 16 || work.Height < CoverHeight + 16)
            throw new FixtureViolation("no_work_area");
        _x = work.Right - CoverWidth - 8;
        _y = work.Bottom - CoverHeight - 8;
        _cover = Create("Studio QA cover", CoverWidth, CoverHeight);
        try
        {
            _cover.RootVisual = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(29, 34, 41)),
                Child = new TextBlock
                {
                    Text = "Studio  •  Capture QA", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(176, 190, 207)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Focusable = false, IsHitTestVisible = false
                }
            };
            _target = Create("Studio QA target", Scene.MaxWidth, Scene.MaxHeight);
            try
            {
                _surface = new Image { Stretch = Stretch.Fill, Focusable = false, IsHitTestVisible = false, SnapsToDevicePixels = true };
                RenderOptions.SetBitmapScalingMode(_surface, BitmapScalingMode.NearestNeighbor);
                _target.RootVisual = _surface;
                if (!NativeMethods.SetWindowPos(_cover.Handle, Bottom, _x, _y, CoverWidth, CoverHeight, ShowNoActivate))
                    throw new FixtureViolation("cover_placement");
            }
            catch { _target.Dispose(); throw; }
        }
        catch { _cover.Dispose(); throw; }
    }

    private HwndSource Create(string name, int width, int height)
    {
        // Neither handle is visible until it is explicitly placed behind the user's existing windows.
        var settings = new HwndSourceParameters(name, width, height)
        {
            WindowStyle = DisabledPopup, ExtendedWindowStyle = NoActivateTool,
            PositionX = _x, PositionY = _y, TreatAsInputRoot = false
        };
        var source = new HwndSource(settings) { SizeToContent = SizeToContent.Manual };
        source.AddHook(DoNotActivate);
        return source;
    }

    private static IntPtr DoNotActivate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new IntPtr(4); } // WM_MOUSEACTIVATE, MA_NOACTIVATEANDEAT
        if (message == 0x0084) { handled = true; return new IntPtr(-1); } // WM_NCHITTEST, HTTRANSPARENT
        return IntPtr.Zero;
    }

    internal async Task PaintAsync(Scene scene, int settleMs, CancellationToken token, Measurement sample)
    {
        token.ThrowIfCancellationRequested();
        var stride = checked((int)scene.Image.Step());
        var bitmap = BitmapSource.Create(scene.Width, scene.Height, 96, 96, PixelFormats.Bgr24, null, scene.Image.Data,
            checked(stride * scene.Height), stride);
        bitmap.Freeze();
        sample.Submitted = CaptureTrace.Now;
        _surface.Source = bitmap;
        if (_width != scene.Width || _height != scene.Height)
        {
            _width = scene.Width;
            _height = scene.Height;
            if (!NativeMethods.SetWindowPos(_target.Handle, _cover.Handle, _x + 4, _y + 4, _width, _height, ShowNoActivate))
                throw new FixtureViolation("target_placement");
        }
        _surface.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        sample.Idle = CaptureTrace.Now;
        // Give WPF and DWM time to present the image. Count a previous marker as stale
        // instead of retrying the measurement until the result changes.
        await Task.Delay(settleMs, token);
        sample.Settled = CaptureTrace.Now;
        AssertCovered();
    }

    internal async Task<CapturedClientFrame> CaptureAsync(CancellationToken token, CaptureTrace? trace = null)
    {
        token.ThrowIfCancellationRequested();
        AssertCovered();
        var frame = await WindowFrameCapture.CaptureClientAsync(_target.Handle, trace, token);
        AssertCovered();
        if (frame.Method == "Screen") throw new FixtureViolation("target_became_foreground");
        return frame;
    }

    internal void AssertCovered()
    {
        var target = _target.Handle;
        var cover = _cover.Handle;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == target || foreground == cover) throw new FixtureViolation("fixture_became_foreground");
        ValidateWindow(target);
        ValidateWindow(cover);
        if (!NativeMethods.GetWindowRect(target, out var a) || !NativeMethods.GetWindowRect(cover, out var b) ||
            a.Left < b.Left || a.Top < b.Top || a.Right > b.Right || a.Bottom > b.Bottom ||
            !NativeMethods.GetClientRect(target, out var client) || client.Width != _width || client.Height != _height)
            throw new FixtureViolation("fixture_bounds");
        // Only compare HWND values; no titles, processes or pixels of other windows are inspected.
        var previous = target;
        for (var i = 0; i < 512; i++)
        {
            previous = GetWindow(previous, 3);
            if (previous == cover) return;
            if (previous == IntPtr.Zero) break;
        }
        throw new FixtureViolation("cover_not_above_target");
    }

    private static void ValidateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd) ||
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != Environment.ProcessId)
            throw new FixtureViolation("fixture_identity");
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64();
        if ((exStyle & NoActivateTool) != NoActivateTool || (exStyle & 0x8) != 0)
            throw new FixtureViolation("unexpected_window_style");
    }

    public void Dispose()
    {
        _surface.Source = null;
        try { _target.Dispose(); }
        finally { _cover.Dispose(); }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, out RECT rect, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
}
