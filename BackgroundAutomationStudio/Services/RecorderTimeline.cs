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
    private readonly RecorderPointerKeys _duringPress = new();
    private readonly int _maxActions;
    private int _keyChangeCost;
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
        _keyboard = new RecorderKeyboard(_game, settings, (action, start, end) =>
        {
            if (_press == null) Commit(action, start, end);
            else if (_duringPress.Count < _maxActions - _steps.Count - _keyChangeCost) _duringPress.Buffer(action, start, end);
            else Full = true;
        });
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
        // Auto-repeat is not a new keyboard edge and must not split a double-click.
        if (down && _keyboard.IsRepeat(vk)) return;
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
                CancelPress();
            return;
        }
        var now = ActiveTime(elapsed);
        var mapped = ClientGeometry.ToReference(point, _reference, width, height);
        var sample = new PointerSample(mapped, point, width, height, now, now);
        if (_press != null && message is NativeMethods.WmRButtonDown or NativeMethods.WmMouseWheel or NativeMethods.WmLButtonDown)
        {
            // The DSL has only one pointer button per gesture. Never replay an incomplete
            // left drag after a different button or a wheel event.
            CancelPress();
            _ignoreDragUntilRelease = message != NativeMethods.WmLButtonDown;
        }
        switch (message)
        {
            case NativeMethods.WmMouseMove:
                if (!IncludeMoves || _press != null ||
                    !RecorderService.ShouldCapturePointerMove(_lastMoveAt, _lastMove, now, mapped)) return;
                if (_click is { } click && now - click.At <= _metrics.DoubleClickTime &&
                    !click.MovedBeyond(sample, _metrics.DoubleClickX, _metrics.DoubleClickY)) return;
                FlushClick();
                Commit(sample.With(_keyboard.BeforePointer(now)).Apply(new MovePointerAction { ClientX = mapped.X, ClientY = mapped.Y }), now, now, inlineDelay: true);
                _lastMove = mapped;
                _lastMoveAt = now;
                break;
            case NativeMethods.WmMouseWheel when wheelDelta != 0:
                FlushClick();
                Commit(sample.With(_keyboard.BeforePointer(now)).Apply(new ScrollAction { ClientX = mapped.X, ClientY = mapped.Y, Delta = wheelDelta }), now, now);
                break;
            case NativeMethods.WmRButtonDown:
                FlushClick();
                Commit(sample.With(_keyboard.BeforePointer(now)).Apply(new RightClickAction { ClientX = mapped.X, ClientY = mapped.Y }), now, now);
                break;
            case NativeMethods.WmLButtonDown:
                var second = _click is { } first && now - first.At <= _metrics.DoubleClickTime &&
                    !first.MovedBeyond(sample, _metrics.DoubleClickX, _metrics.DoubleClickY);
                if (!second) FlushClick();
                sample = sample.With(_keyboard.BeforePointer(now, second));
                if (_game) _press = sample;
                else CompleteClick(sample);
                break;
            case NativeMethods.WmLButtonUp when _game && _press is { } start:
                // Include the final keyboard interval while we are still buffering.
                _keyboard.BeforePointer(now);
                _press = null;
                var (initial, changes) = _duringPress.Consume(start.Keys, start.At, now);
                start = start with { Keys = initial, Continue = start.Continue && initial != null };
                if (start.MovedBeyond(sample, _metrics.DragX, _metrics.DragY) || changes is { Count: > 0 })
                {
                    FlushClick();
                    var drag = new DragAction
                    {
                        StartX = start.Mapped.X, StartY = start.Mapped.Y, EndX = mapped.X, EndY = mapped.Y,
                        Milliseconds = (int)Math.Clamp(now - start.At, 1, int.MaxValue), KeyChanges = changes
                    };
                    Commit(start.Apply(drag), start.At, now);
                }
                else CompleteClick(start with { ReleasedAt = now });
                break;
        }
    }

    internal static bool Inside(POINT point, int width, int height) =>
        point.X >= 0 && point.Y >= 0 && point.X < width && point.Y < height;

    private void CompleteClick(PointerSample sample)
    {
        if (_click is { } previous && previous.Keys == sample.Keys && sample.At - previous.At <= _metrics.DoubleClickTime
            && !previous.MovedBeyond(sample, _metrics.DoubleClickX, _metrics.DoubleClickY))
        {
            _click = null;
            Commit(previous.Apply(new DoubleClickAction { ClientX = sample.Mapped.X, ClientY = sample.Mapped.Y }), previous.At, sample.ReleasedAt);
            return;
        }
        FlushClick();
        _click = sample;
    }

    private void FlushClick()
    {
        if (_click is not { } click) return;
        _click = null;
        Commit(click.Apply(new ClickAction { ClientX = click.Mapped.X, ClientY = click.Mapped.Y }), click.At, click.ReleasedAt);
    }

    private void CancelPress()
    {
        _press = null;
        _duringPress.Restore((action, start, end) => Commit(action, start, end));
    }

    private void FinishPending(long now, bool lostFocus)
    {
        FlushClick();
        CancelPress();
        _keyboard.Finish(now, lostFocus);
        _lastMoveAt = null;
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
        if (action is KeyHoldAction { ContinueKeys: true } or GamePointerAction { ContinueKeys: true })
        {
            var previous = _steps.Count == 0 || delay != 0 ? null : _steps[^1];
            var from = previous switch
            {
                KeyHoldAction prior => prior.KeyName,
                DragAction { KeyChanges: { Count: > 0 } keys } => keys[^1].Keys,
                GamePointerAction pointer => pointer.HeldKeys,
                _ => null
            };
            var to = action is KeyHoldAction key ? key.KeyName : ((GamePointerAction)action).HeldKeys;
            var priorKeys = PointerKeyRules.Resolve(from);
            var nextKeys = PointerKeyRules.Resolve(to);
            var carry = previous is KeyHoldAction && action is KeyHoldAction
                ? GameHoldSequence.SharesChangedKeys(priorKeys, nextKeys)
                : PointerKeyRules.Share(priorKeys, nextKeys);
            if (action is KeyHoldAction hold) hold.ContinueKeys = carry;
            else ((GamePointerAction)action).ContinueKeys = carry;
        }
        // Match ProjectIntegrity's object/array budget so a dense drag cannot produce
        // an unsavable recording or leave only the WAIT prefix in the workflow.
        var cost = action is DragAction { KeyChanges: { } changes } ? changes.Count + 1 : 0;
        if (_steps.Count + _keyChangeCost > _maxActions - (emitWait ? 2 : 1) - cost)
        {
            Full = true;
            return;
        }
        if (emitWait) Add(new WaitAction { Milliseconds = delay });
        _keyChangeCost += cost;
        Add(action);
        _lastEnd = Math.Max(_lastEnd, end);
        Full = _steps.Count + _keyChangeCost >= _maxActions;
    }

    private void Add(AutomationAction action)
    {
        _steps.Add(action);
        _onRecorded?.Invoke(action);
    }

    private readonly record struct PointerSample(POINT Mapped, POINT Live, int Width, int Height, long At, long ReleasedAt,
        string? Keys = null, bool Continue = false)
    {
        internal PointerSample With((string? Keys, bool Continue) keys) => this with { Keys = keys.Keys, Continue = keys.Continue };

        internal T Apply<T>(T action) where T : GamePointerAction
        {
            action.HeldKeys = Keys;
            action.ContinueKeys = Continue;
            return action;
        }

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
