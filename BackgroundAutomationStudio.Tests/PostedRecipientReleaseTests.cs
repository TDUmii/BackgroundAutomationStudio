using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class PostedRecipientReleaseTests
{
    [Theory]
    [InlineData(0, 22, 33)]
    [InlineData(11, 0, 33)]
    [InlineData(11, 22, 0)]
    [InlineData(12, 22, 33)]
    [InlineData(11, 23, 33)]
    [InlineData(11, 22, 34)]
    public void AReplacedChildCannotReceiveAQueuedKeyUp(int window, uint process, uint thread)
    {
        var owner = new PostedRecipient(new IntPtr(11), 22, 33);
        owner.Require(new IntPtr(11), 22, 33);
        Assert.Throws<InvalidOperationException>(() => owner.Require(new IntPtr(window), process, thread));
    }

    [Theory]
    [InlineData(11, 20, 31)]
    [InlineData(11, 21, 30)]
    [InlineData(14, 20, 30)]
    public void SecondDownCannotUseThePositionOfAControlThatMovedOrWasReplaced(int window, int x, int y)
    {
        var owner = new PostedRecipient(new IntPtr(11), 22, 33);
        var point = new POINT(20, 30);
        owner.VerifyPoint(point, (owner.Handle, point));
        Assert.Throws<InvalidOperationException>(() => owner.VerifyPoint(point, (new IntPtr(window), new POINT(x, y))));
    }

    [Fact]
    public void RejectedReleaseDoesNotCauseDeliveryToTheReplacementAndReleasesOtherKeys()
    {
        var owner = new PostedRecipient(new IntPtr(11), 22, 33);
        var released = new List<string>();
        var calls = 0;
        var error = Assert.Throws<InvalidOperationException>(() => HeldGameInput.PlayImmediate(held =>
        {
            held.Press(() => { }, () => released.Add("other"));
            held.Press(() => { }, () =>
            {
                calls++;
                owner.Require(owner.Handle, 23, 33);
                released.Add("replacement");
            }, "W");
        }, default));
        Assert.Equal(2, calls);
        Assert.Equal(["other"], released);
        Assert.Contains("W", error.Message);
    }

    [Fact]
    public async Task StopInsideTheLastRecipientCheckStillWinsOverCompletion()
    {
        var held = false;
        var up = 0;
        using var stop = new CancellationTokenSource();
        var parts = GameHoldSequence.Read(
            [new KeyHoldAction { KeyName = "W", Milliseconds = 2 },
             new KeyHoldAction { KeyName = "W+D", Milliseconds = 2, ContinueKeys = true }], 0, default)!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GameHoldSequence.PlayAsync(parts,
            new InputPause(), () => true, _ => Task.CompletedTask, _ => { },
            (_, key) => (() => { if (key == 'D') held = true; }, () => up++), stop.Token,
            verifyRecipient: () => { if (held) stop.Cancel(); }));
        Assert.Equal(2, up);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingTheKeyboardChildMidHoldCannotFinishTheWrongRow(bool atLastHold)
    {
        var parts = GameHoldSequence.Read(
            [new KeyHoldAction { KeyName = "W", Milliseconds = 10 },
             new KeyHoldAction { KeyName = "W+D", Milliseconds = 30, ContinueKeys = true }], 0, default)!;
        var oldChild = true;
        var advanced = false;
        var edges = new List<string>();
        (Action, Action) Bind(HeldGameInput _, ushort key) => (() =>
        {
            edges.Add("+" + (char)key);
            if (key == (atLastHold ? 'D' : 'W')) oldChild = false;
        }, () => edges.Add("-" + (char)key));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => GameHoldSequence.PlayAsync(parts,
            new InputPause(), () => true, _ => Task.CompletedTask, _ => advanced = true, Bind, default,
            verifyRecipient: () => { if (!oldChild) throw new InvalidOperationException("child switched"); }));
        Assert.Equal("child switched", error.Message);
        Assert.Equal(atLastHold, advanced);
        Assert.Equal(atLastHold ? new[] { "+W", "+D", "-D", "-W" } : new[] { "+W", "-W" }, edges);
    }
}
