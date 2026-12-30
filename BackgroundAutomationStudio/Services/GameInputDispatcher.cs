using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>Foreground game input through the normal Windows input stream. Never takes focus.</summary>
public static class GameInputDispatcher
{
    private const uint MapVkToScanEx = 4;
    private const uint KeyEventExtended = 0x0001;
    private const uint KeyEventScanCode = 0x0008;
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();
    private static readonly ushort[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];
    private static readonly ushort[] MouseButtons = [0x01, 0x02, 0x04, 0x05, 0x06];

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr keyboardLayout);

    public static Task DispatchAsync(
        IntPtr target,
        AutomationAction action,
        int pressDurationMilliseconds,
        Func<bool> isReady,
        Func<CancellationToken, Task> waitUntilReady,
        CancellationToken token) =>
        DispatchAsync(target, action, pressDurationMilliseconds, isReady, waitUntilReady, null, token);

    internal static async Task DispatchAsync(
        IntPtr target, AutomationAction action, int pressDurationMilliseconds, Func<bool> isReady,
        Func<CancellationToken, Task> waitUntilReady, InputPause? pause, CancellationToken token,
        Action? validateMatch = null)
    {
        var sequence = new InputSequence(isReady, waitUntilReady, pause);
        var pressDuration = NormalizePressDuration(pressDurationMilliseconds);
        token.ThrowIfCancellationRequested();
        if (action is GamePointerAction pointer && (pointer.HasGameGesture || pointer.ContinueKeys))
        {
            PointerKeyRules.Validate(pointer, token);
            var parts = GameHoldSequence.Read([pointer], 0, token)!;
            await PlayLinkedHoldsAsync(target, parts, pause ?? new InputPause(), isReady, waitUntilReady,
                _ => { }, token, pressDuration, null);
            return;
        }
        await waitUntilReady(token);
        token.ThrowIfCancellationRequested();
        GamePointer.ValidateAction(target, action);

        async Task WaitForFreeInputAsync(IReadOnlyList<ushort> keys, CancellationToken cancellation)
        {
            // Global Run/Resume shortcuts may still have Ctrl/Shift down. Never release a user's
            // existing key to simulate a shortcut, and never start dragging a held mouse button.
            var blocked = TimeSpan.Zero;
            while (true)
            {
                await sequence.WaitAsync(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (sequence.IsReady() && !ModifierKeys.Any(IsDown) && !keys.Any(IsDown)) return;
                if (sequence.Started || blocked >= TimeSpan.FromSeconds(3))
                    throw new InvalidOperationException(L(
                        "Release held keys and mouse buttons before running the workflow.",
                        "Hãy thả phím và nút chuột đang giữ trước khi chạy quy trình."));
                var started = Stopwatch.GetTimestamp();
                await Task.Delay(15, cancellation);
                blocked += Stopwatch.GetElapsedTime(started);
            }
        }

        async Task PreparePointerAsync(int x, int y, int duration, CancellationToken cancellation)
        {
            while (true)
            {
                await WaitForFreeInputAsync(MouseButtons, cancellation);
                // For a double-click the first half already positioned the pointer. Never
                // drag it back over the game or wait for a new foreground after that click.
                if (sequence.Started) return;
                MoveToClientPoint(target, x, y, () => RequireReady(isReady, cancellation));
                await Task.Delay(GetPointerSettleDuration(duration), cancellation);
                cancellation.ThrowIfCancellationRequested();
                // Recheck the visual match after settling, including size and pause epoch.
                await sequence.WaitAsync(cancellation);
                if (isReady() && !ModifierKeys.Any(IsDown) && !MouseButtons.Any(IsDown)) return;
            }
        }

        Task ClickAsync(PointerAction point, bool right, int duration, int? cadence = null) =>
            HeldGameInput.PlayAsync(duration, false, sequence.IsReady,
                ct => PreparePointerAsync(point.ClientX, point.ClientY, duration, ct),
                held =>
                {
                    GamePointer.VerifyCursor(target, point.ClientX, point.ClientY);
                    if (!sequence.IsReady()) return false;
                    validateMatch?.Invoke();
                    held.Press(
                        () => SendMouseFlags(right ? NativeMethods.MouseeventfRightdown : NativeMethods.MouseeventfLeftdown),
                        () => SendMouseFlags(right ? NativeMethods.MouseeventfRightup : NativeMethods.MouseeventfLeftup),
                        right ? "RMB" : "LMB");
                    sequence.Start(held.PauseEpoch, cadence);
                    return true;
                }, token, pause: pause);

        Task ChordAsync(string name, int duration, bool resume)
        {
            var keys = ResolveChord(name);
            return HeldGameInput.PlayAsync(duration, resume, isReady, ct => WaitForFreeInputAsync(keys, ct),
                held =>
                {
                    var threadId = NativeMethods.GetWindowThreadProcessId(target, out _);
                    var layout = NativeMethods.GetKeyboardLayout(threadId);
                    foreach (var key in keys)
                    {
                        var scan = MapVirtualKeyEx(key, MapVkToScanEx, layout);
                        var down = KeyboardInput(key, scan, false);
                        var up = KeyboardInput(key, scan, true);
                        if (!isReady()) return false;
                        held.Press(() => SendChecked(down), () => SendChecked(up), KeyNames.FromVirtualKey(key));
                    }
                    return true;
                }, token, pause: pause);
        }

        switch (action)
        {
            case ClickAction click:
                await ClickAsync(click, false, pressDuration);
                break;
            case RightClickAction click:
                await ClickAsync(click, true, pressDuration);
                break;
            case DoubleClickAction click:
                var doubleClickTime = Math.Max(1, (int)NativeMethods.GetDoubleClickTime());
                var duration = GetDoubleClickPressDuration(pressDuration, doubleClickTime);
                await ClickAsync(click, false, duration, doubleClickTime);
                await WaitBetweenClicksAsync(doubleClickTime, sequence, token);
                await ClickAsync(click, false, duration);
                break;
            case TypeTextAction text:
                for (var i = 0; i < text.Text.Length; i++)
                {
                    if (i > 0 && i % 32 == 0) await Task.Delay(1, token);
                    await WaitForFreeInputAsync([], token);
                    var epoch = pause?.Epoch ?? 0;
                    RequireReady(sequence.IsReady, token);
                    SendUnicode(text.Text[i]);
                    sequence.Start(epoch);
                }
                break;
            case KeyPressAction key:
                await ChordAsync(key.KeyName, pressDuration, false);
                break;
            case KeyHoldAction hold:
                await ChordAsync(hold.KeyName, hold.Milliseconds, true);
                break;
            case DragAction drag:
                var x = drag.StartX;
                var y = drag.StartY;
                var client = default(ForegroundClient);
                Action? requireDragReady = null;
                await HeldGameInput.PlayAsync(drag.Milliseconds, false, isReady,
                    ct => PreparePointerAsync(x, y, pressDuration, ct),
                    held =>
                    {
                        client = ForegroundClient.Read(target);
                        requireDragReady = held.RequireReady;
                        GamePointer.VerifyCursor(target, x, y);
                        if (!isReady()) return false;
                        held.Press(() => SendMouseFlags(NativeMethods.MouseeventfLeftdown),
                            () => SendMouseFlags(NativeMethods.MouseeventfLeftup), "LMB");
                        return true;
                    }, token, progress =>
                    {
                        x = (int)Math.Round(drag.StartX + (drag.EndX - drag.StartX) * progress);
                        y = (int)Math.Round(drag.StartY + (drag.EndY - drag.StartY) * progress);
                        MoveToClientPoint(target, x, y, requireDragReady!, client);
                    }, pause);
                break;
            case ScrollAction scroll:
                await PreparePointerAsync(scroll.ClientX, scroll.ClientY, pressDuration, token);
                GamePointer.VerifyCursor(target, scroll.ClientX, scroll.ClientY);
                RequireReady(isReady, token);
                SendChecked(new INPUT { Type = NativeMethods.InputMouse, Data = new INPUTUNION { Mouse = new MOUSEINPUT { MouseData = unchecked((uint)scroll.Delta), Flags = NativeMethods.MouseeventfWheel } } });
                break;
            case MovePointerAction move:
                await WaitForFreeInputAsync(MouseButtons, token);
                MoveToClientPoint(target, move.ClientX, move.ClientY, () => RequireReady(isReady, token));
                break;
            default:
                throw new InvalidOperationException($"Unsupported foreground action: {action.ActionType}.");
        }
    }

    internal static int NormalizePressDuration(int value) => AppSettings.NormalizeGamePressDuration(value);

    internal static Task PlayLinkedHoldsAsync(IntPtr target, IReadOnlyList<GameHoldSequence.Segment> segments,
        InputPause pause, Func<bool> ready, Func<CancellationToken, Task> waitUntilReady,
        Action<AutomationAction> reportNext, CancellationToken token, int pressDuration, WindowTarget? reference)
    {
        (Action Down, Action Up) Bind(HeldGameInput _, ushort key) => BindGameKey(target, key);
        GamePointerGesture BindPointer(GamePointerAction row, HeldGameInput held)
        {
            var client = ForegroundClient.Read(target);
            var action = reference == null ? row : (GamePointerAction)ClientGeometry.Adapt(row, reference, client.Width, client.Height);
            var (x, y) = GamePointerGesture.Start(action);
            void CheckButtons(bool dragging)
            {
                if (MouseButtons.Any(button => (!dragging || button != 1) && IsDown(button)) || GameHoldSequence.Busy([], held, IsDown))
                    throw new InvalidOperationException(L("Release physical mouse buttons and modifiers first.", "Hãy nhả nút chuột và phím bổ trợ đang giữ."));
            }
            CheckButtons(false);
            GamePointer.ResolveVisiblePoint(target, x, y);
            if (action is DragAction drag)
            {
                GamePointer.ResolveVisiblePoint(target, drag.EndX, drag.EndY);
                if (drag.Waypoints != null)
                    foreach (var point in drag.Waypoints)
                    {
                        token.ThrowIfCancellationRequested();
                        held.RequireReady();
                        GamePointer.ResolveVisiblePoint(target, point.ClientX, point.ClientY);
                    }
            }
            void Move(int px, int py, bool dragging)
            {
                CheckButtons(dragging);
                MoveToClientPoint(target, px, py, held.RequireReady, client);
                (x, y) = (px, py);
            }
            void CheckDragWindow()
            {
                CheckButtons(true);
                client.EnsureSame(ForegroundClient.Read(target));
                // Focus can stay with the game when a non-activating window covers
                // the current point, including during a stationary part of a drag.
                if (action is DragAction { IsStationary: true }) GamePointer.VerifyCursor(target, x, y);
                else GamePointer.ResolveVisiblePoint(target, x, y);
            }
            return new GamePointerGesture(action, Move,
                (px, py) =>
                {
                    CheckButtons(false);
                    client.EnsureSame(ForegroundClient.Read(target));
                    GamePointer.VerifyCursor(target, px, py);
                },
                (right, _) => SendMouseFlags(right ? NativeMethods.MouseeventfRightdown : NativeMethods.MouseeventfLeftdown),
                right => SendMouseFlags(right ? NativeMethods.MouseeventfRightup : NativeMethods.MouseeventfLeftup),
                delta => SendChecked(new INPUT { Type = NativeMethods.InputMouse, Data = new INPUTUNION
                    { Mouse = new MOUSEINPUT { MouseData = unchecked((uint)delta), Flags = NativeMethods.MouseeventfWheel } } }),
                pressDuration, (int)NativeMethods.GetDoubleClickTime(), GetPointerSettleDuration(pressDuration), CheckDragWindow);
        }
        return GameHoldSequence.PlayAsync(segments, pause, ready, waitUntilReady, reportNext, Bind, token, IsDown,
            bindPointer: BindPointer);
    }

    internal static int GetPointerSettleDuration(int pressDurationMilliseconds) =>
        Math.Clamp(NormalizePressDuration(pressDurationMilliseconds) / 2, 8, 40);

    internal static int GetDoubleClickPressDuration(int pressDurationMilliseconds, int systemDoubleClickTimeMilliseconds) =>
        Math.Min(NormalizePressDuration(pressDurationMilliseconds), Math.Clamp(Math.Max(1, systemDoubleClickTimeMilliseconds) / 3, 10, 250));

    internal static int GetDoubleClickGapDuration(int systemDoubleClickTimeMilliseconds) =>
        Math.Clamp(Math.Max(1, systemDoubleClickTimeMilliseconds) / 5, 25, 90);

    internal static async Task WaitBetweenClicksAsync(int cadence, InputSequence sequence, CancellationToken token)
    {
        if (!await DelayWhileReadyAsync(GetDoubleClickGapDuration(cadence), sequence.IsReady, token))
            throw new GameInputInterruptedException(false);
    }

    internal static async Task<bool> DelayWhileReadyAsync(int milliseconds, Func<bool> isReady, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!isReady()) return false;
            var remaining = milliseconds - Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (remaining <= 0) return true;
            await Task.Delay(Math.Clamp((int)Math.Ceiling(remaining), 1, 10), token);
        }
    }

    public static IReadOnlyList<ushort> ResolveChord(string keyName) =>
        KeyNames.TryResolve(keyName, out var keys) ? keys : throw new InvalidOperationException(L(
            $"Unsupported or duplicate key in \"{keyName}\".", $"Tổ hợp \"{keyName}\" có phím không hỗ trợ hoặc bị lặp."));

    internal static bool IsDown(ushort key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;

    internal static (Action Down, Action Up) BindGameKey(IntPtr target, ushort key)
    {
        // Retain the scan used for each down. The target's keyboard layout may
        // change before the corresponding up, or even between two segments.
        var scan = MapScanCode(target, key);
        var down = KeyboardInput(key, scan, false);
        var up = KeyboardInput(key, scan, true);
        return (() => SendChecked(down), () => SendChecked(up));
    }

    internal static uint MapScanCode(IntPtr target, ushort key) =>
        MapVirtualKeyEx(key, MapVkToScanEx, NativeMethods.GetKeyboardLayout(NativeMethods.GetWindowThreadProcessId(target, out _)));

    internal static INPUT KeyboardInput(ushort key, uint mappedScan, bool keyUp)
    {
        // VK_TO_VSC_EX carries E0 in the high byte. KEYBDINPUT uses a flag instead.
        // A missing mapping (or E1 sequence) falls back to the virtual key, never scan 0.
        var useScan = (mappedScan & 0xFF) != 0 && (mappedScan >> 8) is 0 or 0xE0;
        var flags = keyUp ? NativeMethods.KeyeventfKeyup : 0;
        if (useScan) flags |= KeyEventScanCode;
        if ((mappedScan >> 8) == 0xE0 || IsExtendedKey(key)) flags |= KeyEventExtended;
        return new INPUT
        {
            Type = NativeMethods.InputKeyboard,
            Data = new INPUTUNION { Keyboard = new KEYBDINPUT
            {
                VirtualKey = useScan ? (ushort)0 : key,
                ScanCode = useScan ? (ushort)(mappedScan & 0xFF) : (ushort)0,
                Flags = flags
            } }
        };
    }

    internal static bool IsExtendedKey(ushort key) => key is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x6F or 0xA3 or 0xA5;

    private static void SendUnicode(char character) =>
        SendUnicode(character, inputs => NativeMethods.SendInput((uint)inputs.Length, inputs, InputSize), Marshal.GetLastWin32Error);

    internal static void SendUnicode(char character, Func<INPUT[], uint> send, Func<int> lastError)
    {
        var down = new INPUT { Type = NativeMethods.InputKeyboard, Data = new INPUTUNION { Keyboard = new KEYBDINPUT { ScanCode = character, Flags = NativeMethods.KeyeventfUnicode } } };
        var up = down;
        up.Data.Keyboard.Flags |= NativeMethods.KeyeventfKeyup;
        var sent = send([down, up]);
        if (sent == 2) return;
        var error = RejectedInput(lastError());
        if (sent == 1)
        {
            // The first event is already in the Windows queue. Never repeat that character,
            // even if a standalone key-up succeeds. Never include its value in diagnostics.
            HeldGameInput.PlayImmediate(held =>
            {
                held.Press(() => { }, () =>
                {
                    if (send([up]) != 1) throw RejectedInput(lastError());
                }, "Unicode");
                throw error;
            }, CancellationToken.None);
        }
        throw error;
    }

    internal static void RequireReady(Func<bool> isReady, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ready = isReady();
        token.ThrowIfCancellationRequested();
        if (!ready)
            throw new InvalidOperationException(L("The target changed before input could be sent.", "Cửa sổ đích đã thay đổi trước khi gửi thao tác."));
    }

    // Do not follow a foreground window to a new position with the physical button down.
    // Background messages use client-relative coordinates and do not move the real cursor.
    internal readonly record struct ForegroundClient(int Left, int Top, int Width, int Height)
    {
        internal static ForegroundClient Read(IntPtr target)
        {
            var (width, height) = ClientGeometry.ReadSize(target);
            var origin = new POINT(0, 0);
            if (!NativeMethods.ClientToScreen(target, ref origin))
                throw new InvalidOperationException(L("Cannot locate the game window.", "Không xác định được vị trí cửa sổ game."));
            return new ForegroundClient(origin.X, origin.Y, width, height);
        }

        internal void EnsureSame(ForegroundClient current)
        {
            if (this != current)
                throw new InvalidOperationException(L("The game moved or resized during the gesture.",
                    "Cửa sổ game đã di chuyển hoặc đổi kích thước giữa thao tác."));
        }
    }

    private static void MoveToClientPoint(IntPtr target, int clientX, int clientY, Action requireReady,
        ForegroundClient? expected = null)
    {
        var point = GamePointer.ResolveVisiblePoint(target, clientX, clientY);
        var left = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var top = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);
        var absoluteX = GamePointer.AbsoluteCoordinate(point.X, left, width);
        var absoluteY = GamePointer.AbsoluteCoordinate(point.Y, top, height);
        if (expected is { } client) client.EnsureSame(ForegroundClient.Read(target));
        requireReady();
        SendChecked(new INPUT
        {
            Type = NativeMethods.InputMouse,
            Data = new INPUTUNION { Mouse = new MOUSEINPUT { X = absoluteX, Y = absoluteY, Flags = NativeMethods.MouseeventfMove | NativeMethods.MouseeventfAbsolute | NativeMethods.MouseeventfVirtualdesk } }
        });
    }

    private static void SendMouseFlags(uint flags) =>
        SendChecked(new INPUT { Type = NativeMethods.InputMouse, Data = new INPUTUNION { Mouse = new MOUSEINPUT { Flags = flags } } });

    private static void SendChecked(INPUT input)
    {
        if (NativeMethods.SendInput(1, [input], InputSize) != 1)
            throw RejectedInput(Marshal.GetLastWin32Error());
    }

    private static Win32Exception RejectedInput(int error) => new(error, L(
        "Windows rejected foreground input. Check that Studio and the game have the same permission level.",
        "Windows từ chối gửi thao tác. Hãy kiểm tra Studio và game có cùng cấp quyền."));
    private static string L(string english, string vietnamese) => LocalizationService.Language == "vi" ? vietnamese : english;
}
