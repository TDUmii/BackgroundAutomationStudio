using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using OpenCvSharp;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace BackgroundAutomationStudio.Services;

/// <summary>One-shot HWND capture. No session runs between scans and no desktop image is requested.</summary>
[SupportedOSPlatform("windows10.0.19041")]
internal static class GraphicsWindowCapture
{
    private static IDirect3DDevice? _idleDevice;
    private static readonly Timer Expiry = new(_ => Interlocked.Exchange(ref _idleDevice, null)?.Dispose());

    internal static async Task<Mat> AcquireAsync(CaptureTarget target, CancellationToken token)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new PlatformNotSupportedException();
        var item = CreateItem(target.Hwnd);
        var size = item.Size;
        if (!VisionImage.ValidSize(size.Width, size.Height)) throw CaptureTarget.Changed();
        // Device creation is expensive. Reuse one idle device for a burst of scans, never a
        // frame, pool or session. A failed device is discarded instead of poisoning retries.
        var device = Interlocked.Exchange(ref _idleDevice, null) ?? CreateDevice();
        try
        {
            var image = await ReadAsync(target, item, device, token).ConfigureAwait(false);
            if (Interlocked.CompareExchange(ref _idleDevice, device, null) is null)
            {
                device = null;
                Expiry.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
            }
            return image;
        }
        finally { device?.Dispose(); }
    }

    private static async Task<Mat> ReadAsync(CaptureTarget target, GraphicsCaptureItem item, IDirect3DDevice device, CancellationToken token)
    {
        var size = item.Size;
        if (!VisionImage.ValidSize(size.Width, size.Height)) throw CaptureTarget.Changed();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        token.ThrowIfCancellationRequested();
        session.StartCapture();

        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(1500))
        {
            token.ThrowIfCancellationRequested();
            using var frame = pool.TryGetNextFrame();
            if (frame is null)
            {
                await Task.Delay(8, token).ConfigureAwait(false);
                continue;
            }
            var content = frame.ContentSize;
            if (content.Width != size.Width || content.Height != size.Height) throw CaptureTarget.Changed();
            var region = target.ClientCrop(content.Width, content.Height);
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore)
                .AsTask(token).ConfigureAwait(false);
            if (bitmap.PixelWidth != size.Width || bitmap.PixelHeight != size.Height || bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                throw CaptureTarget.Changed();

            var length = checked(size.Width * size.Height * 4);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                bitmap.CopyToBuffer(buffer.AsBuffer(0, length));
                token.ThrowIfCancellationRequested();
                using var full = Mat.FromPixelData(size.Height, size.Width, MatType.CV_8UC4, buffer);
                using var client = new Mat(full, region);
                return client.CvtColor(ColorConversionCodes.BGRA2BGR);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        throw new TimeoutException();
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
