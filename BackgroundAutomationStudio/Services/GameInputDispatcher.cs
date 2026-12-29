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

    public static async Task DispatchAsync(
        IntPtr target,
        AutomationAction action,
        int pressDurationMilliseconds,
        Func<bool> isReady,
        Func<CancellationToken, Task> waitUntilReady,
        CancellationToken token)
    {
        var pressDuration = NormalizePressDuration(pressDurationMilliseconds);
        token.ThrowIfCancellationRequested();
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
                await waitUntilReady(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (isReady() && !ModifierKeys.Any(IsDown) && !keys.Any(IsDown)) return;
                if (blocked >= TimeSpan.FromSeconds(3))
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
                MoveToClientPoint(target, x, y, isReady, cancellation);
                await Task.Delay(GetPointerSettleDuration(duration), cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (isReady() && !ModifierKeys.Any(IsDown) && !MouseButtons.Any(IsDown)) return;
            }
        }

        Task<bool> ClickAsync(PointerAction point, bool right, int duration) =>
            HeldGameInput.PlayAsync(duration, false, isReady,
                ct => PreparePointerAsync(point.ClientX, point.ClientY, duration, ct),
                held =>
                {
                    GamePointer.VerifyCursor(target, point.ClientX, point.ClientY);
                    if (!isReady()) return false;
                    held.Press(
                        () => SendMouseFlags(right ? NativeMethods.MouseeventfRightdown : NativeMethods.MouseeventfLeftdown),
                        () => SendMouseFlags(right ? NativeMethods.MouseeventfRightup : NativeMethods.MouseeventfLeftup));
                    return true;
                }, token);

        Task<bool> ChordAsync(string name, int duration, bool resume)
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
                        held.Press(() => SendChecked(down), () => SendChecked(up));
                    }
                    return true;
                }, token);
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
                if (!await ClickAsync(click, false, duration)) break;
                if (await DelayWhileReadyAsync(GetDoubleClickGapDuration(doubleClickTime), isReady, token))
                    await ClickAsync(click, false, duration);
                break;
            case TypeTextAction text:
                for (var i = 0; i < text.Text.Length; i++)
                {
                    if (i > 0 && i % 32 == 0) await Task.Delay(1, token);
                    await WaitForFreeInputAsync([], token);
                    SendUnicode(text.Text[i]);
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
                await HeldGameInput.PlayAsync(drag.Milliseconds, true, isReady,
                    ct => PreparePointerAsync(x, y, pressDuration, ct),
                    held =>
                    {
                        GamePointer.VerifyCursor(target, x, y);
                        if (!isReady()) return false;
                        held.Press(() => SendMouseFlags(NativeMethods.MouseeventfLeftdown),
                            () => SendMouseFlags(NativeMethods.MouseeventfLeftup));
                        return true;
                    }, token, progress =>
                    {
                        x = (int)Math.Round(drag.StartX + (drag.EndX - drag.StartX) * progress);
                        y = (int)Math.Round(drag.StartY + (drag.EndY - drag.StartY) * progress);
                        MoveToClientPoint(target, x, y, isReady, token);
                    });
                break;
            case ScrollAction scroll:
                await PreparePointerAsync(scroll.ClientX, scroll.ClientY, pressDuration, token);
                GamePointer.VerifyCursor(target, scroll.ClientX, scroll.ClientY);
                RequireReady(isReady, token);
                SendChecked(new INPUT { Type = NativeMethods.InputMouse, Data = new INPUTUNION { Mouse = new MOUSEINPUT { MouseData = unchecked((uint)scroll.Delta), Flags = NativeMethods.MouseeventfWheel } } });
                break;
            case MovePointerAction move:
                await WaitForFreeInputAsync(MouseButtons, token);
                MoveToClientPoint(target, move.ClientX, move.ClientY, isReady, token);
                break;
            default:
                throw new InvalidOperationException($"Unsupported foreground action: {action.ActionType}.");
        }
    }

    internal static int NormalizePressDuration(int value) => AppSettings.NormalizeGamePressDuration(value);

    internal static int GetPointerSettleDuration(int pressDurationMilliseconds) =>
        Math.Clamp(NormalizePressDuration(pressDurationMilliseconds) / 2, 8, 40);

    internal static int GetDoubleClickPressDuration(int pressDurationMilliseconds, int systemDoubleClickTimeMilliseconds) =>
        Math.Min(NormalizePressDuration(pressDurationMilliseconds), Math.Clamp(Math.Max(1, systemDoubleClickTimeMilliseconds) / 3, 10, 250));

    internal static int GetDoubleClickGapDuration(int systemDoubleClickTimeMilliseconds) =>
        Math.Clamp(Math.Max(1, systemDoubleClickTimeMilliseconds) / 5, 25, 90);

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

    private static bool IsDown(ushort key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;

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

    private static void SendUnicode(char character)
    {
        var down = new INPUT { Type = NativeMethods.InputKeyboard, Data = new INPUTUNION { Keyboard = new KEYBDINPUT { ScanCode = character, Flags = NativeMethods.KeyeventfUnicode } } };
        var up = down;
        up.Data.Keyboard.Flags |= NativeMethods.KeyeventfKeyup;
        var sent = NativeMethods.SendInput(2, [down, up], InputSize);
        if (sent == 2) return;
        var error = Marshal.GetLastWin32Error();
        if (sent == 1) SendChecked(up);
        throw RejectedInput(error);
    }

    private static void RequireReady(Func<bool> isReady, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!isReady())
            throw new InvalidOperationException(L("The target changed before input could be sent.", "Cửa sổ đích đã thay đổi trước khi gửi thao tác."));
    }

    private static void MoveToClientPoint(IntPtr target, int clientX, int clientY, Func<bool> isReady, CancellationToken token)
    {
        var point = GamePointer.ResolveVisiblePoint(target, clientX, clientY);
        var left = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var top = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);
        var absoluteX = GamePointer.AbsoluteCoordinate(point.X, left, width);
        var absoluteY = GamePointer.AbsoluteCoordinate(point.Y, top, height);
        RequireReady(isReady, token);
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
