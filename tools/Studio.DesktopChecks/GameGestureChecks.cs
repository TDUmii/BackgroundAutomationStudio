using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;
using static Studio.DesktopChecks.TestWindow;

namespace Studio.DesktopChecks;

internal sealed partial class LiveChecks
{
    private void VerifyMovementDrag()
    {
        VerifyChord(_events);
        var edges = _events.Where(e => e.Button || e.Arrow && (e.KeyUp || !e.Previous)).ToArray();
        Require(edges is
        [
            { Cover: false, KeyDown: true, Code: 0x26 },
            { Cover: false, Message: NativeMethods.WmLButtonDown },
            { Cover: false, KeyDown: true, Code: 0x27 },
            { Cover: false, KeyUp: true, Code: 0x27 },
            { Cover: false, Message: NativeMethods.WmLButtonUp },
            { Cover: false, KeyUp: true, Code: 0x26 }
        ], "Expected one UP hold spanning one drag with RIGHT pressed and released inside it.");
    }

    private async Task BackgroundGestureAsync()
    {
        Require(_cover.Foreground && Released && !Down(1), "The cover must remain active for background input.");
        Require(NativeMethods.GetCursorPos(out var before), "Cannot sample the cursor.");
        var parsed = new ScriptParser().Parse("""
            HOLD UP 90
            # WITH_KEYS UP
            # CONTINUE_KEYS
            # DRAG_KEYS 100 UP+RIGHT
            # DRAG_KEYS 220 UP
            DRAG 96 110 406 208 340
            # CONTINUE_KEYS
            HOLD UP 90
            """);
        Require(parsed.IsValid && parsed.Actions.Count == 3, "Invalid modified drag fixture.");
        var observed = new List<AutomationAction>();
        using var runner = Runner(PlaybackModes.GameBackground);
        runner.CurrentActionChanged += (_, row) => { if (row != null) observed.Add(row); };
        await runner.RunAsync(_windows.Target, WorkflowFunctionExpander.Plan(parsed.Actions, []).Steps, PlaybackRunOptions.Count(1), Token);
        await DrainAsync();
        VerifyMovementDrag();
        Require(observed.SequenceEqual(parsed.Actions), "The highlighted gesture rows were lost or duplicated.");
        var buttons = _events.Where(e => e.Button).ToArray();
        Require(buttons is [{ X: 96, Y: 110 }, { X: 406, Y: 208 }], "Posted drag endpoints changed.");
        _events.Clear();
        await OnceAsync(PlaybackModes.GameBackground, new ClickAction { ClientX = PatchX, ClientY = PatchY, HeldKeys = "SHIFT+CTRL" });
        Require(_events.Where(e => e.Button).ToArray() is
            [{ Message: NativeMethods.WmLButtonDown, Code: 13 }, { Message: NativeMethods.WmLButtonUp, Code: 12 }],
            "Posted click did not preserve MK_SHIFT and MK_CONTROL through button-up.");
        Require(_cover.Foreground && !_events.Any(e => e.Cover) && !Down(1) && Released &&
            NativeMethods.GetCursorPos(out var after) && SamePoint(before, after),
            "A background keyboard/mouse gesture changed foreground, cursor or global state.");
        Console.WriteLine("  Verified four key edges around one posted drag plus SHIFT+CTRL click flags on the private receiver.");
    }
}
