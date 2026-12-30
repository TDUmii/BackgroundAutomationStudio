using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamReleaseAuditTests : IDisposable
{
    private const uint Id = 48321;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("studio-catalog-");
    private string First => Path.Combine(_root.FullName, "Thư viện cũ");
    private string Other => Path.Combine(_root.FullName, "Thư viện mới");
    private string Third => Path.Combine(_root.FullName, "Thư viện chính");
    public void Dispose() => _root.Delete(recursive: true);

    private static string Install(string root, uint id, string folder, uint flags = 4, string name = "Đường về nhà")
    {
        var apps = Path.Combine(root, "steamapps");
        var location = Directory.CreateDirectory(Path.Combine(apps, "common", folder)).FullName;
        File.WriteAllText(Path.Combine(location, "Fixture.exe"), "synthetic local metadata, never executed");
        File.WriteAllText(Path.Combine(apps, $"appmanifest_{id}.acf"), $$"""
            "AppState" { "AppID" "{{id}}" "installdir" "{{folder}}" "name" "{{name}}"
                        "StateFlags" "{{flags}}" "SizeOnDisk" "124" }
            """);
        return location;
    }

    private void Index(params (string Root, bool Indexed)[] entries)
    {
        var index = new StringBuilder("libraryfolders { ");
        foreach (var (item, i) in entries.Select((item, i) => (item, i)))
        {
            var path = item.Root.Replace("\\", "\\\\");
            var ids = item.Indexed ? $"{Id} 124" : "";
            index.Append($"{i} {{ path \"{path}\" apps {{ {ids} }} }} ");
        }
        var apps = Directory.CreateDirectory(Path.Combine(First, "steamapps"));
        File.WriteAllText(Path.Combine(apps.FullName, "libraryfolders.vdf"), index.Append('}').ToString());
    }

    private static WindowTarget Candidate() => new()
    {
        LastKnownHwnd = 121, ProcessId = 390, WindowClassName = "UnityWndClass",
        ReferenceClientWidth = 1280, ReferenceClientHeight = 720
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EquallyAuthoritativeCopiesDoNotSelectAWindowByRootOrder(bool indexed)
    {
        var old = Install(First, Id, "Game old");
        var moved = Install(Other, Id, "Game new");
        Index((First, indexed), (Other, indexed));
        var probes = 0;
        var opens = 0;
        var service = new SteamGameService(token => SteamLibrary.Discover([First], token), game =>
        {
            probes++;
            Assert.True(game.InstallDirectory == old || game.InstallDirectory == moved);
            return new(Candidate(), true);
        }, _ => opens++, TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchOrAttachAsync(Id, TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(Id));
        Assert.Equal((0, 0), (probes, opens));
    }

    [Fact]
    public async Task AmbiguousCatalogIsStillVisibleButCannotBeUsedForPostLaunchRecovery()
    {
        Install(First, Id, "Old");
        Install(Other, Id, "New");
        Index((First, true), (Other, true));
        var games = SteamLibrary.Discover([First, Other]);
        var conflict = Assert.Single(games);
        Assert.True(conflict.InstallationConflict);
        Assert.Equal(SteamInstallIssue.Duplicate, conflict.InstallIssue);
        ISteamGameService steam = new SteamGameService(_ => games,
            _ => throw new NotSupportedException("Unexpected probe"),
            _ => throw new NotSupportedException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => steam.TryReattachAsync(conflict, default));
        Assert.Contains(Id.ToString(), error.Message);
        Assert.DoesNotContain(_root.FullName, error.Message);
    }

    [Fact]
    public async Task OfflineIndexedLibraryCannotTransferTheSelectionToAnOldCopy()
    {
        Install(First, Id, "Old");
        Index((First, false), (Other, true));
        Assert.False(Directory.Exists(Other));
        var game = Assert.Single(SteamLibrary.Discover([First]));
        Assert.True(game.InstallationConflict);
        Assert.Equal(SteamInstallIssue.IndexedCopyUnavailable, game.InstallIssue);
        var service = new SteamGameService(_ => [game], _ => default,
            _ => throw new NotSupportedException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchOrAttachAsync(Id, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void RepeatedEquivalentIndexEntriesAreOneInstallation()
    {
        var directory = Install(First, Id, "Working copy");
        Index((First, true), (First.ToUpperInvariant(), true), (Path.Combine(First, "."), true));
        var game = Assert.Single(SteamLibrary.Discover([First, First.ToUpperInvariant()]));
        Assert.False(game.InstallationConflict);
        Assert.True(SteamWindowFinder.IsGameExecutable(game, Path.Combine(directory, "Fixture.exe")));
    }

    [Fact]
    public async Task LaterSingleIndexedCopyBeatsTiedStaleManifestsIncludingAnUpdatePendingGame()
    {
        Install(First, Id, "Old");
        Install(Other, Id, "Abandoned");
        var active = Install(Third, Id, "Đang tải", flags: 6);
        Index((First, false), (Other, false), (Third, true));
        var service = new SteamGameService(token => SteamLibrary.Discover([First], token),
            _ => new(Candidate(), true), _ => throw new InvalidOperationException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        var result = await service.LaunchOrAttachAsync(Id, TimeSpan.FromSeconds(2));
        Assert.Equal(active, result.Game.InstallDirectory);
        Assert.False(result.LaunchRequested);
    }

    [Fact]
    public async Task TwoAppIdsInOneDirectoryCannotClaimTheSameRunningGame()
    {
        var directory = Install(First, Id, "Shared");
        Install(First, Id + 1, "Shared", name: "Other game");
        Install(First, Id + 2, "Separate", name: "Independent");
        var executable = Path.Combine(directory, "Fixture.exe");
        var games = SteamLibrary.Discover([First]);
        Assert.Equal(3, games.Count);
        Assert.Equal(2, games.Count(game => game.InstallationConflict));
        Assert.Equal(2, games.Count(game => game.InstallIssue == SteamInstallIssue.SharedFolder));
        Assert.DoesNotContain(games, game => SteamWindowFinder.IsGameExecutable(game, executable));
        var service = new SteamGameService(_ => games, _ => new(Candidate(), true),
            _ => throw new InvalidOperationException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(Id + 1));
        Assert.Equal(Id + 2, (await service.TryAttachAsync(Id + 2))!.Game.AppId);
    }

    [Fact]
    public async Task MissingIndexedDestinationNeverFallsBackToStaleUnindexedManifestDuringMove()
    {
        Install(First, Id, "Old");
        var current = Install(Other, Id, "New");
        Index((First, false), (Other, true));
        File.WriteAllText(Path.Combine(Other, "steamapps", $"appmanifest_{Id}.acf"), "AppState {");
        var opens = 0;
        var service = new SteamGameService(token => SteamLibrary.Discover([First], token), _ => new(Candidate(), true),
            _ => opens++, TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(Id));
        Install(Other, Id, "New");
        Assert.Equal(current, (await service.TryAttachAsync(Id))!.Game.InstallDirectory);
        Assert.Equal(0, opens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConflictCannotDisappearBetweenTheCatalogCheckAndTheLaunchRequest(bool explicitOpen)
    {
        Install(First, Id, "Old");
        Install(Other, Id, "New");
        Index((First, true), (Other, true));
        var conflict = Assert.Single(SteamLibrary.Discover([First]));
        Index((First, true), (Other, false));
        var healthy = Assert.Single(SteamLibrary.Discover([First]));
        var profile = SteamTargetSession.Select(healthy, null, true, 0);
        var requests = 0;
        var probes = 0;
        var lookups = 0;
        var service = new SteamGameService(_ => !explicitOpen && ++lookups == 1 ? [conflict] : [healthy],
            _ => { probes++; return default; },
            _ => { requests++; throw new InvalidOperationException("unexpected launch"); }, TimeSpan.FromMilliseconds(1));
        var session = new SteamTargetSession(service);
        await Assert.ThrowsAsync<InvalidOperationException>(() => explicitOpen
            ? session.OpenAsync(profile, conflict, default)
            : session.ConnectForPlaybackAsync(profile, true, null, default));
        Assert.Equal((0, 0), (requests, probes));
    }

    [Fact]
    public async Task SharedAuxiliaryDirectoryOrSameLauncherNameCannotBlockDistinctGameFolders()
    {
        var first = Install(First, Id, "Game A");
        var second = Install(First, Id + 1, "Game B");
        Install(First, 228980, "Game A");
        Install(First, Id + 2, "Game B", flags: 68);
        foreach (var dir in new[] { first, second })
            File.WriteAllText(Path.Combine(dir, "CommonLauncher.exe"), "empty fake helper");
        var games = SteamLibrary.Discover([First]);
        Assert.Equal(2, games.Count);
        var service = new SteamGameService(_ => games, _ => new(Candidate(), true),
            _ => throw new InvalidOperationException("Unexpected launch"), TimeSpan.FromMilliseconds(1));
        foreach (var game in games)
        {
            Assert.False(game.InstallationConflict);
            Assert.Equal(game.AppId, (await service.TryAttachAsync(game.AppId))!.Game.AppId);
            var launcher = Path.Combine(game.InstallDirectory, "CommonLauncher.exe");
            Assert.False(SteamWindowFinder.IsGameExecutable(game, launcher));
            Assert.True(SteamWindowFinder.IsGameExecutable(game, launcher, allowLauncher: true));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AChangedInstallationCannotBeProbedOrLaunchedUsingAnEarlierSelection(bool changeName, bool mayLaunch)
    {
        var path = Install(First, Id, "First copy");
        var selected = new SteamGame(Id, "Title", path);
        var replacement = changeName
            ? selected with { Name = "Different" }
            : selected with { InstallDirectory = Install(Other, Id, "Second copy") };
        var profile = SteamTargetSession.Select(selected, null, true, 0);
        var lookups = 0;
        var probes = 0;
        var requests = 0;
        var service = new SteamGameService(_ => ++lookups == 1 ? [selected] : [replacement],
            _ => { probes++; return default; },
            _ => { requests++; throw new InvalidOperationException("unexpected launch"); }, TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SteamTargetSession(service).ConnectAsync(profile, mayLaunch, default));
        Assert.Equal((0, 0), (requests, probes));
    }

    [Fact]
    public void ConflictHintsAreActionableInBothLanguagesAndDoNotIncludePaths()
    {
        var original = new SteamGame(Id, "Sensitive title", First);
        Assert.Empty(original.InstallationHint(false));
        Assert.Empty(original.InstallationHint(true));
        foreach (var issue in Enum.GetValues<SteamInstallIssue>().Where(i => i != SteamInstallIssue.None))
        {
            var game = original with { InstallIssue = issue };
            var en = game.InstallationHint(false);
            var vi = game.InstallationHint(true);
            Assert.NotEqual(en, vi);
            foreach (var hint in new[] { en, vi })
            {
                Assert.Contains(Id.ToString(), hint);
                Assert.DoesNotContain(game.Name, hint);
                Assert.DoesNotContain(game.InstallDirectory, hint);
            }
            Assert.Contains(issue == SteamInstallIssue.SharedFolder ? "manually" : "refresh", en);
            Assert.Contains(issue == SteamInstallIssue.SharedFolder ? "thủ công" : "làm mới", vi);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConflictingLibraryAppearingWhileTheWindowSettlesPreventsBinding(bool coldStart)
    {
        Install(First, Id, "Original");
        var requests = 0;
        var samples = 0;
        var reads = 0;
        var service = new SteamGameService(token =>
        {
            reads++;
            return SteamLibrary.Discover([First, Other], token);
        }, _ =>
        {
            if (++samples == 1 && coldStart) return default;
            if (samples == 3) Install(Other, Id, "Second copy");
            return new(Candidate(), true);
        }, _ => requests++, TimeSpan.FromMilliseconds(1));
        if (coldStart)
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchOrAttachAsync(Id, TimeSpan.FromSeconds(3)));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.TryAttachAsync(Id));
        Assert.Equal(coldStart ? 1 : 0, requests);
        Assert.Equal(2, reads); // After the final stable sample, never inside the polling loop.
    }

    [Fact]
    public async Task AConflictingLibraryAppearingDuringHandoffPreventsFinalOwnershipVerification()
    {
        Install(First, Id, "Original");
        var game = Assert.Single(SteamLibrary.Discover([First]));
        var profile = SteamTargetSession.Select(game, null, true, 2);
        var service = new ChangingHandoff(game);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SteamTargetSession(service)
            .ReattachAsync(profile, game, TimeSpan.FromSeconds(3), default));
        Assert.Equal((2, 1, 0), (service.Reads, service.Probes, service.OwnershipChecks));
        Assert.Null(profile.VerifySteamWindow);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationDuringFinalCatalogCheckNeverReturnsAnAttachedWindow(bool useLaunchPath)
    {
        Install(First, Id, "Original");
        var game = Assert.Single(SteamLibrary.Discover([First]));
        using var stop = new CancellationTokenSource();
        var reads = 0;
        var probes = 0;
        var service = new SteamGameService(_ =>
        {
            if (++reads == 2) stop.Cancel();
            return [game];
        }, _ => { probes++; return new(Candidate(), true); },
        _ => throw new NotSupportedException("No launch expected"), TimeSpan.FromMilliseconds(1));
        if (useLaunchPath)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.LaunchOrAttachAsync(Id, TimeSpan.FromSeconds(3), stop.Token));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TryAttachAsync(Id, stop.Token));
        Assert.Equal((2, 4), (reads, probes));
    }

    private sealed class ChangingHandoff(SteamGame game) : ISteamGameService
    {
        internal int Reads, Probes, OwnershipChecks;
        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteamGame>>([++Reads == 1 ? game : game with { InstallIssue = SteamInstallIssue.SharedFolder }]);
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default)
        {
            Probes++;
            return Task.FromResult<SteamAttachResult?>(new(game, Candidate(), false));
        }

        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Unexpected launch");

        public bool OwnsWindow(SteamGame selected, IntPtr hwnd)
        {
            OwnershipChecks++;
            return true;
        }
    }
}
