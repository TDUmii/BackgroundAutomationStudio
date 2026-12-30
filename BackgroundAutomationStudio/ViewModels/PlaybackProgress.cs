using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

/// <summary>
/// One subscription per run. Record every input boundary on its producer thread, but
/// keep only the latest visual state when a busy editor cannot paint at playback speed.
/// </summary>
internal sealed class PlaybackProgress : IDisposable
{
    internal readonly record struct Update(int Step, long Iteration, bool Inactive, string? Status, bool Paused);

    private readonly object _gate = new();
    private readonly Dispatcher _dispatcher;
    private readonly IAutomationRunner _runner;
    private readonly int _stepCount;
    private readonly RunReportRecorder _report;
    private readonly Action<Update> _render;
    private DispatcherOperation? _queued;
    private Update _pending;
    private long _iteration;
    private int _step;
    private bool _closed;

    internal PlaybackProgress(Dispatcher dispatcher, IAutomationRunner runner, int count,
        RunReportRecorder report, Action<Update> render)
    {
        _dispatcher = dispatcher;
        _runner = runner;
        _stepCount = count;
        _report = report;
        _render = render;
        _runner.CurrentActionChanged += OnStep;
        _runner.StatusChanged += OnStatus;
    }

    private void OnStep(object? sender, AutomationAction? current)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (current == null || _stepCount == 0) _pending = _pending with { Inactive = true };
            else
            {
                _step = _step % _stepCount + 1;
                if (_step == 1) _iteration++;
                // A synchronous completion signal for this row can arrive as soon as
                // this handler returns. The report must already know which row it was.
                _report.StepStarted(_iteration, _step);
                _pending = new(_step, _iteration, false, _pending.Status, false);
            }
            if (Defer()) return;
        }
        Flush();
    }

    private void OnStatus(object? sender, string status)
    {
        var paused = _runner.IsPaused;
        lock (_gate)
        {
            if (_closed) return;
            _pending = _pending with { Status = status, Paused = paused };
            if (Defer()) return;
        }
        Flush();
    }

    // Called under _gate. One outstanding dispatcher callback is enough for any burst.
    private bool Defer()
    {
        if (_dispatcher.CheckAccess()) return false;
        _queued ??= _dispatcher.InvokeAsync(() => Flush(posted: true), DispatcherPriority.Background);
        return true;
    }

    private void Flush(bool posted = false)
    {
        Update snapshot;
        lock (_gate)
        {
            if (_closed) return;
            if (posted) _queued = null;
            snapshot = _pending;
            _pending = default;
        }
        if (snapshot != default) _render(snapshot);
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        DispatcherOperation? queued;
        Update final;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            queued = _queued;
            _queued = null;
            final = _pending;
            _pending = default;
        }
        _runner.CurrentActionChanged -= OnStep;
        _runner.StatusChanged -= OnStatus;
        queued?.Abort();
        // Publish the last started row before error handling selects it. Old event
        // delegates and delayed callbacks can no longer affect a later document.
        if (final != default) _render(final);
    }
}
