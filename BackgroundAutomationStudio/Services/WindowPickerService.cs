using System.ComponentModel;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public sealed class WindowPickerService : IDisposable
{
    private readonly IWindowManager _windowManager;
    private NativeMethods.HookProc? _hookProc;
    private NativeMethods.HookProc? _escapeProc;
    private IntPtr _hook;
    private IntPtr _escapeHook;
    private CancellationTokenSource? _active;

    public WindowPickerService(IWindowManager windowManager) => _windowManager = windowManager;

    public async Task<Models.WindowTarget?> PickWindowAsync(IntPtr excludedHwnd, CancellationToken cancellationToken = default)
    {
        var hwnd = await PickAsync(point =>
        {
            var candidate = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(point), NativeMethods.GaRoot);
            if (candidate == IntPtr.Zero || candidate == excludedHwnd || !NativeMethods.IsWindowVisible(candidate)) return IntPtr.Zero;
            NativeMethods.GetWindowThreadProcessId(candidate, out var pid);
            return pid == Environment.ProcessId ? IntPtr.Zero : candidate;
        }, cancellationToken);
        return _windowManager.GetTarget(hwnd);
    }

    public async Task<POINT> PickClientPointAsync(IntPtr targetHwnd, CancellationToken cancellationToken = default)
    {
        var chosen = new POINT();
        await PickAsync(point =>
        {
            if (!_windowManager.IsPointInsideTarget(targetHwnd, point) ||
                !NativeMethods.ScreenToClient(targetHwnd, ref point) ||
                !NativeMethods.GetClientRect(targetHwnd, out var client) ||
                point.X < 0 || point.Y < 0 || point.X >= client.Width || point.Y >= client.Height)
                return IntPtr.Zero;
            chosen = point;
            return targetHwnd;
        }, cancellationToken);
        return chosen;
    }

    private async Task<IntPtr> PickAsync(Func<POINT, IntPtr> resolve, CancellationToken cancellationToken)
    {
        if (_active != null) throw new InvalidOperationException("A selection is already in progress.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _active = lifetime;
        var picked = new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = IntPtr.Zero;
        // Swallow the selection click as a pair. Selecting a game must not also press a menu button.
        _hookProc = (code, message, data) =>
        {
            if (code >= 0 && message.ToInt32() == NativeMethods.WmLButtonDown)
            {
                pending = resolve(Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data).Point);
                return new IntPtr(1);
            }
            if (code >= 0 && message.ToInt32() == NativeMethods.WmLButtonUp)
            {
                if (pending == IntPtr.Zero) picked.TrySetCanceled();
                else picked.TrySetResult(pending);
                return new IntPtr(1);
            }
            return NativeMethods.CallNextHookEx(_hook, code, message, data);
        };
        _escapeProc = (code, message, data) =>
        {
            if (code >= 0 && message.ToInt32() is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown &&
                Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data).VkCode == 0x1B)
            {
                picked.TrySetCanceled();
                return new IntPtr(1);
            }
            return NativeMethods.CallNextHookEx(_escapeHook, code, message, data);
        };
        using var registration = lifetime.Token.Register(() => picked.TrySetCanceled(lifetime.Token));
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var module = NativeMethods.GetModuleHandle(null);
            _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WhMouseLl, _hookProc, module, 0);
            if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            _escapeHook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _escapeProc, module, 0);
            if (_escapeHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            return await picked.Task;
        }
        finally { StopHook(); _active = null; }
    }

    private void StopHook()
    {
        if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook);
        if (_escapeHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_escapeHook);
        _hook = _escapeHook = IntPtr.Zero;
        _hookProc = _escapeProc = null;
    }

    public void Dispose() { _active?.Cancel(); StopHook(); }
}
