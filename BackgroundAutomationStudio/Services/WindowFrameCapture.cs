using System.Diagnostics;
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
    internal int WgcRetries { get; init; }
}

internal sealed record CapturedPixels(Mat Image, string Method, string? FallbackReason = null) : IDisposable
{
    // Local pixel availability, before thread handoff or OpenCV matching. This is not
    // proof of when a game last updated its compositor surface.
    internal long ReadyAt { get; init; } = Stopwatch.GetTimestamp();
    internal int WgcRetries { get; init; }
    public void Dispose() => Image.Dispose();
}

/// <summary>One retry is reserved for an empty WGC frame pool, never for a rejected capture.</summary>
internal sealed class CaptureAttempt
{
    private readonly long _started = Stopwatch.GetTimestamp();
    internal int Retries { get; private set; }

    internal async Task<T> WithFirstFrameRetryAsync<T>(Action verify, Func<Task<T>> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        verify();
        token.ThrowIfCancellationRequested();
        try { return await read().ConfigureAwait(false); }
        catch (FrameArrivalTimeout) when (Stopwatch.GetElapsedTime(_started) < TimeSpan.FromSeconds(4))
        {
            token.ThrowIfCancellationRequested();
            verify();
            token.ThrowIfCancellationRequested();
            Retries = 1;
            return await read().ConfigureAwait(false);
        }
    }

    internal static bool Denied(Exception ex) => ex is UnauthorizedAccessException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 } ||
        ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x887A002B);

    internal static string FailureCode(Exception ex) => ex is FrameArrivalTimeout
        ? "first-frame-timeout" : $"{ex.GetType().Name} 0x{ex.HResult:X8}";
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

    public static Task<CapturedClientFrame> CaptureClientAsync(IntPtr hwnd, CancellationToken cancellationToken = default) =>
        CaptureClientAsync(hwnd, null, cancellationToken);

    internal static async Task<CapturedClientFrame> CaptureClientAsync(IntPtr hwnd, CaptureTrace? trace, CancellationToken cancellationToken)
    {
        trace?.Mark(CaptureStep.Request);
        using var frame = await CapturePixelsAsync(hwnd, cancellationToken, trace).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        trace?.Mark(CaptureStep.Encode);
        var png = Thread.CurrentThread.IsThreadPoolThread
            ? Encode(frame.Image)
            : await Task.Run(() => Encode(frame.Image), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        trace?.Mark(CaptureStep.Complete);
        return new CapturedClientFrame(png, frame.Image.Width, frame.Image.Height, frame.Method)
            { FallbackReason = frame.FallbackReason, WgcRetries = frame.WgcRetries };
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
        CapturePixelsAsync(hwnd, token, null);

    private static Task<CapturedPixels> CapturePixelsAsync(IntPtr hwnd, CancellationToken token, CaptureTrace? trace)
    {
        token.ThrowIfCancellationRequested();
        // Pin ownership at request time, before queuing behind potentially slow GPU work.
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (hwnd == IntPtr.Zero || thread == 0 || pid == 0) throw CaptureTarget.Changed();
        trace?.Mark(CaptureStep.WorkerQueue);
        return RunBoundedAsync(ct => CaptureCoreAsync(hwnd, pid, thread, ct, trace), CaptureTimeout, token, trace);
    }

    // PrintWindow and device creation can block inside native code. Never dispose a bitmap or
    // HDC under an outstanding call, or launch an unbounded number of workers after a timeout.
    internal static async Task<CapturedPixels> RunBoundedAsync(
        Func<CancellationToken, Task<CapturedPixels>> acquire, TimeSpan timeout, CancellationToken token,
        CaptureTrace? trace = null, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var started = clock.GetTimestamp();
        bool Expired() => timeout != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(started) >= timeout;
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
                    if (Expired()) throw new OperationCanceledException(bounded);
                    trace?.Mark(CaptureStep.WorkerStart);
                    return await acquire(bounded).ConfigureAwait(false);
                }
                finally { Workers.Release(); }
            });
            var frame = await operation.WaitAsync(bounded).ConfigureAwait(false);
            // A timer callback may be queued behind the worker on a loaded machine.
            // A completed task can also win a cancellation race in Task.WaitAsync.
            bounded.ThrowIfCancellationRequested();
            if (Expired()) throw new OperationCanceledException(bounded);
            return frame;
        }
        catch (OperationCanceledException ex)
        {
            trace?.Seal();
            if (operation is not null) _ = DisposeLateFrameAsync(operation);
            token.ThrowIfCancellationRequested();
            if (!bounded.IsCancellationRequested && !Expired())
                throw new VisualCaptureException(L(
                    "Windows interrupted capture. Check the target window and try again.",
                    "Windows đã ngắt quá trình chụp. Hãy kiểm tra cửa sổ đích và thử lại."), true, ex)
                    { Failure = CaptureFailure.BackendCancelled };
            throw new VisualCaptureException(L(
                "Window capture timed out. Check that the game is responding and try windowed mode.",
                "Chụp cửa sổ quá thời gian. Hãy kiểm tra xem game có phản hồi và thử chế độ cửa sổ."), true, ex)
                { Failure = CaptureFailure.Deadline };
        }
    }

    private static async Task DisposeLateFrameAsync(Task<CapturedPixels> operation)
    {
        try { (await operation.ConfigureAwait(false)).Dispose(); }
        catch (Exception) when (operation.IsCanceled || operation.IsFaulted) { /* The caller has already left. */ }
    }

    private static async Task<CapturedPixels> CaptureCoreAsync(IntPtr hwnd, uint pid, uint thread, CancellationToken token, CaptureTrace? trace)
    {
        var attempt = new CaptureAttempt();
        trace?.Mark(CaptureStep.Target);
        var target = CaptureTarget.Read(hwnd);
        if (target.ProcessId != pid || target.ThreadId != thread) throw CaptureTarget.Changed();
        if (target.CanUseScreen())
        {
            trace?.Mark(CaptureStep.Screen);
            try
            {
                using var bitmap = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
                token.ThrowIfCancellationRequested();
                using (var graphics = Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(target.X, target.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
                token.ThrowIfCancellationRequested();
                if (target.CanUseScreen() && target == CaptureTarget.Read(hwnd))
                    return FromBitmap(bitmap, "Screen");
            }
            catch (Exception ex) when (!CaptureAttempt.Denied(ex) &&
                ex is VisualCaptureException { IsTransient: true } or System.ComponentModel.Win32Exception or ExternalException)
            {
                // A game can expose an empty desktop surface, even when it renders through Direct3D.
            }
            // Do not silently change PID, thread, position or size if a handle is recycled.
            target.AssertUnchanged();
        }

        token.ThrowIfCancellationRequested();
        string? fallbackReason = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try
            {
                var image = await GraphicsWindowCapture.AcquireAsync(target, attempt, token, trace).ConfigureAwait(false);
                try
                {
                    trace?.Mark(CaptureStep.WgcValidate);
                    token.ThrowIfCancellationRequested();
                    target.AssertUnchanged();
                    RequireContent(image);
                    return new CapturedPixels(image, "Windows.Graphics.Capture") { WgcRetries = attempt.Retries };
                }
                catch { image.Dispose(); throw; }
            }
            catch (Exception ex) when (CaptureAttempt.Denied(ex))
            {
                throw new VisualCaptureException(L("Windows denied window capture.", "Windows đã từ chối chụp cửa sổ."), false, ex)
                    { Failure = CaptureFailure.CaptureDenied };
            }
            catch (Exception ex) when (ex is COMException or NotSupportedException or InvalidCastException
                or TypeLoadException or EntryPointNotFoundException or DllNotFoundException or TimeoutException)
            {
                fallbackReason = CaptureAttempt.FailureCode(ex);
            }
        }
        else fallbackReason = "Windows version";

        trace?.ViaFallback(fallbackReason);
        token.ThrowIfCancellationRequested();
        target.AssertUnchanged();
        if (!PrintWorker.Wait(0))
            throw new VisualCaptureException(L("A previous PrintWindow request is still pending.", "Yêu cầu PrintWindow trước vẫn đang chờ."))
                { Failure = CaptureFailure.PrintBusy };
        try
        {
            trace?.Mark(CaptureStep.PrintWindow);
            using var bitmap = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!NativeMethods.PrintWindow(hwnd, hdc, NativeMethods.PwClientOnly))
                        throw new VisualCaptureException(L(
                            "Background capture failed. Bring the game to the front or try windowed mode.",
                            "Không chụp được cửa sổ nền. Hãy đưa game lên trước hoặc thử chế độ cửa sổ."))
                            { Failure = CaptureFailure.PrintFailed };
                }
                finally { graphics.ReleaseHdc(hdc); }
            }
            token.ThrowIfCancellationRequested();
            target.AssertUnchanged();
            return FromBitmap(bitmap, "PrintWindow", fallbackReason, attempt.Retries);
        }
        finally { PrintWorker.Release(); }
    }

    private static CapturedPixels FromBitmap(Bitmap bitmap, string method, string? fallbackReason = null, int retries = 0)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            using var view = Mat.FromPixelData(bitmap.Height, bitmap.Width, MatType.CV_8UC3, data.Scan0, data.Stride);
            RequireContent(view);
            return new CapturedPixels(view.Clone(), method, fallbackReason) { WgcRetries = retries };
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
                "Không có vùng chụp hợp lệ. Hãy hiển thị cửa sổ đích và bỏ thu nhỏ."))
                { Failure = CaptureFailure.ClientUnavailable };
        if (GetWindowDisplayAffinity(hwnd, out var affinity) && affinity != 0)
            throw new VisualCaptureException(L("This window restricts capture.", "Cửa sổ này hạn chế chụp ảnh."), false)
                { Failure = CaptureFailure.CaptureDenied };
        return new CaptureTarget(hwnd, pid, thread, origin.X, origin.Y, rect.Width, rect.Height);
    }

    internal void AssertUnchanged()
    {
        if (Read(Hwnd) != this) throw Changed();
    }

    internal static VisualCaptureException Changed(CaptureFailure failure = CaptureFailure.TargetChanged) => new(L(
        "The target moved or changed size during capture. Try again when it is stable.",
        "Cửa sổ đích đã di chuyển hoặc đổi kích thước khi chụp. Hãy thử lại khi cửa sổ ổn định.")) { Failure = failure };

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
        throw Changed(CaptureFailure.ClientCrop);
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
