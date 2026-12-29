using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Native;
using OpenCvSharp;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Services;

public sealed record CapturedClientFrame(byte[] Png, int Width, int Height, string Method)
{
    public string? FallbackReason { get; init; }
}

internal sealed record CapturedPixels(Mat Image, string Method, string? FallbackReason = null) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

/// <summary>Captures only the selected window. Unusable images are never reported as a negative match.</summary>
public static class WindowFrameCapture
{
    private static readonly SemaphoreSlim Workers = new(2);
    private static readonly SemaphoreSlim PrintWorker = new(1);
    // The first GPU capture also initializes WinRT, D3D11 and OpenCV in a cold process.
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(6);

    public static byte[] CaptureClientPng(IntPtr hwnd) => CaptureClientPngAsync(hwnd).GetAwaiter().GetResult();

    public static async Task<byte[]> CaptureClientPngAsync(IntPtr hwnd, CancellationToken cancellationToken = default) =>
        (await CaptureClientAsync(hwnd, cancellationToken).ConfigureAwait(false)).Png;

    public static async Task<CapturedClientFrame> CaptureClientAsync(IntPtr hwnd, CancellationToken cancellationToken = default)
    {
        using var frame = await CapturePixelsAsync(hwnd, cancellationToken).ConfigureAwait(false);
        var png = await Task.Run(() => Encode(frame.Image), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new CapturedClientFrame(png, frame.Image.Width, frame.Image.Height, frame.Method) { FallbackReason = frame.FallbackReason };
    }

    /// <summary>Optional scale factors map a live crop back to the project's reference client pixels.</summary>
    public static byte[] CropPng(byte[] framePng, int x, int y, int width, int height, double scaleX = 1, double scaleY = 1)
    {
        using var image = Decode(framePng, preserveAlpha: true);
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || width > image.Width - x || height > image.Height - y)
            throw new ArgumentOutOfRangeException(nameof(width), L("Select a rectangle inside the image.", "Hãy chọn vùng nằm trong ảnh."));
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaleX));
        var w = Math.Max(1, Math.Round(width * scaleX));
        var h = Math.Max(1, Math.Round(height * scaleY));
        if (w > 16384 || h > 16384 || !ValidSize((int)w, (int)h))
            throw new ArgumentOutOfRangeException(nameof(scaleX), L(
                "The scaled template is too large. Select a smaller rectangle.",
                "Ảnh mẫu sau khi đổi kích thước quá lớn. Hãy chọn vùng nhỏ hơn."));
        using var crop = new Mat(image, new Rect(x, y, width, height));
        if (w == width && h == height) return Encode(crop);

        // Reduce first on mixed axes. This bounds the intermediate buffer by the source size.
        using var smaller = new Mat();
        if (w < width || h < height)
            Cv2.Resize(crop, smaller, new OpenCvSharp.Size(Math.Min(width, (int)w), Math.Min(height, (int)h)), 0, 0, InterpolationFlags.Area);
        if (w <= width && h <= height) return Encode(smaller);
        using var enlarged = new Mat();
        Cv2.Resize(smaller.Empty() ? crop : smaller, enlarged, new OpenCvSharp.Size((int)w, (int)h), 0, 0, InterpolationFlags.Cubic);
        return Encode(enlarged);
    }

    public static string SampleColorHex(byte[] framePng, int x, int y)
    {
        using var image = Decode(framePng);
        if ((uint)x >= image.Width || (uint)y >= image.Height)
            throw new ArgumentOutOfRangeException(nameof(x), L("Select a point inside the image.", "Hãy chọn một điểm nằm trong ảnh."));
        var bgr = image.At<Vec3b>(y, x);
        return $"#{bgr.Item2:X2}{bgr.Item1:X2}{bgr.Item0:X2}";
    }

    internal static Task<CapturedPixels> CapturePixelsAsync(IntPtr hwnd, CancellationToken token) =>
        RunBoundedAsync(ct => CaptureCoreAsync(hwnd, ct), CaptureTimeout, token);

    // PrintWindow and device creation can block inside native code. Never dispose a bitmap or
    // HDC under an outstanding call, or launch an unbounded number of workers after a timeout.
    internal static async Task<CapturedPixels> RunBoundedAsync(
        Func<CancellationToken, Task<CapturedPixels>> acquire, TimeSpan timeout, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var bounded = deadline.Token;
        Task<CapturedPixels>? operation = null;
        try
        {
            await Workers.WaitAsync(bounded).ConfigureAwait(false);
            operation = Task.Run(async () =>
            {
                try
                {
                    bounded.ThrowIfCancellationRequested();
                    return await acquire(bounded).ConfigureAwait(false);
                }
                finally { Workers.Release(); }
            });
            return await operation.WaitAsync(bounded).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            if (operation is not null) _ = DisposeLateFrameAsync(operation);
            token.ThrowIfCancellationRequested();
            throw new VisualCaptureException(L(
                "Window capture timed out. Check that the game is responding and try windowed mode.",
                "Chụp cửa sổ quá thời gian. Hãy kiểm tra xem game có phản hồi và thử chế độ cửa sổ."), true, ex);
        }
    }

    private static async Task DisposeLateFrameAsync(Task<CapturedPixels> operation)
    {
        try { (await operation.ConfigureAwait(false)).Dispose(); }
        catch (Exception) when (operation.IsCanceled || operation.IsFaulted) { /* The caller has already left. */ }
    }

    private static async Task<CapturedPixels> CaptureCoreAsync(IntPtr hwnd, CancellationToken token)
    {
        var target = CaptureTarget.Read(hwnd);
        if (target.CanUseScreen())
        {
            try
            {
                using var bitmap = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(target.X, target.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
                token.ThrowIfCancellationRequested();
                if (target.CanUseScreen() && target == CaptureTarget.Read(hwnd))
                    return FromBitmap(bitmap, "Screen");
            }
            catch (Exception ex) when (ex is VisualCaptureException or System.ComponentModel.Win32Exception or ExternalException)
            {
                // A game can expose an empty desktop surface, even when it renders through Direct3D.
            }
            target = CaptureTarget.Read(hwnd);
        }

        token.ThrowIfCancellationRequested();
        string? fallbackReason = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try
            {
                var image = await GraphicsWindowCapture.AcquireAsync(target, token).ConfigureAwait(false);
                try
                {
                    target.AssertUnchanged();
                    RequireContent(image);
                    return new CapturedPixels(image, "Windows.Graphics.Capture");
                }
                catch { image.Dispose(); throw; }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new VisualCaptureException(L("Windows denied window capture.", "Windows đã từ chối chụp cửa sổ."), false, ex);
            }
            catch (Exception ex) when (ex is COMException or NotSupportedException or InvalidCastException
                or TypeLoadException or EntryPointNotFoundException or DllNotFoundException or TimeoutException)
            {
                fallbackReason = $"{ex.GetType().Name} 0x{ex.HResult:X8}";
            }
        }
        else fallbackReason = "Windows version";

        token.ThrowIfCancellationRequested();
        target.AssertUnchanged();
        if (!PrintWorker.Wait(0))
            throw new VisualCaptureException(L("A previous PrintWindow request is still pending.", "Yêu cầu PrintWindow trước vẫn đang chờ."));
        try
        {
            using var bitmap = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    if (!NativeMethods.PrintWindow(hwnd, hdc, NativeMethods.PwClientOnly))
                        throw new VisualCaptureException(L(
                            "Background capture failed. Bring the game to the front or try windowed mode.",
                            "Không chụp được cửa sổ nền. Hãy đưa game lên trước hoặc thử chế độ cửa sổ."));
                }
                finally { graphics.ReleaseHdc(hdc); }
            }
            token.ThrowIfCancellationRequested();
            target.AssertUnchanged();
            return FromBitmap(bitmap, "PrintWindow", fallbackReason);
        }
        finally { PrintWorker.Release(); }
    }

    private static CapturedPixels FromBitmap(Bitmap bitmap, string method, string? fallbackReason = null)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            using var view = Mat.FromPixelData(bitmap.Height, bitmap.Width, MatType.CV_8UC3, data.Scan0, data.Stride);
            RequireContent(view);
            return new CapturedPixels(view.Clone(), method, fallbackReason);
        }
        finally { bitmap.UnlockBits(data); }
    }
}

internal readonly record struct CaptureTarget(IntPtr Hwnd, uint ProcessId, uint ThreadId, int X, int Y, int Width, int Height)
{
    private const uint PreviousWindow = 3;
    private const int ExtendedFrameBounds = 9;
    private const int Cloaked = 14;

    internal static CaptureTarget Read(IntPtr hwnd)
    {
        var origin = new POINT();
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (hwnd == IntPtr.Zero || pid == 0 || thread == 0 || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)
            || IsCloaked(hwnd) || !NativeMethods.GetClientRect(hwnd, out var rect) || !ValidSize(rect.Width, rect.Height)
            || !NativeMethods.ClientToScreen(hwnd, ref origin))
            throw new VisualCaptureException(L(
                "No usable client area. Show the target window and make sure it is not minimized.",
                "Không có vùng chụp hợp lệ. Hãy hiển thị cửa sổ đích và bỏ thu nhỏ."));
        if (GetWindowDisplayAffinity(hwnd, out var affinity) && affinity != 0)
            throw new VisualCaptureException(L("This window restricts capture.", "Cửa sổ này hạn chế chụp ảnh."), false);
        return new CaptureTarget(hwnd, pid, thread, origin.X, origin.Y, rect.Width, rect.Height);
    }

    internal void AssertUnchanged()
    {
        if (Read(Hwnd) != this) throw Changed();
    }

    internal static VisualCaptureException Changed() => new(L(
        "The target moved or changed size during capture. Try again when it is stable.",
        "Cửa sổ đích đã di chuyển hoặc đổi kích thước khi chụp. Hãy thử lại khi cửa sổ ổn định."));

    internal bool CanUseScreen()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero || (foreground != Hwnd && NativeMethods.GetAncestor(foreground, NativeMethods.GaRoot) != Hwnd))
            return false;

        // A foreground game can still be covered by a topmost editor or overlay. Use an HWND
        // capture instead of copying another window, an off-screen strip or a monitor gap.
        if (X > int.MaxValue - Width || Y > int.MaxValue - Height) return false;
        var client = new RECT { Left = X, Top = Y, Right = X + Width, Bottom = Y + Height };
        long visibleArea = 0;
        if (!EnumDisplayMonitors(IntPtr.Zero, ref client, (IntPtr _, IntPtr _, ref RECT bounds, IntPtr _) =>
            {
                var width = Math.Max(0, Math.Min(client.Right, bounds.Right) - Math.Max(client.Left, bounds.Left));
                var height = Math.Max(0, Math.Min(client.Bottom, bounds.Bottom) - Math.Max(client.Top, bounds.Top));
                visibleArea += (long)width * height;
                return true;
            }, IntPtr.Zero) || visibleArea != (long)Width * Height) return false;

        var above = Hwnd;
        for (var i = 0; i < 256; i++)
        {
            above = GetWindow(above, PreviousWindow);
            if (above == IntPtr.Zero) return true;
            if (!NativeMethods.IsWindowVisible(above) || NativeMethods.IsIconic(above) || IsCloaked(above)) continue;
            if (!NativeMethods.GetWindowRect(above, out var bounds)) return false;
            if (bounds.Left < client.Right && bounds.Right > client.Left && bounds.Top < client.Bottom && bounds.Bottom > client.Top)
                return false;
        }
        return false;
    }

    internal Rect ClientCrop(int frameWidth, int frameHeight)
    {
        DwmGetWindowAttribute(Hwnd, ExtendedFrameBounds, out RECT extended, Marshal.SizeOf<RECT>());
        NativeMethods.GetWindowRect(Hwnd, out var outer);
        return ClientCrop(frameWidth, frameHeight, extended, outer);
    }

    internal Rect ClientCrop(int frameWidth, int frameHeight, RECT extended, RECT outer)
    {
        if (frameWidth == Width && frameHeight == Height) return new Rect(0, 0, Width, Height);
        foreach (var rect in new[] { extended, outer })
        {
            if (rect.Width == frameWidth && rect.Height == frameHeight && X >= rect.Left && Y >= rect.Top
                && (long)X + Width <= rect.Right && (long)Y + Height <= rect.Bottom)
                return new Rect(X - rect.Left, Y - rect.Top, Width, Height);
        }
        throw Changed();
    }

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, Cloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, ref RECT clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
