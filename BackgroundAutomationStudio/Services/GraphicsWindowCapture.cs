using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using OpenCvSharp;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace BackgroundAutomationStudio.Services;

/// <summary>The native callback only signals the worker. It never borrows or closes GPU resources.</summary>
internal sealed class FrameArrival
{
    private readonly Channel<bool> _ready = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false
    });

    internal void Notify() => _ready.Writer.TryWrite(true);

    internal async Task<T> ReadAsync<T>(Func<T?> read, TimeSpan timeout, CancellationToken token) where T : class
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(timeout);
        while (true)
        {
            try
            {
                await _ready.Reader.ReadAsync(timer.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && timer.IsCancellationRequested)
            {
                // The event may be queued behind a busy OS worker even though a frame is ready.
                // No further waits or polling once the deadline expires.
                token.ThrowIfCancellationRequested();
                return read() ?? throw new FrameArrivalTimeout();
            }
            token.ThrowIfCancellationRequested();
            if (read() is { } frame) return frame;
            if (timer.IsCancellationRequested) throw new FrameArrivalTimeout();
        }
    }
}

internal sealed class FrameArrivalTimeout : TimeoutException;

/// <summary>One-shot HWND capture. No pool, capture session, image or target survives a request.</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal static class GraphicsWindowCapture
{
    private static IDirect3DDevice? _idleDevice;
    private static readonly Timer Expiry = new(_ => Interlocked.Exchange(ref _idleDevice, null)?.Dispose());
    private static readonly TimeSpan ArrivalLimit = TimeSpan.FromMilliseconds(1500);

    internal static async Task<Mat> AcquireAsync(CaptureTarget target, CaptureAttempt attempt, CancellationToken token, CaptureTrace? trace = null)
    {
        token.ThrowIfCancellationRequested();
        trace?.Mark(CaptureStep.WgcDevice);
        if (!GraphicsCaptureSession.IsSupported()) throw new PlatformNotSupportedException();
        // Keep only a device between requests. A timed-out session is closed before creating
        // its replacement, and device errors invalidate this lease.
        var device = Interlocked.Exchange(ref _idleDevice, null) ?? CreateDevice();
        try
        {
            using var snapshot = await attempt.WithFirstFrameRetryAsync(
                () => target.AssertUnchanged(), () => ReadAsync(target, device, token, trace), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            trace?.Mark(CaptureStep.WgcConvert);
            var image = CopyClient(snapshot.Bitmap, snapshot.Region);
            if (Interlocked.CompareExchange(ref _idleDevice, device, null) is null)
            {
                device = null;
                Expiry.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
            }
            return image;
        }
        finally { device?.Dispose(); }
    }

    private sealed record Snapshot(SoftwareBitmap Bitmap, Rect Region) : IDisposable
    {
        public void Dispose() => Bitmap.Dispose();
    }

    private static async Task<Snapshot> ReadAsync(CaptureTarget target, IDirect3DDevice device, CancellationToken token, CaptureTrace? trace)
    {
        trace?.Mark(CaptureStep.WgcSetup);
        var item = CreateItem(target.Hwnd);
        var size = item.Size;
        if (!VisionImage.ValidSize(size.Width, size.Height)) throw CaptureTarget.Changed(CaptureFailure.InvalidWgcSize);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        var arrival = new FrameArrival();
        void OnFrame(Direct3D11CaptureFramePool _, object args) => arrival.Notify();
        pool.FrameArrived += OnFrame;
        try
        {
            target.AssertUnchanged();
            token.ThrowIfCancellationRequested();
            trace?.Mark(CaptureStep.WgcStart);
            session.StartCapture();
            trace?.Mark(CaptureStep.WgcWait);
            using var frame = await arrival.ReadAsync(pool.TryGetNextFrame, ArrivalLimit, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (trace is not null)
            {
                trace.Mark(CaptureStep.WgcFrame);
                try { trace.FrameTime(frame.SystemRelativeTime); }
                catch (Exception ex) when (!CaptureAttempt.Denied(ex) && ex is COMException or InvalidOperationException or NotSupportedException)
                { /* An unavailable diagnostic clock must not turn a good frame into a fallback. */ }
            }
            var content = frame.ContentSize;
            if (content.Width != size.Width || content.Height != size.Height) throw CaptureTarget.Changed(CaptureFailure.WgcContentSize);
            var region = target.ClientCrop(content.Width, content.Height);
            trace?.Mark(CaptureStep.WgcCopy);
            var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore)
                .AsTask(token).ConfigureAwait(false);
            if (bitmap.PixelWidth == size.Width && bitmap.PixelHeight == size.Height && bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8)
                return new Snapshot(bitmap, region);
            bitmap.Dispose();
            throw CaptureTarget.Changed(CaptureFailure.SurfaceFormat);
        }
        finally { pool.FrameArrived -= OnFrame; }
    }

    internal static Mat CopyClient(SoftwareBitmap bitmap, Rect region)
    {
        // Lock the WinRT bitmap only during the synchronous color conversion. The OpenCV BGR
        // output owns its bytes, so the native view and its reference can both be released here.
        using var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        var plane = buffer.GetPlaneDescription(0);
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out var address, out var capacity);
        if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || bitmap.PixelWidth != plane.Width ||
            bitmap.PixelHeight != plane.Height || address == IntPtr.Zero ||
            !ValidPlane(plane.Width, plane.Height, plane.Stride, plane.StartIndex, capacity, region))
            throw CaptureTarget.Changed(CaptureFailure.InvalidPlane);
        var offset = checked(plane.StartIndex + region.Y * plane.Stride + region.X * 4);
        using var client = Mat.FromPixelData(region.Height, region.Width, MatType.CV_8UC4, address + offset, plane.Stride);
        return client.CvtColor(ColorConversionCodes.BGRA2BGR);
    }

    internal static bool ValidPlane(int width, int height, int stride, int start, uint capacity, Rect region) =>
        VisionImage.ValidSize(width, height) && start >= 0 && stride >= (long)width * 4 &&
        (long)start + (height - 1L) * stride + 4L * width <= Math.Min(capacity, int.MaxValue) &&
        region.X >= 0 && region.Y >= 0 && region.Width > 0 && region.Height > 0 &&
        region.Width <= width - region.X && region.Height <= height - region.Y;

    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr buffer, out uint capacity);
    }

    private static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
        interop.CreateForWindow(hwnd, ref iid, out var item);
        try { return GraphicsCaptureItem.FromAbi(item); }
        finally { Marshal.Release(item); }
    }

    private static IDirect3DDevice CreateDevice()
    {
        const uint hardware = 1, bgraSupport = 0x20, sdkVersion = 7;
        var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); // IDXGIDevice
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, hardware, IntPtr.Zero, bgraSupport, IntPtr.Zero,
            0, sdkVersion, out var device, IntPtr.Zero, IntPtr.Zero));
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(device); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        void CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr item);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, uint driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, IntPtr featureLevel, IntPtr immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
