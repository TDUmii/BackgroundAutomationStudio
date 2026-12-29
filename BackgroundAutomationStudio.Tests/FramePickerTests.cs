using System.Buffers.Binary;
using System.Windows;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Views;
using OpenCvSharp;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = OpenCvSharp.Size;
using DragAction = BackgroundAutomationStudio.Models.DragAction;

namespace BackgroundAutomationStudio.Tests;

public sealed class FramePickerTests
{
    private static WindowTarget Target(bool scaled = true) => new() { ReferenceClientWidth = 160, ReferenceClientHeight = 90, ScaleToClient = scaled };

    [Fact]
    public void Fit_RejectsLetterboxAndExclusiveRightBottomEdges()
    {
        var view = FrameViewport.Fit(800, 800, 1600, 900);
        Assert.Equal(new Rect(0, 175, 800, 450), view.Bounds);
        Assert.Null(view.Hit(new Point(0, 174.99), false));
        Assert.Null(view.Hit(new Point(800, 330), false));
        Assert.Null(view.Hit(new Point(3, 625), false));
        Assert.Equal(new POINT(0, 0), view.Hit(new Point(0, 175), false));
        Assert.Equal(new POINT(1599, 899), view.Hit(new Point(799.99, 624.99), false));
        Assert.Equal(new POINT(1599, 899), view.Hit(new Point(2000, 900), true));
        Assert.Equal(new POINT(0, 0), view.Hit(new Point(-100, 40), true));
    }

    [Theory]
    [InlineData(1000, 490, 1200, 1800)]
    [InlineData(500, 470, 320, 240)]
    [InlineData(1250.75, 515.25, 3840, 2160)]
    [InlineData(709, 316, 1, 1)]
    public void Fit_PixelCentersRoundTripAfterResizing(double windowWidth, double windowHeight, int width, int height)
    {
        var view = FrameViewport.Fit(windowWidth, windowHeight, width, height);
        foreach (var pixel in new[] { new POINT(0, 0), new POINT(width - 1, height - 1), new POINT(width / 2, height / 2) })
            Assert.Equal(pixel, view.Hit(view.Center(pixel), false));
        var all = view.Map(new Int32Rect(0, 0, width, height));
        Assert.Equal(view.Bounds.Width, all.Width, 5);
        Assert.Equal(view.Bounds.Height, all.Height, 5);
        Assert.Null(FrameViewport.Fit(0, windowHeight, width, height).Hit(new Point(), true));
        Assert.Null(view.Hit(new Point(double.NaN, 0), false));
    }

    [Fact]
    public void PickPoint_SavesInReferenceClientPixelsWithoutChangingOtherFields()
    {
        var action = new ScrollAction { Delta = -240, Note = "Wheel" };
        var selection = new FrameSelection(new POINT(60, 15), new POINT(319, 179));
        FramePickerSession.Apply(action, Target(), 320, 180, FramePickerMode.Point, selection);
        Assert.Equal((159, 89, -240, "Wheel"), (action.ClientX, action.ClientY, action.Delta, action.Note));

        FramePickerSession.Apply(action, Target(false), 320, 180, FramePickerMode.Point, selection);
        Assert.Equal((319, 179), (action.ClientX, action.ClientY));
    }

    [Fact]
    public void Drag_SavesDirectionAndDuration_EvenWhenSelectingBackwards()
    {
        var selection = new FrameSelection(new POINT(318, 144), new POINT(16, 6));
        var action = new DragAction { Milliseconds = 781 };
        FramePickerSession.Apply(action, Target(), 320, 180, FramePickerMode.Drag, selection);
        Assert.Equal((159, 72, 8, 3, 781), (action.StartX, action.StartY, action.EndX, action.EndY, action.Milliseconds));
        Assert.Equal(new Int32Rect(16, 6, 303, 139), selection.Bounds);
    }

    [Fact]
    public void Region_ScalesOutwardWithoutRewritingExistingTemplateOrThresholds()
    {
        var image = new ClickImageAction { TemplatePng = [42], SimilarityPercent = 95, OffsetX = -6 };
        var selection = new FrameSelection(new POINT(306, 144), new POINT(13, 27));
        FramePickerSession.Apply(image, Target(), 320, 180, FramePickerMode.Region, selection);
        Assert.Equal((6, 13, 148, 60), (image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight));
        Assert.Equal((95, -6, 42), (image.SimilarityPercent, image.OffsetX, (int)image.TemplatePng.Single()));
        FramePickerSession.SetRegion(image, Int32Rect.Empty);
        Assert.Equal((0, 0, 0, 0), (image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight));
        Assert.True(image.UsesFullClient);
    }

    [Fact]
    public void Region_OnePixelDoesNotAccidentallySelectFullWindow()
    {
        var action = new WaitForColorAction { MinimumPixels = 20 };
        var pixel = new POINT(319, 179);
        FramePickerSession.Apply(action, Target(), 320, 180, FramePickerMode.Region, new FrameSelection(pixel, pixel));
        Assert.Equal((159, 89, 1, 1), (action.RegionX, action.RegionY, action.RegionWidth, action.RegionHeight));
        Assert.Equal(20, action.MinimumPixels);
        Assert.False(action.UsesFullClient);
    }

    [Fact]
    public void Color_DoesNotStoreAnyFrameOrModifyTheMinimumArea()
    {
        var action = new ClickColorAction { MinimumPixels = 37, Tolerance = 17 };
        var pixel = new POINT(15, 50);
        FramePickerSession.Apply(action, Target(), 320, 180, FramePickerMode.Color,
            new FrameSelection(pixel, pixel), color: Color.FromRgb(0, 30, 240));
        Assert.Equal(("#001EF0", 37, 17), (action.ColorHex, action.MinimumPixels, action.Tolerance));
    }

    [Fact]
    public void InvalidSelection_CannotPartiallyOverwriteAction()
    {
        var action = new DragAction { StartX = 17, StartY = 19, EndX = 90, EndY = 18 };
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.Apply(action, Target(), 320, 180,
            FramePickerMode.Drag, new FrameSelection(new POINT(110, 20), new POINT(320, 179))));
        Assert.Equal((17, 19, 90, 18), (action.StartX, action.StartY, action.EndX, action.EndY));
    }

    [Fact]
    public void Crop_StoresOnlyTheSelectionInReferencePixels()
    {
        var frame = PracticeFrame();
        var target = Target();
        var selection = new FrameSelection(new POINT(239, 119), new POINT(120, 60));
        var template = FramePickerSession.CropTemplate(frame, target, selection);
        using var decoded = VisionImage.Decode(template);
        Assert.Equal((60, 30), (decoded.Width, decoded.Height));
        var action = new ClickImageAction { OffsetX = 8 };
        FramePickerSession.Apply(action, target, frame.Width, frame.Height, FramePickerMode.Template, selection, template);
        Assert.Same(template, action.TemplatePng);
        Assert.DoesNotContain(@"\", action.TemplateName);
        Assert.Equal(8, action.OffsetX);
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.CropTemplate(frame, target,
            new FrameSelection(new POINT(0, 0), new POINT(319, 179))));
    }

    [Fact]
    public void TestMatch_UsesAdaptedRegionTemplateAndClickOffsetWithoutChangingSource()
    {
        var frame = PracticeFrame();
        var target = Target();
        var selection = new FrameSelection(new POINT(120, 60), new POINT(239, 119));
        var png = FramePickerSession.CropTemplate(frame, target, selection);
        var action = new ClickImageAction { TemplatePng = png, RegionX = 52, RegionY = 20, RegionWidth = 80, RegionHeight = 50, OffsetX = 4, OffsetY = -7, SimilarityPercent = 85 };
        var result = FramePickerSession.Preview(action, target, frame);
        Assert.True(result.Satisfied);
        Assert.Equal(new Int32Rect(104, 40, 160, 100), result.Region);
        Assert.Equal(new Int32Rect(120, 60, 120, 60), result.Match);
        Assert.Equal(new POINT(188, 76), result.Point);
        Assert.Equal((52, 20, 80, 50, 4, -7), (action.RegionX, action.RegionY, action.RegionWidth, action.RegionHeight, action.OffsetX, action.OffsetY));
    }

    [Fact]
    public void TestMatch_RespectsWaitForDisappearanceAndDoesNotPretendToClick()
    {
        var frame = PracticeFrame();
        var wait = new WaitForColorAction { ColorHex = "#F60A42", Tolerance = 0, WaitForDisappear = true };
        var absent = FramePickerSession.Preview(wait, Target(), frame);
        Assert.True(absent.Satisfied);
        Assert.Null(absent.Point);
        wait.ColorHex = "#1E9641";
        var visible = FramePickerSession.Preview(wait, Target(), frame);
        Assert.False(visible.Satisfied);
        Assert.NotNull(visible.Point);
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.Preview(new ClickColorAction
            { ColorHex = wait.ColorHex, OffsetX = 600, Tolerance = 0 }, Target(), frame));
    }

    [Fact]
    public void TestPoint_RejectsCoordinatesOutsideAnUnscaledWindow()
    {
        var frame = PracticeFrame();
        var point = new ClickAction { ClientX = 160, ClientY = 91 };
        var preview = FramePickerSession.Preview(point, Target(false), frame);
        Assert.Equal(new POINT(160, 91), preview.Point);
        point.ClientX = frame.Width;
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.Preview(point, Target(false), frame));
    }

    [Fact]
    public async Task FilePicker_RejectsOversizedFileAndHugeHeaderBeforeDecoding()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
                file.SetLength(FramePickerSession.MaxTemplateBytes + 1L);
            await Assert.ThrowsAsync<InvalidOperationException>(() => FramePickerSession.ReadTemplateAsync(path, CancellationToken.None));
            var png = PracticeFrame().Png;
            await File.WriteAllBytesAsync(path, png);
            Assert.Equal(png, await FramePickerSession.ReadTemplateAsync(path, CancellationToken.None));
            BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 100_000);
            Assert.False(FramePickerSession.ValidPngHeader(png));
            await File.WriteAllBytesAsync(path, png);
            await Assert.ThrowsAsync<InvalidOperationException>(() => FramePickerSession.ReadTemplateAsync(path, CancellationToken.None));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FilePicker_FullyTransparentCropIsNotAVisualCondition()
    {
        using var empty = new Mat(new Size(10, 20), MatType.CV_8UC4, Scalar.All(0));
        Assert.Throws<InvalidOperationException>(() => FramePickerSession.ValidateTemplate(VisionImage.Encode(empty)));
    }

    [Theory]
    [InlineData("Similarity", "100", "101")]
    [InlineData("Channel", "255", "256")]
    [InlineData("Minimum", "1", "0")]
    [InlineData("Poll", "50", "49")]
    [InlineData("Timeout", "0", "3600001")]
    [InlineData("Offset", "-10000", "-10001")]
    [InlineData("NonZeroInteger", "12000", "0")]
    [InlineData("PositiveInteger", "1", "-1")]
    public void EditorBounds_DoNotSilentlyClampValues(string tag, string valid, string invalid)
    {
        var rule = FrameNumberRule.For(tag);
        Assert.True(rule.Accepts(valid));
        Assert.False(rule.Accepts(invalid));
        Assert.False(rule.Accepts(""));
        Assert.False(rule.Accepts("5.5"));
        Assert.False(rule.Accepts("2147483648"));
    }

    private static CapturedClientFrame PracticeFrame()
    {
        using var image = new Mat(new Size(320, 180), MatType.CV_8UC3, new Scalar(5, 15, 40));
        Cv2.Rectangle(image, new OpenCvSharp.Rect(130, 70, 100, 40), new Scalar(65, 150, 30), -1);
        Cv2.Rectangle(image, new OpenCvSharp.Rect(152, 82, 40, 16), Scalar.White, -1);
        return new CapturedClientFrame(VisionImage.Encode(image), image.Width, image.Height, "Synthetic");
    }
}
