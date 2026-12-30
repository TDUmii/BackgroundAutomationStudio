using System.Windows;
using System.Windows.Media;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class FrameSearchAreaTests
{
    private static FrameSelection Selection(int x1, int y1, int x2, int y2) => new(new POINT(x1, y1), new POINT(x2, y2));

    [Theory]
    [InlineData(0, 0, 0, 0, 24, 0, 0, 25, 25)]
    [InlineData(639, 479, 639, 479, 24, 615, 455, 25, 25)]
    [InlineData(300, 220, 203, 95, 24, 179, 71, 146, 174)]
    [InlineData(255, 225, 255, 225, 96, 159, 129, 193, 193)]
    [InlineData(63, 25, 511, 414, 192, 0, 0, 640, 480)]
    public void PaddingClipsAtTheWindowNotAtTheSelection(int x1, int y1, int x2, int y2, int margin,
        int x, int y, int width, int height)
    {
        var area = FrameSearchArea.Around(Selection(x1, y1, x2, y2), margin, 640, 480, new());
        Assert.Equal(new Int32Rect(x, y, width, height), area.Visible);
        Assert.Equal(area.Stored, area.Visible);
    }

    [Theory]
    [InlineData(1280, 720, 1920, 1080)]
    [InlineData(1920, 1080, 1280, 720)]
    [InlineData(1377, 768, 951, 515)]
    [InlineData(600, 899, 751, 771)]
    [InlineData(1366, 768, 3840, 2160)]
    public void DisplayedSearchBoundsAlwaysMatchPlaybackAtTheCapturedSize(int referenceWidth, int referenceHeight, int w, int h)
    {
        var target = new WindowTarget
        {
            ScaleToClient = true, ReferenceClientWidth = referenceWidth, ReferenceClientHeight = referenceHeight
        };
        var rng = new Random(85861);
        for (var i = 0; i < 180; i++)
        {
            var pick = Selection(rng.Next(w), rng.Next(h), i % 5 == 0 ? w - 1 : rng.Next(w), i % 3 == 0 ? 0 : rng.Next(h));
            var margin = i % 3 == 0 ? 24 : i % 3 == 1 ? 96 : 192;
            var area = FrameSearchArea.Around(pick, margin, w, h, target);
            var action = new WaitForImageAction();
            FramePickerSession.Apply(action, target, w, h, FramePickerMode.Template, pick, [1, 2, 3], searchMargin: margin);
            var mapped = Assert.IsType<WaitForImageAction>(ClientGeometry.Adapt(action, target, w, h));
            Assert.Equal(area.Visible, new Int32Rect(mapped.RegionX, mapped.RegionY, mapped.RegionWidth, mapped.RegionHeight));
            Assert.True(area.Visible.X <= pick.Bounds.X && area.Visible.Y <= pick.Bounds.Y);
            Assert.InRange(area.Visible.X + area.Visible.Width, pick.Bounds.X + pick.Bounds.Width, w);
            Assert.InRange(area.Visible.Y + area.Visible.Height, pick.Bounds.Y + pick.Bounds.Height, h);
            Assert.True(area.Stored.Width > 0 && area.Stored.Height > 0);
        }
    }

    [Fact]
    public void SamplingKeepsAnExistingRegionUnlessTheUserSelectsAPadding()
    {
        var color = new ClickColorAction { RegionX = 16, RegionY = 18, RegionWidth = 300, RegionHeight = 250 };
        var pick = Selection(210, 199, 210, 199);
        FramePickerSession.Apply(color, new(), 640, 480, FramePickerMode.Color, pick, color: Colors.CornflowerBlue);
        Assert.Equal((16, 18, 300, 250), (color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight));
        Assert.Equal("#6495ED", color.ColorHex);
        FramePickerSession.Apply(color, new(), 640, 480, FramePickerMode.Color, pick, color: Colors.Gold, searchMargin: 24);
        Assert.Equal((186, 175, 49, 49), (color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight));
        Assert.Equal("#FFD700", color.ColorHex);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4097)]
    [InlineData(int.MaxValue)]
    public void InvalidMarginsCannotPartiallyApplyTemplateOrSearchCoordinates(int margin)
    {
        var action = new ClickImageAction { TemplateName = "Keep.png", TemplatePng = [4, 5], RegionWidth = 30, RegionHeight = 22 };
        Assert.Throws<ArgumentOutOfRangeException>(() => FramePickerSession.Apply(action, new(), 640, 480,
            FramePickerMode.Template, Selection(22, 22, 120, 150), [1, 2, 3], searchMargin: margin));
        Assert.Equal("Keep.png", action.TemplateName);
        Assert.Equal(new byte[] { 4, 5 }, action.TemplatePng);
        Assert.Equal((0, 0, 30, 22), (action.RegionX, action.RegionY, action.RegionWidth, action.RegionHeight));
    }
}
