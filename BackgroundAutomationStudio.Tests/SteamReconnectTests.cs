using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamReconnectTests
{
    private static readonly SteamGame Game = new(48321, "Orbital Racers", @"D:\OfflineFixture\Orbital");
    private static WindowTarget Link() => SteamTargetSession.Select(Game, null, false, 11);

    [Theory]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public Task LockedEmptyProjectCanConnectForRecordingWithoutPlayingOrChangingPreferences(string mode)
    {
        var catalog = new Catalog();
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.ActiveMode = mode;
            vm.SetTarget(Link());
            vm.GameLocked = true;
            var guard = vm.Project.GameLock;
            Assert.True(vm.GameLocked && vm.ShowSteamConnect && vm.ConnectSteamCommand.CanExecute(null));
            Assert.False(vm.CanChooseTarget || vm.CanRecord || vm.CanPlay);
            await vm.ConnectSteamAsync();
            Assert.True(vm.CanRecord && vm.StartRecordCommand.CanExecute(null));
            Assert.False(vm.CanPlay || vm.CanChooseTarget || vm.LaunchOnRun || vm.IsConnectingSteam);
            Assert.Same(guard, vm.Project.GameLock);
            Assert.Equal(mode, vm.ActiveMode);
            Assert.Equal(11, vm.Project.Target!.SteamWarmupSeconds);
            Assert.Equal(1920, vm.Project.Target.ReferenceClientWidth);
            Assert.True(vm.Project.Target.VerifySteamWindow!(new IntPtr(451)));
            Assert.Empty(vm.Actions);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            Assert.Equal((1, 1), (catalog.Lists, catalog.Opens));
        }, catalog);
    }

    [Fact]
    public Task ReconnectLoadedProfileKeepsItsReferenceAndDoesNotSilentlyChangeMode()
    {
        var catalog = new Catalog();
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            await File.WriteAllTextAsync(dialogs.Path, """
                {"version":1,"gameLock":{"appId":48321,"mode":"GameForeground"},
                 "target":{"steamAppId":48321,"steamTitle":"Orbital Racers","launchOnRun":false,
                  "referenceClientWidth":800,"referenceClientHeight":450,"scaleToClient":true},
                 "actions":[{"$type":"wait","milliseconds":123}]}
                """);
            await vm.OpenAsync();
            var original = Assert.Single(vm.Actions);
            Assert.False(vm.IsModified || vm.GameModeMatches || vm.CanChooseTarget);
            Assert.True(vm.ConnectSteamCommand.CanExecute(null));
            vm.ConnectSteamCommand.Execute(null);
            Assert.True(vm.IsIdle && vm.GameLocked);
            Assert.False(vm.CanRecord || vm.IsModified || vm.GameModeMatches);
            Assert.Equal(PlaybackModes.Automatic, vm.ActiveMode);
            Assert.Equal((800, 450, true), (vm.Project.Target!.ReferenceClientWidth,
                vm.Project.Target.ReferenceClientHeight, vm.ScaleToClient));
            Assert.Equal(451, vm.Project.Target.LastKnownHwnd);
            Assert.Same(original, Assert.Single(vm.Actions));
            vm.UseGameModeCommand.Execute(null);
            Assert.True(vm.GameModeMatches && vm.CanRecord && vm.CanPlay);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            Assert.Equal(1, catalog.Opens);
        }, catalog);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("button")]
    [InlineData("close")]
    public Task CancelDuringCatalogDiscoveryCannotRunOrReplacePinnedTarget(string route)
    {
        var blocked = new TaskCompletionSource<IReadOnlyList<SteamGame>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new Catalog { Pending = blocked.Task };
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            var original = Link();
            vm.ActiveMode = PlaybackModes.GameForeground;
            vm.SetTarget(original);
            vm.GameLocked = true;
            var pending = vm.ConnectSteamAsync();
            Assert.True(vm.IsConnectingSteam && vm.IsPicking && vm.CancelSteamConnectCommand.CanExecute(null));
            Assert.False(vm.IsIdle || vm.ConnectSteamCommand.CanExecute(null) || vm.CanChangeGameLock);
            await vm.ConnectSteamAsync();
            var closing = Task.CompletedTask;
            if (route == "stop") vm.ToggleRunFromHotkey();
            if (route == "button") vm.CancelSteamConnectCommand.Execute(null);
            if (route == "close")
            {
                closing = vm.StopBeforeCloseAsync();
                Assert.False(closing.IsCompleted);
            }
            // Even a provider that completes late must not pass the cancellation boundary.
            blocked.SetResult([Game]);
            await Task.WhenAll(closing, pending);
            Assert.True(vm.IsIdle && vm.GameLocked && vm.CanConnectSteam);
            Assert.False(vm.IsConnectingSteam || vm.CanRecord || vm.CancelSteamConnectCommand.CanExecute(null));
            Assert.Same(original, vm.Project.Target);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
            Assert.Equal((1, 0), (catalog.Lists, catalog.Opens));
        }, catalog);
    }

    [Fact]
    public Task DifferentAppIdCannotReplaceThePinnedTargetOrEnableRecording()
    {
        var catalog = new Catalog { ResultGame = Game with { AppId = 9000 } };
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            var profile = Link();
            vm.SetTarget(profile);
            vm.ActiveMode = PlaybackModes.GameBackground;
            vm.GameLocked = true;
            await vm.ConnectSteamAsync();
            Assert.Same(profile, vm.Project.Target);
            Assert.True(vm.IsIdle && vm.GameLocked);
            Assert.False(vm.CanRecord);
            Assert.Single(dialogs.Errors);
            Assert.Empty(runner.Runs);
        }, catalog);
    }

    [Fact]
    public Task PreviewNeverConnectsEvenIfInvokedDirectly()
    {
        var catalog = new Catalog();
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            vm.SetTarget(Link());
            Assert.False(vm.ShowSteamConnect || vm.ConnectSteamCommand.CanExecute(null));
            vm.ConnectSteamCommand.Execute(null);
            await vm.ConnectSteamAsync();
            Assert.Equal((0, 0), (catalog.Lists, catalog.Opens));
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
        }, catalog, SettingsService.Preview());
    }

    [Fact]
    public async Task ExplicitOpenCanBeCancelledWhileWaitingForTheRealGame()
    {
        using var stop = new CancellationTokenSource();
        var catalog = new Catalog { NewLaunch = true };
        var profile = Link();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SteamTargetSession(catalog).OpenAsync(profile, Game, stop.Token, _ => stop.Cancel()));
        Assert.False(profile.HasReferenceSize);
        Assert.Null(profile.VerifySteamWindow);
        Assert.Equal(1, catalog.Opens);
    }

    private sealed class Catalog : ISteamGameService
    {
        public int Lists { get; private set; }
        public int Opens { get; private set; }
        public bool NewLaunch { get; init; }
        public SteamGame ResultGame { get; init; } = Game;
        public Task<IReadOnlyList<SteamGame>>? Pending { get; init; }
        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default)
        {
            Lists++;
            return Pending ?? Task.FromResult<IReadOnlyList<SteamGame>>([Game]);
        }
        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Game.AppId, appId);
            Opens++;
            return Task.FromResult(new SteamAttachResult(ResultGame, new WindowTarget
            {
                ProcessId = 23, LastKnownHwnd = 451, WindowClassName = "FixtureClass",
                ProcessName = "Orbital.exe", ReferenceClientWidth = 1920, ReferenceClientHeight = 1080
            }, NewLaunch));
        }
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected reattach");
        public bool OwnsWindow(SteamGame game, IntPtr hwnd) => game == Game && hwnd == new IntPtr(451);
    }
}
