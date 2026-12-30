using BackgroundAutomationStudio.Models;
using static Studio.DesktopChecks.Evidence;

namespace Studio.DesktopChecks;

/// <summary>Only the receiver's window procedure changes the cue. Publish new phases after WM_PAINT.</summary>
internal sealed class VisualCue(bool reveal)
{
    private int _mask, _phase, _prints;
    internal int Phase => Volatile.Read(ref _phase); // 0 idle, 1 held, 2 released
    internal int Presses { get; private set; }
    internal int Releases { get; private set; }
    internal int Prints => Volatile.Read(ref _prints);
    internal bool Clear => _mask == 0;
    internal bool Visible => (_mask == 3) == reveal;
    internal void RecordPrint() => Interlocked.Increment(ref _prints);
    internal void Painted() => Volatile.Write(ref _phase, _mask == 3 ? 1 : Presses == 0 ? 0 : 2);

    internal bool Receive(Receipt edge)
    {
        if (edge.Cover || !edge.Arrow) return false;
        var bit = edge.Code == 0x26 ? 1 : 2;
        var before = _mask;
        _mask = edge.KeyDown ? _mask | bit : _mask & ~bit;
        if ((_mask == 3) == (before == 3)) return false;
        if (_mask == 3) Presses++;
        else Releases++;
        return true;
    }
}

internal enum VisualCase
{
    Satisfied, ColorAppear, ImageAppear, ColorDisappear, ImageDisappear,
    Timeout, Cancel, Pause, Stop, Blur, Resize
}

internal readonly record struct VisualScan(bool Image, bool Found, int Phase, bool PhysicalHeld, bool PhysicalClear);

internal static class VisualKeyEvidence
{
    internal static bool Interrupt(VisualCase test) => test is VisualCase.Cancel or VisualCase.Pause or
        VisualCase.Stop or VisualCase.Blur or VisualCase.Resize;
    internal static bool Complete(VisualCase test) => !Interrupt(test) && test != VisualCase.Timeout;
    internal static bool Image(VisualCase test) => test is VisualCase.ImageAppear or VisualCase.ImageDisappear or
        VisualCase.Cancel or VisualCase.Stop;
    internal static bool Disappear(VisualCase test) => test is VisualCase.ImageDisappear or VisualCase.ColorDisappear;

    internal static void Verify(VisualCase test, bool covered, IReadOnlyList<Receipt> events,
        VisualCue cue, IReadOnlyList<VisualScan> scans, int started, bool later)
    {
        Require(cue.Prints == 0, "The receiver was asked to print. A fallback cannot prove a covered WGC match.");
        Require(started == (test == VisualCase.Satisfied ? 4 : 1) && later == Complete(test),
            "The workflow skipped a visual row or advanced after interruption.");
        Require(scans.Count > 0 && scans.All(s => s.Phase is 0 or 1 &&
            (!covered && s.Phase == 1 ? s.PhysicalHeld && !s.PhysicalClear : s.PhysicalClear && !s.PhysicalHeld)),
            "A scan observed an unexpected keyboard state or ran after release.");
        if (test == VisualCase.Satisfied)
        {
            Require(events.Count == 0 && cue is { Presses: 0, Releases: 0, Phase: 0, Clear: true } &&
                scans.Select(s => (s.Image, s.Found, s.Phase)).SequenceEqual(
                    [(false, true, 0), (true, true, 0), (false, false, 0), (true, false, 0)]),
                "A satisfied APPEAR/DISAPPEAR wait did not finish on its initial frame without input.");
            return;
        }

        Require(events.All(e => e.Arrow && (!e.Cover || test == VisualCase.Blur && e.KeyUp)) && cue.Presses == 1,
            "Expected only one receiver-side UP+RIGHT gesture.");
        VerifyChord(events, allowCoverRelease: test == VisualCase.Blur);
        if (test != VisualCase.Blur)
            Require(cue is { Clear: true, Releases: 1, Phase: 2 }, "The receiver did not repaint and return to idle on key-up.");
        // Under blur Windows can deliver an up to the newly active private cover.
        // VerifyChord still requires both releases, in reverse order, with valid scans.
        var initial = Disappear(test);
        var final = test == VisualCase.Timeout ? initial : !initial;
        Require(scans.Count >= 2 && scans[0].Phase == 0 && scans[0].Found == initial &&
            scans.All(s => s.Image == Image(test)) && scans.Skip(1).All(s => s.Phase == 1) &&
            scans.Take(scans.Count - 1).All(s => s.Found == initial) && scans[^1].Found == final,
            "Missing valid precheck, receiver-held scan or expected visual transition.");
    }

    internal static void SelfTest(Receipt[] chord, Action<Action> reject)
    {
        var cue = new VisualCue(true);
        Require(!cue.Visible && !cue.Receive(chord[0]) && !cue.Visible, "A partial chord lit the cue.");
        Require(!cue.Receive(chord[1] with { Cover = true }) && cue.Receive(chord[1]) && cue.Visible,
            "Only the original receiver may light the cue.");
        Require(cue.Phase == 0, "Unpainted cue was published.");
        cue.Painted();
        Require(cue.Phase == 1 && !cue.Receive(chord[1]) && cue.Presses == 1, "Repeats must not redraw a cue.");
        Require(cue.Receive(chord[2]) && !cue.Visible && !cue.Receive(chord[3]) && cue.Clear, "Missing receiver reset.");
        cue.Painted();

        VisualScan idle = new(false, false, 0, false, true);
        VisualScan held = new(false, true, 1, true, false);
        VisualScan posted = new(false, true, 1, false, true);
        Verify(VisualCase.ColorAppear, false, chord, cue, [idle, held], 1, true);
        Verify(VisualCase.ColorAppear, true, chord, cue, [idle, posted], 1, true);
        Verify(VisualCase.ImageDisappear, true, chord, cue,
            [idle with { Image = true, Found = true }, posted with { Image = true, Found = false }], 1, true);
        Verify(VisualCase.Timeout, false, chord, cue, [idle, held with { Found = false }], 1, false);
        Verify(VisualCase.Cancel, true, chord, cue, [idle with { Image = true }, posted with { Image = true }], 1, false);
        var idleCue = new VisualCue(false);
        VisualScan[] prechecks = [idle with { Found = true }, idle with { Found = true, Image = true }, idle, idle with { Image = true }];
        Verify(VisualCase.Satisfied, false, [], idleCue, prechecks, 4, true);
        reject(() => Verify(VisualCase.Satisfied, true, chord, idleCue, prechecks, 4, true));
        reject(() => Verify(VisualCase.Satisfied, true, [], idleCue, prechecks[..3], 4, true));
        reject(() => Verify(VisualCase.ColorAppear, true, chord, cue, [idle, held], 1, true));
        reject(() => Verify(VisualCase.ColorAppear, false, chord, cue, [idle, posted], 1, true));
        reject(() => Verify(VisualCase.ColorAppear, false, chord, cue, [held], 1, true));
        reject(() => Verify(VisualCase.ColorAppear, false, chord, cue, [idle, held with { Phase = 2 }], 1, true));
        reject(() => Verify(VisualCase.ColorAppear, false, chord, cue, [idle, held with { Found = false }], 1, true));
        reject(() => Verify(VisualCase.Timeout, false, chord, cue, [idle, held with { Found = false }], 1, true));
        reject(() => Verify(VisualCase.Pause, true, chord[..3], cue, [idle, posted], 1, false));
        reject(() => Verify(VisualCase.Resize, true, [.. chord, new(false, 0x100, 0x25, 0)], cue, [idle, posted], 1, false));
        reject(() => Verify(VisualCase.Cancel, true, [.. chord, chord[0] with { Cover = true, Flags = 0x41480001 }],
            cue, [idle with { Image = true }, posted with { Image = true }], 1, false));
        cue.RecordPrint();
        reject(() => Verify(VisualCase.ColorAppear, true, chord, cue, [idle, posted], 1, true));

        // These bytes exercise the inline Base64 grammar only. No decoding, captures
        // or native calls are required to round-trip each live workflow in this mode.
        foreach (var test in Enum.GetValues<VisualCase>())
        {
            var rows = LiveChecks.VisualScript(test, [1, 2, 3]);
            Require(rows[^1] is WaitAction { Milliseconds: 30 } &&
                rows.Count == (test == VisualCase.Satisfied ? 5 : 2) &&
                rows.SkipLast(1).All(row => row is IVisualKeyWait { HoldKeys: Chord, PollIntervalMilliseconds: 180 }),
                "The visual fixture lost a wait, chord or trailing marker.");
            if (test == VisualCase.Satisfied) continue;
            Require((rows[0] is WaitForImageAction) == Image(test) &&
                ((IVisualKeyWait)rows[0]).WaitForDisappear == Disappear(test), "Wrong kind of visual wait.");
        }
        Console.WriteLine("PASS verifier   visual-key cues, late results, capture fallback, release and script fixtures");
    }
}
