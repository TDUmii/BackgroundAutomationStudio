using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public sealed partial class BackgroundAutomationRunner : IAutomationRunner, IRunSignalSource, IDisposable
{
    private readonly IWindowManager _windowManager;
    private readonly Func<string> _playbackModeProvider;
    private readonly Func<int> _gamePressDurationProvider;
    private readonly IVisualMatchingService _visualMatching;
    private readonly bool _allowForegroundRecovery;
    private readonly InputPause _pauseGate = new();
    private CancellationTokenSource? _runCts;
    private volatile bool _autoFocusPaused;
    private int _targetReadinessEpoch;

    public BackgroundAutomationRunner(IWindowManager windowManager, Func<string>? playbackModeProvider = null, Func<int>? gamePressDurationProvider = null, IVisualMatchingService? visualMatching = null)
        : this(windowManager, playbackModeProvider, gamePressDurationProvider, visualMatching, allowForegroundRecovery: true) { }

    // The quiet practice verifier supplies its own guarded, non-activating window.
    // It must fail closed instead of restoring any application on the user's desktop.
    internal BackgroundAutomationRunner(IWindowManager windowManager, Func<string>? playbackModeProvider,
        Func<int>? gamePressDurationProvider, IVisualMatchingService? visualMatching, bool allowForegroundRecovery)
    {
        _allowForegroundRecovery = allowForegroundRecovery;
        _windowManager = windowManager;
        _playbackModeProvider = playbackModeProvider ?? (() => PlaybackModes.Automatic);
        _gamePressDurationProvider = gamePressDurationProvider ?? (() => AppSettings.DefaultGamePressDurationMilliseconds);
        _visualMatching = visualMatching ?? new VisualMatchingService();
    }

    public bool IsRunning => Volatile.Read(ref _runCts) is not null;
    public bool IsPaused => IsRunning && (!_pauseGate.IsSet || _autoFocusPaused);
    public event EventHandler<AutomationAction?>? CurrentActionChanged;
    public event EventHandler<string>? StatusChanged;
    private event Action<RunSignal>? Signal;
    event Action<RunSignal>? IRunSignalSource.PlaybackSignal
    {
        add => Signal += value;
        remove => Signal -= value;
    }

    public async Task RunAsync(WindowTarget target, IReadOnlyList<AutomationAction> actions, PlaybackRunOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsRunning) throw AlreadyRunning();
        var enabled = PlaybackSteps.Enabled(actions, cancellationToken);
        var playbackMode = PlaybackModes.Normalize(_playbackModeProvider());
        if (!_allowForegroundRecovery && (playbackMode != PlaybackModes.GameBackground || !target.IsPractice || target.IsSteam))
            throw new InvalidOperationException("Passive delivery requires a background practice room.");
        if (enabled.Count == 0) throw new InvalidOperationException(L("Enable at least one workflow action before running.", "Hãy bật ít nhất một thao tác trước khi chạy."));
        // Reject a malformed saved chord before activation, even if it appears late in a workflow.
        foreach (var action in enabled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (action is KeyPressAction key) GameInputDispatcher.ResolveChord(key.KeyName);
            if (action is KeyHoldAction hold) GameInputDispatcher.ResolveChord(hold.KeyName);
            if (action is GamePointerAction gesture) PointerKeyRules.Validate(gesture, cancellationToken, playbackMode);
            VisualConfirmation.Validate(action);
            if (action is IVisualKeyWait) VisualKeyWait.Validate(action, playbackMode);
            if (action is ImageScanAction image) ValidateImageAction(image);
            if (action is ColorScanAction color) ValidateColorAction(color);
        }

        var hwnd = _windowManager.Resolve(target);
        if (hwnd == IntPtr.Zero && target.ResolutionHint != null)
            throw new InvalidOperationException(target.ResolutionHint);
        var window = PlaybackWindow.Bind(hwnd);
        WindowManager.RequireBinding(target, hwnd, window.ProcessId, window.ThreadId);
        if (target.IsSteam && (target.ProcessId != window.ProcessId || target.LastKnownHwnd != hwnd.ToInt64() ||
                               target.VerifySteamWindow?.Invoke(hwnd) != true))
            throw new InvalidOperationException(L("The Steam target changed. Reconnect before running.",
                "Cửa sổ game Steam đã thay đổi. Hãy kết nối lại trước khi chạy."));
        var repeatMode = RepeatModes.Normalize(options.Mode);
        var repeatCount = Math.Clamp(options.RepeatCount, 1, 1_000_000);
        var engineLabel = $"{LocalizationService.Get("EngineActive")} {PlaybackModes.GetIndex(playbackMode)} · {LocalizationService.Get(PlaybackModes.GetResourceKey(playbackMode))}";
        var gameForeground = playbackMode == PlaybackModes.GameForeground;
        var gameBackground = playbackMode == PlaybackModes.GameBackground;
        var gamePressDuration = AppSettings.NormalizeGamePressDuration(_gamePressDurationProvider());
        using var schedule = StartSchedule(options);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, schedule?.Token ?? CancellationToken.None);
        var token = run.Token;
        if (Interlocked.CompareExchange(ref _runCts, run, null) is not null) throw AlreadyRunning();

        bool IsReady() => !token.IsCancellationRequested && _pauseGate.IsSet && window.IsAvailable && !NativeMethods.IsIconic(hwnd)
            && (!gameForeground || IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow()))
            && (_allowForegroundRecovery || !window.IsForeground);
        Task WaitUntilReady(CancellationToken ct) => WaitForTargetAsync(window, gameForeground, ct);

        long completedRuns = 0;
        void ReportStep(AutomationAction step)
        {
            token.ThrowIfCancellationRequested();
            CurrentActionChanged?.Invoke(this, step);
            token.ThrowIfCancellationRequested();
            var iteration = completedRuns + 1;
            var label = repeatMode == RepeatModes.Count ? $"{iteration}/{repeatCount}" : $"{iteration}/∞";
            var name = Infrastructure.ActionTypeLocalizationConverter.Translate(step.ActionType);
            StatusChanged?.Invoke(this, L($"{engineLabel} - Run {label} - {name}", $"{engineLabel} - Lượt {label} - {name}"));
        }
        void NextLinkedStep(AutomationAction step)
        {
            Signal?.Invoke(RunSignal.InputSubmitted);
            ReportStep(step);
        }
        _autoFocusPaused = false;
        try
        {
            await WaitForManualResumeAsync(token);
            // Some engines stop updating after a false WM_KILLFOCUS, even though the real
            // foreground never changed. A run started in the active game needs no focus shim.
            var guardBackground = _allowForegroundRecovery && !gameForeground && !window.IsForeground;
            using var activationShield = guardBackground ? new ActivationShield(window) : null;
            using var syntheticFocus = guardBackground && gameBackground ? new SyntheticFocusSession(
                () => window.IsOwner && !window.IsForeground,
                (message, value) => NativeMethods.PostMessage(hwnd, message, new IntPtr(value), IntPtr.Zero)) : null;
            using var guardCts = guardBackground ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            var guardTask = guardCts is null ? null : GuardForegroundContinuouslyAsync(window, activationShield!, guardCts.Token);
            try
            {
                await PrepareTargetAsync(window, gameForeground, gameBackground, activationShield, token);
                if (enabled.Any(step => step is PointerAction or DragAction or ImageScanAction or ColorScanAction))
                {
                    // Restoration or a foreground activation can resize a game. Check the
                    // resulting client before sending even the first key in a mixed workflow.
                    await WaitUntilReady(token);
                    var size = ClientGeometry.ReadSize(hwnd);
                    if (enabled.Count > 1000 || enabled.Any(step => step is ImageScanAction))
                        await Task.Run(() => WorkflowPreflight.Validate(enabled, target, size, token, playbackMode), token);
                    else WorkflowPreflight.Validate(enabled, target, size, token, playbackMode);
                    window.EnsureAvailable();
                    if (ClientGeometry.ReadSize(hwnd) != size)
                        throw new InvalidOperationException(L("The game resized during validation. Wait for it to settle and try again.",
                            "Game đã đổi kích thước khi kiểm tra. Hãy chờ cửa sổ ổn định rồi chạy lại."));
                }
                var lastYield = Stopwatch.GetTimestamp();
                AutomationAction? lastGamePress = null;
                long releasedAt = 0;
                while (repeatMode != RepeatModes.Count || completedRuns < repeatCount)
                {
                    for (var step = 0; step < enabled.Count; step++)
                    {
                        var source = enabled[step];
                        // Even a count-only script of synchronous background actions must allow
                        // the dispatcher to process the emergency hotkey and redraw progress.
                        if (Stopwatch.GetElapsedTime(lastYield).TotalMilliseconds >= 12)
                        {
                            await Task.Delay(1, token);
                            lastYield = Stopwatch.GetTimestamp();
                        }
                        await WaitUntilReady(token);
                        ReportStep(source);
                        if (source.DelayBefore > 0) await DelayWithPauseAsync(source.DelayBefore, WaitUntilReady, token);
                        await WaitUntilReady(token);
                        syntheticFocus?.Refresh();
                        if (source is WaitAction wait)
                        {
                            await DelayWithPauseAsync(wait.Milliseconds, WaitUntilReady, token);
                            Signal?.Invoke(RunSignal.WaitCompleted);
                            continue;
                        }
                        AutomationAction action;
                        Action? validateMatch = null;
                        Func<CancellationToken, Task> ensureReady = WaitUntilReady;
                        if (source is VisualScanAction visualStep)
                        {
                            VisualKeyWait.Delivery? keyWait = null;
                            if (source is IVisualKeyWait { HoldKeys: not null })
                            {
                                var gap = RepeatGap(lastGamePress, source, gamePressDuration, Stopwatch.GetElapsedTime(releasedAt));
                                if (gap > 0) await DelayWithPauseAsync(gap, WaitUntilReady, token);
                                await WaitUntilReady(token);
                                keyWait = BindVisualWait(window, gameForeground) with
                                {
                                    Started = () => Signal?.Invoke(RunSignal.HoldStarted)
                                };
                            }
                            var visual = await ResolveVisualAsync(hwnd, visualStep, target, IsReady, WaitUntilReady, token, keyWait);
                            Signal?.Invoke(RunSignal.VisualGatePassed);
                            if (visual == null)
                            {
                                if (keyWait?.Pressed == true)
                                {
                                    lastGamePress = source;
                                    releasedAt = Stopwatch.GetTimestamp();
                                }
                                continue;
                            }
                            action = visual.Action;
                            validateMatch = () => visual.Validate(IsReady(), _pauseGate.Epoch,
                                ClientGeometry.ReadSize(hwnd), Stopwatch.GetTimestamp());
                            ensureReady = ct =>
                            {
                                ct.ThrowIfCancellationRequested();
                                validateMatch();
                                return Task.CompletedTask;
                            };
                        }
                        else action = ClientGeometry.Adapt(source, target, hwnd);
                        if (gameForeground || gameBackground)
                        {
                            // A frame-polled game can treat two back-to-back taps as one long hold.
                            var gap = RepeatGap(lastGamePress, action, gamePressDuration, Stopwatch.GetElapsedTime(releasedAt));
                            if (gap > 0) await DelayWithPauseAsync(gap, ensureReady, token);
                        }
                        await ensureReady(token);
                        GamePointer.ValidateAction(hwnd, action);
                        if ((gameForeground || gameBackground) && action is (KeyHoldAction or GamePointerAction { HasGameGesture: true }) &&
                            GameHoldSequence.Read(enabled, step, token) is { } segments)
                        {
                            if (gameForeground)
                                await GameInputDispatcher.PlayLinkedHoldsAsync(hwnd, segments, _pauseGate, IsReady, WaitUntilReady, NextLinkedStep, token, gamePressDuration, target);
                            else
                                await PostLinkedHoldsAsync(window, segments, IsReady, WaitUntilReady, NextLinkedStep, token, gamePressDuration, target);
                            token.ThrowIfCancellationRequested();
                            step += segments.Count - 1;
                            action = segments[^1].Row;
                            StatusChanged?.Invoke(this, gameForeground
                                ? L("Sent the game input sequence", "Đã gửi chuỗi thao tác game")
                                : L("Queued the game input sequence. Game processing cannot be verified.", "Đã gửi chuỗi thao tác game trong nền. Không thể xác minh game đã xử lý."));
                        }
                        else if (gameForeground)
                        {
                            await GameInputDispatcher.DispatchAsync(hwnd, action, gamePressDuration, IsReady, ensureReady, _pauseGate, token, validateMatch);
                            token.ThrowIfCancellationRequested();
                            StatusChanged?.Invoke(this, L("Foreground input sent while the target is active", "Đã gửi thao tác khi cửa sổ đích đang hoạt động"));
                        }
                        else
                        {
                            await DispatchBackgroundAsync(window, action, playbackMode, gamePressDuration, IsReady, ensureReady, token, validateMatch);
                        }
                        Signal?.Invoke(RunSignal.InputSubmitted);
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
        catch (GameInputInterruptedException interruption) when (interruption.ManualPause && !token.IsCancellationRequested)
        {
            // A deliberate pause in a one-shot gesture is a safe stop, never a completed run.
            Signal?.Invoke(RunSignal.PausedMidAction);
            StatusChanged?.Invoke(this, interruption.Message);
        }
        catch (Exception error) when (token.IsCancellationRequested && error is OperationCanceledException or GameInputInterruptedException)
        {
            Signal?.Invoke(schedule?.IsCancellationRequested == true ? RunSignal.ScheduleReached : RunSignal.Stopped);
            StatusChanged?.Invoke(this, schedule?.IsCancellationRequested == true
                ? L($"Schedule reached - stopped after {completedRuns} complete run(s)", $"Đã đến lịch dừng - kết thúc sau {completedRuns} lần chạy hoàn chỉnh")
                : L("Workflow stopped", "Đã dừng quy trình"));
        }
        finally
        {
            _autoFocusPaused = false;
            _pauseGate.Resume();
            Interlocked.CompareExchange(ref _runCts, null, run);
            CurrentActionChanged?.Invoke(this, null);
        }
    }

    private static InvalidOperationException AlreadyRunning() => new(L("A workflow is already running.", "Một quy trình đang chạy."));

    internal static int RepeatGap(AutomationAction? previous, AutomationAction next, int pressDuration, TimeSpan elapsed)
    {
        static string? Chord(AutomationAction? action, bool atEnd) => action switch
        {
            KeyPressAction tap => tap.KeyName,
            KeyHoldAction hold => hold.KeyName,
            IVisualKeyWait wait => wait.HoldKeys,
            DragAction { KeyChanges: { Count: > 0 } changes } when atEnd => changes[^1].Keys,
            GamePointerAction pointer => pointer.HeldKeys,
            _ => null
        };

        if (previous is null || elapsed.TotalMilliseconds >= 40) return 0;
        static bool LeftButton(AutomationAction action) =>
            action is ClickAction or DoubleClickAction or DragAction { IsStationary: true };
        var sameButton = LeftButton(previous) && LeftButton(next)
            || previous is RightClickAction && next is RightClickAction;
        // Independent rows need a release interval for the same physical chord even
        // when the order or left-hand alias differs. Linked rows never come here.
        var last = Chord(previous, atEnd: true);
        var first = Chord(next, atEnd: false);
        var sameChord = last != null && string.Equals(last, first, StringComparison.OrdinalIgnoreCase);
        if (!sameButton && !sameChord && KeyNames.TryResolve(last, out var before) && KeyNames.TryResolve(first, out var after))
        {
            for (var i = 0; i < before.Length; i++) before[i] = KeyNames.PhysicalKey(before[i]);
            for (var i = 0; i < after.Length; i++) after[i] = KeyNames.PhysicalKey(after[i]);
            sameChord = previous is IVisualKeyWait || next is IVisualKeyWait
                ? PointerKeyRules.Share(before, after) : PointerKeyRules.Same(before, after);
        }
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
        await WaitForManualResumeAsync(token);
        window.EnsureAvailable();
        if (!_allowForegroundRecovery)
        {
            RequirePassiveWindow(window);
            return;
        }
        if (gameForeground && (NativeMethods.IsIconic(hwnd) || !IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow())))
        {
            StatusChanged?.Invoke(this, L("Activating the target for foreground game input...", "Đang đưa cửa sổ đích lên trước để gửi thao tác..."));
            await WaitForManualResumeAsync(token);
            window.EnsureAvailable();
            if (!window.IsForeground || NativeMethods.IsIconic(hwnd)) _windowManager.Activate(hwnd);
            await Task.Delay(180, token);
            await WaitForManualResumeAsync(token);
            window.EnsureAvailable();
            if (!IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow()))
                throw new InvalidOperationException(L("Windows did not allow the target to become active. Activate it once, then start with the global hotkey.", "Windows không cho phép kích hoạt cửa sổ đích. Hãy kích hoạt cửa sổ đó một lần rồi bắt đầu bằng phím tắt toàn cục."));
        }
        if (!gameForeground && NativeMethods.IsIconic(hwnd))
        {
            var foregroundBeforeRestore = NativeMethods.GetForegroundWindow();
            var epoch = _pauseGate.Epoch;
            await WaitForManualResumeAsync(token);
            window.EnsureAvailable();
            NativeMethods.ShowWindow(hwnd, NativeMethods.SwShowNoActivate);
            RestoreUserForegroundIfStolen(hwnd, foregroundBeforeRestore, epoch, token);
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

    internal sealed record VisualClick(PointerAction Action, int Epoch, (int Width, int Height) Size, long MatchedAt)
    {
        public void Validate(bool ready, int currentEpoch, (int Width, int Height) size, long now)
        {
            // Waiting for a physically held modifier or a slow UI thread can invalidate a
            // formerly correct match even when the target window is still active.
            if (!ready || currentEpoch != Epoch || size != Size || Stopwatch.GetElapsedTime(MatchedAt, now).TotalMilliseconds > 500)
                throw new InvalidOperationException(L(
                    "The visual match expired or the target changed. Run again to find a fresh point.",
                    "Điểm khớp đã quá cũ hoặc cửa sổ đích đã thay đổi. Hãy chạy lại để tìm điểm mới."));
        }
    }

    private async Task<VisualClick?> ResolveVisualAsync(IntPtr hwnd, VisualScanAction source, WindowTarget target,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token, VisualKeyWait.Delivery? keyWait = null)
    {
        var timeout = source.TimeoutMilliseconds;
        var poll = source.PollIntervalMilliseconds;
        var disappear = source is WaitForImageAction { WaitForDisappear: true } or WaitForColorAction { WaitForDisappear: true };
        token.ThrowIfCancellationRequested();
        var timeoutMessage = source is ImageScanAction
            ? L(disappear ? $"Image did not disappear within {timeout:N0} ms." : $"Image was not found within {timeout:N0} ms.",
                disappear ? $"Ảnh không biến mất trong {timeout:N0} mili giây." : $"Không tìm thấy ảnh trong {timeout:N0} mili giây.")
            : L(disappear ? $"Color did not disappear within {timeout:N0} ms." : $"Color was not found within {timeout:N0} ms.",
                disappear ? $"Màu không biến mất trong {timeout:N0} mili giây." : $"Không tìm thấy màu trong {timeout:N0} mili giây.");

        (int Width, int Height) size = default;
        var matchedEpoch = 0;
        long matchedAt = 0;
        AutomationAction adapted = source;
        VisualMatchResult? Scan(CancellationToken ct)
        {
            var epoch = _pauseGate.Epoch;
            if (!isReady()) return null;
            var currentSize = ClientGeometry.ReadSize(hwnd);
            if (size != currentSize)
            {
                size = currentSize;
                adapted = ClientGeometry.Adapt(source, target, size.Width, size.Height);
            }
            var scanStarted = Stopwatch.GetTimestamp();
            var result = adapted switch
            {
                ImageScanAction image => _visualMatching.Find(hwnd, image.TemplatePng, image.RegionX, image.RegionY,
                    image.RegionWidth, image.RegionHeight, image.SimilarityPercent / 100d, ct, image.TemplateScaleX, image.TemplateScaleY),
                ColorScanAction color => _visualMatching.FindColor(hwnd, color.ColorHex, color.Tolerance, color.MinimumPixels,
                    color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight, ct),
                _ => throw new InvalidOperationException("Expected a visual action.")
            };
            // A resize can complete and reverse while the scan is in flight. Verify the
            // actual pixel buffer too, before accepting either presence or disappearance.
            if (epoch != _pauseGate.Epoch || !isReady() || size != ClientGeometry.ReadSize(hwnd) || !result.CoversClient(size)) return null;
            matchedEpoch = epoch;
            // Matching can take longer than the click's entire 500 ms safety window.
            // Custom matchers without a pixel timestamp use the conservative scan start.
            matchedAt = result.SourceFrame?.ReadyAt ?? scanStarted;
            return result;
        }

        var evidence = new VisualWaitEvidence();
        if (keyWait != null)
        {
            await VisualKeyWait.PlayAsync((IVisualKeyWait)source, timeoutMessage, Scan, isReady, _pauseGate, keyWait, token, evidence: evidence)
                .ConfigureAwait(false);
            return null;
        }
        var confirmations = source.Confirmations;
        if (confirmations > 1)
            timeoutMessage = L($"Visual condition not confirmed within {timeout:N0} ms.",
                $"Chưa xác nhận được điều kiện hình ảnh trong {timeout:N0} mili giây.");
        VisualConfirmationContext ReadContext()
        {
            var client = ClientGeometry.ReadSize(hwnd);
            var active = IsTargetWindow(hwnd, NativeMethods.GetForegroundWindow());
            return new(_pauseGate.Epoch, Volatile.Read(ref _targetReadinessEpoch), active, client);
        }
        var match = await WaitForMatchAsync(timeout, poll, disappear, timeoutMessage, Scan, isReady, waitUntilReady, token,
            evidence, confirmations, source is ClickImageAction or ClickColorAction, confirmations > 1 ? ReadContext : null);
        if (adapted is WaitForImageAction or WaitForColorAction) return null;
        if (size != ClientGeometry.ReadSize(hwnd))
            throw new InvalidOperationException(L("The target was resized after matching.", "Cửa sổ đích đã đổi kích thước sau khi tìm thấy điểm."));
        return new VisualClick(CreateVisualClick(adapted, match, size.Width, size.Height), matchedEpoch, size, matchedAt);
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
        Func<CancellationToken, VisualMatchResult?> scan, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady,
        CancellationToken token, VisualWaitEvidence? evidence = null, int confirmations = 1, bool stableCenter = false,
        Func<VisualConfirmationContext>? readContext = null)
    {
        var tracker = confirmations == 1 ? null : new VisualConfirmationTracker(confirmations, disappear, stableCenter);
        var remaining = TimeSpan.FromMilliseconds(timeout);
        Exception? captureFailure = null;

        Task CheckReadiness(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Reuse the existing pause-aware delay slices to notice a resize, minimize
            // or change of focus between scans, even when it reverts before the next one.
            if (tracker is { Current: > 0 } && (!isReady() || tracker.Changed(readContext?.Invoke())))
            {
                tracker.Reset(evidence);
            }
            return waitUntilReady(ct);
        }

        Func<CancellationToken, Task> ready = tracker == null ? waitUntilReady : CheckReadiness;
        do
        {
            token.ThrowIfCancellationRequested();
            await ready(token);
            token.ThrowIfCancellationRequested();
            var started = Stopwatch.GetTimestamp();
            using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Zero means one immediate scan, not a token that is cancelled before capture.
            if (timeout > 0) scanCts.CancelAfter(remaining);
            var scanToken = scanCts.Token;
            try
            {
                var context = tracker == null ? null : readContext?.Invoke();
                var match = await Task.Run(() => scan(scanToken), scanToken).WaitAsync(scanToken);
                scanToken.ThrowIfCancellationRequested();
                // CancelAfter can itself run late on a busy system. A frame delivered outside
                // the remaining time must never authorize a later click, even if its token won the race.
                if (!ScanWithinDeadline(timeout, remaining, Stopwatch.GetElapsedTime(started))) break;
                // A paused scan, changed client or unavailable frame never counts as disappearance.
                if (!isReady() || tracker != null && context != readContext?.Invoke()) match = null;
                // Readiness may cross a stop or deadline while querying window ownership/focus.
                scanToken.ThrowIfCancellationRequested();
                if (!ScanWithinDeadline(timeout, remaining, Stopwatch.GetElapsedTime(started))) break;
                if (tracker == null)
                {
                    evidence?.Observe(match);
                    if (match is not null && match.Found != disappear) return match;
                }
                else if (tracker.Observe(match, context, evidence) && match != null) return match;
                captureFailure = null;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && scanCts.IsCancellationRequested)
            {
                break;
            }
            catch (VisualCaptureException ex) when (ex.IsTransient)
            {
                captureFailure = ex;
                tracker?.Reset();
                evidence?.Observe(null);
            }
            remaining -= Stopwatch.GetElapsedTime(started);
            var delay = Math.Min(poll, (int)Math.Floor(remaining.TotalMilliseconds));
            if (delay <= 0) break;
            // Charge real scheduler time, excluding waits for manual resume or target focus.
            remaining -= await DelayWithPauseAsync(delay, ready, token);
        } while (remaining > TimeSpan.Zero);
        token.ThrowIfCancellationRequested();
        var detail = captureFailure is null ? evidence?.Explain(timeoutMessage) ?? timeoutMessage :
            $"{timeoutMessage} {captureFailure.Message}";
        throw new TimeoutException(tracker?.Explain(detail) ?? detail, captureFailure);
    }

    internal static bool ScanWithinDeadline(int timeout, TimeSpan remaining, TimeSpan elapsed) =>
        timeout == 0 || elapsed < remaining;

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

    private void RestoreUserForegroundIfStolen(IntPtr target, IntPtr previousForeground, int epoch, CancellationToken token)
    {
        if (!_allowForegroundRecovery) throw new GameInputInterruptedException(false);
        if (previousForeground == IntPtr.Zero || IsTargetWindow(target, previousForeground) || !NativeMethods.IsWindow(previousForeground)) return;
        if (!IsTargetWindow(target, NativeMethods.GetForegroundWindow())) return;
        if (token.IsCancellationRequested || !_pauseGate.IsSet || _autoFocusPaused || _pauseGate.Epoch != epoch) return;
        if (NativeMethods.SetForegroundWindow(previousForeground))
            StatusChanged?.Invoke(this, L("Target tried to take focus - your active window was restored", "Cửa sổ đích đã thử lấy focus - cửa sổ bạn đang dùng đã được khôi phục"));
    }

    private static bool IsTargetWindow(IntPtr target, IntPtr candidate) =>
        candidate != IntPtr.Zero &&
        (candidate == target || NativeMethods.GetAncestor(candidate, NativeMethods.GaRoot) == target);

    private async Task WaitForManualResumeAsync(CancellationToken token)
    {
        while (!_pauseGate.IsSet) await Task.Delay(20, token);
        token.ThrowIfCancellationRequested();
    }

    private async Task WaitForTargetAsync(PlaybackWindow window, bool foreground, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            window.EnsureAvailable();
            if (!_allowForegroundRecovery) RequirePassiveWindow(window);
            if (!_pauseGate.IsSet)
            {
                await WaitForManualResumeAsync(token);
                continue;
            }
            var inactive = NativeMethods.IsIconic(window.Handle) ||
                (foreground && !IsTargetWindow(window.Handle, NativeMethods.GetForegroundWindow()));
            if (inactive && !_autoFocusPaused)
            {
                // A restored target must start a new sequence of visual confirmations.
                Interlocked.Increment(ref _targetReadinessEpoch);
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

    private static void RequirePassiveWindow(PlaybackWindow window)
    {
        if (window.IsForeground || NativeMethods.IsIconic(window.Handle) ||
            (NativeMethods.GetWindowLongPtr(window.Handle, NativeMethods.GwlExStyle).ToInt64() & NativeMethods.WsExNoActivate) == 0)
            throw new GameInputInterruptedException(false);
    }

    private readonly record struct PlaybackWindow(IntPtr Handle, uint ProcessId, uint ThreadId)
    {
        public static PlaybackWindow Bind(IntPtr hwnd)
        {
            var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            var window = new PlaybackWindow(hwnd, pid, thread);
            window.EnsureAvailable();
            return window;
        }

        public bool IsOwner => ProcessId != 0 && ThreadId != 0 &&
            NativeMethods.GetWindowThreadProcessId(Handle, out var pid) == ThreadId && pid == ProcessId;
        public bool IsAvailable => IsOwner && NativeMethods.IsWindowVisible(Handle);
        public bool IsForeground => IsTargetWindow(Handle, NativeMethods.GetForegroundWindow());

        public void EnsureAvailable()
        {
            if (!IsAvailable) throw new InvalidOperationException(L(
                "The selected window is closed, hidden or has changed owner. Select the game again.",
                "Cửa sổ đã đóng, bị ẩn hoặc đổi tiến trình. Hãy chọn lại game."));
        }

        public PostedRecipient BindRecipient(IntPtr recipient)
        {
            EnsureRecipient(recipient);
            var owner = PostedRecipient.Bind(recipient);
            EnsureRecipient(recipient);
            return owner;
        }

        public void VerifyRecipient(PostedRecipient owner)
        {
            EnsureRecipient(owner.Handle);
            owner.Verify();
        }

        public void EnsureRecipient(IntPtr recipient)
        {
            if (!IsOwner || (recipient != Handle && NativeMethods.GetAncestor(recipient, NativeMethods.GaRoot) != Handle))
                throw new InvalidOperationException(L("The selected input control is no longer available.", "Điều khiển đã chọn không còn khả dụng."));
        }
    }

    private void DispatchClick(PlaybackWindow window, PointerAction action, bool twice, string playbackMode,
        Action requireCurrent, CancellationToken token)
    {
        var root = window.Handle;
        var screen = new POINT(action.ClientX, action.ClientY);
        if (!NativeMethods.ClientToScreen(root, ref screen)) throw new InvalidOperationException("Could not convert the client click point.");
        if (playbackMode != PlaybackModes.Win32Messages &&
            TryDispatchModernControl(window, screen, twice ? 2 : 1, playbackMode == PlaybackModes.UiAutomation,
                requireCurrent, token, out var semanticCommand))
        {
            token.ThrowIfCancellationRequested();
            StatusChanged?.Invoke(this, semanticCommand
                ? L("Focus-safe semantic command sent in background", "Đã gửi lệnh ngữ nghĩa an toàn focus trong nền")
                : L("UI Automation invoked by explicit compatibility choice - target focus may change", "Đã gọi UI Automation theo lựa chọn tương thích - focus cửa sổ đích có thể thay đổi"));
            return;
        }

        requireCurrent();
        if (playbackMode == PlaybackModes.UiAutomation)
        {
            throw new InvalidOperationException(L(
                $"No actionable UI Automation control was found at client point {action.ClientX}, {action.ClientY}. Choose Automatic or Classic Win32 messages for fallback.",
                $"Không tìm thấy điều khiển UI Automation có thể thao tác tại điểm {action.ClientX}, {action.ClientY}. Hãy chọn Tự động hoặc Thông điệp Win32 cổ điển để dùng phương án dự phòng."));
        }

        PostClick(window, action, false, twice, requireCurrent, token);
        StatusChanged?.Invoke(this, playbackMode == PlaybackModes.Automatic
            ? L("No focus-safe semantic command found - Classic Win32 message sent", "Không tìm thấy lệnh ngữ nghĩa giữ focus - đã gửi thông điệp Win32 cổ điển")
            : L("Classic Win32 click message sent in background", "Đã gửi thông điệp nhấp Win32 cổ điển trong nền"));
    }

    internal sealed class ForegroundGuard(int epoch)
    {
        private int _epoch = epoch;
        private IntPtr _previous;

        public IntPtr Observe(IntPtr current, bool isTarget, bool active, int currentEpoch)
        {
            // A foreground chosen during a pause belongs to the user, including the game
            // itself. A complete Pause/Resume may also fit between two polling ticks.
            var changed = currentEpoch != _epoch;
            _epoch = currentEpoch;
            if (!active || changed || !isTarget)
            {
                if (!active || changed || current != IntPtr.Zero) _previous = current;
                return IntPtr.Zero;
            }
            return _previous == current ? IntPtr.Zero : _previous;
        }
    }

    private async Task GuardForegroundContinuouslyAsync(PlaybackWindow window, ActivationShield shield, CancellationToken token)
    {
        var target = window.Handle;
        var guard = new ForegroundGuard(_pauseGate.Epoch);
        var shielding = true;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!window.IsOwner) return;
            var epoch = _pauseGate.Epoch;
            var active = _pauseGate.IsSet && !_autoFocusPaused;
            if (shielding != active)
            {
                if (active) shield.Enable(); else shield.Suspend();
                shielding = active;
            }
            var current = NativeMethods.GetForegroundWindow();
            var previous = guard.Observe(current, IsTargetWindow(target, current), active, epoch);
            if (previous != IntPtr.Zero) RestoreUserForegroundIfStolen(target, previous, epoch, token);
            await Task.Delay(16, token);
        }
    }

    private void ReportClassicKeyboard() => StatusChanged?.Invoke(this,
        L("Keyboard action sent through Classic Win32 messages", "Đã gửi thao tác bàn phím bằng thông điệp Win32 cổ điển"));

    private bool TryDispatchModernControl(PlaybackWindow window, POINT screenPoint, int invokeCount,
        bool allowFocusUnsafeUiAutomation, Action requireCurrent, CancellationToken token, out bool semanticCommand)
    {
        var root = window.Handle;
        semanticCommand = false;
        var dispatching = false;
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
                token.ThrowIfCancellationRequested();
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
            if (FindCoreWindow(root) != IntPtr.Zero && FocusSafeSemanticCommands.TryGet(best.Current.AutomationId, out var command))
            {
                dispatching = true;
                for (var i = 0; i < invokeCount; i++)
                {
                    var recipient = GetKeyboardRecipient(root);
                    var owner = window.BindRecipient(recipient);
                    requireCurrent();
                    if (command.Text != null)
                    {
                        foreach (var ch in command.Text)
                        {
                            requireCurrent();
                            window.VerifyRecipient(owner);
                            Post(recipient, NativeMethods.WmChar, new IntPtr(ch), IntPtr.Zero);
                        }
                    }
                    else
                    {
                        var keys = GameInputDispatcher.ResolveChord(command.Key!);
                        HeldGameInput.PlayImmediate(held => PressPostedChord(window, recipient, keys, held, owner),
                            token, _pauseGate, () => { requireCurrent(); return true; });
                    }
                }
                semanticCommand = true;
                return true;
            }
            if (!allowFocusUnsafeUiAutomation) return false;
            dispatching = true;
            for (var i = 0; i < invokeCount; i++)
            {
                requireCurrent();
                if (!InvokeBackgroundAction(best)) return false;
                if (i + 1 < invokeCount && token.WaitHandle.WaitOne(Math.Min(100, (int)NativeMethods.GetDoubleClickTime() / 3)))
                    token.ThrowIfCancellationRequested();
            }
            return true;
        }
        // Only discovery may fall back. After the first attempt we cannot know whether the
        // target processed the command, so a second delivery could duplicate an action.
        catch (Exception ex) when (!dispatching && ex is ElementNotAvailableException or InvalidOperationException or UnauthorizedAccessException or COMException)
        {
            return false;
        }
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
        int pressDuration, Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token,
        Action? validateMatch)
    {
        var root = window.Handle;
        var game = playbackMode == PlaybackModes.GameBackground;
        var initialEpoch = _pauseGate.Epoch;
        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            var paused = !_pauseGate.IsSet || _pauseGate.Epoch != initialEpoch;
            if (paused || !isReady()) throw new GameInputInterruptedException(paused);
            validateMatch?.Invoke();
        }
        switch (action)
        {
            case ClickAction or RightClickAction or DoubleClickAction when game:
                await PostGameClickAsync(window, (PointerAction)action, pressDuration, isReady, waitUntilReady, token, validateMatch);
                break;
            case ClickAction click: DispatchClick(window, click, false, playbackMode, RequireCurrent, token); break;
            case RightClickAction click:
                PostClick(window, click, true, false, RequireCurrent, token);
                StatusChanged?.Invoke(this, L("Right-click sent through Classic Win32 messages", "Đã gửi nhấp phải bằng thông điệp Win32 cổ điển"));
                break;
            case DoubleClickAction click: DispatchClick(window, click, true, playbackMode, RequireCurrent, token); break;
            case TypeTextAction text:
                var recipient = GetKeyboardRecipient(root);
                var owner = window.BindRecipient(recipient);
                var sequence = new InputSequence(isReady, waitUntilReady, _pauseGate);
                for (var i = 0; i < text.Text.Length; i++)
                {
                    if (i > 0 && i % 32 == 0) await Task.Delay(1, token);
                    await sequence.WaitAsync(token);
                    window.VerifyRecipient(owner);
                    if (game && GetKeyboardRecipient(root) != recipient)
                        throw new GameInputInterruptedException(false);
                    var epoch = _pauseGate.Epoch;
                    token.ThrowIfCancellationRequested();
                    if (!sequence.IsReady()) throw new GameInputInterruptedException(!_pauseGate.IsSet);
                    Post(recipient, NativeMethods.WmChar, new IntPtr(text.Text[i]), IntPtr.Zero);
                    sequence.Start(epoch);
                }
                if (!game) ReportClassicKeyboard();
                break;
            case KeyPressAction key when game:
                await PostChordAsync(window, key.KeyName, pressDuration, false, isReady, waitUntilReady, token);
                break;
            case KeyPressAction key:
                var keys = GameInputDispatcher.ResolveChord(key.KeyName);
                HeldGameInput.PlayImmediate(held => PressPostedChord(window, GetKeyboardRecipient(root), keys, held),
                    token, _pauseGate, isReady);
                ReportClassicKeyboard();
                break;
            case KeyHoldAction hold:
                await PostChordAsync(window, hold.KeyName, hold.Milliseconds, true, isReady, waitUntilReady, token);
                break;
            case DragAction drag:
                await PostDragAsync(window, drag, isReady, waitUntilReady, token);
                break;
            case ScrollAction scroll: PostScroll(window, scroll, RequireCurrent); break;
            case MovePointerAction move: PostMove(window, move, RequireCurrent); break;
            default: throw new InvalidOperationException($"Unsupported background action: {action.ActionType}.");
        }
        token.ThrowIfCancellationRequested();
        if (game) StatusChanged?.Invoke(this, L(
            "Background Engine v2 queued targeted input without activation - processing cannot be verified",
            "Background Engine v2 đã xếp thao tác cho cửa sổ đích mà không kích hoạt - không thể xác minh game đã xử lý"));
    }

    private async Task PostGameClickAsync(PlaybackWindow window, PointerAction action, int duration,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token, Action? validateMatch)
    {
        var right = action is RightClickAction;
        var twice = action is DoubleClickAction;
        var cadence = (int)NativeMethods.GetDoubleClickTime();
        if (twice) duration = GameInputDispatcher.GetDoubleClickPressDuration(duration, cadence);
        var resolved = BackgroundMessageTargetResolver.Resolve(window.Handle, action.ClientX, action.ClientY);
        var recipient = resolved.Hwnd;
        var owner = window.BindRecipient(recipient);
        var position = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        var state = right ? NativeMethods.MkRButton : NativeMethods.MkLButton;
        var up = right ? NativeMethods.WmRButtonUp : NativeMethods.WmLButtonUp;
        var sequence = new InputSequence(isReady, waitUntilReady, _pauseGate);
        for (var index = 0; index < (twice ? 2 : 1); index++)
        {
            var down = right ? NativeMethods.WmRButtonDown : index == 0 ? NativeMethods.WmLButtonDown : NativeMethods.WmLButtonDblClk;
            await HeldGameInput.PlayAsync(duration, false, sequence.IsReady, sequence.WaitAsync, held =>
            {
                window.VerifyRecipient(owner);
                GamePointer.ValidateAction(window.Handle, action);
                owner.VerifyPoint(resolved.ClientPoint,
                    BackgroundMessageTargetResolver.Resolve(window.Handle, action.ClientX, action.ClientY));
                token.ThrowIfCancellationRequested();
                validateMatch?.Invoke();
                Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, position);
                held.Press(() =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, down, new IntPtr(state), position);
                }, () =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, up, IntPtr.Zero, position);
                }, right ? "RMB" : "LMB");
                sequence.Start(held.PauseEpoch, twice ? cadence : null);
                return true;
            }, token, pause: _pauseGate);
            if (twice && index == 0) await GameInputDispatcher.WaitBetweenClicksAsync(cadence, sequence, token);
        }
    }

    private Task PostLinkedHoldsAsync(PlaybackWindow window, IReadOnlyList<GameHoldSequence.Segment> segments,
        Func<bool> ready, Func<CancellationToken, Task> waitUntilReady, Action<AutomationAction> reportNext, CancellationToken token,
        int pressDuration, WindowTarget reference)
    {
        var recipient = GetKeyboardRecipient(window.Handle);
        var owner = window.BindRecipient(recipient);
        void VerifyRecipient()
        {
            window.VerifyRecipient(owner);
            if (GetKeyboardRecipient(window.Handle) != recipient)
                throw new InvalidOperationException(L("The keyboard target changed during the hold.", "Điều khiển nhận phím đã thay đổi trong lúc giữ phím."));
        }
        (Action Down, Action Up) Bind(HeldGameInput held, ushort key) =>
            BindPostedGameKey(recipient, held, key, () => window.VerifyRecipient(owner));
        return GameHoldSequence.PlayAsync(segments, _pauseGate, ready, waitUntilReady, reportNext, Bind, token,
            verifyRecipient: VerifyRecipient, bindPointer: (row, held) => BindPostedPointer(window, reference, row, held, pressDuration));
    }

    private static GamePointerGesture BindPostedPointer(PlaybackWindow window, WindowTarget reference, GamePointerAction row,
        HeldGameInput held, int pressDuration)
    {
        var root = window.Handle;
        var size = ClientGeometry.ReadSize(root);
        var action = (GamePointerAction)ClientGeometry.Adapt(row, reference, size.Width, size.Height);
        GamePointer.ValidateAction(root, action);
        var (x, y) = GamePointerGesture.Start(action);
        var resolved = BackgroundMessageTargetResolver.Resolve(root, x, y);
        var recipient = resolved.Hwnd;
        var owner = window.BindRecipient(recipient);
        var position = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        void Check()
        {
            window.VerifyRecipient(owner);
            if (ClientGeometry.ReadSize(root) != size)
                throw new InvalidOperationException(L("The game resized during the gesture.", "Game đã đổi kích thước giữa thao tác."));
        }
        IntPtr Flags(uint extra = 0) => new((int)extra | GamePointerGesture.ModifierFlags(held));
        void Move(int px, int py, bool dragging)
        {
            Check();
            GamePointer.ValidateClientPoint(root, px, py);
            var point = BackgroundMessageTargetResolver.TranslateRootPoint(root, recipient, px, py);
            var next = PackPoint(point.X, point.Y);
            held.RequireReady();
            Post(recipient, NativeMethods.WmMouseMove, Flags(dragging ? NativeMethods.MkLButton : 0), next);
            position = next;
        }
        void Verify(int px, int py)
        {
            Check();
            var current = BackgroundMessageTargetResolver.Resolve(root, px, py);
            if (current.Hwnd != recipient || PackPoint(current.ClientPoint.X, current.ClientPoint.Y) != position)
                throw new InvalidOperationException(L("The target under the pointer changed.", "Điều khiển tại điểm nhấp đã thay đổi."));
        }
        void Down(bool right, bool second)
        {
            window.VerifyRecipient(owner);
            var message = right ? NativeMethods.WmRButtonDown : second ? NativeMethods.WmLButtonDblClk : NativeMethods.WmLButtonDown;
            Post(recipient, message, Flags(right ? NativeMethods.MkRButton : NativeMethods.MkLButton), position);
        }
        void Up(bool right)
        {
            // Cleanup remains pinned to the recipient of down even on blur or resize.
            window.VerifyRecipient(owner);
            Post(recipient, right ? NativeMethods.WmRButtonUp : NativeMethods.WmLButtonUp, Flags(), position);
        }
        void Wheel(int delta)
        {
            var screen = new POINT(x, y);
            if (!NativeMethods.ClientToScreen(root, ref screen)) throw new InvalidOperationException("Cannot resolve wheel point.");
            held.RequireReady();
            window.VerifyRecipient(owner);
            Post(recipient, NativeMethods.WmMouseWheel, Flags(unchecked((uint)(ushort)(short)delta << 16)), PackPoint(screen.X, screen.Y));
        }
        return new GamePointerGesture(action, Move, Verify, Down, Up, Wheel, pressDuration, (int)NativeMethods.GetDoubleClickTime(),
            CheckDragWindow: Check);
    }

    private Task PostChordAsync(PlaybackWindow window, string name, int duration, bool resume,
        Func<bool> isReady, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var keys = GameInputDispatcher.ResolveChord(name);
        var recipient = GetKeyboardRecipient(window.Handle);
        var owner = window.BindRecipient(recipient);
        bool Ready()
        {
            if (!isReady()) return false;
            window.VerifyRecipient(owner);
            // A single TAB/ENTER can legitimately move focus after its down.
            // A continuing hold must still target the same focused control.
            if (resume && GetKeyboardRecipient(window.Handle) != recipient)
                throw new GameInputInterruptedException(false);
            return true;
        }
        return HeldGameInput.PlayAsync(duration, resume, Ready, waitUntilReady, held =>
        {
            if (!resume && GetKeyboardRecipient(window.Handle) != recipient)
                throw new GameInputInterruptedException(false);
            PressPostedChord(window, recipient, keys, held, owner);
            return true;
        }, token, pause: _pauseGate);
    }

    private static void PressPostedChord(PlaybackWindow window, IntPtr recipient, IReadOnlyList<ushort> keys,
        HeldGameInput held, PostedRecipient? original = null)
    {
        var owner = original ?? window.BindRecipient(recipient);
        var altDown = false;
        foreach (var key in keys)
        {
            window.VerifyRecipient(owner);
            var scan = GameInputDispatcher.MapScanCode(recipient, key);
            var isAlt = KeyNames.IsAlt(key);
            var context = altDown;
            held.Press(
                () =>
                {
                    window.VerifyRecipient(owner);
                    PostKeyMessage(recipient, key, scan, false, context);
                },
                () =>
                {
                    window.VerifyRecipient(owner);
                    PostKeyMessage(recipient, key, scan, true, context || isAlt);
                }, KeyNames.FromVirtualKey(key));
            altDown |= isAlt;
        }
    }

    private Task PostDragAsync(PlaybackWindow window, DragAction action, Func<bool> isReady,
        Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
    {
        var root = window.Handle;
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.StartX, action.StartY);
        var recipient = resolved.Hwnd;
        var owner = window.BindRecipient(recipient);
        var size = ClientGeometry.ReadSize(root);
        var current = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        return HeldGameInput.PlayAsync(action.Milliseconds, false, isReady, waitUntilReady, held =>
        {
            window.VerifyRecipient(owner);
            GamePointer.ValidateAction(root, action);
            owner.VerifyPoint(resolved.ClientPoint, BackgroundMessageTargetResolver.Resolve(root, action.StartX, action.StartY));
            token.ThrowIfCancellationRequested();
            if (!isReady()) return false;
            Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, current);
            held.Press(() =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, NativeMethods.WmLButtonDown, new IntPtr(NativeMethods.MkLButton), current);
                },
                () =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, NativeMethods.WmLButtonUp, IntPtr.Zero, current);
                }, "LMB");
            return true;
        }, token, progress =>
        {
            var x = (int)Math.Round(action.StartX + (action.EndX - action.StartX) * progress);
            var y = (int)Math.Round(action.StartY + (action.EndY - action.StartY) * progress);
            window.VerifyRecipient(owner);
            if (ClientGeometry.ReadSize(root) != size)
                throw new GameInputInterruptedException(false);
            GamePointer.ValidateClientPoint(root, x, y);
            var point = BackgroundMessageTargetResolver.TranslateRootPoint(root, recipient, x, y);
            var next = PackPoint(point.X, point.Y);
            token.ThrowIfCancellationRequested();
            Post(recipient, NativeMethods.WmMouseMove, new IntPtr(NativeMethods.MkLButton), next);
            current = next;
        }, _pauseGate);
    }

    public void Pause()
    {
        if (!IsRunning) return;
        _pauseGate.Pause();
        StatusChanged?.Invoke(this, L("Paused", "Đã tạm dừng"));
    }

    public void Resume()
    {
        if (!IsRunning) return;
        _pauseGate.Resume();
        StatusChanged?.Invoke(this, L("Resuming...", "Đang tiếp tục..."));
    }

    public void Stop()
    {
        var run = Volatile.Read(ref _runCts);
        try { run?.Cancel(); }
        catch (ObjectDisposedException) { } // Run completed concurrently.
    }

    internal static async Task<TimeSpan> DelayWithPauseAsync(int milliseconds, Func<CancellationToken, Task> waitUntilReady, CancellationToken token)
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
        // A pause during the final slice must not let the last WAIT finish the whole run.
        if (milliseconds > 0) await waitUntilReady(token);
        token.ThrowIfCancellationRequested();
        return TimeSpan.FromMilliseconds(milliseconds) - remaining;
    }

    private void PostClick(PlaybackWindow window, PointerAction action, bool right, bool twice, Action requireCurrent, CancellationToken token)
    {
        var root = window.Handle;
        GamePointer.ValidateAction(root, action);
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        var recipient = resolved.Hwnd;
        var owner = window.BindRecipient(recipient);
        var position = PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y);
        var down = right ? NativeMethods.WmRButtonDown : NativeMethods.WmLButtonDown;
        var up = right ? NativeMethods.WmRButtonUp : NativeMethods.WmLButtonUp;
        var state = right ? NativeMethods.MkRButton : NativeMethods.MkLButton;
        window.VerifyRecipient(owner);
        requireCurrent();
        Post(recipient, NativeMethods.WmMouseMove, IntPtr.Zero, position);
        for (var index = 0; index < (twice ? 2 : 1); index++)
        {
            var message = index == 0 ? down : NativeMethods.WmLButtonDblClk;
            HeldGameInput.PlayImmediate(held =>
            {
                window.VerifyRecipient(owner);
                requireCurrent();
                held.Press(() =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, message, new IntPtr(state), position);
                }, () =>
                {
                    window.VerifyRecipient(owner);
                    Post(recipient, up, IntPtr.Zero, position);
                }, right ? "RMB" : "LMB");
            }, token, _pauseGate);
        }
        token.ThrowIfCancellationRequested();
    }

    private static void PostScroll(PlaybackWindow window, ScrollAction action, Action requireCurrent)
    {
        var root = window.Handle;
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        var owner = window.BindRecipient(resolved.Hwnd);
        var screen = new POINT(action.ClientX, action.ClientY);
        if (!NativeMethods.ClientToScreen(root, ref screen)) throw new InvalidOperationException("Could not convert the client scroll point.");
        var wheel = new IntPtr(unchecked((int)((uint)(ushort)(short)action.Delta << 16)));
        requireCurrent();
        window.VerifyRecipient(owner);
        Post(resolved.Hwnd, NativeMethods.WmMouseWheel, wheel, PackPoint(screen.X, screen.Y));
    }

    private static void PostMove(PlaybackWindow window, MovePointerAction action, Action requireCurrent)
    {
        var root = window.Handle;
        var resolved = BackgroundMessageTargetResolver.Resolve(root, action.ClientX, action.ClientY);
        var owner = window.BindRecipient(resolved.Hwnd);
        requireCurrent();
        window.VerifyRecipient(owner);
        Post(resolved.Hwnd, NativeMethods.WmMouseMove, IntPtr.Zero, PackPoint(resolved.ClientPoint.X, resolved.ClientPoint.Y));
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
        private bool _addedNoActivate;
        public bool IsActive { get; private set; }

        public ActivationShield(PlaybackWindow window)
        {
            _window = window;
            Enable();
        }

        public void Enable()
        {
            var hwnd = _window.Handle;
            if (IsActive || !_window.IsOwner || _window.IsForeground) return;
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

        public void Suspend()
        {
            IsActive = false;
            if (!_addedNoActivate || !_window.IsOwner) return;
            // The game may have changed other style flags, e.g. when going borderless.
            var current = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle).ToInt64();
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle, new IntPtr(current & ~NativeMethods.WsExNoActivate));
            _addedNoActivate = (NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle).ToInt64() & NativeMethods.WsExNoActivate) != 0;
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }

        public void Dispose() => Suspend();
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
