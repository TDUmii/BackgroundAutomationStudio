using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;

namespace BackgroundAutomationStudio.Practice;

/// <summary>The only special launch mode is a passive, local training window. It cannot load a
/// project, send input or choose a target. Its controller must still be this exact live process.</summary>
internal sealed record PracticeActivation(Guid Session, int ParentId, long StartedUtc, bool Vietnamese)
{
    internal const string Flag = "--practice-room";
    internal const string QuietFlag = "--practice-room-quiet";
    internal bool Quiet { get; init; }
    internal string Id => Session.ToString("N");

    internal static PracticeActivation? Parse(IReadOnlyList<string> args)
    {
        if (args.Count != 5 || args[0] is not (Flag or QuietFlag) || args[1].Length != 32 ||
            !Guid.TryParseExact(args[1], "N", out var session) || session == Guid.Empty ||
            !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            pid <= 0 || pid == Environment.ProcessId ||
            !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > DateTime.MaxValue.Ticks || args[4] is not ("vi" or "en")) return null;
        return new(session, pid, ticks, args[4] == "vi") { Quiet = args[0] == QuietFlag };
    }

    internal static PracticeActivation Create(bool vietnamese)
    {
        using var parent = Process.GetCurrentProcess();
        return new(Guid.NewGuid(), parent.Id, parent.StartTime.ToUniversalTime().Ticks, vietnamese);
    }

    internal string[] Arguments() =>
        [Quiet ? QuietFlag : Flag, Id, ParentId.ToString(CultureInfo.InvariantCulture), StartedUtc.ToString(CultureInfo.InvariantCulture),
            Vietnamese ? "vi" : "en"];

    internal bool Matches(Process candidate)
    {
        try
        {
            return candidate.Id == ParentId && !candidate.HasExited &&
                candidate.StartTime.ToUniversalTime().Ticks == StartedUtc;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    internal PracticeRoomWindow? Open()
    {
        Process parent;
        try { parent = Process.GetProcessById(ParentId); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
        if (!Matches(parent)) { parent.Dispose(); return null; }
        try
        {
            var room = new PracticeRoomWindow(Vietnamese, Id);
            if (Quiet) room.PrepareQuietRoom(Id, ParentId);
            var guard = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            guard.Tick += CheckController;
            room.Closed += (_, _) =>
            {
                guard.Stop();
                guard.Tick -= CheckController;
                parent.Dispose();
            };
            guard.Start();
            return room;

            void CheckController(object? sender, EventArgs args)
            {
                if (!Matches(parent)) room.Close();
            }
        }
        catch { parent.Dispose(); throw; }
    }
}
