using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Records only successful down events. Cancellation releases them synchronously, including
/// during WPF shutdown when the continuation of a pending delay might never run.
/// </summary>
internal sealed class HeldGameInput : IDisposable
{
    private readonly Stack<Action> _releases = new();
    private readonly CancellationToken _token;
    private readonly CancellationTokenRegistration _registration;
    private ExceptionDispatchInfo? _releaseError;

    public HeldGameInput(CancellationToken token)
    {
        _token = token;
        _registration = token.Register(Release);
    }

    public void Press(Action down, Action up)
    {
        lock (_releases)
        {
            _token.ThrowIfCancellationRequested();
            down();
            _releases.Push(up);
            // A synchronous hook may have requested Stop from inside down().
            if (_token.IsCancellationRequested)
            {
                Release();
                _token.ThrowIfCancellationRequested();
            }
        }
    }

    private void Release()
    {
        lock (_releases)
        {
            while (_releases.TryPop(out var up))
            {
                try { up(); }
                catch (Exception error)
                {
                    // A rejected release must never prevent the rest of a chord from being freed.
                    try { up(); }
                    catch { _releaseError ??= ExceptionDispatchInfo.Capture(error); }
                }
            }
        }
    }

    public void Dispose()
    {
        _registration.Dispose();
        Release();
        _releaseError?.Throw();
    }

    /// <summary>
    /// Measure actual elapsed time so Windows timer rounding does not accumulate per slice.
    /// A tap ends on interruption. A hold or drag resumes with only its remaining active time.
    /// </summary>
    internal static async Task<bool> PlayAsync(
        int milliseconds, bool resume, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady,
        Func<HeldGameInput, bool> press, CancellationToken token, Action<double>? move = null)
    {
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
        var elapsed = TimeSpan.Zero;
        while (elapsed < duration)
        {
            token.ThrowIfCancellationRequested();
            await waitUntilReady(token);
            token.ThrowIfCancellationRequested();
            var pressed = false;
            using (var held = new HeldGameInput(token))
            {
                if (isReady() && press(held))
                {
                    pressed = true;
                    var started = Stopwatch.GetTimestamp();
                    var previous = elapsed;
                    while (isReady() && elapsed < duration)
                    {
                        var remaining = (duration - elapsed).TotalMilliseconds;
                        await Task.Delay(Math.Clamp((int)Math.Ceiling(remaining), 1, 10), token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (!isReady()) break;
                        elapsed = previous + Stopwatch.GetElapsedTime(started);
                        move?.Invoke(Math.Min(1d, elapsed.TotalMilliseconds / duration.TotalMilliseconds));
                    }
                }
            }
            if (elapsed >= duration) return true;
            // A pointer preparation callback can move the cursor. Never invoke it again
            // after a tap has already been delivered, even if the tap ended early.
            if (pressed && !resume) return false;
        }
        return true;
    }
}
