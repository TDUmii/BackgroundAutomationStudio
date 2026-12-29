using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>One recording session. All timestamps are monotonic milliseconds since Start.</summary>
internal sealed class RecorderTimeline
{
    private readonly WindowTarget _reference;
    private readonly RecorderKeyboard _keyboard;
    private readonly bool _game;
    private readonly RecorderMetrics _metrics;
    private readonly Action<AutomationAction>? _onRecorded;
    private readonly List<AutomationAction> _steps = [];
    private readonly int _maxActions;
    private long _excluded;
    private long _blurredAt;
    private long _lastEnd;
    private long? _lastMoveAt;
    private POINT _lastMove;
    private PointerSample? _press;
    private PointerSample? _click;
    private bool _finished;
    private bool _ignoreDragUntilRelease;

    internal bool Focused { get; private set; }
    internal bool IncludeMoves { get; }
    internal bool TrackingDrag => _press != null;
    internal bool Full { get; private set; }

    internal RecorderTimeline(string mode, bool includeMoves, WindowTarget? reference, AppSettings settings,
        RecorderMetrics metrics, Action<AutomationAction>? onRecorded = null, int maxActions = ProjectIntegrity.MaximumActions)
    {
        _game = PlaybackModes.IsGame(mode);
        IncludeMoves = mode == PlaybackModes.GameForeground && includeMoves;
        _metrics = metrics;
        _onRecorded = onRecorded;
        _maxActions = maxActions;
        _reference = new WindowTarget
        {
            ScaleToClient = reference?.ScaleToClient == true,
            ReferenceClientWidth = reference?.ReferenceClientWidth ?? 0,
            ReferenceClientHeight = reference?.ReferenceClientHeight ?? 0
        };
        if (_reference.ScaleToClient && !_reference.HasReferenceSize)
            throw new InvalidOperationException(LocalizationService.Language == "vi"
                ? "Hãy chọn lại cửa sổ để ghi nhận kích thước gốc trước khi ghi."
                : "Reselect the window to capture a valid reference size before recording.");
        _keyboard = new RecorderKeyboard(_game, settings, (action, start, end) => Commit(action, start, end));
    }

    public long ActiveTime(long elapsed) => Math.Max(0, (Focused ? elapsed : _blurredAt) - _excluded);

    public void Focus(bool focused, long elapsed)
    {
        if (_finished || Focused == focused) return;
        if (focused)
        {
            // Exclude time in another application, including the time before first activation.
            _excluded += Math.Max(0, elapsed - _blurredAt);
            Focused = true;
        }
        else
        {
            var now = ActiveTime(elapsed);
            Focused = false;
            _blurredAt = elapsed;
            FinishPending(now, true);
        }
    }

    internal void IgnoreHeldKey(int key) => _keyboard.IgnoreHeldKey(key);

    public void Tick(long elapsed)
    {
        if (!_finished && Focused && _click is { } click && _press == null
            && ActiveTime(elapsed) - click.At > _metrics.DoubleClickTime)
            FlushClick();
    }

    public void Key(int vk, bool down, long elapsed, Func<bool, string>? translate = null)
    {
        if (_finished || Full || !Focused) return;
        FlushClick();
        _keyboard.Handle(vk, down, ActiveTime(elapsed), translate);
    }

    public void Mouse(int message, POINT? client, int width, int height, int wheelDelta, long elapsed)
    {
        if (_finished || Full || !Focused) return;
        if (message == NativeMethods.WmLButtonDown) _ignoreDragUntilRelease = false;
        if (_ignoreDragUntilRelease && message == NativeMethods.WmMouseMove) return;
        if (message == NativeMethods.WmLButtonUp) _ignoreDragUntilRelease = false;
        if (client is not { } point || !Inside(point, width, height))
        {
            // Never clamp clicks on the title bar, an occluder or another monitor onto an edge.
            if (message == NativeMethods.WmLButtonDown || message == NativeMethods.WmMouseMove && _press != null)
                _ignoreDragUntilRelease = true;
            if (message is NativeMethods.WmLButtonDown or NativeMethods.WmLButtonUp or NativeMethods.WmMouseMove)
                _press = null;
            return;
        }
        var now = ActiveTime(elapsed);
        var mapped = ClientGeometry.ToReference(point, _reference, width, height);
        var sample = new PointerSample(mapped, point, width, height, now, now);
        switch (message)
        {
            case NativeMethods.WmMouseMove:
                if (!IncludeMoves || _press != null ||
                    !RecorderService.ShouldCapturePointerMove(_lastMoveAt, _lastMove, now, mapped)) return;
                if (_click is { } click && now - click.At <= _metrics.DoubleClickTime &&
                    !click.MovedBeyond(sample, _metrics.DoubleClickX, _metrics.DoubleClickY)) return;
                FlushClick();
                _keyboard.BeforePointer(now);
                Commit(new MovePointerAction { ClientX = mapped.X, ClientY = mapped.Y }, now, now, inlineDelay: true);
                _lastMove = mapped;
                _lastMoveAt = now;
                break;
            case NativeMethods.WmMouseWheel when wheelDelta != 0:
                FlushClick();
                _keyboard.BeforePointer(now);
                Commit(new ScrollAction { ClientX = mapped.X, ClientY = mapped.Y, Delta = wheelDelta }, now, now);
                break;
            case NativeMethods.WmRButtonDown:
                FlushClick();
                _keyboard.BeforePointer(now);
                Commit(new RightClickAction { ClientX = mapped.X, ClientY = mapped.Y }, now, now);
                break;
            case NativeMethods.WmLButtonDown:
                _keyboard.BeforePointer(now);
                if (_game) _press = sample;
                else CompleteClick(sample);
                break;
            case NativeMethods.WmLButtonUp when _game && _press is { } start:
                _press = null;
                if (start.MovedBeyond(sample, _metrics.DragX, _metrics.DragY))
                {
                    FlushClick();
                    var drag = new DragAction
                    {
                        StartX = start.Mapped.X, StartY = start.Mapped.Y, EndX = mapped.X, EndY = mapped.Y,
                        Milliseconds = (int)Math.Clamp(now - start.At, 1, int.MaxValue)
                    };
                    Commit(drag, start.At, now);
                    _keyboard.AfterPointer(now);
                }
                else CompleteClick(start with { ReleasedAt = now });
                break;
        }
    }

    internal static bool Inside(POINT point, int width, int height) =>
        point.X >= 0 && point.Y >= 0 && point.X < width && point.Y < height;

    private void CompleteClick(PointerSample sample)
    {
        if (_click is { } previous && sample.At - previous.At <= _metrics.DoubleClickTime
            && !previous.MovedBeyond(sample, _metrics.DoubleClickX, _metrics.DoubleClickY))
        {
            _click = null;
            Commit(new DoubleClickAction { ClientX = sample.Mapped.X, ClientY = sample.Mapped.Y }, previous.At, sample.ReleasedAt);
            return;
        }
        FlushClick();
        _click = sample;
    }

    private void FlushClick()
    {
        if (_click is not { } click) return;
        _click = null;
        Commit(new ClickAction { ClientX = click.Mapped.X, ClientY = click.Mapped.Y }, click.At, click.ReleasedAt);
    }

    private void FinishPending(long now, bool lostFocus)
    {
        FlushClick();
        _keyboard.Finish(now, lostFocus);
        _lastMoveAt = null;
        _press = null;
        _ignoreDragUntilRelease = false;
    }

    public void Finish(long elapsed)
    {
        if (_finished) return;
        if (Focused) FinishPending(ActiveTime(elapsed), false);
        _blurredAt = elapsed;
        Focused = false;
        _finished = true;
    }

    public IReadOnlyList<AutomationAction> TakeSteps()
    {
        if (!_finished) throw new InvalidOperationException("Finish recording before reading its result.");
        var actions = _steps.ToArray();
        _steps.Clear();
        return actions;
    }

    public void KeepCompletedSteps()
    {
        _finished = true;
        Focused = false;
        // Wait steps are added only as a prefix to an accepted recording action.
        if (_steps.Count > 0 && _steps[^1] is WaitAction) _steps.RemoveAt(_steps.Count - 1);
    }

    private void Commit(AutomationAction action, long start, long end, bool inlineDelay = false)
    {
        if (Full) return;
        var delay = _steps.Count == 0 ? 0 : (int)Math.Clamp(start - _lastEnd, 0, int.MaxValue);
        if (inlineDelay) action.DelayBefore = delay;
        var emitWait = !inlineDelay && delay > 0;
        if (action is KeyHoldAction { ContinueKeys: true } hold &&
            (delay != 0 || _steps.Count == 0 || _steps[^1] is not KeyHoldAction))
            hold.ContinueKeys = false;
        if (_steps.Count > _maxActions - (emitWait ? 2 : 1))
        {
            Full = true;
            return;
        }
        if (emitWait) Add(new WaitAction { Milliseconds = delay });
        Add(action);
        _lastEnd = Math.Max(_lastEnd, end);
        Full = _steps.Count >= _maxActions;
    }

    private void Add(AutomationAction action)
    {
        _steps.Add(action);
        _onRecorded?.Invoke(action);
    }

    private readonly record struct PointerSample(POINT Mapped, POINT Live, int Width, int Height, long At, long ReleasedAt)
    {
        internal bool MovedBeyond(PointerSample other, int thresholdX, int thresholdY)
        {
            var resized = Width != other.Width || Height != other.Height;
            var first = resized ? Mapped : Live;
            var last = resized ? other.Mapped : other.Live;
            return Math.Abs(first.X - last.X) >= thresholdX || Math.Abs(first.Y - last.Y) >= thresholdY;
        }
    }
}

internal readonly record struct RecorderMetrics(int DoubleClickTime, int DoubleClickX, int DoubleClickY, int DragX, int DragY)
{
    public static RecorderMetrics Read() => new((int)NativeMethods.GetDoubleClickTime(),
        Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SmCxDoubleclk) / 2),
        Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SmCyDoubleclk) / 2),
        Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SmCxDrag)),
        Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SmCyDrag)));
}
