using System.Text.Json;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ClientGeometryTests
{
    private static WindowTarget Reference(int width = 1280, int height = 720) =>
        new() { ScaleToClient = true, ReferenceClientWidth = width, ReferenceClientHeight = height };

    [Fact]
    public void LegacyTargetsAndNonSpatialStepsDoNotEvenQueryTheWindow()
    {
        var click = new ClickAction { ClientX = 100, ClientY = 80 };
        Assert.Same(click, ClientGeometry.Adapt(click, new WindowTarget(), IntPtr.Zero));
        var key = new KeyPressAction { KeyName = "SPACE" };
        Assert.Same(key, ClientGeometry.Adapt(key, Reference(), IntPtr.Zero));
        Assert.Same(click, ClientGeometry.Adapt(click, Reference(), 1280, 720));
    }

    [Fact]
    public void ReplaysWithoutMutatingTheOriginalOrChangingStepIdentity()
    {
        var source = new ScrollAction { ClientX = 640, ClientY = 360, Delta = -120, DelayBefore = 13, Note = "wheel" };
        var scaled = Assert.IsType<ScrollAction>(ClientGeometry.Adapt(source, Reference(), 1920, 1080));
        Assert.Equal((960, 540), (scaled.ClientX, scaled.ClientY));
        Assert.Equal((640, 360), (source.ClientX, source.ClientY));
        Assert.Equal((source.Id, -120, 13, "wheel"), (scaled.Id, scaled.Delta, scaled.DelayBefore, scaled.Note));
        var back = Assert.IsType<ScrollAction>(ClientGeometry.ToReference(scaled, Reference(), 1920, 1080));
        Assert.Equal((640, 360), (back.ClientX, back.ClientY));
    }

    [Fact]
    public void DragKeepsCornersAndDurationAcrossDifferentAspectRatios()
    {
        var drag = new DragAction { StartX = 0, StartY = 719, EndX = 1279, EndY = 360, Milliseconds = 450 };
        var result = Assert.IsType<DragAction>(ClientGeometry.Adapt(drag, Reference(), 1024, 768));
        Assert.Equal((0, 767, 1023, 384, 450), (result.StartX, result.StartY, result.EndX, result.EndY, result.Milliseconds));
    }

    [Fact]
    public void PartialAndFullSearchRegionsAndSignedOffsetsScaleIndependently()
    {
        var image = new ClickImageAction { RegionX = 2, RegionY = 719, RegionWidth = 1, RegionHeight = 1,
            OffsetX = -10, OffsetY = 5, TemplatePng = [1, 2, 3] };
        var result = Assert.IsType<ClickImageAction>(ClientGeometry.Adapt(image, Reference(), 640, 1080));
        Assert.Equal((1, 1078, 1, 2), (result.RegionX, result.RegionY, result.RegionWidth, result.RegionHeight));
        Assert.Equal((-5, 8, 0.5, 1.5), (result.OffsetX, result.OffsetY, result.TemplateScaleX, result.TemplateScaleY));
        Assert.Equal((1d, 1d, -10, 5), (image.TemplateScaleX, image.TemplateScaleY, image.OffsetX, image.OffsetY));
        var color = new ClickColorAction { MinimumPixels = 20, OffsetY = -5, ColorHex = "#112233" };
        var mapped = Assert.IsType<ClickColorAction>(ClientGeometry.Adapt(color, Reference(), 640, 1080));
        Assert.True(mapped.UsesFullClient);
        Assert.Equal((15, -8, "#112233"), (mapped.MinimumPixels, mapped.OffsetY, mapped.ColorHex));
    }

    [Fact]
    public void MappingNeverShrinksSearchIntoFullScreenOrMovesOffClient()
    {
        foreach (var from in new[] { 1, 2, 7, 64, 1024, 1366, 1920, 3840 })
        foreach (var to in new[] { 1, 3, 48, 640, 1280, 2560, 3840 })
        {
            var previous = -1;
            for (var value = 0; value < from; value++)
            {
                var pos = ClientGeometry.ScalePixel(value, from, to);
                Assert.InRange(pos, previous, to - 1);
                previous = pos;
                var (left, size) = ClientGeometry.ScaleRange(value, 1, from, to);
                Assert.InRange(left, 0, to - 1);
                Assert.InRange(size, 1, to - left);
            }
        }
    }

    [Fact]
    public void InvalidBoundsFailBeforeAProjectCanSendAClampedClick()
    {
        Assert.Throws<InvalidOperationException>(() => ClientGeometry.ScalePixel(-1, 1024, 1280));
        Assert.Throws<InvalidOperationException>(() => ClientGeometry.ScalePixel(1024, 1024, 1280));
        Assert.Throws<InvalidOperationException>(() => ClientGeometry.ScaleRange(int.MaxValue - 1, 16, int.MaxValue, 500));
        Assert.Throws<InvalidOperationException>(() => ClientGeometry.Adapt(new ClickAction(), Reference(0, 0), 1024, 768));
        Assert.Throws<InvalidOperationException>(() => ClientGeometry.Adapt(new ClickColorAction { OffsetY = -9000 }, Reference(), 2560, 1440));
    }

    [Fact]
    public void PickerMapsBackToTheReferenceAndProjectStoresOnlyReferenceData()
    {
        var target = Reference();
        var point = ClientGeometry.ToReference(new POINT(960, 540), target, 1920, 1080);
        Assert.Equal((640, 360), (point.X, point.Y));
        var project = new AutomationProject { Target = target, Actions = [new WaitForImageAction { TemplateScaleX = 2 }] };
        var json = JsonSerializer.Serialize(project, ProjectService.JsonOptions);
        Assert.DoesNotContain("templateScale", json);
        Assert.DoesNotContain("referenceDisplay", json);
        var loaded = JsonSerializer.Deserialize<AutomationProject>(json, ProjectService.JsonOptions)!;
        Assert.True(loaded.Target!.ScaleToClient);
        Assert.Equal((1280, 720), (loaded.Target.ReferenceClientWidth, loaded.Target.ReferenceClientHeight));
        Assert.Equal(1, Assert.IsType<WaitForImageAction>(loaded.Actions[0]).TemplateScaleX);
    }
}
