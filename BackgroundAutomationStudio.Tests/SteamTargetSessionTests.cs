using System.IO;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.Views;
using Xunit;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamTargetSessionTests
{
    private static readonly SteamGame Local = new(12345, "Training ground", @"D:\Example\Local");
    private static readonly SteamGame Other = new(12346, "Practice", @"D:\Example\Other");
    private static readonly IntPtr Handle = new(861);
    private static WindowTarget Saved(bool launch = true) => SteamTargetSession.Select(Local, null, launch, 7);
    private static WindowTarget Live() => new()
    {
        ProcessName = "Training.exe", WindowTitle = "Training",
        ProcessId = 442, LastKnownHwnd = Handle.ToInt64(),
        ReferenceClientWidth = 1600, ReferenceClientHeight = 900
    };

    [Theory]
    [InlineData(true, true, 1, 0)]
    [InlineData(true, false, 0, 1)]
    [InlineData(false, true, 0, 1)]
    [InlineData(false, false, 0, 1)]
    public async Task BothTheProjectAndTheCallerMustAllowLaunching(bool project, bool caller, int launches, int attaches)
    {
        var steam = new Catalog();
        var connected = await new SteamTargetSession(steam).ConnectAsync(Saved(project), caller, default);
        Assert.Equal(launches, steam.Launches);
        Assert.Equal(attaches, steam.Attaches);
        Assert.Equal(launches == 1, connected.LaunchRequested);
        Assert.Equal(Local.AppId, connected.Target.SteamAppId);
        Assert.Equal(Local.Name, connected.Target.SteamTitle);
        Assert.Equal(7, connected.Target.SteamWarmupSeconds);
        Assert.Equal(1600, connected.Target.ReferenceClientWidth);
        Assert.True(connected.Target.VerifySteamWindow!(Handle));
    }

    [Fact]
    public async Task WarmupRebindsOnceWithoutLaunchingAgain()
    {
        var steam = new Catalog();
        var saved = Saved();
        saved.SteamWarmupSeconds = 1;
        saved.ReferenceClientWidth = 1280;
        saved.ReferenceClientHeight = 720;
        var progress = new List<int>();
        var result = await new SteamTargetSession(steam).ConnectForPlaybackAsync(saved, true, progress.Add, default);
        Assert.Equal([1], progress);
        Assert.True(result.LaunchRequested);
        Assert.Equal((1, 1), (steam.Launches, steam.Attaches));
        Assert.Equal(1280, result.Target.ReferenceClientWidth);
    }

    [Fact]
    public async Task CancellationDuringWarmupCannotReachTheInputWindow()
    {
        var steam = new Catalog();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SteamTargetSession(steam)
            .ConnectForPlaybackAsync(Saved(), true, _ => cancel.Cancel(), cancel.Token));
        Assert.Equal((1, 0), (steam.Launches, steam.Attaches));
    }

    [Theory]
    [InlineData(false, 90)]
    [InlineData(true, 0)]
    public async Task ImmediateAttachOrZeroWarmupAvoidsASecondLookup(bool mayLaunch, int seconds)
    {
        var steam = new Catalog();
        var saved = Saved();
        saved.SteamWarmupSeconds = seconds;
        var result = await new SteamTargetSession(steam)
            .ConnectForPlaybackAsync(saved, mayLaunch, _ => throw new InvalidOperationException("Unexpected warmup"), default);
        Assert.Equal(mayLaunch, result.LaunchRequested);
        Assert.Equal(1, steam.Launches + steam.Attaches);
    }

    [Fact]
    public async Task AClosedGameIsNotStartedByAnAttachOnlyRequest()
    {
        var steam = new Catalog { Running = false };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SteamTargetSession(steam).ConnectAsync(Saved(false), true, default));
        Assert.Equal(0, steam.Launches);
        Assert.Equal(1, steam.Attaches);
    }

    [Fact]
    public async Task UsesCanonicalLocalTitleAndCarriesReferenceOnlyForSameId()
    {
        var saved = Saved();
        saved.SteamTitle = "  TRAINING ground ";
        saved.ProcessId = 3;
        saved.LastKnownHwnd = 47;
        saved.ProcessName = "NeverRun.exe";
        saved.WindowTitle = "Untrusted caption";
        saved.ReferenceClientWidth = 800;
        saved.ReferenceClientHeight = 450;
        saved.ScaleToClient = true;
        var target = (await new SteamTargetSession(new Catalog()).ConnectAsync(saved, true, default)).Target;
        Assert.Equal("Training.exe", target.ProcessName);
        Assert.Equal(Local.Name, target.SteamTitle);
        Assert.Equal("Training", target.WindowTitle);
        Assert.Equal(Handle.ToInt64(), target.LastKnownHwnd);
        Assert.Equal(800, target.ReferenceClientWidth);
        Assert.Equal(450, target.ReferenceClientHeight);
        Assert.True(target.ScaleToClient);
        var another = SteamTargetSession.Select(Other, target, false, 800);
        Assert.False(another.HasReferenceSize);
        Assert.False(another.ScaleToClient);
        Assert.Null(another.VerifySteamWindow);
        Assert.Equal(600, another.SteamWarmupSeconds);
        Assert.Equal(0, SteamTargetSession.Select(Local, target, false, -9).SteamWarmupSeconds);
    }

    [Theory]
    [InlineData(null, "Training ground")]
    [InlineData(0u, "Training ground")]
    [InlineData(12346u, "Training ground")]
    [InlineData(12345u, "Unexpected game")]
    public async Task RequiresMatchingCatalogEntryBeforeAnyLaunch(uint? savedId, string name)
    {
        var saved = Saved();
        saved.SteamAppId = savedId;
        saved.SteamTitle = name;
        var steam = new Catalog();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SteamTargetSession(steam).ConnectAsync(saved, true, default));
        Assert.Equal(0, steam.Launches + steam.Attaches);
    }

    [Fact]
    public void BindingFailsIfIdentityIsMissingOrChanges()
    {
        var steam = new Catalog();
        var session = new SteamTargetSession(steam);
        var saved = Saved();
        var empty = Live();
        empty.LastKnownHwnd = 0;
        Assert.Throws<InvalidOperationException>(() => session.Bind(saved, new(Local, empty, false)));
        empty = Live();
        empty.ProcessId = 0;
        Assert.Throws<InvalidOperationException>(() => session.Bind(saved, new(Local, empty, false)));
        Assert.Throws<InvalidOperationException>(() => session.Bind(saved, new(Other, Live(), false)));
        var target = session.Bind(saved, new(Local, Live(), false));
        Assert.False(target.VerifySteamWindow!(new IntPtr(1000)));
        target.ProcessId++;
        Assert.False(target.VerifySteamWindow(Handle));
        target.ProcessId--;
        target.SteamAppId++;
        Assert.False(target.VerifySteamWindow(Handle));
        target.SteamAppId--;
        steam.Owned = false;
        Assert.False(target.VerifySteamWindow(Handle));
        Assert.Throws<InvalidOperationException>(() => session.Bind(saved, new(Local, Live(), false)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationNeverPublishesTheNextBinding(int stage)
    {
        using var stop = new CancellationTokenSource();
        var steam = new Catalog { OnStage = n => { if (stage == n) stop.Cancel(); } };
        if (stage == 0) stop.Cancel();
        var saved = Saved();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SteamTargetSession(steam).ConnectAsync(saved, true, stop.Token));
        Assert.Null(saved.VerifySteamWindow);
        Assert.Equal(0, saved.LastKnownHwnd);
        Assert.Equal(stage == 2 ? 1 : 0, steam.Launches);
    }

    [Fact]
    public void ASerializedWindowHandleCannotAuthorizeInput()
    {
        var project = ProjectIntegrity.Read("""
            {"version":1,"target":{"steamAppId":12345,"steamTitle":" Training ground ",
                "lastKnownHwnd":861,"processId":442,"launchOnRun":true,"processName":"Training.exe"}}
            """u8.ToArray(), default);
        var loaded = Assert.IsType<WindowTarget>(project.Target);
        Assert.Equal(0, loaded.LastKnownHwnd);
        Assert.Equal(0, loaded.ProcessId);
        Assert.Null(loaded.VerifySteamWindow);
        Assert.Equal(Local.Name, loaded.SteamTitle);
        loaded.LastKnownHwnd = Handle.ToInt64();
        Assert.Equal(IntPtr.Zero, new WindowManager().Resolve(loaded));
    }

    [Theory]
    [InlineData("""{"steamAppId":0}""")]
    [InlineData("""{"steamAppId":12345,"steamTitle":"bad\nname"}""")]
    [InlineData("""{"steamAppId":12345,"steamWarmupSeconds":601}""")]
    [InlineData("""{"steamAppId":12345,"steamWarmupSeconds":-1}""")]
    [InlineData("""{"scaleToClient":true,"referenceClientWidth":0,"referenceClientHeight":10}""")]
    [InlineData("""{"scaleToClient":true,"referenceClientWidth":2,"referenceClientHeight":70000}""")]
    public void RejectsInvalidMetadataBeforeBinding(string json) =>
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(Encoding.UTF8.GetBytes("{\"version\":1,\"target\":" + json + "}"), default));

    [Theory]
    [InlineData("", true)]
    [InlineData("hanh trinh", true)]
    [InlineData("HÀNH", true)]
    [InlineData("12345", true)]
    [InlineData("234", true)]
    [InlineData("999", false)]
    [InlineData("not installed", false)]
    public void SearchHandlesAccentsAndAppIds(string query, bool expected) =>
        Assert.Equal(expected, SteamLibraryWindow.Matches(new(12345, "Hành trình", "X"), query));

    private sealed class Catalog : ISteamGameService
    {
        public bool Owned { get; set; } = true;
        public bool Running { get; init; } = true;
        public int Launches { get; private set; }
        public int Attaches { get; private set; }
        public Action<int>? OnStage { get; init; }
        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default)
        {
            OnStage?.Invoke(1);
            return Task.FromResult<IReadOnlyList<SteamGame>>([Local]);
        }
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default)
        {
            Attaches++;
            Assert.Equal(Local.AppId, appId);
            OnStage?.Invoke(2);
            return Task.FromResult<SteamAttachResult?>(Running ? new(Local, Live(), false) : null);
        }
        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Launches++;
            Assert.Equal(Local.AppId, appId);
            Assert.InRange(timeout.TotalSeconds, 1, 120);
            OnStage?.Invoke(2);
            return Task.FromResult(new SteamAttachResult(Local, Live(), true));
        }
        public bool OwnsWindow(SteamGame game, IntPtr hwnd) => Owned && game == Local && hwnd == Handle;
    }
}
