using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class SteamHandoffTests
{
    private static readonly SteamGame Game = new(48321, "Orbital Racers", @"D:\Fixture\Orbital");
    private static WindowTarget Profile() => SteamTargetSession.Select(Game, null, true, 1);
    private static WindowTarget Unity(int hwnd, int pid, int width = 1280, int height = 720) => new()
    {
        LastKnownHwnd = hwnd, ProcessId = pid, WindowTitle = Game.Name,
        ProcessName = "Orbital.exe", WindowClassName = "UnityWndClass",
        RecordedWidth = width + 16, RecordedHeight = height + 39,
        ReferenceClientWidth = width, ReferenceClientHeight = height
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostLaunchGapReacquiresTheGameWithoutLaunchingTwice(bool explicitOpen)
    {
        var steam = new Catalog { Gap = true };
        var profile = Profile();
        var session = new SteamTargetSession(steam);
        var progress = new List<int>();
        var connected = await (explicitOpen ? session.OpenAsync(profile, Game, default, progress.Add) :
            session.ConnectForPlaybackAsync(profile, true, progress.Add, default)).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal([1], progress);
        Assert.True(connected.LaunchRequested);
        Assert.Equal((1, 2), (steam.Launches, steam.Attaches));
        Assert.Equal((99L, 552, 1280, 720), (connected.Target.LastKnownHwnd, connected.Target.ProcessId,
            connected.Target.ReferenceClientWidth, connected.Target.ReferenceClientHeight));
        Assert.False(connected.Target.VerifySteamWindow!(new IntPtr(11)));
        Assert.True(connected.Target.VerifySteamWindow(new IntPtr(99)));
        Assert.False(profile.HasReferenceSize);
        Assert.Equal(0, profile.LastKnownHwnd);
    }

    [Fact]
    public async Task ASecondCatalogCannotSwitchTheInstallRootDuringStartup()
    {
        var steam = new Catalog { Replacement = Game with { InstallDirectory = @"E:\Different\Orbital" } };
        var profile = Profile();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SteamTargetSession(steam)
            .ConnectForPlaybackAsync(profile, true, null, default));
        Assert.Equal(1, steam.Launches);
        Assert.Null(profile.VerifySteamWindow);
    }

    [Fact]
    public async Task AnUnresponsiveReplacementCatalogCannotOutliveTheGracePeriod()
    {
        var lookup = new TaskCompletionSource<IReadOnlyList<SteamGame>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steam = new Catalog { Lookup = lookup.Task };
        var profile = Profile();
        var attempt = new SteamTargetSession(steam).ReattachAsync(profile, Game, TimeSpan.FromMilliseconds(180), default);
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => attempt.WaitAsync(TimeSpan.FromSeconds(4)));
            Assert.True(attempt.IsFaulted);
        }
        finally { lookup.TrySetResult([Game]); }
        Assert.Equal((0, 0, 0), (steam.Launches, steam.Attaches, steam.OwnershipChecks));
        Assert.Null(profile.VerifySteamWindow);
    }

    [Fact]
    public async Task UnresponsiveAttachCannotOutliveItsDeadlineOrPublishAResultLater()
    {
        var pending = new TaskCompletionSource<SteamAttachResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steam = new Catalog { Attach = _ => pending.Task };
        var profile = Profile();
        var session = new SteamTargetSession(steam);
        var attempt = session.ReattachAsync(profile, Game, TimeSpan.FromMilliseconds(180), default);
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => attempt.WaitAsync(TimeSpan.FromSeconds(4)));
            Assert.True(attempt.IsFaulted); // The session deadline fired, not the outer test guard.
        }
        finally { pending.TrySetResult(new SteamAttachResult(Game, Unity(99, 552), false)); }
        Assert.Equal((0, 1, 0), (steam.Launches, steam.Attaches, steam.OwnershipChecks));
        Assert.Null(profile.VerifySteamWindow);
    }

    [Fact]
    public async Task CancelWhileWaitingForReplacementNeverWaitsForTheFullGracePeriod()
    {
        var pending = new TaskCompletionSource<SteamAttachResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var steam = new Catalog { Attach = _ => pending.Task };
        var session = new SteamTargetSession(steam);
        var attempt = session.ReattachAsync(Profile(), Game, TimeSpan.FromSeconds(8), cancel.Token);
        Assert.Equal(1, steam.Attaches);
        cancel.Cancel();
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.WaitAsync(TimeSpan.FromSeconds(3))); }
        finally { pending.TrySetResult(null); }
        Assert.Equal((0, 0), (steam.Launches, steam.OwnershipChecks));
    }

    [Fact]
    public async Task AChangedIdentityIsRejectedImmediatelyWithoutRetry()
    {
        var other = new SteamGame(48322, Game.Name, Game.InstallDirectory);
        var steam = new Catalog { Attach = _ => Task.FromResult<SteamAttachResult?>(new(other, Unity(99, 552), false)) };
        var session = new SteamTargetSession(steam);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReattachAsync(Profile(), Game, TimeSpan.FromSeconds(2), default));
        Assert.Equal((0, 1, 0), (steam.Launches, steam.Attaches, steam.OwnershipChecks));
    }

    [Fact]
    public async Task RepeatedNativeProbesReadTheCatalogOnceAndOnlyPollTheSelectedInstall()
    {
        var discoveries = 0;
        var samples = 0;
        using var cancel = new CancellationTokenSource();
        var service = new SteamGameService(_ => { discoveries++; return [Game]; }, selected =>
        {
            Assert.Equal(Game, selected);
            if (++samples == 3) cancel.Cancel();
            return new SteamWindowProbe(null, samples == 1);
        }, _ => throw new InvalidOperationException("A retry opened Steam."), TimeSpan.Zero);
        var attempt = new SteamTargetSession(service).ReattachAsync(Profile(), Game, TimeSpan.FromSeconds(8), cancel.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.Equal(1, discoveries);
        Assert.Equal(3, samples);
    }

    [Fact]
    public async Task NativeReplacementRequiresFourConsecutiveSnapshotsAfterTheLastGap()
    {
        var samples = 0;
        ISteamGameService service = new SteamGameService(_ => throw new InvalidOperationException("Unexpected catalog reload."), _ =>
        {
            var sample = ++samples;
            if (sample == 3) return default;
            var candidate = Unity(99, 552);
            candidate.WindowTitle = $"Frame {sample}";
            return new SteamWindowProbe(candidate, true);
        }, _ => throw new InvalidOperationException("Unexpected launch."), TimeSpan.Zero);
        Assert.Null(await service.TryReattachAsync(Game, default));
        var result = await service.TryReattachAsync(Game, default);
        Assert.NotNull(result);
        Assert.Equal((7, "Frame 7", false), (samples, result.Target.WindowTitle, result.LaunchRequested));
    }

    [Fact]
    public void AProbeCannotMixTwoWindowSnapshots()
    {
        var window = Unity(99, 552);
        Assert.True(SteamWindowFinder.MatchesSample(window, new IntPtr(99), 552, (1280, 720)));
        Assert.False(SteamWindowFinder.MatchesSample(window, new IntPtr(98), 552, (1280, 720)));
        Assert.False(SteamWindowFinder.MatchesSample(window, new IntPtr(99), 553, (1280, 720)));
        Assert.False(SteamWindowFinder.MatchesSample(window, new IntPtr(99), 552, (720, 1280)));
        window.WindowClassName = "UnitySplashWindow";
        Assert.False(SteamWindowFinder.MatchesSample(window, new IntPtr(99), 552, (1280, 720)));
    }

    [Fact]
    public void BoundIdentityCannotFollowAnEditedHandleOrWindowClass()
    {
        var steam = new Catalog();
        var target = new SteamTargetSession(steam).Bind(Profile(), new SteamAttachResult(Game, Unity(99, 552), false));
        var verify = target.VerifySteamWindow!;
        Assert.True(verify(new IntPtr(99)));
        target.LastKnownHwnd = 11;
        Assert.False(verify(new IntPtr(99)));
        Assert.False(verify(new IntPtr(11)));
        target.LastKnownHwnd = 99;
        target.WindowClassName = "OtherClass";
        Assert.False(verify(new IntPtr(99)));
        Assert.Equal(2, steam.OwnershipChecks);
    }

    [Fact]
    public async Task AWindowMovingBetweenMonitorsIsNotStableEvenIfItsClientSizeIsUnchanged()
    {
        var sample = 0;
        var steam = new SteamGameService(_ => [Game], _ =>
        {
            var window = Unity(99, 552);
            window.RecordedX = ++sample % 2 == 0 ? -1920 : 0;
            return new SteamWindowProbe(window, true);
        }, _ => throw new InvalidOperationException("Unexpected launch."), TimeSpan.Zero);
        Assert.Null(await steam.TryAttachAsync(Game.AppId));
    }

    [Theory]
    [InlineData("Launcher64.exe", false)]
    [InlineData("OrbitalLauncher_x64.exe", false)]
    [InlineData("OrbitalLauncher-Win64-Shipping.exe", false)]
    [InlineData("LauncherX86.exe", false)]
    [InlineData("Orbital-Win64-Shipping.exe", true)]
    [InlineData("LauncherQuest64.exe", true)]
    [InlineData("Orbital_x64.exe", true)]
    [InlineData("RocketLauncherSimulator.exe", true)]
    public void PlatformSuffixDoesNotConfuseALauncherWithTheGame(string name, bool playable)
    {
        var root = Directory.CreateTempSubdirectory("steam-handoff-");
        var path = Path.Combine(root.FullName, name);
        try
        {
            File.WriteAllBytes(path, [1]);
            var game = Game with { InstallDirectory = root.FullName };
            Assert.True(SteamWindowFinder.IsGameExecutable(game, path, allowLauncher: true));
            Assert.Equal(playable, SteamWindowFinder.IsGameExecutable(game, path));
        }
        finally
        {
            File.Delete(path);
            root.Delete();
        }
    }

    private sealed class Catalog : ISteamGameService
    {
        public SteamGame Replacement { get; init; } = Game;
        public bool Gap { get; init; }
        public Task<IReadOnlyList<SteamGame>>? Lookup { get; init; }
        public int Attaches { get; private set; }
        public int Launches { get; private set; }
        public int OwnershipChecks { get; private set; }
        public Func<CancellationToken, Task<SteamAttachResult?>>? Attach { get; init; }

        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default) =>
            Lookup ?? Task.FromResult<IReadOnlyList<SteamGame>>([Launches == 0 ? Game : Replacement]);

        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Game.AppId, appId);
            Attaches++;
            if (Attach != null) return Attach(cancellationToken);
            return Task.FromResult<SteamAttachResult?>(Gap && Attaches == 1 ? null : new(Replacement, Unity(99, 552), false));
        }

        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Game.AppId, appId);
            Launches++;
            return Task.FromResult(new SteamAttachResult(Game, Unity(11, 221, 460, 300), true));
        }

        public bool OwnsWindow(SteamGame game, IntPtr hwnd)
        {
            OwnershipChecks++;
            return game.AppId == Game.AppId && hwnd.ToInt64() is 11 or 99;
        }
    }
}
