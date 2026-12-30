using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class VisualCrowdedIconTests
{
    [Theory]
    [InlineData(1, .90)]
    [InlineData(1, .99)]
    [InlineData(1, 1.00)]
    [InlineData(20, .90)]
    [InlineData(20, .99)]
    [InlineData(20, 1.00)]
    public void AOneChannelChangeDoesNotPromoteTheWrongButton(int rows, double threshold)
    {
        // The last row contains a target with a one-unit change at a single pixel.
        // All other icons have the same grayscale silhouette but a different team color.
        // The 20-row sample also exercises the bounded fallback for more than 512 peaks.
        const int columns = 32, pad = 8;
        var height = rows * 16;
        using var frame = new Mat(new Size(columns * 16 + 2 * pad, height + 2 * pad),
            MatType.CV_8UC3, new Scalar(35, 28, 20));
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var x = pad + column * 16;
            var y = pad + row * 16;
            var fill = row == rows - 1 && column == columns - 1 ? new Scalar(0, 0, 230) : new Scalar(0, 20, 191);
            Cv2.Rectangle(frame, new Rect(x + 2, y + 2, 12, 12), fill, -1);
            Cv2.Line(frame, new Point(x + 3, y + 4), new Point(x + 9, y + 8), Scalar.White);
        }
        var lastX = pad + (columns - 1) * 16;
        var lastY = pad + height - 16;
        using var region = new Mat(frame, new Rect(lastX, lastY, 16, 16));
        var needle = VisionImage.Encode(region);
        frame.Set(lastY + 5, lastX + 12, new Vec3b(1, 0, 230));
        var png = VisionImage.Encode(frame);
        var hit = VisualMatchingService.FindInPng(png, needle, pad, pad, columns * 16, height, threshold);
        Assert.Equal(threshold < 1, hit.Found);
        Assert.Equal(threshold < 1 ? (lastX + 8, lastY + 8) : (0, 0), (hit.CenterX, hit.CenterY));
        Assert.InRange(hit.Similarity, .999, .9999999);
        var outside = VisualMatchingService.FindInPng(png, needle, pad, pad, (columns - 1) * 16, height, .99);
        Assert.False(outside.Found);
    }
}
