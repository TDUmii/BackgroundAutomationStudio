using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamWindowSelectionTests
{
    private static readonly SteamGame Game = new(311, "Fixture", @"D:\Fixture");
    private static WindowTarget Window(int handle, int pid = 99, int width = 1280, int height = 720) => new()
    {
        LastKnownHwnd = handle, ProcessId = pid, WindowClassName = "UnityWndClass",
        ReferenceClientWidth = width, ReferenceClientHeight = height
    };

    private static SteamWindowProbe Probe(params WindowTarget[] windows)
    {
        var selection = new SteamWindowFinder.WindowSelection();
        foreach (var window in windows) selection.Consider(window);
        return selection.Result(running: true);
    }

    [Theory]
    [InlineData(false, 99)]
    [InlineData(true, 99)]
    [InlineData(false, 158)]
    [InlineData(true, 158)]
    public void EqualTopWindowsDoNotResolveByHandleOrZOrder(bool reverse, int secondPid)
    {
        var first = Window(112);
        var second = Window(17, secondPid);
        var probe = reverse ? Probe(second, first) : Probe(first, second);
        Assert.Null(probe.Target);
        Assert.True(probe.Running);
        Assert.True(probe.Ambiguous);
    }

    [Fact]
    public void AUniqueLargerWindowWinsBeforeOrAfterSmallerTies()
    {
        var a = Window(17);
        var b = Window(112);
        var game = Window(34, width: 1920, height: 1080);
        Assert.Same(game, Probe(a, b, game).Target);
        Assert.Same(game, Probe(game, a, b).Target);
        Assert.False(Probe(a, b, game).Ambiguous);
        Assert.Null(Probe(game, a, Window(157, width: 1080, height: 1920), b).Target);
        Assert.Same(a, Probe(a, a).Target);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistentTieExplainsHowToRecoverWithoutOpeningSteam(bool mayLaunch)
    {
        var opens = 0;
        var samples = 0;
        var service = new SteamGameService(_ => [Game], _ =>
        {
            samples++;
            return Probe(Window(112), Window(17));
        }, _ => opens++, TimeSpan.FromMilliseconds(1));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (mayLaunch) await service.LaunchOrAttachAsync(Game.AppId, TimeSpan.FromSeconds(2));
            else await service.TryAttachAsync(Game.AppId);
        });
        Assert.True(error.Message.Contains("windows", StringComparison.OrdinalIgnoreCase) ||
            error.Message.Contains("cửa sổ", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, opens);
        Assert.InRange(samples, 2, 10);
    }

    [Fact]
    public async Task ShortTieDoesNotTriggerAnotherLaunchAndMustSettleBeforeBinding()
    {
        var samples = 0;
        var opens = 0;
        var service = new SteamGameService(_ => [Game], _ =>
        {
            samples++;
            return samples <= 2 ? Probe(Window(112), Window(17)) : Probe(Window(112));
        }, _ => opens++, TimeSpan.FromMilliseconds(1));
        var result = await service.LaunchOrAttachAsync(Game.AppId, TimeSpan.FromSeconds(2));
        Assert.False(result.LaunchRequested);
        Assert.Equal(0, opens);
        Assert.Equal(112, result.Target.LastKnownHwnd);
        Assert.Equal(6, samples);
    }

    [Fact]
    public async Task NewlyLaunchedGameCanOutliveAnOverlappingLauncher()
    {
        var samples = 0;
        var opens = 0;
        var service = new SteamGameService(_ => [Game], _ => ++samples switch
        {
            1 => default,
            <= 8 => Probe(Window(112), Window(17)),
            _ => Probe(Window(112))
        }, _ => opens++, TimeSpan.FromMilliseconds(1));
        var result = await service.LaunchOrAttachAsync(Game.AppId, TimeSpan.FromSeconds(2));
        Assert.True(result.LaunchRequested);
        Assert.Equal(1, opens);
        Assert.Equal(112, result.Target.LastKnownHwnd);
        Assert.Equal(12, samples);
    }

    [Fact]
    public async Task WarmupRecheckReportsOverlapAsPendingWithoutLaunching()
    {
        var overlap = true;
        ISteamGameService service = new SteamGameService(_ => throw new InvalidOperationException("Unexpected catalog lookup"),
            _ => overlap ? Probe(Window(112), Window(17)) : Probe(Window(112)),
            _ => throw new InvalidOperationException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        Assert.Null(await service.TryReattachAsync(Game, default));
        overlap = false;
        var attached = await service.TryReattachAsync(Game, default);
        Assert.Equal(112, attached!.Target.LastKnownHwnd);
    }
}
