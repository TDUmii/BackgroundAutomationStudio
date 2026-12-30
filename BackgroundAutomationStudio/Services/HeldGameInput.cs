using System.Diagnostics;

namespace BackgroundAutomationStudio.Services;

/// <summary>One active gesture per runner. Remember pauses even if Resume arrives before the next timer tick.</summary>
internal sealed class InputPause
{
    private readonly object _sync = new();
    private volatile bool _paused;
    private int _epoch;
    private HeldGameInput? _active;

    public bool IsSet => !_paused;
    public int Epoch => Volatile.Read(ref _epoch);

    public void Pause()
    {
        HeldGameInput? active;
        lock (_sync)
        {
            if (_paused) return;
            _paused = true;
            Interlocked.Increment(ref _epoch);
            active = _active;
        }
        // Never hold the pause lock while calling an external input API.
        active?.Release();
    }

    public void Resume()
    {
        lock (_sync) _paused = false;
    }

    internal int Attach(HeldGameInput held)
    {
        lock (_sync)
        {
            _active = held;
            return _epoch;
        }
    }

    internal void Detach(HeldGameInput held)
    {
        lock (_sync) if (_active == held) _active = null;
    }
}

internal sealed class GameInputInterruptedException(bool manualPause) : InvalidOperationException(
    LocalizationService.Language == "vi"
        ? manualPause
            ? "Đã dừng vì bạn tạm dừng giữa thao tác. Một phần thao tác có thể đã được gửi. Hãy kiểm tra game trước khi chạy lại."
            : "Đã dừng vì cửa sổ đích mất focus hoặc không còn sẵn sàng giữa thao tác. Hãy kiểm tra game trước khi chạy lại."
        : manualPause
            ? "Stopped because you paused during an action. Some input may have been sent. Check the game before running again."
            : "Stopped because the target lost focus or became unavailable during an action. Check the game before running again.")
{
    public bool ManualPause { get; } = manualPause;
}

/// <summary>
/// Once a compound action has started, its remaining events must never wait for a new foreground
/// window or continue after a pause. Used for both halves of a double-click and for typed text.
/// </summary>
internal sealed class InputSequence(Func<bool> ready, Func<CancellationToken, Task> wait, InputPause? pause)
{
    private int? _epoch;
    private (long Started, int Milliseconds)? _secondClick;
    public bool Started => _epoch.HasValue;
    public void Start(int epoch, int? doubleClickTime = null)
    {
        _secondClick = !Started && doubleClickTime.HasValue ? (Stopwatch.GetTimestamp(), doubleClickTime.Value) : null;
        _epoch ??= epoch;
    }

    public bool IsReady()
    {
        var available = ready();
        if (_epoch is int epoch)
        {
            var paused = pause != null && (!pause.IsSet || pause.Epoch != epoch);
            if (!available || paused) throw new GameInputInterruptedException(paused);
            if (_secondClick is { } limit && Stopwatch.GetElapsedTime(limit.Started).TotalMilliseconds >= limit.Milliseconds)
                throw new InvalidOperationException(LocalizationService.Language == "vi"
                    ? "Đã gửi lần nhấp đầu. Đã dừng vì quá thời gian để nhấp đúp."
                    : "The first click was sent. Stopped because the double-click interval expired.");
        }
        return available;
    }

    public Task WaitAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Started) return wait(token);
        IsReady();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Records only successful down events. Cancellation releases them synchronously, including
/// during WPF shutdown when the continuation of a pending delay might never run.
/// </summary>
internal sealed class HeldGameInput : IDisposable
{
    private const ushort PointerButton = ushort.MaxValue;
    // A linked HOLD may release an earlier key while retaining a later one, e.g. W+D -> D.
    // The remaining entries stay in press order so Stop can still unwind them in reverse.
    private readonly List<(Action Up, string? Name, ushort Key)> _releases = [];
    private readonly CancellationToken _token;
    private readonly CancellationTokenRegistration _registration;
    private readonly InputPause? _pause;
    private readonly Func<bool>? _ready;
    private List<Exception>? _releaseErrors;
    private long _releasedAt;
    private bool _dispatching;

    public HeldGameInput(CancellationToken token, InputPause? pause = null, Func<bool>? ready = null)
    {
        _token = token;
        _pause = pause;
        _ready = ready;
        PauseEpoch = pause?.Attach(this) ?? 0;
        _registration = token.Register(Release);
    }

    public int PauseEpoch { get; }
    internal bool Started { get; private set; }
    internal bool Paused => _pause != null && (!_pause.IsSet || _pause.Epoch != PauseEpoch);

    private bool IsReady()
    {
        _token.ThrowIfCancellationRequested();
        if (Paused) return false;
        // Resolving the current window may run callbacks. A stop or pause can
        // unwind the chord here, even when the target itself remains ready.
        var ready = _ready?.Invoke() != false;
        _token.ThrowIfCancellationRequested();
        return ready && !Paused;
    }

    internal void RequireReady()
    {
        if (!IsReady()) throw new GameInputInterruptedException(Paused);
    }

    internal void Send(Action send)
    {
        lock (_releases)
        {
            RequireReady();
            _dispatching = true;
            try { send(); Started = true; }
            finally
            {
                _dispatching = false;
                if (_token.IsCancellationRequested || Paused) Release();
            }
            RequireReady();
        }
    }

    internal void PressButton(Action down, Action up, bool right)
    {
        if (OwnsKey(PointerButton)) throw new InvalidOperationException("A pointer button is already held.");
        Press(down, up, right ? "RMB" : "LMB", PointerButton);
    }

    internal void ReleaseButton()
    {
        Send(() =>
        {
            var index = _releases.FindLastIndex(entry => entry.Key == PointerButton);
            if (index < 0) throw new GameInputInterruptedException(Paused);
            ReleaseAt(index);
            if (_releaseErrors != null)
                throw new InvalidOperationException(LocalizationService.Language == "vi"
                    ? "Đã ngừng thao tác chuột." : "Pointer playback stopped.");
        });
    }

    public void Press(Action down, Action up, string? name = null, ushort key = 0)
    {
        lock (_releases)
        {
            RequireReady();
            _dispatching = true;
            try
            {
                down();
                _releases.Add((up, name, key));
                Started = true;
            }
            finally
            {
                // A synchronous hook may request Stop from inside down(). Defer that unwind
                // until the just-accepted down is on the stack, ahead of earlier chord keys.
                _dispatching = false;
                if (_token.IsCancellationRequested || Paused) Release();
            }
            _token.ThrowIfCancellationRequested();
        }
    }

    private bool Advance(Action<double> move, double progress)
    {
        lock (_releases)
        {
            _token.ThrowIfCancellationRequested();
            if (_releases.Count == 0 || !IsReady()) return false;
            _dispatching = true;
            try { move(progress); }
            finally
            {
                _dispatching = false;
                if (_token.IsCancellationRequested || Paused) Release();
            }
            return IsReady();
        }
    }

    internal bool OwnsKey(ushort key)
    {
        lock (_releases)
        {
            foreach (var entry in _releases)
                if (entry.Key == key) return true;
            return false;
        }
    }

    internal void ReleaseRemoved(ushort[] next)
    {
        lock (_releases)
        {
            for (var i = _releases.Count - 1; i >= 0; i--)
            {
                if (_releases[i].Key == PointerButton || next.AsSpan().Contains(_releases[i].Key)) continue;
                RequireReady();
                _dispatching = true;
                try { ReleaseAt(i); }
                finally
                {
                    _dispatching = false;
                    if (_token.IsCancellationRequested || Paused) Release();
                }
                _token.ThrowIfCancellationRequested();
                if (_releaseErrors != null)
                    throw new InvalidOperationException(LocalizationService.Language == "vi"
                        ? "Đã dừng trước khi nhấn thêm phím." : "Stopped before pressing additional keys.");
                if (Paused) throw new GameInputInterruptedException(true);
            }
        }
    }

    private void ReleaseAt(int index)
    {
        var release = _releases[index];
        _releases.RemoveAt(index);
        try { release.Up(); }
        catch (Exception first)
        {
            // A rejected release must never prevent the rest of a chord from being freed.
            try { release.Up(); }
            catch (Exception retry)
            {
                var detail = release.Name == null ? retry.Message : $"{release.Name} ({retry.Message})";
                (_releaseErrors ??= []).Add(new InvalidOperationException(detail, new AggregateException(first, retry)));
            }
        }
    }

    internal void Release()
    {
        lock (_releases)
        {
            if (_dispatching || _releases.Count == 0) return;
            _releasedAt = Stopwatch.GetTimestamp();
            // A synchronous Stop inside the first mouse-up must not release the
            // modifiers before a rejected mouse-up has been retried.
            _dispatching = true;
            try
            {
                var button = _releases.FindLastIndex(entry => entry.Key == PointerButton);
                if (button >= 0) ReleaseAt(button);
                while (_releases.Count > 0) ReleaseAt(_releases.Count - 1);
            }
            finally { _dispatching = false; }
        }
    }

    public void Dispose() => Finish(null);

    internal void Finish(Exception? inputError)
    {
        _pause?.Detach(this);
        _registration.Dispose();
        Release();
        if (_releaseErrors == null) return;
        var details = string.Join(", ", _releaseErrors.Select(error => error.Message));
        var message = LocalizationService.Language == "vi"
            ? $"Không thể nhả hết phím hoặc nút chuột sau hai lần thử. Hãy kiểm tra và nhả thủ công. {details}"
            : $"Some keys or mouse buttons could not be released after two attempts. Check and release them manually. {details}";
        if (inputError != null)
        {
            _releaseErrors.Insert(0, inputError);
            if (inputError is not OperationCanceledException) message += $" {inputError.Message}";
        }
        throw new InvalidOperationException(message, new AggregateException(_releaseErrors));
    }

    internal TimeSpan RemainingAfterPause(long started, TimeSpan duration)
    {
        Release();
        return _releasedAt > started ? duration - Stopwatch.GetElapsedTime(started, _releasedAt) : duration;
    }

    internal static void PlayImmediate(Action<HeldGameInput> press, CancellationToken token, InputPause? pause = null,
        Func<bool>? isReady = null)
    {
        var held = new HeldGameInput(token, pause, isReady);
        Exception? error = null;
        try { press(held); }
        catch (Exception ex) { error = ex; throw; }
        finally { held.Finish(error); }
    }

    /// <summary>
    /// An interrupted gesture never counts as complete. Only an explicitly paused, fully
    /// pressed keyboard hold can resume for its remaining active time. Never re-grab a drag.
    /// </summary>
    internal static async Task PlayAsync(
        int milliseconds, bool resumeAfterPause, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady,
        Func<HeldGameInput, bool> press, CancellationToken token, Action<double>? move = null, InputPause? pause = null)
    {
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
        var remaining = duration;
        while (remaining > TimeSpan.Zero)
        {
            token.ThrowIfCancellationRequested();
            await waitUntilReady(token);
            token.ThrowIfCancellationRequested();
            if (pause?.IsSet == false || !isReady())
            {
                await Task.Delay(1, token);
                continue;
            }

            var held = new HeldGameInput(token, pause, isReady);
            Exception? error = null;
            try
            {
                if (!press(held))
                {
                    token.ThrowIfCancellationRequested();
                    if (held.Started) throw new GameInputInterruptedException(held.Paused);
                    // Lost readiness during preflight. No event was accepted, so waiting is safe.
                    await Task.Delay(1, token);
                    continue;
                }
                if (!held.Started) throw new InvalidOperationException("The input action did not press a key or mouse button.");
                var started = Stopwatch.GetTimestamp();
                while (!held.Paused && isReady())
                {
                    var left = (remaining - Stopwatch.GetElapsedTime(started)).TotalMilliseconds;
                    if (left > 0)
                        await Task.Delay(Math.Clamp((int)Math.Ceiling(left), 1, 10), token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (held.Paused || !isReady()) break;
                    var elapsed = Stopwatch.GetElapsedTime(started);
                    if (move != null && !held.Advance(move, Math.Min(1d, elapsed / duration))) break;
                    if (elapsed >= remaining) return;
                }
                token.ThrowIfCancellationRequested();
                if (!resumeAfterPause || move != null || !held.Paused)
                    throw new GameInputInterruptedException(held.Paused);

                remaining = held.RemainingAfterPause(started, remaining);
            }
            catch (GameInputInterruptedException) when (!held.Started && held.Paused)
            {
                // A pause can land between the final readiness check and the first down.
                // Let the normal preflight revalidate the target before making any attempt.
                token.ThrowIfCancellationRequested();
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally { held.Finish(error); }
        }
    }
}
