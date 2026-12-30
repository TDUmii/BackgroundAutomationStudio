namespace BackgroundAutomationStudio.Services;

/// <summary>Only the target's foreground status matters, never the identity of another application.</summary>
internal readonly record struct VisualConfirmationContext(int PauseEpoch, int ReadinessEpoch,
    bool Foreground, (int Width, int Height) Client);

/// <summary>One visual action. Retain only numeric evidence, never captured surfaces or a click to replay.</summary>
internal sealed class VisualConfirmationTracker
{
    private const int CenterTolerance = 4;
    private readonly int _required;
    private readonly bool _disappear, _stableCenter;
    private VisualConfirmationContext? _context;
    private (int Width, int Height)? _frameSize;
    private long? _lastTimestamp;
    private (int X, int Y) _anchor;

    internal VisualConfirmationTracker(int required, bool disappear, bool stableCenter)
    {
        if (required is < 1 or > VisualConfirmation.Maximum) throw new ArgumentOutOfRangeException(nameof(required));
        _required = required;
        _disappear = disappear;
        _stableCenter = stableCenter && !disappear;
    }

    internal int Current { get; private set; }
    internal int Best { get; private set; }
    internal void Reset(VisualWaitEvidence? evidence = null)
    {
        Current = 0;
        evidence?.Observe(null);
    }

    internal bool Changed(VisualConfirmationContext? context) => Current > 0 && context != _context;

    internal bool Observe(VisualMatchResult? match, VisualConfirmationContext? context, VisualWaitEvidence? evidence = null)
    {
        if (match == null)
        {
            Reset(evidence);
            return false;
        }

        (int Width, int Height)? size = null;
        if (match.SourceFrame is { } frame)
        {
            // Count a fresh observation only once. ReadyAt is local pixel availability,
            // not proof that the game's underlying composition surface was updated.
            size = (frame.Width, frame.Height);
            if (_lastTimestamp >= frame.ReadyAt || context is { } state && state.Client != size)
            {
                Reset(evidence);
                return false;
            }
            _lastTimestamp = frame.ReadyAt;
        }
        evidence?.Observe(match);
        if (match.Found == _disappear)
        {
            Reset();
            return false;
        }

        // Compare to the first qualifying center, not the preceding center. Otherwise
        // a continuously moving button can pass by drifting a few pixels on each scan.
        if (Current == 0 || Changed(context) || size != _frameSize ||
            _stableCenter && (Math.Abs((long)match.CenterX - _anchor.X) > CenterTolerance ||
                              Math.Abs((long)match.CenterY - _anchor.Y) > CenterTolerance))
        {
            _context = context;
            _frameSize = size;
            _anchor = (match.CenterX, match.CenterY);
            Current = 0;
        }
        Current++;
        Best = Math.Max(Best, Current);
        return Current >= _required;
    }

    internal string Explain(string message, string? language = null) =>
        (language ?? LocalizationService.Language) == "vi"
            ? $"{message} Chuỗi xác nhận dài nhất đạt {Best}/{_required} lần quét liên tiếp."
            : $"{message} Longest sequence of matching scans was {Best}/{_required}.";
}
