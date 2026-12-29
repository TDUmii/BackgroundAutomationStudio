using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public sealed class BackgroundAutomationRunner : IAutomationRunner, IDisposable
{
    private readonly IWindowManager _windowManager;
    private readonly Func<string> _playbackModeProvider;
    private readonly Func<int> _gamePressDurationProvider;
    private readonly IVisualMatchingService _visualMatching;
    private readonly ManualResetEventSlim _pauseGate = new(true);
    private CancellationTokenSource? _runCts;
    private volatile bool _autoFocusPaused;
    private int _pauseEpoch;

    public BackgroundAutomationRunner(IWindowManager windowManager, Func<string>? playbackModeProvider = null, Func<int>? gamePressDurationProvider = null, IVisualMatchingService? visualMatching = null)
    {
        _windowManager = windowManager;
        _playbackModeProvider = playbackModeProvider ?? (() => PlaybackModes.Automatic);
        _gamePressDurationProvider = gamePressDurationProvider ?? (() => AppSettings.DefaultGamePressDurationMilliseconds);
        _visualMatching = visualMatching ?? new VisualMatchingService();
    }

    public bool IsRunning => Volatile.Read(ref _runCts) is not null;
    public bool IsPaused => IsRunning && (!_pauseGate.IsSet || _autoFocusPaused);
    public event EventHandler<AutomationAction?>? CurrentActionChanged;
    public event EventHandler<string>? StatusChanged;

    public async Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions, PlaybackRunOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsRunning) throw AlreadyRunning();
        var enabled = actions.Where(action => action.Enabled).ToArray();
        if (enabled.Length == 0) throw new InvalidOperationException(L("Enable at least one workflow action before running.", "Hãy bật ít nhất một thao tác trước khi chạy."));
        // Reject a malformed saved chord before activation, even if it appears late in a workflow.
        foreach (var action in enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (action is KeyPressAction key) GameInputDispatcher.ResolveChord(key.KeyName);
            if (action is KeyHoldAction hold) GameInputDispatcher.ResolveChord(hold.KeyName);
            if (action is ImageScanAction image) ValidateImageAction(image);
            if (action is ColorScanAction color) ValidateColorAction(color);
        }

        var hwnd = _windowManager.Resolve(target);
        var window = PlaybackWindow.Bind(hwnd);
        var repeatMode = RepeatModes.Normalize(options.Mode);
        var repeatCount = Math.Clamp(options.RepeatCount, 1, 1_000_000);
        var playbackMode = PlaybackModes.Normalize(_playbackModeProvider());
        var engineLabel = $"{LocalizationService.Get("EngineActive")} {PlaybackModes.GetIndex(playbackMode)} · {LocalizationService.Get(PlaybackModes.GetResourceKey(playbackMode))}";
        var gameForeground = playbackMode == PlaybackModes.GameForeground;
        var gameBackground = playbackMode == PlaybackModes.GameBackground;
        var gamePressDuration = AppSettings.NormalizeGamePressDuration(_gamePressDurationProvider());
        using var schedule = StartSchedule(options);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, schedule?.Token ?? CancellationToken.None);
        var token = run.Token;
        if (Interlocked.CompareExchange(ref _runCts, run, null) is not null) throw AlreadyRunning();

        bool IsReady() => _pauseGate.IsSet && window.IsAvailable && !NativeMethods.IsIconic(hwnd)
            && (!gameForeground || IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow()));
        Task WaitUntilReady(CancellationToken ct) => WaitForTargetAsync(window, gameForeground, ct);
        Task RequireFreshMatch(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsReady()) throw new InvalidOperationException(L(
                "The target changed after the visual match. Run again to find a fresh point.",
                "Cửa sổ đích đã thay đổi sau khi tìm thấy hình ảnh. Hãy chạy lại để tìm điểm mới."));
            return Task.CompletedTask;
        }

        long completedRuns = 0;
        _pauseGate.Set();
        _autoFocusPaused = false;
        try
        {
            token.ThrowIfCancellationRequested();
            // Some engines stop updating after a false WM_KILLFOCUS, even though the real
            // foreground never changed. A run started in the active game needs no focus shim.
            var guardBackground = !gameForeground && !window.IsForeground;
            using var activationShield = guardBackground ? new ActivationShield(window) : null;
            using var syntheticFocus = guardBackground && gameBackground ? new SyntheticFocusSession(
                () => window.IsOwner && !window.IsForeground,
                (message, value) => NativeMethods.PostMessage(hwnd, message, new IntPtr(value), IntPtr.Zero)) : null;
            using var guardCts = guardBackground ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            var guardTask = guardCts is null ? null : GuardForegroundContinuouslyAsync(window, guardCts.Token);
            try
            {
                await PrepareTargetAsync(window, gameForeground, gameBackground, activationShield, token);
                var lastYield = Stopwatch.GetTimestamp();
                AutomationAction? lastGamePress = null;
                long releasedAt = 0;
                while (repeatMode != RepeatModes.Count || completedRuns < repeatCount)
                {
                    foreach (var source in enabled)
                    {
                        // Even a count-only script of synchronous background actions must allow
                        // the dispatcher to process the emergency hotkey and redraw progress.
                        if (Stopwatch.GetElapsedTime(lastYield).TotalMilliseconds >= 12)
                        {
                            await Task.Delay(1, token);
                            lastYield = Stopwatch.GetTimestamp();
                        }
                        await WaitUntilReady(token);
                        CurrentActionChanged?.Invoke(this, source);
                        var iteration = completedRuns + 1;
                        var label = repeatMode == RepeatModes.Count ? $"{iteration}/{repeatCount}" : $"{iteration}/∞";
                        StatusChanged?.Invoke(this, L($"{engineLabel} - Run {label} - {source.ActionType}", $"{engineLabel} - Lần chạy {label} - {source.ActionType}"));
                        if (source.DelayBefore > 0) await DelayWithPauseAsync(source.DelayBefore, WaitUntilReady, token);
                        await WaitUntilReady(token);
                        syntheticFocus?.Refresh();
                        if (source is WaitAction wait)
                        {
                            await DelayWithPauseAsync(wait.Milliseconds, WaitUntilReady, token);
                            continue;
                        }
                        var visual = source is ImageScanAction or ColorScanAction;
                        var action = visual
                            ? await ResolveVisualAsync(hwnd, source, target, IsReady, WaitUntilReady, token)
                            : ClientGeometry.Adapt(source, target, hwnd);
                        if (action is null) continue;
                        Func<CancellationToken, Task> ensureReady = visual ? RequireFreshMatch : WaitUntilReady;
                        if (gameForeground || gameBackground)
                        {
                            // A frame-polled game can treat two back-to-back taps as one long hold.
                            var gap = RepeatGap(lastGamePress, action, gamePressDuration, Stopwatch.GetElapsedTime(releasedAt));
                            if (gap > 0) await DelayWithPauseAsync(gap, ensureReady, token);
                        }
                        await ensureReady(token);
                        GamePointer.ValidateAction(hwnd, action);
                        if (gameForeground)
                        {
                            await GameInputDispatcher.DispatchAsync(hwnd, action, gamePressDuration, IsReady, ensureReady, token);
                            StatusChanged?.Invoke(this, L("Foreground input sent while the target is active", "Đã gửi thao tác khi cửa sổ đích đang hoạt động"));
                        }
                        else
                        {
                            await DispatchBackgroundAsync(window, action, playbackMode, gamePressDuration, IsReady, ensureReady, token);
                        }
                        lastGamePress = action;
                        releasedAt = Stopwatch.GetTimestamp();
                    }
                    completedRuns++;
                }
            }
            finally
            {
                guardCts?.Cancel();
                if (guardTask is not null) try { await guardTask; } catch (OperationCanceledException) { }
            }
            token.ThrowIfCancellationRequested();
            StatusChanged?.Invoke(this, gameForeground
                ? L($"Game macro completed - {completedRuns} run(s)", $"Đã hoàn tất macro game - {completedRuns} lần chạy")
                : L($"Delivery finished - {completedRuns} run(s); target processing was not verified", $"Đã gửi xong - {completedRuns} lần chạy; không thể xác minh cửa sổ đích đã xử lý"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusChanged?.Invoke(this, schedule?.IsCancellationRequested == true
                ? L($"Schedule reached - stopped after {completedRuns} complete run(s)", $"Đã đến lịch dừng - kết thúc sau {completedRuns} lần chạy hoàn chỉnh")
                : L("Workflow stopped", "Đã dừng quy trình"));
        }
        finally
        {
            _autoFocusPaused = false;
            _pauseGate.Set();
            Interlocked.CompareExchange(ref _runCts, null, run);
            CurrentActionChanged?.Invoke(this, null);
        }
    }

    private static InvalidOperationException AlreadyRunning() => new(L("A workflow is already running.", "Một quy trình đang chạy."));

    internal static int RepeatGap(AutomationAction? previous, AutomationAction next, int pressDuration, TimeSpan elapsed)
    {
        static string? Chord(AutomationAction? action) => action switch
        {
            KeyPressAction tap => tap.KeyName,
            KeyHoldAction hold => hold.KeyName,
            _ => null
        };

        if (previous is null || elapsed.TotalMilliseconds >= 40) return 0;
        var sameButton = previous is ClickAction or DoubleClickAction && next is ClickAction or DoubleClickAction
            || previous is RightClickAction && next is RightClickAction;
        var sameChord = Chord(previous) is { } chord && string.Equals(chord, Chord(next), StringComparison.OrdinalIgnoreCase);
        if (!sameButton && !sameChord) return 0;
        var minimumGap = Math.Clamp(pressDuration / 2, 10, 40);
        return Math.Max(0, minimumGap - (int)elapsed.TotalMilliseconds);
    }

    internal static CancellationTokenSource? StartSchedule(PlaybackRunOptions options)
    {
        var now = DateTimeOffset.Now;
        var duration = RepeatModes.Normalize(options.Mode) switch
        {
            RepeatModes.Duration when options.Duration > TimeSpan.Zero => options.Duration,
            RepeatModes.UntilTime when options.StopAt is { } stopAt && stopAt > now => stopAt - now,
            RepeatModes.Duration => throw new InvalidOperationException(L("The run duration must be greater than zero.", "Thời lượng chạy phải lớn hơn 0.")),
            RepeatModes.UntilTime => throw new InvalidOperationException(L("The scheduled stop time must be in the future.", "Giờ dừng đã đặt phải nằm trong tương lai.")),
            _ => (TimeSpan?)null
        };
        // A separate token interrupts waits, captures and pressed input even while paused.
        return duration is null ? null : new CancellationTokenSource(duration.Value);
    }

    private async Task PrepareTargetAsync(PlaybackWindow window, bool gameForeground, bool gameBackground, ActivationShield? activationShield, CancellationToken token)
    {
        var hwnd = window.Handle;
        window.EnsureAvailable();
        if (gameForeground && (NativeMethods.IsIconic(hwnd) || !IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow())))
        {
            StatusChanged?.Invoke(this, L("Activating the target for foreground game input...", "Đang đưa cửa sổ đích lên trước để gửi thao tác..."));
            token.ThrowIfCancellationRequested();
            _windowManager.Activate(hwnd);
            await Task.Delay(180, token);
            window.EnsureAvailable();
            if (!IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow()))
                throw new InvalidOperationException(L("Windows did not allow the target to become active. Activate it once, then start with the global hotkey.", "Windows không cho phép kích hoạt cửa sổ đích. Hãy kích hoạt cửa sổ đó một lần rồi bắt đầu bằng phím tắt toàn cục."));
        }
        if (!gameForeground && NativeMethods.IsIconic(hwnd))
        {
            var foregroundBeforeRestore = NativeMethods.GetForegroundWindow();
            NativeMethods.ShowWindow(hwnd, NativeMethods.SwShowNoActivate);
            RestoreUserForegroundIfStolen(hwnd, foregroundBeforeRestore);
            await Task.Delay(150, token);
            window.EnsureAvailable();
        }
        if (gameForeground)
            StatusChanged?.Invoke(this, L("Game foreground mode - input starts only while the target is active", "Chế độ game phía trước - chỉ gửi thao tác khi cửa sổ đích đang hoạt động"));
        else if (gameBackground)
            StatusChanged?.Invoke(this, L("Experimental game background mode - no focus activation; the game may ignore input", "Chế độ game nền thử nghiệm - không kích hoạt cửa sổ, game có thể bỏ qua thao tác"));
        else if (activationShield is null)
            StatusChanged?.Invoke(this, L("The selected window is already active", "Cửa sổ đích đang hoạt động"));
        else
            StatusChanged?.Invoke(this, activationShield.IsActive
                ? L("Activation shield active - target cannot take foreground focus", "Đã bật lá chắn kích hoạt - cửa sổ đích không thể lấy focus phía trước")
                : L("Activation shield unavailable - foreground recovery remains active", "Không thể bật lá chắn kích hoạt - vẫn dùng khôi phục cửa sổ phía trước"));
    }

    private async Task<PointerAction?> ResolveVisualAsync(IntPtr hwnd, AutomationAction source, WindowTarget target,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var (timeout, poll) = source switch
        {
            ImageScanAction image => (image.TimeoutMilliseconds, image.PollIntervalMilliseconds),
            ColorScanAction color => (color.TimeoutMilliseconds, color.PollIntervalMilliseconds),
            _ => throw new InvalidOperationException("Expected a visual action.")
        };
        var disappear = source is WaitForImageAction { WaitForDisappear: true } or WaitForColorAction { WaitForDisappear: true };
        var timeoutMessage = source is ImageScanAction
            ? L(disappear ? $"Image did not disappear within {timeout:N0} ms." : $"Image was not found within {timeout:N0} ms.",
                disappear ? $"Ảnh không biến mất trong {timeout:N0} mili giây." : $"Không tìm thấy ảnh trong {timeout:N0} mili giây.")
            : L(disappear ? $"Color did not disappear within {timeout:N0} ms." : $"Color was not found within {timeout:N0} ms.",
                disappear ? $"Màu không biến mất trong {timeout:N0} mili giây." : $"Không tìm thấy màu trong {timeout:N0} mili giây.");

        (int Width, int Height) size = default;
        AutomationAction adapted = source;
        VisualMatchResult? Scan(CancellationToken ct)
        {
            var epoch = Volatile.Read(ref _pauseEpoch);
            if (!isReady()) return null;
            var currentSize = ClientGeometry.ReadSize(hwnd);
            if (size != currentSize)
            {
                size = currentSize;
                adapted = ClientGeometry.Adapt(source, target, size.Width, size.Height);
            }
            var result = adapted switch
            {
                ImageScanAction image => _visualMatching.Find(hwnd, image.TemplatePng, image.RegionX, image.RegionY,
                    image.RegionWidth, image.RegionHeight, image.SimilarityPercent / 100d, ct, image.TemplateScaleX, image.TemplateScaleY),
                ColorScanAction color => _visualMatching.FindColor(hwnd, color.ColorHex, color.Tolerance, color.MinimumPixels,
                    color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight, ct),
                _ => throw new InvalidOperationException("Expected a visual action.")
            };
            return epoch == Volatile.Read(ref _pauseEpoch) && isReady() && size == ClientGeometry.ReadSize(hwnd) ? result : null;
        }

        var match = await WaitForMatchAsync(timeout, poll, disappear, timeoutMessage, Scan, isReady, waitUntilReady, token);
        if (adapted is WaitForImageAction or WaitForColorAction) return null;
        if (size != ClientGeometry.ReadSize(hwnd))
            throw new InvalidOperationException(L("The target was resized after matching.", "Cửa sổ đích đã đổi kích thước sau khi tìm thấy điểm."));
        return CreateVisualClick(adapted, match, size.Width, size.Height);
    }

    internal static PointerAction CreateVisualClick(AutomationAction action, VisualMatchResult match, int width, int height)
    {
        var (offsetX, offsetY, right) = action switch
        {
            ClickImageAction image => (image.OffsetX, image.OffsetY, image.RightClick),
            ClickColorAction color => (color.OffsetX, color.OffsetY, color.RightClick),
            _ => throw new InvalidOperationException("Expected an image or color click.")
        };
        if (!match.Found) throw new InvalidOperationException(L("No visual match to click.", "Không có kết quả khớp để nhấp."));
        var x = (long)match.CenterX + offsetX;
        var y = (long)match.CenterY + offsetY;
        GamePointer.ValidateBounds(x, y, width, height);
        PointerAction click = right ? new RightClickAction() : new ClickAction();
        click.ClientX = (int)x;
        click.ClientY = (int)y;
        return click;
    }

    internal static async Task<VisualMatchResult> WaitForMatchAsync(int timeout, int poll, bool disappear, string timeoutMessage,
        Func<CancellationToken, VisualMatchResult?> scan, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var remaining = TimeSpan.FromMilliseconds(timeout);
        Exception? captureFailure = null;
        do
        {
            token.ThrowIfCancellationRequested();
            await waitUntilReady(token);
            token.ThrowIfCancellationRequested();
            var started = Stopwatch.GetTimestamp();
            using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Zero means one immediate scan, not a token that is cancelled before capture.
            if (timeout > 0) scanCts.CancelAfter(remaining);
            var scanToken = scanCts.Token;
            try
            {
                var match = await Task.Run(() => scan(scanToken), scanToken).WaitAsync(scanToken);
                scanToken.ThrowIfCancellationRequested();
                // A paused scan, changed client or unavailable frame never counts as disappearance.
                if (isReady() && match is not null && match.Found != disappear) return match;
                captureFailure = null;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && scanCts.IsCancellationRequested)
            {
                break;
            }
            catch (VisualCaptureException ex) when (ex.IsTransient)
            {
                captureFailure = ex;
            }
            remaining -= Stopwatch.GetElapsedTime(started);
            var delay = Math.Min(poll, (int)Math.Floor(remaining.TotalMilliseconds));
            if (delay <= 0) break;
            await DelayWithPauseAsync(delay, waitUntilReady, token);
            remaining -= TimeSpan.FromMilliseconds(delay);
        } while (remaining > TimeSpan.Zero);
        token.ThrowIfCancellationRequested();
        throw new TimeoutException(captureFailure is null ? timeoutMessage : $"{timeoutMessage} {captureFailure.Message}", captureFailure);
    }

    private static void ValidateImageAction(ImageScanAction action)
    {
        if (action.TemplatePng.Length == 0) throw new InvalidOperationException(L("Choose a PNG template before running image scan.", "Hãy chọn ảnh mẫu PNG trước khi chạy quét ảnh."));
        if (action.RegionWidth == 0 ^ action.RegionHeight == 0) throw new InvalidOperationException(L("Set both search region width and height, or leave both at zero for the full client area.", "Hãy đặt cả chiều rộng và chiều cao vùng quét, hoặc để cả hai bằng 0 để quét toàn vùng khách."));
    }

    private static void ValidateColorAction(ColorScanAction action)
    {
        if (!action.HasValidColor) throw new InvalidOperationException(L("Enter a valid color as #RRGGBB or RGB values.", "Hãy nhập màu hợp lệ theo dạng #RRGGBB hoặc RGB."));
        if (action.RegionWidth == 0 ^ action.RegionHeight == 0) throw new InvalidOperationException(L("Set both search region width and height, or leave both at zero for the full client area.", "Hãy đặt cả chiều rộng và chiều cao vùng quét, hoặc để cả hai bằng 0 để quét toàn vùng khách."));
    }

    private void RestoreUserForegroundIfStolen(IntPtr target, IntPtr previousForeground)
    {
        if (previousForeground == IntPtr.Zero || IsTargetWindow(target, previousForeground) || !NativeMethods.IsWindow(previousForeground)) return;
        if (!IsTargetWindow(target, NativeMethods.GetForegroundWindow())) return;
        if (NativeMethods.SetForegroundWindow(previousForeground))
            StatusChanged?.Invoke(this, L("Target tried to take focus - your active window was restored", "Cửa sổ đích đã thử lấy focus - cửa sổ bạn đang dùng đã được khôi phục"));
    }

    private static bool IsTargetWindow(IntPtr target, IntPtr candidate) =>
        candidate != IntPtr.Zero &&
        (candidate == target || NativeMethods.GetAncestor(candidate, NativeMethods.GaRoot) == target);

    private async Task WaitForTargetAsync(PlaybackWindow window, bool foreground, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            window.EnsureAvailable();
            var inactive = NativeMethods.IsIconic(window.Handle) ||
                (foreground && !IsTargetWindow(window.Handle, NativeMethods.GetForegroundWindow()));
            if (inactive && !_autoFocusPaused)
            {
                _autoFocusPaused = true;
                StatusChanged?.Invoke(this, foreground
                    ? L("Game macro auto-paused - return to the target to continue", "Macro game tự tạm dừng - quay lại cửa sổ đích để tiếp tục")
                    : L("Target minimized - restore it to continue", "Cửa sổ đích đã thu nhỏ - hãy khôi phục để tiếp tục"));
            }
            if (_pauseGate.IsSet && !inactive)
            {
                if (_autoFocusPaused)
                {
                    _autoFocusPaused = false;
                    StatusChanged?.Invoke(this, L("Target ready - workflow resumed", "Cửa sổ đích đã sẵn sàng - tiếp tục quy trình"));
                }
                token.ThrowIfCancellationRequested();
                return;
            }
            await Task.Delay(35, token);
        }
    }

    private readonly record struct PlaybackWindow(IntPtr Handle, uint ProcessId)
    {
        public static PlaybackWindow Bind(IntPtr hwnd)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            var window = new PlaybackWindow(hwnd, pid);
            window.EnsureAvailable();
            return window;
        }

        public bool IsOwner => ProcessId != 0 && NativeMethods.GetWindowThreadProcessId(Handle, out var pid) != 0 && pid == ProcessId;
        public bool IsAvailable => IsOwner && NativeMethods.IsWindowVisible(Handle);
        public bool IsForeground => IsTargetWindow(Handle, NativeMethods.GetForegroundWindow());

        public void EnsureAvailable()
        {
            if (!IsAvailable) throw new InvalidOperationException(L(
                "The selected window is closed, hidden or has changed owner. Select the game again.",
                "Cửa sổ đã đóng, bị ẩn hoặc đổi tiến trình. Hãy chọn lại game."));
        }

        public void EnsureRecipient(IntPtr recipient)
        {
            if (!IsOwner || (recipient != Handle && NativeMethods.GetAncestor(recipient, NativeMethods.GaRoot) != Handle))
                throw new InvalidOperationException(L("The selected input control is no longer available.", "Điều khiển đã chọn không còn khả dụng."));
        }
    }

    private void DispatchClick(IntPtr root, PointerAction action, bool twice, string playbackMode)
    {
        var screen = new POINT(action.ClientX, action.ClientY);
        if (!NativeMethods.ClientToScreen(root, ref screen)) throw new InvalidOperationException("Could not convert the client click point.");
        if (playbackMode != PlaybackModes.Win32Messages &&
            TryDispatchModernControl(root, screen, twice ? 2 : 1, playbackMode == PlaybackModes.UiAutomation, out var semanticCommand))
        {
            StatusChanged?.Invoke(this, semanticCommand
                ? L("Focus-safe semantic command sent in background", "Đã gửi lệnh ngữ nghĩa an toàn focus trong nền")
                : L("UI Automation invoked by explicit compatibility choice - target focus may change", "Đã gọi UI Automation theo lựa chọn tương thích - focus cửa sổ đích có thể thay đổi"));
            return;
        }

        if (playbackMode == PlaybackModes.UiAutomation)
        {
            throw new InvalidOperationException(L(
                $"No actionable UI Automation control was found at client point {action.ClientX}, {action.ClientY}. Choose Automatic or Classic Win32 messages for fallback.",
                $"Không tìm thấy điều khiển UI Automation có thể thao tác tại điểm {action.ClientX}, {action.ClientY}. Hãy chọn Tự động hoặc Thông điệp Win32 cổ điển để dùng phương án dự phòng."));
        }

        PostClick(root, action, false, twice);
        StatusChanged?.Invoke(this, playbackMode == PlaybackModes.Automatic
            ? L("No focus-safe semantic command found - Classic Win32 message sent", "Không tìm thấy lệnh ngữ nghĩa giữ focus - đã gửi thông điệp Win32 cổ điển")
            : L("Classic Win32 click message sent in background", "Đã gửi thông điệp nhấp Win32 cổ điển trong nền"));
    }

    private async Task GuardForegroundContinuouslyAsync(PlaybackWindow window, CancellationToken token)
    {
        var target = window.Handle;
        var userForeground = NativeMethods.GetForegroundWindow();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!window.IsOwner) return;
            var current = NativeMethods.GetForegroundWindow();
            if (IsTargetWindow(target, current)) RestoreUserForegroundIfStolen(target, userForeground);
            else if (current != IntPtr.Zero && NativeMethods.IsWindow(current)) userForeground = current;
            await Task.Delay(16, token);
        }
    }

    private void DispatchRightClick(IntPtr root, RightClickAction action)
    {
        PostClick(root, action, true, false);
        StatusChanged?.Invoke(this, L("Right-click sent through Classic Win32 messages", "Đã gửi nhấp phải bằng thông điệp Win32 cổ điển"));
    }

    private void ReportClassicKeyboard() => StatusChanged?.Invoke(this,
        L("Keyboard action sent through Classic Win32 messages", "Đã gửi thao tác bàn phím bằng thông điệp Win32 cổ điển"));

    private static bool TryDispatchModernControl(IntPtr root, POINT screenPoint, int invokeCount, bool allowFocusUnsafeUiAutomation, out bool semanticCommand)
    {
        semanticCommand = false;
        try
        {
            var rootElement = AutomationElement.FromHandle(root);
            if (rootElement is null) return false;
            var point = new System.Windows.Point(screenPoint.X, screenPoint.Y);
            AutomationElement? best = null;
            var bestArea = double.MaxValue;
            var candidates = rootElement.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            for (var i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                System.Windows.Rect bounds;
                try
                {
                    bounds = candidate.Current.BoundingRectangle;
                    if (bounds.IsEmpty || !bounds.Contains(point) || !candidate.Current.IsEnabled) continue;
                }
                catch (ElementNotAvailableException) { continue; }

                if (!SupportsBackgroundAction(candidate)) continue;
                var area = Math.Max(1, bounds.Width * bounds.Height);
                if (area < bestArea) { best = candidate; bestArea = area; }
            }
            if (best is null) return false;
            if (TryPostSemanticBackgroundAction(root, best, invokeCount))
            {
                semanticCommand = true;
                return true;
            }
            if (!allowFocusUnsafeUiAutomation) return false;
            for (var i = 0; i < invokeCount; i++)
            {
                if (!InvokeBackgroundAction(best)) return false;
                if (i + 1 < invokeCount) Thread.Sleep(Math.Min(100, (int)NativeMethods.GetDoubleClickTime() / 3));
            }
            return true;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or UnauthorizedAccessException or COMException)
        {
            return false;
        }
    }

    private static bool TryPostSemanticBackgroundAction(IntPtr root, AutomationElement element, int invokeCount)
    {
        if (FindCoreWindow(root) == IntPtr.Zero) return false;
        string automationId;
        try { automationId = element.Current.AutomationId; }
        catch (ElementNotAvailableException) { return false; }
        if (!FocusSafeSemanticCommands.TryGet(automationId, out var command)) return false;
        for (var i = 0; i < invokeCount; i++)
        {
            if (command.Text is not null) PostText(root, command.Text); else PostKey(root, command.Key!);
        }
        return true;
    }

    private static bool SupportsBackgroundAction(AutomationElement element) =>
        element.TryGetCurrentPattern(InvokePattern.Pattern, out _) ||
        element.TryGetCurrentPattern(TogglePattern.Pattern, out _) ||
        element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _) ||
        element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _);

    private static bool InvokeBackgroundAction(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) { ((InvokePattern)invoke).Invoke(); return true; }
        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) { ((TogglePattern)toggle).Toggle(); return true; }
        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection)) { ((SelectionItemPattern)selection).Select(); return true; }
        if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
        {
            var pattern = (ExpandCollapsePattern)expand;
            if (pattern.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) pattern.Expand(); else pattern.Collapse();
            return true;
        }
        return false;
    }

    private async Task DispatchBackgroundAsync(PlaybackWindow window, AutomationAction action, string playbackMode,
        int pressDuration, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var root = window.Handle;
        var game = playbackMode == PlaybackModes.GameBackground;
        switch (action)
        {
            case ClickAction or RightClickAction or DoubleClickAction when game:
                await PostGameClickAsync(window, (PointerAction)action, pressDuration, isReady, waitUntilReady, token);
                break;
            case ClickAction click: DispatchClick(root, click, false, playbackMode); break;
            case RightClickAction click: DispatchRightClick(root, click); break;
            case DoubleClickAction click: DispatchClick(root, click, true, playbackMode); break;
            case TypeTextAction text:
                var recipient = GetKeyboardRecipient(root);
                for (var i = 0; i < text.Text.Length; i++)
                {
                    if (i > 0 && i % 32 == 0) await Task.Delay(1, token);
                    await waitUntilReady(token);
                    window.EnsureRecipient(recipient);
                    Post(recipient, NativeMethods.WmChar, new IntPtr(text.Text[i]), IntPtr.Zero);
                }
                if (!game) ReportClassicKeyboard();
                break;
            case KeyPressAction key when game:
                await PostChordAsync(window, key.KeyName, pressDuration, false, isReady, waitUntilReady, token);
                break;
            case KeyPressAction key:
                PostKey(root, key.KeyName);
                ReportClassicKeyboard();
                break;
            case KeyHoldAction hold:
                await PostChordAsync(window, hold.KeyName, hold.Milliseconds, true, isReady, waitUntilReady, token);
                break;
            case DragAction drag:
                await PostDragAsync(window, drag, isReady, waitUntilReady, token);
                break;
            case ScrollAction scroll: PostScroll(root, scroll); break;
            case MovePointerAction move: PostMove(root, move); break;
            default: throw new InvalidOperationException($"Unsupported background action: {action.ActionType}.");
        }
        if (game) StatusChanged?.Invoke(this, L(
            "Background Engine v2 queued targeted input without activation - processing cannot be verified",
            "Background Engine v2 đã xếp thao tác cho cửa sổ đích mà không kích hoạt - không thể xác minh game đã xử lý"));
    }

    private static async Task PostGameClickAsync(PlaybackWindow window, PointerAction action, int duration,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var right = action is RightClickAction;
        var twice = action is DoubleClickAction;
        var cadence = (int)NativeMethods.GetDoubleClickTime();
        if (twice) duration = GameInputDispatcher.GetDoubleClickPressDuration(duration, cadence);
        var resolved = BackgroundMessageTargetResolver.Resolve(window.Handle, action.ClientX, action.ClientY);
        var recipient = resolved.Hwnd;
        var position = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        var state = right ? NativeMethods.MkRButton : NativeMethods.MkLButton;
        var up = right ? NativeMethods.WmRButtonUp : NativeMethods.WmLButtonUp;
        for (var index = 0; index < (twice ? 2 : 1); index++)
        {
            var down = right ? NativeMethods.WmRButtonDown : index == 0 ? NativeMethods.WmLButtonDown : NativeMethods.WmLButtonDblClk;
            var completed = await HeldGameInput.PlayAsync(duration, false, isReady, waitUntilReady, held =>
            {
                window.EnsureRecipient(recipient);
                GamePointer.ValidateAction(window.Handle, action);
                Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, position);
                held.Press(() => Post(recipient, down, new IntPtr(state), position), () =>
                {
                    window.EnsureRecipient(recipient);
                    Post(recipient, up, IntPtr.Zero, position);
                });
                return true;
            }, token);
            if (!twice || index != 0 || !completed ||
                !await GameInputDispatcher.DelayWhileReadyAsync(GameInputDispatcher.GetDoubleClickGapDuration(cadence), isReady, token)) break;
        }
    }

    private static Task PostChordAsync(PlaybackWindow window, string name, int duration, bool resume,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var keys = GameInputDispatcher.ResolveChord(name);
        return HeldGameInput.PlayAsync(duration, resume, isReady, waitUntilReady, held =>
        {
            var recipient = GetKeyboardRecipient(window.Handle);
            window.EnsureRecipient(recipient);
            PressPostedChord(window, recipient, keys, held);
            return true;
        }, token);
    }

    private static void PressPostedChord(PlaybackWindow window, IntPtr recipient, IReadOnlyList<ushort> keys, HeldGameInput held)
    {
        var altDown = false;
        foreach (var key in keys)
        {
            var scan = GameInputDispatcher.MapScanCode(recipient, key);
            var isAlt = KeyNames.IsAlt(key);
            var context = altDown;
            held.Press(
                () => PostKeyMessage(recipient, key, scan, false, context),
                () =>
                {
                    window.EnsureRecipient(recipient);
                    PostKeyMessage(recipient, key, scan, true, context || isAlt);
                });
            altDown |= isAlt;
        }
    }

    private static Task PostDragAsync(PlaybackWindow window, DragAction action, Func<bool> isReady,
        Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var root = window.Handle;
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.StartX, action.StartY);
        var recipient = resolved.Hwnd;
        var current = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        return HeldGameInput.PlayAsync(action.Milliseconds, true, isReady, waitUntilReady, held =>
        {
            window.EnsureRecipient(recipient);
            GamePointer.ValidateAction(root, action);
            Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, current);
            held.Press(() => Post(recipient, NativeMethods.WmLButtonDown, new IntPtr(NativeMethods.MkLButton), current),
                () =>
                {
                    window.EnsureRecipient(recipient);
                    Post(recipient, NativeMethods.WmLButtonUp, IntPtr.Zero, current);
                });
            return true;
        }, token, progress =>
        {
            var x = (int)Math.Round(action.StartX + (action.EndX - action.StartX) * progress);
            var y = (int)Math.Round(action.StartY + (action.EndY - action.StartY) * progress);
            window.EnsureRecipient(recipient);
            GamePointer.ValidateClientPoint(root, x, y);
            var point = BackgroundMessageTargetResolver.TranslateRootPoint(root, recipient, x, y);
            current = PackPoint(point.X, point.Y);
            token.ThrowIfCancellationRequested();
            Post(recipient, NativeMethods.WmMouseMove, new IntPtr(NativeMethods.MkLButton), current);
        });
    }

    public void Pause()
    {
        if (!IsRunning) return;
        Interlocked.Increment(ref _pauseEpoch);
        _pauseGate.Reset();
        StatusChanged?.Invoke(this, L("Paused", "Đã tạm dừng"));
    }

    public void Resume()
    {
        if (!IsRunning) return;
        _pauseGate.Set();
        StatusChanged?.Invoke(this, L("Resuming...", "Đang tiếp tục..."));
    }

    public void Stop()
    {
        var run = Volatile.Read(ref _runCts);
        try { run?.Cancel(); }
        catch (ObjectDisposedException) { } // Run completed concurrently.
        _pauseGate.Set();
    }

    internal static async Task DelayWithPauseAsync(int milliseconds, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var remaining = TimeSpan.FromMilliseconds(milliseconds);
        while (remaining > TimeSpan.Zero)
        {
            token.ThrowIfCancellationRequested();
            await waitUntilReady(token);
            var started = Stopwatch.GetTimestamp();
            await Task.Delay(Math.Clamp((int)Math.Ceiling(remaining.TotalMilliseconds), 1, 35), token);
            remaining -= Stopwatch.GetElapsedTime(started);
        }
    }

    private static void PostClick(IntPtr root, PointerAction action, bool right, bool twice)
    {
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        var recipient = resolved.Hwnd;
        var position = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        var down = right ? NativeMethods.WmRButtonDown : NativeMethods.WmLButtonDown;
        var up = right ? NativeMethods.WmRButtonUp : NativeMethods.WmLButtonUp;
        var state = right ? NativeMethods.MkRButton : NativeMethods.MkLButton;
        Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, position);
        Post(recipient, down, new IntPtr(state), position);
        Post(recipient, up, IntPtr.Zero, position);
        if (twice)
        {
            Post(recipient, NativeMethods.WmLButtonDblClk, new IntPtr(NativeMethods.MkLButton), position);
            Post(recipient, NativeMethods.WmLButtonUp, IntPtr.Zero, position);
        }
    }

    private static void PostScroll(IntPtr root, ScrollAction action)
    {
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        var screen = new POINT(action.ClientX, action.ClientY);
        if (!NativeMethods.ClientToScreen(root, ref screen)) throw new InvalidOperationException("Could not convert the client scroll point.");
        var wheel = new IntPtr(unchecked((int)((uint)(ushort)(short)action.Delta << 16)));
        Post(resolved.Hwnd, NativeMethods.WmMouseWheel, wheel, PackPoint(screen.X, screen.Y));
    }

    private static void PostMove(IntPtr root, MovePointerAction action)
    {
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        Post(resolved.Hwnd, NativeMethods.WmMouseMove, IntPtr.Zero, PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y));
    }

    private static void PostText(IntPtr root, string text)
    {
        var recipient = GetKeyboardRecipient(root);
        foreach (var ch in text) Post(recipient, NativeMethods.WmChar, new IntPtr(ch), IntPtr.Zero);
    }

    private static void PostKey(IntPtr root, string keyName)
    {
        var window = PlaybackWindow.Bind(root);
        using var held = new HeldGameInput(CancellationToken.None);
        PressPostedChord(window, GetKeyboardRecipient(root), GameInputDispatcher.ResolveChord(keyName), held);
    }

    private static IntPtr GetKeyboardRecipient(IntPtr root)
    {
        var threadId = NativeMethods.GetWindowThreadProcessId(root, out _);
        var info = new GUITHREADINFO { Size = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (NativeMethods.GetGUIThreadInfo(threadId, ref info) && info.Focus != IntPtr.Zero && NativeMethods.GetAncestor(info.Focus, NativeMethods.GaRoot) == root) return info.Focus;
        var coreWindow = FindCoreWindow(root);
        return coreWindow != IntPtr.Zero ? coreWindow : root;
    }

    private static IntPtr FindCoreWindow(IntPtr root)
    {
        var coreWindow = IntPtr.Zero;
        NativeMethods.EnumChildWindows(root, (candidate, _) =>
        {
            var className = new System.Text.StringBuilder(256);
            NativeMethods.GetClassName(candidate, className, className.Capacity);
            if (!string.Equals(className.ToString(), "Windows.UI.Core.CoreWindow", StringComparison.Ordinal)) return true;
            coreWindow = candidate;
            return false;
        }, IntPtr.Zero);
        return coreWindow;
    }

    private static void PostKeyMessage(IntPtr hwnd, ushort key, uint scan, bool up, bool altDown)
    {
        var (message, virtualKey, parameter) = CreateKeyMessage(key, scan, up, altDown);
        Post(hwnd, message, new IntPtr(virtualKey), new IntPtr(parameter));
    }

    internal static (int Message, ushort Key, long Parameter) CreateKeyMessage(ushort key, uint scan, bool up, bool altDown)
    {
        var parameter = 1L | ((long)(scan & 0xFF) << 16);
        if (GameInputDispatcher.IsExtendedKey(key) || (scan >> 8) == 0xE0) parameter |= 1L << 24;
        if (altDown) parameter |= 1L << 29;
        if (up) parameter |= 1L << 30 | 1L << 31;
        var message = altDown || KeyNames.IsAlt(key) || key == 0x79 // F10 also uses WM_SYSKEYDOWN.
            ? up ? NativeMethods.WmSysKeyUp : NativeMethods.WmSysKeyDown
            : up ? NativeMethods.WmKeyUp : NativeMethods.WmKeyDown;
        return (message, KeyNames.MessageKey(key), parameter);
    }

    internal static ushort ToVirtualKey(string key) => KeyNames.ToVirtualKey(key);

    private static IntPtr PackPoint(int x, int y) => new((y & 0xFFFF) << 16 | (x & 0xFFFF));
    private static void Post(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam)
    {
        if (!NativeMethods.PostMessage(hwnd, message, wParam, lParam)) throw new InvalidOperationException("The target window rejected a background input message.");
    }

    private static string L(string english, string vietnamese) => LocalizationService.Language == "vi" ? vietnamese : english;

    private sealed class ActivationShield : IDisposable
    {
        private readonly PlaybackWindow _window;
        private IntPtr _hwnd => _window.Handle;
        private readonly bool _addedNoActivate;
        public bool IsActive { get; }

        public ActivationShield(PlaybackWindow window)
        {
            _window = window;
            var hwnd = window.Handle;
            if (!window.IsOwner || window.IsForeground) return;
            var originalStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
            var shieldedStyle = new IntPtr(originalStyle.ToInt64() | NativeMethods.WsExNoActivate);
            if (shieldedStyle == originalStyle) { IsActive = true; return; }
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, shieldedStyle);
            _addedNoActivate = (NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64() & NativeMethods.WsExNoActivate) != 0;
            if (!_addedNoActivate) return;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
            IsActive = true;
        }

        public void Dispose()
        {
            if (!_addedNoActivate || !_window.IsOwner) return;
            // The game may have changed other style flags, e.g. when going borderless.
            var current = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle).ToInt64();
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle, new IntPtr(current & ~NativeMethods.WsExNoActivate));
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }
    }

    internal sealed class SyntheticFocusSession : IDisposable
    {
        private readonly Func<bool> _isBackground;
        private readonly Func<int, int, bool> _post;
        private long _lastRefresh;
        private bool _sentActivation;

        public SyntheticFocusSession(Func<bool> isBackground, Func<int, int, bool> post)
        {
            _isBackground = isBackground;
            _post = post;
            Refresh(force: true);
        }

        public void Refresh(bool force = false)
        {
            if (!_isBackground()) { _sentActivation = false; return; }
            var now = Environment.TickCount64;
            if (!force && now - _lastRefresh < 750) return;
            _lastRefresh = now;
            _sentActivation |= PostWhileBackground(NativeMethods.WmActivateApp, 1);
            _sentActivation |= PostWhileBackground(NativeMethods.WmNcActivate, 1);
            _sentActivation |= PostWhileBackground(NativeMethods.WmActivate, 1);
            _sentActivation |= PostWhileBackground(NativeMethods.WmSetFocus, 0);
        }

        private bool PostWhileBackground(int message, int value) =>
            _isBackground() && _post(message, value);

        public void Dispose()
        {
            if (!_sentActivation || !_isBackground()) return;
            _sentActivation = false;
            PostWhileBackground(NativeMethods.WmKillFocus, 0);
            PostWhileBackground(NativeMethods.WmActivate, 0);
            PostWhileBackground(NativeMethods.WmNcActivate, 0);
            PostWhileBackground(NativeMethods.WmActivateApp, 0);
        }
    }

    public void Dispose() => Stop();
}
