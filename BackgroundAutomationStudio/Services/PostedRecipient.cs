using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Pin a control for one background gesture, even if the hosting root remains alive.
/// Desktop controls may legitimately run in another process. Remember its original
/// owner instead of assuming that it must equal the root process.
/// </summary>
internal readonly record struct PostedRecipient(IntPtr Handle, uint Process, uint Thread)
{
    internal static PostedRecipient Bind(IntPtr handle)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(handle, out var process);
        var owner = new PostedRecipient(handle, process, thread);
        owner.Require(handle, process, thread);
        return owner;
    }

    internal void Verify()
    {
        var thread = NativeMethods.GetWindowThreadProcessId(Handle, out var process);
        Require(Handle, process, thread);
    }

    internal void Require(IntPtr handle, uint process, uint thread)
    {
        if (handle == IntPtr.Zero || process == 0 || thread == 0 ||
            Handle != handle || Process != process || Thread != thread)
            throw Changed();
    }

    internal void VerifyPoint(POINT point, (IntPtr Hwnd, POINT ClientPoint) current)
    {
        if (Handle != current.Hwnd ||
            current.ClientPoint.X != point.X || current.ClientPoint.Y != point.Y) throw Changed();
    }

    private static InvalidOperationException Changed() => new(LocalizationService.Language == "vi"
        ? "Điều khiển nhận thao tác đã đóng hoặc thay đổi. Hãy kiểm tra lại cửa sổ đích."
        : "The input control closed or changed. Check the target window.");
}
