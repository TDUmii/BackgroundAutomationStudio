using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

[Collection("Shared Studio language")]
public sealed class RegisteredShortcutTests
{
    private static readonly RecorderMetrics Metrics = new(400, 3, 3, 4, 4);

    [Theory]
    [InlineData(true, 0xA0)]
    [InlineData(false, 0xA0)]
    [InlineData(true, 0xA1)]
    [InlineData(false, 0xA1)]
    public void RecorderReservesOnlyRegisteredShortcutsAndSnapshotsThem(bool registered, int shift)
    {
        var settings = new AppSettings { PauseHotkey = "SHIFT+W" };
        var bound = new StudioShortcuts(settings, pause: registered);
        var timeline = new RecorderTimeline(PlaybackModes.GameForeground, false, null, settings,
            Metrics, registeredShortcuts: bound);
        settings.PauseHotkey = "CTRL+F3";
        timeline.Focus(true, 0);
        timeline.Key(shift, true, 0);
        timeline.Key('W', true, 0);
        timeline.Key('W', true, 100);
        timeline.Key('W', false, 250);
        timeline.Key(shift, false, 250);
        timeline.Finish(300);
        var recorded = timeline.TakeSteps();
        if (registered) Assert.Empty(recorded);
        else
        {
            var hold = Assert.IsType<KeyHoldAction>(Assert.Single(recorded));
            Assert.Equal(shift == 0xA0 ? "LSHIFT+W" : "RSHIFT+W", hold.KeyName);
            Assert.Equal(250, hold.Milliseconds);
        }
        Assert.Equal(registered, bound.Contains(4, 'W'));
        Assert.False(bound.Contains(2, 0x72));
    }

    [Theory]
    [InlineData(PlaybackModes.Automatic)]
    [InlineData(PlaybackModes.GameForeground)]
    [InlineData(PlaybackModes.GameBackground)]
    public void FailedRegistrationDoesNotEraseDesktopOrGameChords(string mode)
    {
        var settings = new AppSettings { RecordHotkey = "CTRL+R" };
        var timeline = new RecorderTimeline(mode, false, null, settings, Metrics,
            registeredShortcuts: new StudioShortcuts(settings, record: false));
        timeline.Focus(true, 0);
        timeline.Key(0xA3, true, 0);
        timeline.Key('R', true, 0);
        timeline.Key('R', false, 190);
        timeline.Key(0xA3, false, 190);
        timeline.Finish(250);
        var script = new ScriptParser().Serialize(timeline.TakeSteps());
        Assert.Contains("RCTRL+R", script);
    }

    [Theory]
    [InlineData("CTRL+SHIFT+F9", "RSHIFT+RCTRL+F9", "RunStopShort")]
    [InlineData("CTRL+SHIFT+F8", "F8+SHIFT+LCTRL", "RecordHotkey")]
    [InlineData("CTRL+SHIFT+F10", "LSHIFT+CTRL+F10", "PauseShort")]
    public void DefaultActionsAreRecognizedInAnyKeyOrder(string registered, string chord, string label)
    {
        var bindings = new StudioShortcuts(new AppSettings());
        var error = Assert.Throws<InvalidOperationException>(() =>
            WorkflowPreflight.Validate([new WaitAction(), new KeyPressAction { KeyName = chord }], null, null,
                playbackMode: PlaybackModes.GameForeground, registeredShortcuts: bindings));
        Assert.Contains("2", error.Message);
        Assert.Contains(registered, error.Message);
        Assert.Contains(LocalizationService.Get(label), error.Message);
    }

    [Theory]
    [InlineData("KEY SHIFT+W")]
    [InlineData("HOLD W+RSHIFT 120")]
    [InlineData("HOLD SHIFT 60\n# CONTINUE_KEYS\nHOLD LSHIFT+D+W 60")]
    [InlineData("# WITH_KEYS LSHIFT+W\nCLICK 4 5")]
    [InlineData("# WITH_KEYS LSHIFT\n# DRAG_KEYS 50 SHIFT+W\nDRAG 10 11 12 13 90")]
    [InlineData("WAIT_COLOR #46E6A1 9 240 12000 100 APPEAR 574 120 86 36 HOLD SHIFT+W")]
    public void ForegroundPreflightChecksKeyboardPointerAndVisualHolds(string script)
    {
        var result = new ScriptParser().Parse(script);
        Assert.True(result.IsValid, string.Join(", ", result.Errors));
        var chords = new StudioShortcuts(new AppSettings { PauseHotkey = "SHIFT+W" });
        var before = new ScriptParser().Serialize(result.Actions);
        var error = Assert.Throws<InvalidOperationException>(() =>
            WorkflowPreflight.Validate(result.Actions, null, null,
                playbackMode: PlaybackModes.GameForeground, registeredShortcuts: chords));
        Assert.Contains("SHIFT+W", error.Message);
        Assert.Equal(before, new ScriptParser().Serialize(result.Actions));
        WorkflowPreflight.Validate(result.Actions, null, null,
            playbackMode: PlaybackModes.GameBackground, registeredShortcuts: chords);
    }

    [Theory]
    [InlineData(PlaybackModes.Automatic)]
    [InlineData(PlaybackModes.Win32Messages)]
    [InlineData(PlaybackModes.UiAutomation)]
    [InlineData(PlaybackModes.GameBackground)]
    public void DesktopAndPostedPlaybackAreNotBlockedByForegroundReservations(string mode)
    {
        var shortcuts = new StudioShortcuts(new AppSettings { RunHotkey = "ALT+R" });
        WorkflowPreflight.Validate([new KeyPressAction { KeyName = "RALT+R" }], null, null,
            playbackMode: mode, registeredShortcuts: shortcuts);
    }

    [Fact]
    public void RegistrationSnapshotIsEmptyUntilStudioHasBoundItsShortcuts()
    {
        using var recorder = new RecorderService(new WindowManager());
        Assert.Same(StudioShortcuts.None, recorder.RegisteredShortcuts);
        Assert.False(recorder.RegisteredShortcuts.Contains(6, 0x78));
        var wait = new WaitForImageAction { HoldKeys = "F9+RCTRL+SHIFT" };
        recorder.RegisteredShortcuts.ValidateForeground(wait, default);
        var active = new StudioShortcuts(new AppSettings());
        var error = Assert.Throws<InvalidOperationException>(() => active.ValidateForeground(wait, default));
        Assert.Contains("CTRL+SHIFT+F9", error.Message);
    }

    [Fact]
    public void RegistrationUpdateCopiesOnlyTheActualSuccessfulBindingsForNextSession()
    {
        using var recorder = new RecorderService(new WindowManager());
        var local = new AppSettings { RunHotkey = "SHIFT+F17", PauseHotkey = "SHIFT+F18", RecordHotkey = "SHIFT+F19" };
        recorder.SetRegisteredShortcuts(local, run: true, pause: false, record: true);
        var captured = recorder.RegisteredShortcuts;
        Assert.True(captured.Contains(4, 0x80));
        Assert.False(captured.Contains(4, 0x81));
        Assert.True(captured.Contains(4, 0x82));
        local.RunHotkey = "SHIFT+F16";
        recorder.SetRegisteredShortcuts(local, run: true, pause: true, record: false);
        Assert.True(captured.Contains(4, 0x80));
        Assert.False(captured.Contains(4, 0x7F));
        Assert.False(recorder.RegisteredShortcuts.Contains(4, 0x80));
        Assert.True(recorder.RegisteredShortcuts.Contains(4, 0x7F));
        Assert.True(recorder.RegisteredShortcuts.Contains(4, 0x81));
        Assert.False(recorder.RegisteredShortcuts.Contains(4, 0x82));
    }

    [Fact]
    public void NoCollisionForTextExtraModifiersUnregisteredKeysOrRetainedDragKeys()
    {
        var shortcuts = new StudioShortcuts(new AppSettings { RunHotkey = "SHIFT+W", PauseHotkey = "CTRL+R" },
            pause: false);
        WorkflowPreflight.Validate([
            new TypeTextAction { Text = "SHIFT+W" },
            new KeyPressAction { KeyName = "CTRL+R" },
            new KeyPressAction { KeyName = "CTRL+SHIFT+W" },
            new KeyHoldAction { KeyName = "RSHIFT" },
            new DragAction { Milliseconds = 150, HeldKeys = "W", KeyChanges = [new(60, "SHIFT+W")] }
        ], null, null, playbackMode: PlaybackModes.GameForeground, registeredShortcuts: shortcuts);
    }

    [Theory]
    [InlineData("en", "Settings")]
    [InlineData("vi", "Cài đặt")]
    public Task ActiveShortcutConflictStopsBeforeSteamAndCanBeFixedWithoutEditingTheFile(string language, string advice)
    {
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
        settings.Current.PlaybackMode = PlaybackModes.GameForeground;
        settings.Current.RecordHotkey = "SHIFT+W";
        var steam = new NoSteam();
        return EditorTest.Run((vm, _, runner) =>
        {
            var previous = LocalizationService.Language;
            try
            {
                LocalizationService.Apply(language);
                vm.SetShortcutAvailability(true, true, true);
                vm.SetTarget(new WindowTarget { SteamAppId = 41, SteamTitle = "Fixture", LaunchOnRun = true });
                vm.NewFunctionCommand.Execute(null);
                vm.FunctionNameDraft = "Sprint";
                vm.FunctionScriptDraft = "WAIT 1\nHOLD LSHIFT+W 300";
                vm.SaveFunctionCommand.Execute(null);
                vm.ScriptText = "# DISABLED WAIT 1\nWAIT 1\nCALL \"Sprint\"";
                Assert.Empty(vm.ScriptErrors);
                var before = vm.ScriptText;
                vm.RunCommand.Execute(null);
                Assert.True(vm.LastRunFailed);
                Assert.True(vm.HasFailedRow);
                Assert.Same(vm.Actions[2], vm.SelectFailedRow());
                Assert.Contains(advice, vm.RunSummary);
                Assert.Contains("SHIFT+W", vm.RunSummary);
                Assert.DoesNotContain("SHIFT+W", vm.LastReportJson!);
                Assert.Equal(0, steam.Calls);
                Assert.Empty(runner.Runs);
                vm.SetShortcutAvailability(true, true, false);
                vm.CheckCommand.Execute(null);
                Assert.False(vm.LastRunFailed);
                Assert.Equal(before, vm.ScriptText);
                Assert.Equal(0, steam.Calls);
                vm.SetTarget(new WindowTarget { ProcessName = "fixture.exe" });
                vm.RunCommand.Execute(null);
                Assert.Single(runner.Runs);
                Assert.Equal(before, vm.ScriptText);
                return Task.CompletedTask;
            }
            finally { LocalizationService.Apply(previous); }
        }, steam, settings);
    }

    private sealed class NoSteam : ISteamGameService
    {
        internal int Calls;
        private Exception Unexpected() { Calls++; return new InvalidOperationException("Unexpected Steam call."); }
        public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default) => throw Unexpected();
        public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default) => throw Unexpected();
        public bool OwnsWindow(SteamGame game, IntPtr hwnd) => throw Unexpected();
    }
}
