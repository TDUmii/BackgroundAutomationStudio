namespace BackgroundAutomationStudio.Practice;

internal enum PracticeStage { Cable, Route, Beacon, Complete }

internal readonly record struct PracticePoint(double X, double Y)
{
    internal bool Near(PracticePoint point, double radius) =>
        Math.Pow(X - point.X, 2) + Math.Pow(Y - point.Y, 2) <= radius * radius;
}

/// <summary>All scene coordinates, hit targets and project actions share this client space.</summary>
internal sealed class PracticeRoom
{
    internal const int Width = 720, Height = 448;
    internal const int RideMilliseconds = 1450;
    internal const string Ready = "#68A5FF", Green = "#46E6A1", Amber = "#FFB53E";
    internal static readonly PracticePoint Signal = new(617, 138), Lamp = new(618, 288);
    internal static readonly IReadOnlyList<PracticePoint> Route = Array.AsReadOnly<PracticePoint>(
        [new(93, 293), new(238, 242), new(384, 308), new(523, 251)]);

    internal PracticeStage Stage { get; private set; }
    internal double Progress { get; private set; }
    internal bool Driving { get; private set; }
    internal bool Dragging { get; private set; }
    internal bool Pressed { get; private set; }
    internal bool PointerDrive { get; private set; }
    internal int Checkpoint { get; private set; }
    internal bool Retry { get; private set; }
    internal PracticePoint Cell { get; private set; } = Route[0];
    internal bool Active => Driving || Dragging || Pressed;

    internal static bool TryPoint(int x, int y, int width, int height, out PracticePoint point)
    {
        point = default;
        if (width is <= 0 or > 32767 || height is <= 0 or > 32767 ||
            x < 0 || x >= width || y < 0 || y >= height) return false;
        point = new PracticePoint(x * (double)Width / width, y * (double)Height / height);
        return true;
    }

    internal void Reset()
    {
        Stop();
        Stage = PracticeStage.Cable;
        Progress = 0;
        Checkpoint = 0;
        Cell = Route[0];
        Retry = false;
    }

    internal void Stop()
    {
        Driving = PointerDrive = Pressed = Dragging = false;
        if (Stage != PracticeStage.Route) return;
        Retry |= Checkpoint > 0 || Cell != Route[0];
        Checkpoint = 0;
        Cell = Route[0];
    }

    internal void StartDrive(bool pointer = false)
    {
        if (Active || Stage != PracticeStage.Cable) return;
        Driving = true;
        PointerDrive = pointer;
    }

    internal void Advance(double milliseconds)
    {
        if (!Driving || !double.IsFinite(milliseconds) || milliseconds <= 0) return;
        // A delayed UI tick must not simulate time suspended in another application.
        Progress = Math.Min(1, Progress + Math.Min(milliseconds, 100) / RideMilliseconds);
        if (Progress < 1 - 1e-9) return;
        Progress = 1;
        Driving = PointerDrive = false;
        Stage = PracticeStage.Route;
    }

    internal void Press(PracticePoint point)
    {
        if (Active) return;
        if (Stage == PracticeStage.Cable && point.Near(new PracticePoint(98 + 445 * Progress, 167), 39))
            StartDrive(pointer: true);
        else if (Stage == PracticeStage.Route && point.Near(Route[0], 25))
        {
            Checkpoint = 0;
            Retry = false;
            Dragging = true;
            Cell = Route[0];
        }
        else if (Stage == PracticeStage.Beacon && point.Near(Lamp, 28)) Pressed = true;
    }

    internal void Move(PracticePoint point)
    {
        if (!Dragging) return;
        Cell = point;
        if (Checkpoint + 1 < Route.Count && point.Near(Route[Checkpoint + 1], 24)) Checkpoint++;
    }

    internal void Release(PracticePoint point)
    {
        if (PointerDrive) { Stop(); return; }
        if (Dragging)
        {
            Move(point);
            Dragging = false;
            if (Checkpoint == Route.Count - 1 && point.Near(Route[^1], 26))
            {
                Cell = Route[^1];
                Stage = PracticeStage.Beacon;
            }
            else { Stop(); Retry = true; }
        }
        else if (Pressed)
        {
            Pressed = false;
            if (point.Near(Lamp, 28)) Stage = PracticeStage.Complete;
        }
    }

    internal void KeyboardStep()
    {
        if (Stage != PracticeStage.Route || Active) return;
        Retry = false;
        Cell = Route[++Checkpoint];
        if (Checkpoint == Route.Count - 1) Stage = PracticeStage.Beacon;
    }

    internal void Light()
    {
        if (Stage == PracticeStage.Beacon && !Active) Stage = PracticeStage.Complete;
    }
}
