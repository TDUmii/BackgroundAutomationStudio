using System.IO;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

/// <summary>Exercises the real file, editor, preflight and Steam session code without an HWND or a shell.</summary>
public sealed class SteamProfileCompatibilityTests
{
    private static readonly SteamGame Game = new(48321, "Orbital Racers", @"D:\Fixture\Games\Orbital");

    private static WindowTarget Profile(int warmup = 0) => SteamTargetSession.Select(Game, null, true, warmup);
    private static WindowTarget Window(int hwnd = 802, int pid = 82, int width = 1920, int height = 1080) => new()
    {
        LastKnownHwnd = hwnd, ProcessId = pid, ProcessName = "Racers.exe", WindowClassName = "FixtureGame",
        WindowTitle = "Orbital Racers - loading", RecordedX = -1920, RecordedY = -40,
        RecordedWidth = 1936, RecordedHeight = 1119, ReferenceClientWidth = width, ReferenceClientHeight = height
    };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RechecksSelectionWhenTheCatalogChangesDuringOpenOrRun(bool manualOpen, bool pathChanged)
    {
        var replacement = pathChanged ? Game with { InstallDirectory = Game.InstallDirectory + "-old" }
            : Game with { Name = "Orbital Editor" };
        var steam = new Catalog { Launch = () => Task.FromResult(new SteamAttachResult(replacement, Window(), true)) };
        var session = new SteamTargetSession(steam);
        var saved = Profile();
        await Assert.ThrowsAsync<InvalidOperationException>(() => manualOpen
            ? session.OpenAsync(saved, Game, default)
            : session.ConnectAsync(saved, true, default));
        Assert.Null(saved.VerifySteamWindow);
        Assert.Equal(0, saved.LastKnownHwnd);
        Assert.Equal(0, steam.OwnershipChecks);
    }

    [Fact]
    public async Task ExplicitOpenHonorsEquivalentLocalPathWithoutEnablingLaunchOnFutureRuns()
    {
        var same = Game with { InstallDirectory = @"d:\fixture\games\.\Orbital\" };
        var steam = new Catalog { Launch = () => Task.FromResult(new SteamAttachResult(same, Window(), true)) };
        var session = new SteamTargetSession(steam);
        var saved = SteamTargetSession.Select(Game, null, false, 1);
        var opened = await session.OpenAsync(saved, Game, default);
        Assert.True(opened.LaunchRequested);
        Assert.False(opened.Target.LaunchOnRun);
        Assert.Equal(1, opened.Target.SteamWarmupSeconds);
        Assert.Equal(1, steam.Attaches); // Fresh launch was verified again after startup.
        var reused = await session.ConnectAsync(opened.Target, true, default);
        Assert.False(reused.LaunchRequested);
        Assert.Equal((1, 2), (steam.Launches, steam.Attaches));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAtTheFinalOwnershipCheckWinsOverSuccess(bool manualOpen)
    {
        using var stop = new CancellationTokenSource();
        var steam = new Catalog { OnOwnership = stop.Cancel };
        var session = new SteamTargetSession(steam);
        var saved = Profile();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manualOpen
            ? session.OpenAsync(saved, Game, stop.Token)
            : session.ConnectAsync(saved, true, stop.Token));
        Assert.Equal(1, steam.OwnershipChecks);
        Assert.Null(saved.VerifySteamWindow);
    }

    [Fact]
    public Task OpenAndCheckDoNotActivateTheSavedProcessOrTrustItsWindow()
    {
        var steam = new Catalog();
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            await File.WriteAllTextAsync(dialogs.Path, """
                {"version":1,"target":{"steamAppId":48321,"steamTitle":"Orbital Racers","launchOnRun":true,
                  "steamWarmupSeconds":0,"processName":"Unrelated.exe","lastKnownHwnd":900,"processId":700,
                  "windowTitle":"Wrong window","windowClassName":"Other","recordedX":-2560,"recordedY":-100,
                  "referenceClientWidth":800,"referenceClientHeight":450,"scaleToClient":true},
                  "actions":[{"$type":"click","clientX":799,"clientY":449}]}
                """);
            await vm.OpenAsync();
            Assert.Empty(dialogs.Errors);
            Assert.Equal(Game.Name, vm.TargetName);
            Assert.True(vm.IsSteamTarget && vm.CanPlay);
            Assert.False(vm.CanRecord);
            Assert.True(vm.CheckCommand.CanExecute(null));
            vm.CheckCommand.Execute(null);
            Assert.True(vm.IsIdle);
            Assert.False(vm.LastRunFailed);
            Assert.False(vm.IsModified);
            Assert.Empty(runner.Runs);
            Assert.Equal((0, 0, 0), (steam.Lists, steam.Launches, steam.Attaches));
            var loaded = Assert.IsType<WindowTarget>(vm.Project.Target);
            Assert.Equal((0L, 0), (loaded.LastKnownHwnd, loaded.ProcessId));
            Assert.Null(loaded.VerifySteamWindow);
            vm.RunCommand.Execute(null);
            var linked = Assert.IsType<WindowTarget>(vm.Project.Target);
            Assert.Equal((802L, 82, "Racers.exe"), (linked.LastKnownHwnd, linked.ProcessId, linked.ProcessName));
            Assert.Equal((800, 450, true), (linked.ReferenceClientWidth, linked.ReferenceClientHeight, linked.ScaleToClient));
            Assert.Equal((1, 1, 0), (steam.Lists, steam.Launches, steam.Attaches));
        }, steam);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosingWhileSteamIgnoresCancellationCannotPublishALateResult(bool alreadyLaunching)
    {
        var listing = new TaskCompletionSource<IReadOnlyList<SteamGame>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = new TaskCompletionSource<SteamAttachResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (alreadyLaunching) listing.SetResult([Game]);
        var steam = new Catalog { List = () => listing.Task, Launch = () => opening.Task };
        return EditorTest.Run(async (vm, dialogs, runner) =>
        {
            var saved = Profile();
            vm.SetTarget(saved);
            vm.ScriptText = "WAIT 40";
            vm.RunCommand.Execute(null);
            Assert.True(vm.IsRunning);
            var closing = vm.StopBeforeCloseAsync();
            if (alreadyLaunching) opening.SetResult(new SteamAttachResult(Game, Window(), true));
            else listing.SetResult([]);
            await closing;
            Assert.True(vm.IsIdle);
            Assert.False(vm.LastRunFailed);
            Assert.Same(saved, vm.Project.Target);
            Assert.False(vm.CanRecord);
            Assert.Equal(alreadyLaunching ? 1 : 0, steam.Launches);
            Assert.Equal(0, steam.OwnershipChecks);
            Assert.Empty(dialogs.Errors);
            Assert.Empty(runner.Runs);
        }, steam);
    }

    [Fact]
    public Task StoppingDuringWarmupKeepsTheUnboundProfileAndItsUnsavedState()
    {
        var steam = new Catalog();
        return EditorTest.Run(async (vm, _, runner) =>
        {
            var original = Profile(60);
            vm.SetTarget(original);
            vm.ScriptText = "WAIT 20";
            Assert.True(await vm.SaveAsync(false));
            vm.RunCommand.Execute(null);
            Assert.True(vm.IsRunning);
            Assert.Equal(1, steam.OwnershipChecks);
            await vm.StopBeforeCloseAsync();
            Assert.Same(original, vm.Project.Target);
            Assert.False(vm.IsModified);
            Assert.False(vm.CanRecord);
            Assert.False(vm.LastRunFailed);
            Assert.Equal(0, steam.Attaches);
            Assert.Empty(runner.Runs);
        }, steam);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WarmupReplacesTheLauncherAndKeepsOnlyAnExistingUserReference(bool userReference)
    {
        var steam = new Catalog
        {
            Launch = () => Task.FromResult(new SteamAttachResult(Game, Window(410, 41, 400, 240), true))
        };
        return EditorTest.Run(async (vm, _, _) =>
        {
            var saved = Profile(1);
            if (userReference)
            {
                saved.ReferenceClientWidth = 800;
                saved.ReferenceClientHeight = 450;
                saved.ScaleToClient = true;
            }
            vm.SetTarget(saved);
            vm.ScriptText = "WAIT 40";
            Assert.True(await vm.SaveAsync(false));
            vm.RunCommand.Execute(null);
            Assert.True(vm.IsRunning);
            Assert.Same(saved, vm.Project.Target);
            while (vm.IsRunning) await Task.Delay(20);
            var final = Assert.IsType<WindowTarget>(vm.Project.Target);
            Assert.Equal((1, 1), (steam.Launches, steam.Attaches));
            Assert.Equal((802L, 82), (final.LastKnownHwnd, final.ProcessId));
            Assert.False(final.VerifySteamWindow!(new IntPtr(410)));
            Assert.True(final.VerifySteamWindow(new IntPtr(802)));
            Assert.Equal(userReference ? (800, 450) : (1920, 1080), (final.ReferenceClientWidth, final.ReferenceClientHeight));
            Assert.Equal(userReference, final.ScaleToClient);
            Assert.Equal(!userReference, vm.IsModified);
        }, steam);
    }

    [Theory]
    [InlineData("""{"steamAppId":48321,"SteamAppId":99999}""")]
    [InlineData("""{"steamAppId":48321,"steamAppId":null,"processName":"Other.exe"}""")]
    [InlineData("""{"steamAppId":48321,"launchOnRun":false,"LaunchOnRun":true}""")]
    [InlineData("""{"steamAppId":48321,"scaleToClient":true,"scaleToClient":false}""")]
    public void ProjectRejectsConflictingTargetFields(string target)
    {
        var bytes = Encoding.UTF8.GetBytes("{\"version\":1,\"target\":" + target + "}");
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(bytes, default));
    }

    [Theory]
    [InlineData("""{"$type":"clickColor","regionWidth":-1,"regionHeight":-1}""", false)]
    [InlineData("""{"$type":"waitForColor","regionX":-1,"regionWidth":24,"regionHeight":8}""", true)]
    [InlineData("""{"$type":"clickImage","REGIONY":-1,"regionWidth":24,"regionHeight":8}""", false)]
    [InlineData("""{"$type":"waitForImage","regionWidth":12,"RegionHeight":-1}""", true)]
    public void NegativeSearchBoundsCannotBeSilentlyMovedOrExpandedToTheWholeClient(string action, bool inFunction)
    {
        // The model clamps negatives to zero. Validate the original file before calling those setters.
        var scope = inFunction
            ? "\"functions\":[{\"name\":\"Scan\",\"actions\":[" + action + "]}]"
            : "\"actions\":[" + action + "]";
        var bytes = Encoding.UTF8.GetBytes("{\"version\":1,\"target\":{\"steamAppId\":48321}," + scope + "}");
        Assert.Throws<InvalidDataException>(() => ProjectIntegrity.Read(bytes, default));
    }

    [Fact]
    public void LegacyFullClientSearchAndNegativeMonitorOriginsRemainValid()
    {
        var project = ProjectIntegrity.Read("""
            {"version":1,"target":{"steamAppId":48321,"recordedX":-1920,"recordedY":-125},
             "actions":[{"$type":"clickColor","colorHex":"#FFA000","regionWidth":0,"regionHeight":0,"offsetX":-3}],
             "functions":[{"name":"Scan","actions":[{"$type":"waitForColor","colorHex":"#FFA000"}]}]}
            """u8.ToArray(), default);
        var target = Assert.IsType<WindowTarget>(project.Target);
        Assert.Equal((-1920, -125), (target.RecordedX, target.RecordedY));
        var click = Assert.IsType<ClickColorAction>(Assert.Single(project.Actions));
        Assert.True(click.UsesFullClient);
        Assert.Equal(-3, click.OffsetX);
        var nested = Assert.IsType<WaitForColorAction>(Assert.Single(Assert.Single(project.Functions).Actions));
        Assert.True(nested.UsesFullClient);
    }

    [Theory]
    [InlineData("client")]
    [InlineData("pid")]
    [InlineData("hwnd")]
    public async Task AttachmentRequiresOneStableWindowAndClientSize(string change)
    {
        var count = 0;
        var service = new SteamGameService(_ => [Game], _ =>
        {
            var target = Window();
            if (++count % 2 == 0)
            {
                if (change == "client") target.ReferenceClientHeight -= 20;
                if (change == "pid") target.ProcessId++;
                if (change == "hwnd") target.LastKnownHwnd++;
            }
            return new SteamWindowProbe(target, true);
        }, _ => throw new InvalidOperationException("An attach must never open Steam."), TimeSpan.Zero);
        Assert.Null(await service.TryAttachAsync(Game.AppId));
    }

    [Fact]
    public void MonitorCoordinatesAreIndependentOfClientPixelsAndSearchBounds()
    {
        var saved = Window(width: 800, height: 450);
        saved.ScaleToClient = true;
        var click = new ClickAction { ClientX = 799, ClientY = 449 };
        var region = new WaitForColorAction
        {
            ColorHex = "#336699", RegionX = 799, RegionY = 449, RegionWidth = 1, RegionHeight = 1, MinimumPixels = 1
        };
        WorkflowPreflight.Validate([click, region], saved, (1280, 720));
        var adapted = Assert.IsType<ClickAction>(ClientGeometry.Adapt(click, saved, 1280, 720));
        Assert.Equal((1279, 719), (adapted.ClientX, adapted.ClientY));
        var mapped = Assert.IsType<WaitForColorAction>(ClientGeometry.Adapt(region, saved, 1280, 720));
        Assert.Equal((1280, 720), (mapped.RegionX + mapped.RegionWidth, mapped.RegionY + mapped.RegionHeight));
        Assert.Equal((799, 449, 1, 1), (region.RegionX, region.RegionY, region.RegionWidth, region.RegionHeight));
        region.RegionWidth = int.MaxValue;
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([click, region], saved, (1280, 720)));
    }

    [Fact]
    public void AColorThatCannotPossiblyFitCannotSatisfyADisappearanceWait()
    {
        var wait = new WaitForColorAction
        {
            ColorHex = "#FFFFFF", WaitForDisappear = true, RegionWidth = 2, RegionHeight = 2, MinimumPixels = 4
        };
        WorkflowPreflight.Validate([wait], Profile(), null);
        wait.MinimumPixels = 5;
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([wait], Profile(), null));
    }

    [Fact]
    public void ImagePreflightAllowsSupportedDownscalesButRejectsImpossibleSearches()
    {
        using var pixels = new Mat(new Size(20, 20), MatType.CV_8UC3, Scalar.White);
        Cv2.ImEncode(".png", pixels, out var png);
        var image = new WaitForImageAction { TemplatePng = png, RegionWidth = 16, RegionHeight = 16 };
        WorkflowPreflight.Validate([image], Profile(), null);
        image.RegionWidth = 15;
        Assert.Throws<InvalidOperationException>(() => WorkflowPreflight.Validate([image], Profile(), null));
    }

    private sealed class Catalog : ISteamGameService
    {
        internal Func<Task<IReadOnlyList<SteamGame>>> List { get; init; } = () => Task.FromResult<IReadOnlyList<SteamGame>>([Game]);
        internal Func<Task<SteamAttachResult>> Launch { get; init; } = () => Task.FromResult(new SteamAttachResult(Game, Window(), true));
        internal Action? OnOwnership { get; init; }
        internal int Lists { get; private set; }
        internal int Launches { get; private set; }
        internal int Attaches { get; private set; }
        internal int OwnershipChecks { get; private set; }

        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default)
        {
            Lists++;
            return List();
        }
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Game.AppId, appId);
            Attaches++;
            return Task.FromResult<SteamAttachResult?>(new(Game, Window(), false));
        }
        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Game.AppId, appId);
            Launches++;
            return Launch();
        }
        public bool OwnsWindow(SteamGame game, IntPtr hwnd)
        {
            OwnershipChecks++;
            OnOwnership?.Invoke();
            return game.AppId == Game.AppId && hwnd.ToInt64() is 410 or 802;
        }
    }
}
