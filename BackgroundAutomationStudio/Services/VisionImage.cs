using System.Buffers.Binary;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Services;

/// <summary>Unusable frames are not evidence that a requested image or color has disappeared.</summary>
public sealed class VisualCaptureException(string message, bool isTransient = true, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    public bool IsTransient { get; } = isTransient;
    internal CaptureFailure Failure { get; init; }
}

internal static class VisionImage
{
    // Bound native allocations before sending dimensions to OpenCV, GDI or the GPU.
    internal static bool ValidSize(int width, int height) =>
        width is > 0 and <= 16384 && height is > 0 and <= 16384 && (long)width * height <= 33_554_432;

    internal static Mat Decode(byte[] png, bool preserveAlpha = false)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (png is not { Length: >= 33 and <= 134_217_728 } || !png.AsSpan().StartsWith(signature) ||
            !png.AsSpan(8, 8).SequenceEqual("\0\0\0\rIHDR"u8) ||
            !ValidSize(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))))
            throw InvalidPng();

        try
        {
            var image = Cv2.ImDecode(png, preserveAlpha ? ImreadModes.Unchanged : ImreadModes.Color);
            if (!image.Empty()) return image;
            image.Dispose();
            throw InvalidPng();
        }
        catch (OpenCVException ex) { throw InvalidPng(ex); }
    }

    internal static byte[] Encode(Mat image)
    {
        if (Cv2.ImEncode(".png", image, out var png)) return png;
        throw new InvalidOperationException(L("Could not encode the captured image.", "Không thể mã hóa ảnh đã chụp."));
    }

    internal static Rect Region(int frameWidth, int frameHeight, int x, int y, int width, int height, bool allowClip = false)
    {
        if (width == 0 && height == 0) return new Rect(0, 0, frameWidth, frameHeight);
        // A resized window may expose only part of a previously valid search region.
        // Playback and its preview must see the entire region before reporting disappearance.
        if (width <= 0 || height <= 0 || x < 0 || y < 0 || x >= frameWidth || y >= frameHeight ||
            !allowClip && (width > frameWidth - x || height > frameHeight - y))
            throw new InvalidOperationException(L("The search region is outside the client or has invalid dimensions.",
                "Vùng quét nằm ngoài cửa sổ đích hoặc có kích thước không hợp lệ."));
        return new Rect(x, y, Math.Min(width, frameWidth - x), Math.Min(height, frameHeight - y));
    }

    internal static void RequireContent(Mat bgr)
    {
        // A black/white PrintWindow buffer can otherwise satisfy WAIT_* DISAPPEAR or CLICK_COLOR.
        if (bgr.Empty()) throw BlankFrame();
        using var channels = bgr.Reshape(1);
        Cv2.MinMaxLoc(channels, out double min, out double max);
        if (max <= 1 || min >= 254) throw BlankFrame();
    }

    internal static VisualCaptureException BlankFrame() => new(L(
        "The target returned a blank frame. Wait for loading to finish or use a visible windowed game.",
        "Cửa sổ đích trả về khung hình trống. Hãy đợi tải xong hoặc dùng chế độ cửa sổ hiển thị."))
        { Failure = CaptureFailure.BlankFrame };

    private static InvalidOperationException InvalidPng(Exception? inner = null) => new(
        L("Provide a readable PNG of at most 32 megapixels.", "Hãy chọn ảnh PNG hợp lệ có tối đa 32 megapixel."), inner);

    internal static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
