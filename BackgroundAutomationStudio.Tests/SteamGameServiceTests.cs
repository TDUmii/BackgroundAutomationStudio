using System.ComponentModel;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class SteamGameServiceTests
{
    private static readonly SteamGame Game = new(42, "Name with / and \"quotes\"", @"D:\Fake\Unsafe & Name");
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Launch_UsesOnlyTheVerifiedNumericId_AndWaitsForStableWindow()
    {
        var urls = new List<string>();
        var sample = 0;
        var service = Fake(_ => ++sample switch
        {
            1 or 2 => default,
            3 or 4 => new SteamWindowProbe(Window(handle: 5), true),
            5 => new SteamWindowProbe(null, true),
            6 => new SteamWindowProbe(Window(handle: 6, pid: 2), true),
            7 => new SteamWindowProbe(Window(handle: 6, pid: 3, width: 480), true),
            _ => new SteamWindowProbe(Window(handle: 6, pid: 3, title: $"Frames: {sample}"), true)
        }, urls.Add);

        var result = await service.LaunchOrAttachAsync(Game.AppId, Budget);
        Assert.Equal("steam://rungameid/42", Assert.Single(urls));
        Assert.True(result.LaunchRequested);
        Assert.Equal(Game, result.Game);
        Assert.Equal(6, result.Target.LastKnownHwnd);
        Assert.Equal(3, result.Target.ProcessId);
        Assert.Equal("Frames: 11", result.Target.WindowTitle);
    }

    [Fact]
    public async Task Launch_AlreadyRunningGameOrSplashNeverOpensSteamAgain()
    {
        var observations = 0;
        var service = Fake(_ => ++observations <= 2
            ? new SteamWindowProbe(null, true)
            : new SteamWindowProbe(Window(), true));

        var result = await service.LaunchOrAttachAsync(Game.AppId, Budget);
        Assert.False(result.LaunchRequested);
        Assert.Equal(6, observations);
        var second = await service.LaunchOrAttachAsync(Game.AppId, Budget);
        Assert.False(second.LaunchRequested);
        Assert.Equal(10, observations);
    }

    [Fact]
    public async Task Launch_RefreshesCatalogAfterTheUserMadeASelection()
    {
        var installed = true;
        var service = Fake(_ => throw new InvalidOperationException("Unexpected window probe"),
            discover: _ => installed ? [Game] : []);
        Assert.Equal(Game, Assert.Single(await service.GetInstalledGamesAsync()));
        installed = false;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchOrAttachAsync(42, Budget));
        Assert.Contains("not installed", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(42));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.LaunchOrAttachAsync(0, Budget));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.LaunchOrAttachAsync(42, TimeSpan.Zero));
    }

    [Fact]
    public async Task TryAttach_DoesNotLaunchOrAcceptAnUnstableWindow()
    {
        var observations = 0;
        var stopped = Fake(_ => default);
        Assert.Null(await stopped.TryAttachAsync(42));
        var changing = Fake(_ => new SteamWindowProbe(Window(handle: ++observations), true));
        Assert.Null(await changing.TryAttachAsync(42));
        Assert.Equal(4, observations);
        var stable = Fake(_ => new SteamWindowProbe(Window(), true));
        Assert.False((await stable.TryAttachAsync(42))!.LaunchRequested);
    }

    [Fact]
    public async Task Launch_ReportsMissingProtocolHandlerWithoutRetrying()
    {
        var requests = 0;
        var service = Fake(_ => default, _ => { requests++; throw new Win32Exception(1155); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchOrAttachAsync(42, Budget));
        Assert.IsType<Win32Exception>(error.InnerException);
        Assert.Contains("Steam", error.Message);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Launch_CancelledBeforeOrDuringLookupNeverSendsARequest()
    {
        using var stop = new CancellationTokenSource();
        var probes = 0;
        var service = Fake(_ => { probes++; stop.Cancel(); return default; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LaunchOrAttachAsync(42, Budget, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LaunchOrAttachAsync(42, Budget, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TryAttachAsync(42, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetInstalledGamesAsync(stop.Token));
        Assert.Equal(1, probes);
    }

    [Fact]
    public async Task Launch_CancellationWhileWaitingIsDistinctFromATimeout()
    {
        using var stop = new CancellationTokenSource();
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = Fake(_ => default, _ => sent.SetResult());
        var pending = service.LaunchOrAttachAsync(42, Budget, stop.Token);
        await sent.Task.WaitAsync(Budget);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<TimeoutException>(() => Fake(_ => new SteamWindowProbe(null, true))
            .LaunchOrAttachAsync(42, TimeSpan.FromMilliseconds(60)));
    }

    [Fact]
    public async Task Launch_DeadlineIncludesBlockedLookupAndPreventsLateShellExecution()
    {
        using var release = new ManualResetEventSlim();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var service = Fake(_ =>
        {
            started.SetResult();
            release.Wait(Budget);
            done.SetResult();
            return default;
        }, _ => Interlocked.Increment(ref requests));
        var pending = service.LaunchOrAttachAsync(42, TimeSpan.FromMilliseconds(500));
        try
        {
            await started.Task.WaitAsync(Budget);
            await Assert.ThrowsAsync<TimeoutException>(() => pending);
        }
        finally { release.Set(); }
        await done.Task.WaitAsync(Budget);
        Assert.Equal(0, Volatile.Read(ref requests));
    }

    private static SteamGameService Fake(Func<SteamGame, SteamWindowProbe> probe, Action<string>? open = null,
        Func<CancellationToken, IReadOnlyList<SteamGame>>? discover = null) =>
        new(discover ?? (_ => [Game]), probe, open ?? (_ => throw new Xunit.Sdk.XunitException("Unexpected launch")), TimeSpan.FromMilliseconds(1));

    private static WindowTarget Window(long handle = 7, int pid = 1, int width = 1024, string title = "Game") => new()
    {
        LastKnownHwnd = handle,
        ProcessId = pid,
        ProcessName = "game.exe",
        WindowClassName = "UnityWndClass",
        WindowTitle = title,
        RecordedWidth = width,
        RecordedHeight = 720
    };
}
