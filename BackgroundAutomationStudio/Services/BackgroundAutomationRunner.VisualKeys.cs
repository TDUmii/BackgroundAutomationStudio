using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public sealed partial class BackgroundAutomationRunner
{
    private static VisualKeyWait.Delivery BindVisualWait(PlaybackWindow window, bool foreground)
    {
        window.EnsureAvailable();
        var target = CaptureTarget.Read(window.Handle);
        var wasActive = window.IsForeground;
        var recipient = foreground ? window.Handle : GetKeyboardRecipient(window.Handle);
        window.EnsureRecipient(recipient);
        var ownerThread = NativeMethods.GetWindowThreadProcessId(recipient, out var ownerPid);
        if (ownerThread == 0 || ownerPid == 0 || ownerPid != target.ProcessId) throw VisualOwnerChanged();

        // An up belongs only to the original recipient. A changed active child or lost
        // focus aborts the hold, but can never redirect cleanup to the newly active child.
        void VerifyOwner()
        {
            window.EnsureRecipient(recipient);
            if (NativeMethods.GetWindowThreadProcessId(recipient, out var pid) != ownerThread || pid != ownerPid)
                throw VisualOwnerChanged();
        }

        void Verify()
        {
            window.EnsureAvailable();
            if (NativeMethods.IsIconic(window.Handle)) throw new GameInputInterruptedException(false);
            VerifyVisualTarget(target, CaptureTarget.Read(window.Handle), foreground || wasActive, window.IsForeground);
            if (foreground) return;
            VerifyOwner();
            if (GetKeyboardRecipient(window.Handle) != recipient)
                throw new InvalidOperationException(L("The keyboard target changed during the visual wait.",
                    "Điều khiển nhận phím đã thay đổi trong lúc chờ nhận diện."));
        }

        return foreground
            ? new VisualKeyWait.Delivery((_, key) => GameInputDispatcher.BindGameKey(window.Handle, key),
                Verify, GameInputDispatcher.IsDown)
            : new VisualKeyWait.Delivery((held, key) => BindPostedGameKey(recipient, held, key, VerifyOwner), Verify);
    }

    private static VisualCaptureException VisualOwnerChanged() => new(L(
        "The capture target closed or changed owner. Reconnect the window.",
        "Cửa sổ đích đã đóng hoặc đổi tiến trình. Hãy kết nối lại cửa sổ."), false);

    internal static void VerifyVisualTarget(CaptureTarget initial, CaptureTarget live, bool expectedActive, bool active)
    {
        if (initial.Hwnd != live.Hwnd || initial.ProcessId != live.ProcessId || initial.ThreadId != live.ThreadId)
            throw VisualOwnerChanged();
        if (initial != live)
            throw new InvalidOperationException(L("The target moved or resized during the visual wait. Run again when it is stable.",
                "Cửa sổ đích đã di chuyển hoặc đổi kích thước khi chờ nhận diện. Hãy chạy lại khi cửa sổ ổn định."));
        if (expectedActive != active) throw new GameInputInterruptedException(false);
    }

    private static (Action Down, Action Up) BindPostedGameKey(IntPtr recipient, HeldGameInput held, ushort key, Action verifyOwner)
    {
        var scan = GameInputDispatcher.MapScanCode(recipient, key);
        bool AltDown() => held.OwnsKey(0xA4) || held.OwnsKey(0xA5);
        return (() =>
        {
            verifyOwner();
            PostKeyMessage(recipient, key, scan, false, AltDown());
        }, () =>
        {
            verifyOwner();
            PostKeyMessage(recipient, key, scan, true, KeyNames.IsAlt(key) || AltDown());
        });
    }
}
