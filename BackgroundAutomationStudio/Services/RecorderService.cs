using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Installs passive hooks only for the explicit recording session. Windows delivers these
/// low-level and out-of-context callbacks on the installing UI thread's message pump.
/// </summary>
public sealed class RecorderService : IDisposable
{
    private const uint EventSystemForeground = 3;
    private readonly IWindowManager _windowManager;
    private readonly Func<string>? _playbackModeProvider;
    private readonly Func<bool>? _recordPointerPathProvider;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly NativeMethods.HookProc _mouseProc;
    private readonly NativeMethods.HookProc _keyboardProc;
    private readonly WinEventProc _foregroundProc;
    private readonly Stopwatch _clock = new();
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private IntPtr _foregroundHook;
    private IntPtr _targetHwnd;
    private uint _targetPid;
    private uint _targetThread;
    private RecorderTimeline? _timeline;
    private DispatcherTimer? _dragSampler;
    internal const int DragSampleIntervalMs = 20;

    internal StudioShortcuts RegisteredShortcuts { get; private set; } = StudioShortcuts.None;

    /// <summary>Supply the shortcuts the owner actually registered with Windows.
    /// The next recording uses this snapshot. The active session keeps its own.</summary>
    public void SetRegisteredShortcuts(AppSettings settings, bool run, bool pause, bool record)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RegisteredShortcuts = new StudioShortcuts(settings, run, pause, record);
    }

    internal const int PointerMoveSampleMilliseconds = 32;
    internal const int PointerMoveMinimumDistance = 2;
    public bool IsRecording { get; private set; }
    public bool IsTargetFocused => IsRecording && _timeline?.Focused == true;
    public string? StopReason { get; private set; }
    public string? RecordingNotice { get; private set; }
    public bool WillRecordPointerPath => _timeline?.IncludeMoves ??
        (PlaybackModes.Normalize(_playbackModeProvider?.Invoke() ?? _settingsProvider().PlaybackMode) == PlaybackModes.GameForeground &&
         (_recordPointerPathProvider?.Invoke() ?? _settingsProvider().RecordPointerPath));
    public bool WillRecordDragPath => _timeline?.RecordDragPath ??
        (PlaybackModes.IsGame(_playbackModeProvider?.Invoke() ?? _settingsProvider().PlaybackMode) && _settingsProvider().RecordDragPath);
    public TimeSpan Elapsed => IsRecording && _timeline is { } timeline
        ? TimeSpan.FromMilliseconds(timeline.ActiveTime(_clock.ElapsedMilliseconds)) : TimeSpan.Zero;
    public event EventHandler<AutomationAction>? ActionRecorded;

    public RecorderService(IWindowManager windowManager, Func<string>? playbackModeProvider = null,
        Func<bool>? recordPointerPathProvider = null, Func<AppSettings>? settingsProvider = null)
    {
        _windowManager = windowManager;
        _playbackModeProvider = playbackModeProvider;
        _recordPointerPathProvider = recordPointerPathProvider;
        _settingsProvider = settingsProvider ?? (() => new AppSettings());
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
        _foregroundProc = ForegroundChanged;
    }

    public void Start(IntPtr targetHwnd) => Start(targetHwnd, null);

    public void Start(IntPtr targetHwnd, WindowTarget? reference, int maximumSteps = ProjectIntegrity.MaximumActions)
    {
        if (IsRecording) throw new InvalidOperationException(L("Recording is already active.", "Đang ghi thao tác."));
        if (maximumSteps <= 0) throw new InvalidOperationException(L(
            "The project has no space for more steps. Remove steps or record in a new project.",
            "Dự án đã đầy. Hãy bớt bước hoặc ghi trong dự án mới."));
        StopReason = RecordingNotice = null;
        _targetHwnd = NativeMethods.GetAncestor(targetHwnd, NativeMethods.GaRoot);
        _targetThread = NativeMethods.GetWindowThreadProcessId(_targetHwnd, out _targetPid);
        if (_targetHwnd == IntPtr.Zero || _targetThread == 0 || _targetPid == 0 || !NativeMethods.IsWindowVisible(_targetHwnd))
            throw new InvalidOperationException(L("The target window is not available.", "Cửa sổ đích không khả dụng."));

        if (reference != null)
            WindowManager.RequireBinding(reference, _targetHwnd, _targetPid, _targetThread);
        var settings = _settingsProvider();
        var mode = PlaybackModes.Normalize(_playbackModeProvider?.Invoke() ?? settings.PlaybackMode);
        var path = _recordPointerPathProvider?.Invoke() ?? settings.RecordPointerPath;
        _timeline = new RecorderTimeline(mode, path, reference, settings, RecorderMetrics.Read(),
            action => ActionRecorded?.Invoke(this, action), Math.Min(maximumSteps, ProjectIntegrity.MaximumActions), RegisteredShortcuts);
        try
        {
            var module = NativeMethods.GetModuleHandle(null);
            _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WhMouseLl, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero) throw HookError();
            _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _keyboardProc, module, 0);
            if (_keyboardHook == IntPtr.Zero) throw HookError();
            // This observer never hooks application code. Each input and the recording timer
            // also recheck the owner and focus, including if event registration is unavailable.
            _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _foregroundProc, 0, 0, 0);
            _clock.Restart();
            IsRecording = true;
            CheckTarget();
            if (!IsRecording) throw new InvalidOperationException(StopReason);
        }
        catch
        {
            Cancel();
            throw;
        }
    }

    private static Win32Exception HookError() => new(Marshal.GetLastWin32Error(),
        L("Unable to install recorder hooks.", "Không thể bắt đầu ghi bàn phím và chuột."));

    /// <summary>Called from the Studio recording timer, including when no input is arriving.</summary>
    public void CheckTarget()
    {
        try
        {
            if (UpdateFocus() && _timeline is { } timeline)
            {
                // Windows sends no movement messages while stationary. Sample only the
                // selected client, on the existing recording timer, during an opted-in drag.
                if (timeline.TrackingPath && NativeMethods.GetCursorPos(out var cursor))
                    RecordMouse(timeline, NativeMethods.WmMouseMove, cursor, 0, stationaryOnly: true);
                timeline.Tick(_clock.ElapsedMilliseconds);
            }
            CheckCapacity();
        }
        catch (Exception) { StopOnError(); }
    }

    private bool UpdateFocus(IntPtr? observedForeground = null)
    {
        if (!IsRecording || _timeline is not { } timeline) return false;
        var thread = NativeMethods.GetWindowThreadProcessId(_targetHwnd, out var pid);
        if (!SameOwner(_targetPid, _targetThread, pid, thread))
        {
            EndRecording(L("The selected window closed or changed owner. Recording stopped.",
                "Cửa sổ đích đã đóng hoặc đổi tiến trình. Đã dừng ghi."), lostTarget: true);
            return false;
        }

        var active = NativeMethods.IsWindowVisible(_targetHwnd) && !NativeMethods.IsIconic(_targetHwnd)
            && (observedForeground is null || IsTarget(observedForeground.Value))
            && IsTarget(NativeMethods.GetForegroundWindow());
        var resumed = active && !timeline.Focused;
        timeline.Focus(active, _clock.ElapsedMilliseconds);
        if (!active) StopDragSampler();
        if (resumed)
        {
            // An auto-repeat or a shortcut held across focus changes did not begin here.
            for (var key = 8; key < 255; key++)
                if ((KeyNames.FromVirtualKey(key) != null || key is 0x5B or 0x5C) &&
                    (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0) timeline.IgnoreHeldKey(key);
        }
        return active;
    }

    private bool IsTarget(IntPtr hwnd) => hwnd != IntPtr.Zero &&
        (hwnd == _targetHwnd || NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot) == _targetHwnd);

    internal static bool SameOwner(uint expectedPid, uint expectedThread, uint pid, uint thread) =>
        pid != 0 && thread != 0 && expectedPid == pid && expectedThread == thread;

    private void ForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint eventThread, uint eventTime)
    {
        if (!IsRecording || hook != _foregroundHook || eventType != EventSystemForeground) return;
        try { UpdateFocus(hwnd); CheckCapacity(); }
        catch (Exception) { StopOnError(); }
    }

    private IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && IsRecording && _timeline is { } timeline)
        {
            var message = wParam.ToInt32();
            var interested = message is NativeMethods.WmLButtonDown or NativeMethods.WmLButtonUp or
                NativeMethods.WmRButtonDown or NativeMethods.WmMouseWheel ||
                message == NativeMethods.WmMouseMove && (timeline.IncludeMoves || timeline.TrackingDrag);
            try
            {
                if (interested && UpdateFocus())
                {
                    var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var delta = unchecked((short)(data.MouseData >> 16));
                    RecordMouse(timeline, message, data.Point, delta);
                    CheckCapacity();
                    SyncDragSampler();
                }
            }
            catch (Exception) { StopOnError(); }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    // A stationary cursor produces no WM_MOUSEMOVE. A 250 ms UI clock can shorten
    // a deliberate dwell by almost a quarter second. Sample only during an opted-in
    // left drag, on the same dispatcher as the hooks. Always recheck the target first.
    private void SyncDragSampler()
    {
        if (!IsRecording || _timeline is not { Focused: true, TrackingPath: true })
        {
            StopDragSampler();
            return;
        }
        if (_dragSampler != null || Dispatcher.FromThread(Thread.CurrentThread) is not { } dispatcher) return;
        _dragSampler = new DispatcherTimer(TimeSpan.FromMilliseconds(DragSampleIntervalMs),
            DispatcherPriority.Input, SampleDrag, dispatcher);
    }

    private void SampleDrag(object? sender, EventArgs e)
    {
        if (sender != _dragSampler || _dragSampler == null) return;
        try
        {
            if (IsRecording && _timeline is { TrackingPath: true } timeline && UpdateFocus() &&
                timeline.TrackingPath && NativeMethods.GetCursorPos(out var point))
                RecordMouse(timeline, NativeMethods.WmMouseMove, point, 0, stationaryOnly: true);
            CheckCapacity();
            SyncDragSampler();
        }
        catch (Exception) { StopOnError(); }
    }

    private void StopDragSampler()
    {
        if (_dragSampler is not { } timer) return;
        _dragSampler = null;
        timer.Stop();
        timer.Tick -= SampleDrag;
    }

    private void RecordMouse(RecorderTimeline timeline, int message, POINT screen, int delta, bool stationaryOnly = false)
    {
        var client = screen;
        var valid = _windowManager.IsPointInsideTarget(_targetHwnd, screen)
            && NativeMethods.ScreenToClient(_targetHwnd, ref client);
        if (!NativeMethods.GetClientRect(_targetHwnd, out var rect)) valid = false;
        timeline.Mouse(message, valid ? client : null, rect.Width, rect.Height, delta, _clock.ElapsedMilliseconds, stationaryOnly);
    }

    private IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && IsRecording && _timeline is { } timeline)
        {
            var message = wParam.ToInt32();
            var down = message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
            try
            {
                // Do not read a foreign window's key, scan code or text.
                if ((down || message is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp) && UpdateFocus())
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    timeline.Key(PhysicalKey(data.VkCode, data.ScanCode, data.Flags), down, _clock.ElapsedMilliseconds,
                        shift => TranslateKey(data.VkCode, data.ScanCode, shift));
                    CheckCapacity();
                }
            }
            catch (Exception) { StopOnError(); }
        }
        return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    // Side-specific keys also distinguish left and right modifiers in mixed-layout games.
    internal static int PhysicalKey(uint key, uint scan, uint flags) => key switch
    {
        0x10 => (scan & 0xFF) == 0x36 ? 0xA1 : 0xA0,
        0x11 => (flags & 1) != 0 ? 0xA3 : 0xA2,
        0x12 => (flags & 1) != 0 ? 0xA5 : 0xA4,
        _ => (int)key
    };

    private string TranslateKey(uint key, uint scan, bool shift)
    {
        if (key == 0xE7 && scan <= char.MaxValue) return ((char)scan).ToString(); // VK_PACKET
        var state = new byte[256];
        if (!NativeMethods.GetKeyboardState(state)) return string.Empty;
        state[0x10] = shift ? (byte)0x80 : (byte)0;
        state[0x11] = state[0x12] = state[0xA2] = state[0xA3] = state[0xA4] = state[0xA5] = 0;
        var buffer = new StringBuilder(8);
        // Bit 2 leaves the user's dead-key / composition state alone.
        var count = NativeMethods.ToUnicodeEx(key, scan, state, buffer, buffer.Capacity, 4, NativeMethods.GetKeyboardLayout(_targetThread));
        return count > 0 ? buffer.ToString(0, Math.Min(count, buffer.Length)) : string.Empty;
    }

    internal static bool ShouldCapturePointerMove(DateTime? previousAt, POINT previousPoint, bool hasPreviousPoint, DateTime now, POINT currentPoint) =>
        ShouldCapturePointerMove(hasPreviousPoint && previousAt is not null ? 0L : null, previousPoint,
            previousAt is { } at ? (long)(now - at).TotalMilliseconds : 0, currentPoint);

    internal static bool ShouldCapturePointerMove(long? previousAt, POINT previousPoint, long now, POINT currentPoint)
    {
        if (previousAt is null) return true;
        if (now - previousAt < PointerMoveSampleMilliseconds) return false;
        var dx = Math.Abs((long)currentPoint.X - previousPoint.X);
        var dy = Math.Abs((long)currentPoint.Y - previousPoint.Y);
        return dx >= PointerMoveMinimumDistance || dy >= PointerMoveMinimumDistance ||
               dx * dx + dy * dy >= PointerMoveMinimumDistance * PointerMoveMinimumDistance;
    }

    private void CheckCapacity()
    {
        if (IsRecording && _timeline?.Full == true) EndRecording(_timeline.LimitReason ?? LimitMessage(), false);
    }

    private static string LimitMessage() => L("The recording reached the project step limit. Save it before recording more.",
        "Đã đạt giới hạn số bước của dự án. Hãy lưu trước khi ghi thêm.");

    public IReadOnlyList<AutomationAction> Stop()
    {
        if (IsRecording)
        {
            CheckTarget();
            if (IsRecording) EndRecording(null, false);
        }
        var timeline = _timeline;
        _timeline = null;
        return timeline?.TakeSteps() ?? [];
    }

    private void EndRecording(string? reason, bool lostTarget)
    {
        IsRecording = false;
        StopReason = reason;
        _clock.Stop();
        RemoveHooks();
        if (lostTarget) _timeline?.Focus(false, _clock.ElapsedMilliseconds);
        _timeline?.Finish(_clock.ElapsedMilliseconds);
        if (_timeline?.Full == true) StopReason ??= _timeline.LimitReason ?? LimitMessage();
        // Coalesced samples and a discarded, unfinished stroke are informational. A
        // complete recording remains usable and must not be reported as interrupted.
        RecordingNotice = StopReason == null ? _timeline?.PathNotice : null;
    }

    public void Cancel()
    {
        IsRecording = false;
        _clock.Reset();
        RemoveHooks();
        _timeline = null;
        StopReason = RecordingNotice = null;
    }

    private void StopOnError()
    {
        // Never let a managed exception cross a native callback or retain a broken hook.
        IsRecording = false;
        _clock.Stop();
        RemoveHooks();
        _timeline?.KeepCompletedSteps();
        StopReason = L("Recording was interrupted. Only completed steps were kept.",
            "Ghi thao tác bị gián đoạn. Chỉ giữ lại các bước đã hoàn tất.");
    }

    private void RemoveHooks()
    {
        StopDragSampler();
        if (_mouseHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_keyboardHook);
        if (_foregroundHook != IntPtr.Zero) UnhookWinEvent(_foregroundHook);
        _mouseHook = _keyboardHook = _foregroundHook = IntPtr.Zero;
    }

    private static string L(string english, string vietnamese) => LocalizationService.Language == "vi" ? vietnamese : english;
    public void Dispose() => Cancel();

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint eventThread, uint eventTime);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
