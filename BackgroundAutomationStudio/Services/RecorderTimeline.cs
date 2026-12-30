using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>One recording session. All timestamps are monotonic milliseconds since Start.</summary>
internal sealed class RecorderTimeline
{
    internal const int LongPressMilliseconds = 250;
    private readonly WindowTarget _reference;
    private readonly RecorderKeyboard _keyboard;
    private readonly bool _game;
    private readonly RecorderMetrics _metrics;
    private readonly Action<AutomationAction>? _onRecorded;
    private readonly List<AutomationAction> _steps = [];
    private readonly RecorderPointerKeys _duringPress = new();
    private readonly int _maxActions;
    private int _gestureCost;
    private RecorderDragPath? _dragPath;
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
    internal bool RecordDragPath { get; }
    internal bool TrackingPath => _dragPath != null;
    internal string? PathNotice { get; private set; }
    internal string? LimitReason { get; private set; }
    internal bool Full { get; private set; }

    internal RecorderTimeline(string mode, bool includeMoves, WindowTarget? reference, AppSettings settings,
        RecorderMetrics metrics, Action<AutomationAction>? onRecorded = null, int maxActions = ProjectIntegrity.MaximumActions,
        StudioShortcuts? registeredShortcuts = null)
    {
        _game = PlaybackModes.IsGame(mode);
        RecordDragPath = _game && settings.RecordDragPath;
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
        _keyboard = new RecorderKeyboard(_game, registeredShortcuts ?? new StudioShortcuts(settings), (action, start, end) =>
        {
            if (_press == null) Commit(action, start, end);
            else if (_duringPress.Count < _maxActions - _steps.Count - _gestureCost) _duringPress.Buffer(action, start, end);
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

    public void Mouse(int message, POINT? client, int width, int height, int wheelDelta, long elapsed,
        bool stationaryOnly = false)
    {
        if (_finished || Full || !Focused) return;
        if (_dragPath != null && _press is { } origin &&
            (width != origin.Width || height != origin.Height || client is not { } active || !Inside(active, width, height)))
        {
            StopPath("The target resized or the pointer left its client area. Recording stopped and the incomplete drag was discarded.",
                "Cửa sổ đổi kích thước hoặc con trỏ ra ngoài vùng đích. Đã dừng ghi và bỏ lần kéo chưa hoàn tất.");
            return;
        }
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
            if (_dragPath != null)
            {
                StopPath("The drag was interrupted by another mouse button or the wheel. Recording stopped and the incomplete drag was discarded.",
                    "Có nút chuột khác hoặc thao tác cuộn khi đang kéo. Đã dừng ghi và bỏ lần kéo chưa hoàn tất.");
                return;
            }
            // The DSL has only one pointer button per gesture. Never replay an incomplete
            // left drag after a different button or a wheel event.
            CancelPress();
            _ignoreDragUntilRelease = message != NativeMethods.WmLButtonDown;
        }
        switch (message)
        {
            case NativeMethods.WmMouseMove:
                if (_dragPath != null && _press is { } anchor)
                {
                    if (stationaryOnly && !_dragPath.CanSampleDwell(now - anchor.At, mapped)) break;
                    if (!_dragPath.Sample(now - anchor.At, mapped, anchor.MovedBeyond(sample, _metrics.DragX, _metrics.DragY)))
                        StopPathAtLimit();
                    break;
                }
                if (stationaryOnly || !IncludeMoves || _press != null ||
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
                if (_game)
                {
                    _press = sample;
                    if (RecordDragPath) _dragPath = new RecorderDragPath(mapped);
                }
                else CompleteClick(sample);
                break;
            case NativeMethods.WmLButtonUp when _game && _press is { } start:
                IReadOnlyList<DragWaypoint>? path = null;
                var crossed = _dragPath?.BeyondClick == true;
                if (_dragPath != null && !_dragPath.Finish(now - start.At, mapped, out path))
                {
                    StopPathAtLimit();
                    return;
                }
                var mergedTimes = _dragPath?.MergedTimes == true;
                if (crossed && mergedTimes && path == null && !start.MovedBeyond(sample, _metrics.DragX, _metrics.DragY))
                {
                    StopPath("The full loop fit inside one timer tick. Recording stopped without substituting a click.",
                        "Đường kéo khép kín diễn ra quá nhanh để ghi được. Đã dừng ghi và bỏ thao tác này.");
                    return;
                }
                _dragPath = null;
                // Include the final keyboard interval while we are still buffering.
                _keyboard.BeforePointer(now);
                _press = null;
                var (initial, changes) = _duringPress.Consume(start.Keys, start.At, now);
                start = start with { Keys = initial, Continue = start.Continue && initial != null };
                var moved = crossed || start.MovedBeyond(sample, _metrics.DragX, _metrics.DragY);
                // A charged press has real down/up timing even without a path or a
                // chord change. Ignore sub-threshold jitter just as a short click does.
                var heldInPlace = !moved && now - start.At >= LongPressMilliseconds;
                if (moved || heldInPlace || changes is { Count: > 0 })
                {
                    if (mergedTimes && !heldInPlace) PathNotice ??= LocalizationService.Language == "vi"
                        ? "Đường kéo có nhiều vị trí trong cùng một mili giây. Đã giữ vị trí cuối của mỗi mốc."
                        : "Several positions shared a millisecond. The drag retained the last position at each time.";
                    FlushClick(start);
                    var end = heldInPlace ? start.Mapped : mapped;
                    var drag = new DragAction
                    {
                        StartX = start.Mapped.X, StartY = start.Mapped.Y, EndX = end.X, EndY = end.Y,
                        Milliseconds = (int)Math.Clamp(now - start.At, 1, int.MaxValue),
                        KeyChanges = changes, Waypoints = heldInPlace ? null : path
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
        FlushClick(sample);
        _click = sample;
    }

    private void FlushClick(PointerSample? following = null)
    {
        if (_click is not { } click) return;
        _click = null;
        Commit(click.Apply(new ClickAction { ClientX = click.Mapped.X, ClientY = click.Mapped.Y }), click.At, click.ReleasedAt);
        // A possible second click deferred the keyboard interval between presses.
        // Restore it if a drag, a key change or cancellation split the pair.
        if ((following ?? _press) is { Continue: true } next && click.Keys != null &&
            next.Keys == click.Keys && next.At > click.ReleasedAt)
            Commit(new KeyHoldAction
            {
                KeyName = click.Keys, ContinueKeys = true,
                Milliseconds = (int)Math.Min(next.At - click.ReleasedAt, int.MaxValue)
            }, click.ReleasedAt, next.At);
    }

    private void CancelPress()
    {
        if (_press != null) FlushClick();
        if (_dragPath != null)
            PathNotice = LocalizationService.Language == "vi"
                ? "Đã bỏ đường kéo chưa hoàn tất khi dừng ghi hoặc chuyển cửa sổ."
                : "An unfinished drag was discarded when recording stopped or the target lost focus.";
        _dragPath = null;
        _press = null;
        _duringPress.Restore((action, start, end) => Commit(action, start, end));
    }

    private void StopPathAtLimit() => StopPath(
        $"The drag exceeded {DragPath.MaximumWaypoints} points or its timing limit. The incomplete drag was discarded. Record shorter sections.",
        $"Đường kéo vượt quá {DragPath.MaximumWaypoints} điểm hoặc giới hạn thời gian. Đã bỏ lần kéo dở. Hãy ghi thành các đoạn ngắn hơn.");

    private void StopPath(string english, string vietnamese)
    {
        FlushClick();
        Full = true;
        LimitReason = PathNotice = LocalizationService.Language == "vi" ? vietnamese : english;
        _dragPath = null;
        _press = null;
        _duringPress.Clear();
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
        var cost = ProjectIntegrity.EmbeddedStepCount(action);
        if (_steps.Count + _gestureCost > _maxActions - (emitWait ? 2 : 1) - cost)
        {
            Full = true;
            if (action is DragAction { HasWaypoints: true })
                LimitReason = PathNotice = LocalizationService.Language == "vi"
                    ? "Dự án không còn đủ chỗ cho đường kéo. Đã dừng ghi và chỉ giữ các bước trước đó."
                    : "There was no room for the drag path. Recording stopped with the previous steps preserved.";
            return;
        }
        if (emitWait) Add(new WaitAction { Milliseconds = delay });
        _gestureCost += cost;
        Add(action);
        _lastEnd = Math.Max(_lastEnd, end);
        Full = _steps.Count + _gestureCost >= _maxActions;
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
