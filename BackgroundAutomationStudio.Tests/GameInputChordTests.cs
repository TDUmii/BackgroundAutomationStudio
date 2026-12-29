using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class GameInputChordTests
{
    [Fact]
    public void DisabledStepKeepsItsDelayAndNoteWithoutAddingAnActiveWait()
    {
        var parser = new ScriptParser();
        AutomationAction[] actions =
        [
            new KeyPressAction { Enabled = false, KeyName = "E", DelayBefore = 2200, Note = "Use lever" },
            new KeyHoldAction { KeyName = "SHIFT+W", DelayBefore = 143, Milliseconds = 750 },
            new WaitAction { Milliseconds = 100 }
        ];
        var script = parser.Serialize(actions);
        Assert.Contains("# DELAY 2200\r\n# NOTE Use lever\r\n# DISABLED KEY E", script);
        var parsed = parser.Parse(script);
        Assert.True(parsed.IsValid);
        Assert.Equal(3, parsed.Actions.Count);
        var disabled = Assert.IsType<KeyPressAction>(parsed.Actions[0]);
        Assert.Equal((false, 2200, "Use lever"), (disabled.Enabled, disabled.DelayBefore, disabled.Note));
        var enabled = WorkflowFunctionExpander.Expand(parsed.Actions, []);
        Assert.Equal(2, enabled.Count);
        Assert.Equal(143, Assert.IsType<KeyHoldAction>(enabled[0]).DelayBefore);
        Assert.Equal(100, Assert.IsType<WaitAction>(enabled[1]).Milliseconds);
        Assert.Equal(script, parser.Serialize(parsed.Actions));
    }

    [Theory]
    [InlineData("# DELAY -1\nKEY W", 1)]
    [InlineData("# DELAY\nKEY W", 1)]
    [InlineData("# DELAY 2147483648\nKEY W", 1)]
    [InlineData("# DELAY 13\n# DELAY 45\nKEY W", 2)]
    [InlineData("KEY W\n# DELAY 15", 2)]
    public void DelayErrorsReferToTheirDirective(string script, int line) =>
        Assert.Equal(line, Assert.Single(new ScriptParser().Parse(script).Errors).Line);

    [Theory]
    [InlineData("HOLD w + d + Shift 1250", "HOLD W+D+SHIFT 1250")]
    [InlineData("KEY ctrl + s", "KEY CTRL+S")]
    [InlineData("HOLD Up+LEFT+SPACE 10", "HOLD UP+LEFT+SPACE 10")]
    [InlineData("HOLD RCTRL+numPAD9+F24 570", "HOLD RCTRL+NUMPAD9+F24 570")]
    [InlineData("KEY SHIFT+ALT+F13", "KEY SHIFT+ALT+F13")]
    [InlineData("KEY LSHIFT+RSHIFT", "KEY LSHIFT+RSHIFT")]
    [InlineData("KEY PERIOD", "KEY PERIOD")]
    public void ParseAndSerializeGameplayChords(string script, string expected)
    {
        var parser = new ScriptParser();
        var result = parser.Parse(script);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(expected, parser.Serialize(result.Actions));
    }

    [Theory]
    [InlineData("W+")]
    [InlineData("+W")]
    [InlineData("W++D")]
    [InlineData("W+ +D")]
    [InlineData("W+w")]
    [InlineData("SHIFT+LSHIFT+W")]
    [InlineData("CTRL+LCTRL")]
    [InlineData("LALT+ALT")]
    [InlineData("SHIFT+!")]
    [InlineData("F01")]
    [InlineData("F25")]
    [InlineData("W+D+QQ")]
    [InlineData("NUMPAD10")]
    [InlineData("Á")]
    [InlineData("漢")]
    [InlineData("1+1")]
    public void RejectInvalidChordsInEditorDslAndDirectPlayback(string name)
    {
        Assert.False(KeyNames.IsSupported(name));
        Assert.False(new ScriptParser().Parse($"KEY {name}").IsValid);
        Assert.False(new ScriptParser().Parse($"HOLD {name} 150").IsValid);
        Assert.Throws<InvalidOperationException>(() => GameInputDispatcher.ResolveChord(name));
    }

    [Fact]
    public void EveryRecordedNameIsAlsoAcceptedByDslAndBothDispatchers()
    {
        Assert.Null(KeyNames.FromVirtualKey(0));
        Assert.Null(KeyNames.FromVirtualKey(0xFF));
        var count = 0;
        for (var key = 0; key < 256; key++)
        {
            var name = KeyNames.FromVirtualKey(key);
            if (name is null) continue;
            Assert.True(KeyNames.IsSupported(name));
            Assert.True(new ScriptParser().Parse($"HOLD {name} 100").IsValid);
            Assert.Equal((ushort)key, BackgroundAutomationRunner.ToVirtualKey(name));
            Assert.Equal((ushort)key, Assert.Single(GameInputDispatcher.ResolveChord(name)));
            count++;
        }
        Assert.InRange(count, 100, 256);
    }

    [Fact]
    public void ModifiersPrecedeMovementKeysWithoutReorderingTheMovement()
    {
        Assert.Equal(new ushort[] { 0x10, 0xA3, 'W', 'D', 0x20 },
            GameInputDispatcher.ResolveChord("W+SHIFT+D+RCTRL+SPACE"));
    }

    [Theory]
    [InlineData(0x57, 0x11, 0x11, 0x08)]
    [InlineData(0xA0, 0x2A, 0x2A, 0x08)]
    [InlineData(0xA1, 0x36, 0x36, 0x08)]
    [InlineData(0xA3, 0xE01D, 0x1D, 0x09)]
    [InlineData(0xA5, 0xE038, 0x38, 0x09)]
    [InlineData(0x25, 0xE04B, 0x4B, 0x09)]
    [InlineData(0x25, 0x4B, 0x4B, 0x09)]
    [InlineData(0x64, 0x4B, 0x4B, 0x08)]
    [InlineData(0x6F, 0xE035, 0x35, 0x09)]
    public void PhysicalKeyMakesAndBreaksShareTheSameScanCode(int key, int scan, int expected, int flags)
    {
        var down = GameInputDispatcher.KeyboardInput((ushort)key, (uint)scan, false);
        var up = GameInputDispatcher.KeyboardInput((ushort)key, (uint)scan, true);
        Assert.Equal(NativeMethods.InputKeyboard, down.Type);
        Assert.Equal((ushort)0, down.Data.Keyboard.VirtualKey);
        Assert.Equal((ushort)expected, down.Data.Keyboard.ScanCode);
        Assert.Equal((uint)flags, down.Data.Keyboard.Flags);
        Assert.Equal(down.Data.Keyboard.ScanCode, up.Data.Keyboard.ScanCode);
        Assert.Equal((uint)flags | NativeMethods.KeyeventfKeyup, up.Data.Keyboard.Flags);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xE11D)]
    public void UnavailableScanMappingFallsBackToVirtualKey(int scan)
    {
        var down = GameInputDispatcher.KeyboardInput(0x87, (uint)scan, false).Data.Keyboard;
        Assert.Equal((ushort)0x87, down.VirtualKey);
        Assert.Equal(0u, down.Flags);
        Assert.Equal((ushort)0, down.ScanCode);
    }

    [Fact]
    public void BackgroundExtendedAndAltFlagsFollowWin32MessageLayout()
    {
        var right = BackgroundAutomationRunner.CreateKeyMessage(0xA3, 0xE01D, true, false);
        Assert.Equal((NativeMethods.WmKeyUp, (ushort)0x11, 0xC11D0001L), right);
        var alt = BackgroundAutomationRunner.CreateKeyMessage(0xA4, 0x38, false, false);
        Assert.Equal((NativeMethods.WmSysKeyDown, (ushort)0x12, 0x00380001L), alt);
        var withAlt = BackgroundAutomationRunner.CreateKeyMessage(0x57, 0x11, false, true);
        Assert.Equal((NativeMethods.WmSysKeyDown, (ushort)0x57, 0x20110001L), withAlt);
        Assert.Equal(NativeMethods.WmSysKeyDown, BackgroundAutomationRunner.CreateKeyMessage(0x79, 0x44, false, false).Message);
    }

    [Fact]
    public void RepeatedTapsHaveOneFrameForReleaseWithoutSlowingChangedChordsOrAddingToExistingWaits()
    {
        var tap = new KeyPressAction { KeyName = "W" };
        var move = new KeyHoldAction { KeyName = "W" };
        var diagonal = new KeyHoldAction { KeyName = "W+D" };
        Assert.Equal(22, BackgroundAutomationRunner.RepeatGap(tap, move, 45, TimeSpan.Zero));
        Assert.Equal(6, BackgroundAutomationRunner.RepeatGap(tap, tap, 45, TimeSpan.FromMilliseconds(16)));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(move, diagonal, 45, TimeSpan.Zero));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(move, move, 45, TimeSpan.FromMilliseconds(80)));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(null, move, 45, TimeSpan.Zero));
        Assert.Equal(40, BackgroundAutomationRunner.RepeatGap(new ClickAction(), new DoubleClickAction(), 1000, TimeSpan.Zero));
        Assert.Equal(0, BackgroundAutomationRunner.RepeatGap(new ClickAction(), new RightClickAction(), 1000, TimeSpan.Zero));
    }

    [Fact]
    public void CancellingReleasesActualDownEventsImmediatelyAndInReverse()
    {
        var events = new List<string>();
        using var cancel = new CancellationTokenSource();
        using (var held = new HeldGameInput(cancel.Token))
        {
            foreach (var key in new[] { "SHIFT", "W", "D" })
                held.Press(() => events.Add("+" + key), () => events.Add("-" + key));
            cancel.Cancel();
            Assert.Equal(new[] { "+SHIFT", "+W", "+D", "-D", "-W", "-SHIFT" }, events);
            Assert.Throws<OperationCanceledException>(() => held.Press(() => events.Add("+X"), () => events.Add("-X")));
        }
        Assert.Equal(6, events.Count);
    }

    [Fact]
    public void ARejectedSecondDownCannotLeaveTheFirstKeyPressed()
    {
        var events = new List<string>();
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var held = new HeldGameInput(CancellationToken.None);
            held.Press(() => events.Add("+CTRL"), () => events.Add("-CTRL"));
            held.Press(() => throw new InvalidOperationException("Rejected."), () => events.Add("-W"));
        });
        Assert.Equal(new[] { "+CTRL", "-CTRL" }, events);
    }

    [Fact]
    public void ReleaseFailureDoesNotPreventReleasingOtherKeys()
    {
        var releases = new List<string>();
        var failedAttempts = 0;
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var held = new HeldGameInput(CancellationToken.None);
            held.Press(() => { }, () => releases.Add("SHIFT"));
            held.Press(() => { }, () => { failedAttempts++; throw new InvalidOperationException("Rejected."); });
            held.Press(() => { }, () => releases.Add("D"));
        });
        Assert.Equal("Rejected.", error.Message);
        Assert.Equal(new[] { "D", "SHIFT" }, releases);
        Assert.Equal(2, failedAttempts);
    }

    [Fact]
    public void CancellationInsideDownStillReleasesTheNewKey()
    {
        using var cancel = new CancellationTokenSource();
        using var held = new HeldGameInput(cancel.Token);
        var released = false;
        Assert.Throws<OperationCanceledException>(() => held.Press(cancel.Cancel, () => released = true));
        Assert.True(released);
    }

    [Fact]
    public async Task AnInterruptedHoldReleasesBeforeWaitingAndResumesOnlyOnce()
    {
        var events = new List<string>();
        var ready = true;
        var firstHold = true;
        var progress = new List<double>();
        var completed = await HeldGameInput.PlayAsync(50, true, () => ready, _ =>
        {
            if (!ready)
            {
                Assert.Equal("up", events.Last());
                events.Add("resume");
                ready = true;
            }
            return Task.CompletedTask;
        }, held =>
        {
            held.Press(() => events.Add("down"), () => events.Add("up"));
            if (firstHold) { firstHold = false; ready = false; }
            return true;
        }, CancellationToken.None, p => progress.Add(p));
        Assert.True(completed);
        Assert.Equal(new[] { "down", "up", "resume", "down", "up" }, events);
        Assert.Equal(1d, progress.Last());
        Assert.Equal(progress.OrderBy(x => x), progress);
    }

    [Fact]
    public async Task AnInterruptedTapIsNeverDuplicated()
    {
        var ready = true;
        var downs = 0;
        var ups = 0;
        var completed = await HeldGameInput.PlayAsync(40, false, () => ready, _ => Task.CompletedTask,
            held =>
            {
                held.Press(() => downs++, () => ups++);
                ready = false;
                return true;
            }, CancellationToken.None);
        Assert.False(completed);
        Assert.Equal((1, 1), (downs, ups));
    }
}
