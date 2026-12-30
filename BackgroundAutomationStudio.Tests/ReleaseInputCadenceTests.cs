using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class ReleaseInputCadenceTests
{
    private static int Gap(AutomationAction previous, AutomationAction next, int elapsed = 0) =>
        BackgroundAutomationRunner.RepeatGap(previous, next, 60, TimeSpan.FromMilliseconds(elapsed));

    [Theory]
    [InlineData("W+D", "D+W")]
    [InlineData("W+SHIFT", "SHIFT+W")]
    [InlineData("SHIFT+W", "LSHIFT+W")]
    [InlineData("CTRL+SHIFT+A", "LSHIFT+A+LCTRL")]
    [InlineData("ALT", "LALT")]
    [InlineData("CTRL + W", "W+LCTRL")]
    public void ReorderedOrAliasedKeysNeedTheSameGapAsIdenticalKeys(string a, string b)
    {
        var first = new KeyPressAction { KeyName = a };
        var second = new KeyHoldAction { KeyName = b };
        Assert.Equal(30, Gap(first, second));
        Assert.Equal(10, Gap(second, first, 20));
        Assert.Equal(0, Gap(first, second, 30));
    }

    [Theory]
    [InlineData("A", "D")]
    [InlineData("W", "W+D")]
    [InlineData("RSHIFT+W", "SHIFT+W")]
    [InlineData("LCTRL+RALT+E", "LCTRL+LALT+E")]
    public void ChangingTheChordOrModifierSideDoesNotSlowMovement(string a, string b) =>
        Assert.Equal(0, Gap(new KeyPressAction { KeyName = a }, new KeyPressAction { KeyName = b }));

    [Fact]
    public void StandalonePointerBoundaryUsesTheActualFirstAndLastChords()
    {
        var drag = new DragAction { HeldKeys = "W", Milliseconds = 200, KeyChanges = [new(100, "SHIFT+D")] };
        var w = new KeyHoldAction { KeyName = "W" };
        var d = new KeyHoldAction { KeyName = "D+LSHIFT" };
        Assert.Equal(30, Gap(w, drag));
        Assert.Equal(30, Gap(drag, d));
        Assert.Equal(0, Gap(drag, w));
        Assert.Equal(0, Gap(d, drag));
        drag.KeyChanges = [new(50, null)];
        Assert.Equal(0, Gap(drag, w));
        Assert.Equal(30, Gap(new ClickAction { HeldKeys = "W" }, w));
        Assert.Equal(30, Gap(w, new ScrollAction { HeldKeys = "W" }));
        Assert.Equal(30, Gap(new MovePointerAction { HeldKeys = "W" },
            new WaitForColorAction { HoldKeys = "SHIFT+W" }));
    }
}
