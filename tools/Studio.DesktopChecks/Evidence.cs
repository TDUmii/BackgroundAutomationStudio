using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace Studio.DesktopChecks;

/// <summary>Only messages received by our own two window procedures are observed.</summary>
internal readonly record struct Receipt(bool Cover, int Message, int Code, long Flags, long At = 0)
{
    public bool KeyDown => Message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
    public bool KeyUp => Message is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp;
    public bool Arrow => (KeyDown || KeyUp) && Code is 0x26 or 0x27;
    public bool IsCharacter => Message == NativeMethods.WmChar;
    public bool Button => Message is NativeMethods.WmLButtonDown or NativeMethods.WmLButtonUp;
    public bool DragMove => Message == NativeMethods.WmMouseMove;
    public int Scan => (int)((Flags >> 16) & 255);
    public bool Extended => (Flags & (1L << 24)) != 0;
    public bool Previous => (Flags & (1L << 30)) != 0;
    public bool Transition => (Flags & (1L << 31)) != 0;
    public int X => (short)Flags;
    public int Y => (short)(Flags >> 16);
}

internal static class Evidence
{
    public const string Typed = "9Ấ雪";
    public const string Chord = "UP+RIGHT";

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void VerifyChord(IEnumerable<Receipt> events, int pairs = 1, bool allowCoverRelease = false)
    {
        var edges = events.Where(e => e.Arrow && (e.KeyUp || !e.Previous)).ToArray();
        Require(edges.Length == 4 * pairs, $"Expected {4 * pairs} chord edges, observed {edges.Length}.");
        // Fixed expected physical arrow scans are independent of the dispatch implementation.
        for (var i = 0; i < edges.Length; i++)
        {
            var edge = edges[i];
            var up = i % 4 >= 2;
            var vertical = i % 4 is 0 or 3;
            Require(edge.Code == (vertical ? 0x26 : 0x27) && edge.KeyUp == up,
                $"Wrong chord order at edge {i + 1}. Expect UP down, RIGHT down, RIGHT up, UP up.");
            Require(edge.Scan == (vertical ? 0x48 : 0x4D) && edge.Extended && edge.Previous == up && edge.Transition == up,
                $"Edge {i + 1} had scan 0x{edge.Scan:X2}, extended={edge.Extended}, previous={edge.Previous}, transition={edge.Transition}.");
            Require(!edge.Cover || (allowCoverRelease && up), "A chord press escaped the target.");
        }
    }

    public static void VerifyText(IEnumerable<Receipt> events)
    {
        var text = new string(events.Where(e => e.IsCharacter && !e.Cover).Select(e => (char)e.Code).ToArray());
        Require(text == Typed, $"WM_CHAR {TextProof(events)}.");
        Require(!events.Any(e => e.IsCharacter && e.Cover), "Text reached the cover.");
    }

    public static string TextProof(IEnumerable<Receipt> events)
    {
        static string Units(IEnumerable<int> units) => string.Join(' ', units.Select(c => $"U+{c:X4}"));
        var received = events.Where(e => e.IsCharacter && !e.Cover).Select(e => e.Code).ToArray();
        // Only expose the three test code units from the private receiver. Discard unexpected
        // typing, interrupted sequences and all data from the foreground guard.
        var synthetic = received.Length == Typed.Length && !events.Any(e => e.KeyDown && !e.Arrow && e.Code != 0xE7);
        var observed = synthetic ? Units(received) : $"{received.Length} units (redacted)";
        return $"expected=[{Units(Typed.Select(c => (int)c))}] observed=[{observed}]";
    }

    public static void VerifyClicks(IEnumerable<Receipt> events, params (int X, int Y)[] centers)
    {
        var buttons = events.Where(e => e.Button).ToArray();
        Require(buttons.Length == centers.Length * 2, $"Expected {centers.Length * 2} mouse edges, received {buttons.Length}.");
        for (var i = 0; i < buttons.Length; i++)
        {
            var message = buttons[i];
            var point = centers[i / 2];
            Require(!message.Cover && message.Message == (i % 2 == 0 ? NativeMethods.WmLButtonDown : NativeMethods.WmLButtonUp),
                "A click went to the wrong window or had unbalanced transitions.");
            Require(Math.Abs(message.X - point.X) <= 1 && Math.Abs(message.Y - point.Y) <= 1,
                $"Click at ({message.X},{message.Y}) missed expected ({point.X},{point.Y}).");
        }
    }

    public static void SelfTest()
    {
        static void Reject(Action verify)
        {
            try { verify(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("The verifier accepted corrupted evidence.");
        }

        Require(GameInputDispatcher.ResolveChord(Chord).SequenceEqual(new ushort[] { 0x26, 0x27 }), "Unexpected key vocabulary.");
        Receipt[] chord =
        [
            new(false, 0x100, 0x26, 0x01480001), new(false, 0x100, 0x27, 0x014D0001),
            new(false, 0x101, 0x27, 0xC14D0001), new(false, 0x101, 0x26, 0xC1480001)
        ];
        VerifyChord(chord);
        Reject(() => VerifyChord(chord[..3]));
        Reject(() => VerifyChord([chord[0], chord[2], chord[1], chord[3]]));
        Reject(() => VerifyChord([chord[0] with { Flags = 0x00480001 }, .. chord[1..]]));
        Reject(() => VerifyChord([chord[0] with { Cover = true }, .. chord[1..]]));
        Reject(() => VerifyChord([.. chord[..3], chord[3] with { Flags = 0x81480001 }]));
        VerifyChord([.. chord[..3], chord[3] with { Cover = true }, .. chord], 2, true);
        var typed = Typed.Select(ch => new Receipt(false, NativeMethods.WmChar, ch, 0)).ToArray();
        VerifyText(typed);
        Reject(() => VerifyText(typed[..^1]));
        Reject(() => VerifyText([typed[0], typed[1] with { Code = '?' }, typed[2]]));
        Require(TextProof(typed).Contains("U+1EA4 U+96EA"), "Expected precomposed Vietnamese and CJK code units.");
        Require(TextProof([.. typed, new(false, NativeMethods.WmKeyDown, 0x41, 0)]).Contains("redacted"),
            "Unrelated keyboard data must be redacted.");
        Receipt[] clicks = [new(false, 0x201, 1, 0x00700121), new(false, 0x202, 0, 0x00700121)];
        VerifyClicks(clicks, (289, 112));
        Reject(() => VerifyClicks(clicks, (112, 289)));
        Reject(() => VerifyClicks([clicks[0] with { Cover = true }, clicks[1]], (289, 112)));
        CurveEvidence.SelfTest(Reject);
        VisualKeyEvidence.SelfTest(chord, Reject);
        Console.WriteLine("PASS verifier   chord order, scan bits, Unicode, destination, click coordinates and timed drag evidence");
    }
}
