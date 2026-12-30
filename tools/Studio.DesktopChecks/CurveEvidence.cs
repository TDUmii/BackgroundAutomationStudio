using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;

namespace Studio.DesktopChecks;

/// <summary>Independent receiver-side checks. No calls to the production path interpolator.</summary>
internal static class CurveEvidence
{
    internal const int Duration = 2460;
    internal const int EndX = 406, EndY = 82;
    private const int FirstChange = 345, SecondChange = 1100;
    private readonly record struct Sample(int X, int Y, long Time);
    private static readonly Sample[] Route =
    [
        new(96, 110, 0), new(96, 236, 200), new(315, 236, 960), new(315, 82, 1700), new(EndX, EndY, Duration)
    ];

    internal static DragAction Fixture()
    {
        // Give each turn a 540 ms dwell. Even a 250 ms recording timer must witness the
        // stationary period, independently of Windows mouse-message coalescing.
        var parsed = new ScriptParser().Parse("""
            # WITH_KEYS UP
            # DRAG_POINT 200 96 236
            # DRAG_POINT 740 96 236
            # DRAG_POINT 960 315 236
            # DRAG_POINT 1500 315 236
            # DRAG_POINT 1700 315 82
            # DRAG_POINT 2240 315 82
            # DRAG_KEYS 345 UP+RIGHT
            # DRAG_KEYS 1100 UP
            DRAG 96 110 406 82 2460
            """);
        Require(parsed.IsValid && parsed.Actions is [DragAction { Waypoints.Count: 6, KeyChanges.Count: 2 }],
            "Timed drag fixture did not parse.");
        return (DragAction)parsed.Actions[0];
    }

    internal static string VerifyReceived(IReadOnlyList<Receipt> received, bool replay = false)
    {
        var relevant = received.Where(e => e.Button || e.DragMove || e.Arrow).ToArray();
        Require(relevant.All(e => !e.Cover), "A timed gesture reached the cover.");
        Require(relevant.Zip(relevant.Skip(1)).All(pair => pair.First.At <= pair.Second.At),
            "The gesture evidence is not in arrival order.");
        VerifyChord(relevant);
        var edges = relevant.Where(e => e.Button || e.Arrow && (e.KeyUp || !e.Previous)).ToArray();
        Require(edges is
        [
            { KeyDown: true, Code: 0x26 },
            { Message: NativeMethods.WmLButtonDown, Code: 1 },
            { KeyDown: true, Code: 0x27 },
            { KeyUp: true, Code: 0x27 },
            { Message: NativeMethods.WmLButtonUp, Code: 0 },
            { KeyUp: true, Code: 0x26 }
        ], "UP must span the full drag, with RIGHT pressed and released inside it.");
        var pointer = relevant.Where(e => e.DragMove || e.Button).ToArray();
        Require(pointer.Length >= 5 && pointer[0].Message == NativeMethods.WmLButtonDown &&
            pointer[^1].Message == NativeMethods.WmLButtonUp &&
            pointer[1..^1].All(e => e.DragMove && e.Code == 1),
            "Each intermediate point requires one uninterrupted left-button hold.");
        var zero = pointer[0].At;
        return VerifyRoute(pointer.Select(e => new Sample(e.X, e.Y, e.At - zero)).ToArray(),
            edges[2].At - zero, edges[3].At - zero, replay ? 370 : 325, recorded: false);
    }

    internal static string VerifyRecorded(DragAction drag)
    {
        Require(drag is { HeldKeys: "UP", KeyChanges: [{ Keys: "UP+RIGHT" }, { Keys: "UP" }], Waypoints.Count: >= 6 },
            "The recorded drag lost a corner, a dwell or a chord transition.");
        var samples = new List<Sample> { new(drag.StartX, drag.StartY, 0) };
        samples.AddRange(drag.Waypoints!.Select(p => new Sample(p.ClientX, p.ClientY, p.AtMilliseconds)));
        samples.Add(new(drag.EndX, drag.EndY, drag.Milliseconds));
        return VerifyRoute(samples, drag.KeyChanges![0].AtMilliseconds, drag.KeyChanges[1].AtMilliseconds, 395, recorded: true);
    }

    private static string VerifyRoute(IReadOnlyList<Sample> samples, long added, long removed, int minHold, bool recorded)
    {
        static bool At(Sample a, Sample b) => a.X == b.X && a.Y == b.Y;
        static bool Between(int value, int a, int b) => value >= Math.Min(a, b) && value <= Math.Max(a, b);
        Require(At(samples[0], Route[0]) && At(samples[^1], Route[^1]), "The timed drag endpoints changed.");
        Require(Math.Abs(samples[^1].Time - Duration) <= 325, "The total drag duration departed from the fixture.");
        Require(Math.Abs(added - FirstChange) <= 210 && Math.Abs(removed - SecondChange) <= 210 && added < removed,
            "RIGHT was not held at the expected times.");
        var index = 0;
        List<long> arrivals = [], holds = [];
        for (var target = 1; target < Route.Length; target++)
        {
            var last = samples[index];
            var destination = Route[target];
            while (!At(last, destination))
            {
                Require(++index < samples.Count, "The timed drag missed an exact corner.");
                var next = samples[index];
                Require(next.Time >= last.Time && (!recorded || next.Time > last.Time) &&
                    Between(next.X, last.X, destination.X) && Between(next.Y, last.Y, destination.Y),
                    $"The timed drag jumped, reversed or cut across leg {target} at {last.Time}..{next.Time} ms (recorded={recorded}).");
                last = next;
            }
            var arrival = last.Time;
            Require(Math.Abs(arrival - destination.Time) <= 230, $"The arrival time on leg {target} was outside tolerance.");
            while (index + 1 < samples.Count && At(samples[index + 1], destination)) index++;
            if (target == Route.Length - 1) break;
            Require(index + 1 < samples.Count, "The curve ended before leaving its last corner.");
            // A recording explicitly stores stationary samples. A live receiver sees
            // only the arrival followed by the first movement away from the corner.
            var departure = recorded ? samples[index].Time : samples[index + 1].Time;
            var dwell = departure - arrival;
            Require(dwell >= minHold && dwell <= 780, $"Corner {target} had an invalid dwell ({dwell} ms).");
            if (target == 1) Require(added >= arrival && added < samples[index + 1].Time,
                "RIGHT did not go down during the first turn.");
            if (target == 2) Require(removed >= arrival && removed < samples[index + 1].Time,
                "RIGHT did not come up during the second turn.");
            arrivals.Add(arrival);
            holds.Add(dwell);
        }
        Require(index == samples.Count - 1, "The timed drag moved after its final endpoint.");
        return $"samples={samples.Count} corners_ms=[{string.Join(",", arrivals)}] holds_ms=[{string.Join(",", holds)}] " +
            $"right_ms=[{added},{removed}] duration_ms={samples[^1].Time}";
    }

    internal static void SelfTest(Action<Action> reject)
    {
        static Receipt Move(int x, int y, long at, int message = 0x200) =>
            new(false, message, message == 0x202 ? 0 : 1, ((long)y << 16) | (ushort)x, at);
        Receipt[] trace =
        [
            new(false, 0x100, 0x26, 0x01480001, 40),
            Move(96, 110, 100, 0x201), Move(96, 236, 300),
            new(false, 0x100, 0x27, 0x014D0001, 445),
            Move(137, 236, 880), Move(315, 236, 1060),
            new(false, 0x101, 0x27, 0xC14D0001, 1200),
            Move(315, 224, 1650), Move(315, 82, 1800), Move(326, 82, 2360),
            Move(EndX, EndY, 2560, 0x202), new(false, 0x101, 0x26, 0xC1480001, 2580)
        ];
        _ = VerifyReceived(trace);
        _ = VerifyRecorded(Fixture());
        void RejectAt(int at, Receipt invalid)
        {
            var damaged = trace.ToArray();
            damaged[at] = invalid;
            reject(() => VerifyReceived(damaged));
        }
        RejectAt(2, Move(96, 235, 300));
        RejectAt(4, trace[4] with { At = 580 });
        RejectAt(5, trace[5] with { Cover = true });
        RejectAt(6, trace[6] with { At = 1550 });
        RejectAt(7, trace[7] with { Code = 0 });
        RejectAt(8, Move(310, 82, 1800));
        RejectAt(10, Move(EndX - 1, EndY, 2560, 0x202));
        reject(() => VerifyReceived(trace[..^1]));
        reject(() => VerifyReceived([.. trace, Move(EndX, EndY, 2600)]));
        var damagedRow = Fixture();
        damagedRow.Waypoints = damagedRow.Waypoints!.Where((_, i) => i != 1).ToArray();
        reject(() => VerifyRecorded(damagedRow));
    }
}
