using System.Globalization;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ReleaseInputPresentationTests
{
    [Theory]
    [InlineData("en", "Hold left button", "hold left")]
    [InlineData("vi", "Giữ chuột trái", "giu chuot trai")]
    public void StationaryRowsUseAReadableCaptionAndCanBeFoundInEitherLanguage(string locale, string title, string query)
    {
        var converter = new ActionPresentation();
        var press = new DragAction
        {
            StartX = 32, StartY = 46, EndX = 32, EndY = 46, Milliseconds = 650,
            HeldKeys = "W", KeyChanges = [new(120, "SHIFT+D")]
        };
        var ordinary = (DragAction)press.Clone();
        ordinary.EndX++;
        var loop = (DragAction)press.Clone();
        loop.Waypoints = [new(100, 100, 20)];
        AutomationAction[] rows = [ordinary, press, loop];
        Assert.Equal(title, converter.Convert([press, locale], typeof(string), "Name", CultureInfo.InvariantCulture));
        Assert.NotEqual(title, converter.Convert([ordinary, locale], typeof(string), "Name", CultureInfo.InvariantCulture));
        Assert.NotEqual(title, converter.Convert([loop, locale], typeof(string), "Name", CultureInfo.InvariantCulture));
        var caption = ActionPresentation.Describe(press, locale == "vi");
        Assert.Contains("32,46", caption);
        Assert.DoesNotContain("→", caption);
        Assert.Contains("650 ms", caption);
        Assert.Contains("W", caption);
        Assert.Equal([1], WorkflowFind.Search(query, rows, []).Rows);
        Assert.Equal([0, 1, 2], WorkflowFind.Search("shift+d", rows, []).Rows);
        Assert.Equal([0, 1, 2], WorkflowFind.Search("drag", rows, []).Rows);
    }
}
