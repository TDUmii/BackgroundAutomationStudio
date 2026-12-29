using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;
using static Studio.DesktopChecks.Evidence;

namespace Studio.DesktopChecks;

/// <summary>Do not allow title-based reattachment, another HWND, or a switch to a third foreground window.</summary>
internal sealed class BoundWindows : IWindowManager
{
    private readonly TestWindow _target, _cover;
    private readonly WindowManager _windows = new();
    private readonly CancellationTokenSource _stop;
    private volatile bool _covered;
    private POINT _cursor;
    public WindowTarget Target { get; }
    public int Activations { get; private set; }

    public BoundWindows(TestWindow target, TestWindow cover, CancellationTokenSource stop)
    {
        _target = target;
        _cover = cover;
        _stop = stop;
        Target = GetTarget(target.Handle);
        Require(Target.ProcessId == Environment.ProcessId && Target.ReferenceClientWidth == TestWindow.Width &&
            Target.ReferenceClientHeight == TestWindow.Height, "Unexpected fixture identity or client geometry.");
    }

    public void Check()
    {
        _stop.Token.ThrowIfCancellationRequested();
        var foreground = NativeMethods.GetForegroundWindow();
        if (!_target.Ready || !_cover.Ready || (foreground != _target.Handle && foreground != _cover.Handle))
        {
            _stop.Cancel();
            throw new OperationCanceledException("A test window changed identity or lost the desktop.", _stop.Token);
        }
        if (_covered && (foreground != _cover.Handle || !NativeMethods.GetCursorPos(out var now) || now.X != _cursor.X || now.Y != _cursor.Y))
        {
            _stop.Cancel();
            throw new OperationCanceledException("The covered test changed focus or cursor position.", _stop.Token);
        }
    }

    public async Task WatchAsync(CancellationToken done)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await timer.WaitForNextTickAsync(done).ConfigureAwait(false)) Check();
        }
        catch (OperationCanceledException error) when (done.IsCancellationRequested || _stop.IsCancellationRequested)
        {
            if (!done.IsCancellationRequested) Console.Error.WriteLine($"STOP {error.Message}");
        }
    }

    public void RequireStableCover()
    {
        Check();
        Require(_cover.Foreground && NativeMethods.GetCursorPos(out _cursor), "The cover must own focus before background tests.");
        _covered = true;
        Check();
    }

    public WindowTarget GetTarget(IntPtr hwnd)
    {
        Check();
        Require(hwnd == _target.Handle, "Only the private target may be selected.");
        return _windows.GetTarget(hwnd);
    }

    public IntPtr Resolve(WindowTarget target)
    {
        Check();
        Require(ReferenceEquals(target, Target) && target.LastKnownHwnd == _target.Handle.ToInt64() &&
            target.ProcessId == Environment.ProcessId, "A foreign or stale workflow target was rejected.");
        return _target.Handle;
    }

    public void Activate(IntPtr hwnd)
    {
        Check();
        Require(!_covered && hwnd == _target.Handle, "Unexpected activation request.");
        _windows.Activate(hwnd);
        Activations++;
    }

    public bool IsPointInsideTarget(IntPtr hwnd, POINT point) => hwnd == _target.Handle && _target.Owned && _windows.IsPointInsideTarget(hwnd, point);
    public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) => Resolve(target) == hwnd && _windows.IsLayoutCurrent(target, hwnd);
    public void RestoreLayout(WindowTarget target, IntPtr hwnd) => throw new InvalidOperationException("The desktop checks do not move windows.");
}
