using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;

namespace BackgroundAutomationStudio.Services;

public interface IWindowManager
{
    WindowTarget GetTarget(IntPtr hwnd);
    IntPtr Resolve(WindowTarget target);
    void RestoreLayout(WindowTarget target, IntPtr hwnd);
    bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd);
    void Activate(IntPtr hwnd);
    bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint);
}

public sealed class WindowManager : IWindowManager
{
    public WindowTarget GetTarget(IntPtr hwnd)
    {
        hwnd = NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot);
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) throw new InvalidOperationException("The selected window is no longer available.");
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (thread == 0 || pid == 0) throw new InvalidOperationException("The selected window is no longer available.");
        using var process = Process.GetProcessById((int)pid);
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) throw new Win32Exception("Unable to read the selected window bounds.");
        var title = ReadWindowText(hwnd);
        NativeMethods.GetClientRect(hwnd, out var client);
        var target = new WindowTarget
        {
            ReferenceClientWidth = Math.Max(0, client.Width),
            ReferenceClientHeight = Math.Max(0, client.Height),
            ProcessName = process.ProcessName + ".exe",
            ProcessId = (int)pid,
            WindowThreadId = thread,
            WindowTitle = title,
            WindowTitleContains = CreateStableTitleFragment(title),
            WindowClassName = ReadClassName(hwnd),
            RecordedX = rect.Left,
            RecordedY = rect.Top,
            RecordedWidth = rect.Width,
            RecordedHeight = rect.Height,
            LastKnownHwnd = hwnd.ToInt64()
        };
        if (NativeMethods.GetWindowThreadProcessId(hwnd, out var current) != thread || current != pid)
            throw new InvalidOperationException("The selected window changed. Select it again.");
        return target;
    }

    public IntPtr Resolve(WindowTarget target)
    {
        var last = new IntPtr(target.LastKnownHwnd);
        if (target.IsPractice)
        {
            if (!target.IsSteam && last != IntPtr.Zero && target.VerifyPracticeWindow?.Invoke(last) == true)
            {
                target.ResolutionHint = null;
                return last;
            }
            target.ResolutionHint = LocalizationService.Language == "vi"
                ? "Hãy mở lại phòng tập Cảng Đêm trước khi chạy." : "Reopen the Night Harbor practice room before running.";
            return IntPtr.Zero;
        }
        if (target.IsSteam)
        {
            // Never bind a loaded Steam profile to a window by caption or process name alone.
            if (last == IntPtr.Zero || target.VerifySteamWindow is null) return IntPtr.Zero;
            NativeMethods.GetWindowThreadProcessId(last, out var pid);
            return pid != 0 && pid == target.ProcessId && target.VerifySteamWindow(last) ? last : IntPtr.Zero;
        }
        return ResolveDesktop(target, hwnd => ReadDesktopWindow(hwnd, target.WindowClassName),
            visit => NativeMethods.EnumWindows((hwnd, _) => visit(hwnd), IntPtr.Zero));
    }

    internal readonly record struct DesktopWindow(IntPtr Handle, int ProcessId, uint ThreadId,
        string ProcessName, string ClassName, string Title, bool Visible = true, bool Root = true);

    internal static IntPtr ResolveDesktop(WindowTarget target, Func<IntPtr, DesktopWindow?> read,
        Func<Func<IntPtr, bool>, bool> enumerate)
    {
        target.ResolutionHint = null;
        var last = new IntPtr(target.LastKnownHwnd);
        IntPtr Reject(string en, string vi)
        {
            target.ResolutionHint = LocalizationService.Language == "vi" ? vi : en;
            return IntPtr.Zero;
        }

        bool Matches(DesktopWindow window) =>
            window.Handle != IntPtr.Zero && window.ProcessId > 0 && window.ProcessId != Environment.ProcessId &&
            window.ThreadId != 0 && window.Visible && window.Root &&
            string.Equals(window.ProcessName, target.ProcessName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(window.ClassName, target.WindowClassName, StringComparison.Ordinal);
        bool Exact(DesktopWindow window) => string.Equals(window.Title, target.WindowTitle, StringComparison.OrdinalIgnoreCase);

        // Once picked or resolved, losing the window must never transfer input to a
        // different process or a similarly titled sibling. A minimized window is visible.
        if (last != IntPtr.Zero || target.ProcessId != 0 || target.WindowThreadId != 0)
        {
            if (last != IntPtr.Zero && read(last) is { } current && current.Handle == last &&
                current.ProcessId == target.ProcessId && current.ThreadId == target.WindowThreadId && Matches(current) &&
                (Exact(current) || (!string.IsNullOrWhiteSpace(target.WindowTitleContains) &&
                    current.Title.Contains(target.WindowTitleContains, StringComparison.OrdinalIgnoreCase)))) return last;
            return Reject("The selected window closed or changed. Select the target window again.",
                "Cửa sổ đã chọn đã đóng hoặc thay đổi. Hãy chọn lại cửa sổ đích.");
        }

        if (string.IsNullOrWhiteSpace(target.ProcessName) || string.IsNullOrWhiteSpace(target.WindowClassName) ||
            string.IsNullOrWhiteSpace(target.WindowTitle))
            return Reject("The saved window details are incomplete. Select the target window.",
                "Thiếu thông tin cửa sổ đã lưu. Hãy chọn cửa sổ đích.");

        // A caption fragment such as a browser name is never sufficient to bind a
        // project. Enumeration order is z-order, not a measure of confidence.
        DesktopWindow? candidate = null;
        var ambiguous = false;
        var complete = enumerate(hwnd =>
        {
            if (read(hwnd) is not { } window || window.Handle != hwnd || !Matches(window) || !Exact(window)) return true;
            if (candidate != null) { ambiguous = true; return false; }
            candidate = window;
            return true;
        });
        if (ambiguous)
            return Reject("Several windows match this project. Select the intended target window.",
                "Có nhiều cửa sổ khớp với dự án. Hãy chọn đúng cửa sổ đích.");
        if (!complete || candidate is not { } chosen || read(chosen.Handle) != chosen)
            return Reject("No exact window match. Open the saved window or select a target again.",
                "Không tìm thấy cửa sổ khớp chính xác. Hãy mở cửa sổ đã lưu hoặc chọn lại đích.");
        target.ProcessId = chosen.ProcessId;
        target.WindowThreadId = chosen.ThreadId;
        target.LastKnownHwnd = chosen.Handle.ToInt64();
        // Derive the hint from the local caption, not a second arbitrary title in a file.
        target.WindowTitleContains = CreateStableTitleFragment(chosen.Title);
        return chosen.Handle;
    }

    // Resolve and the first native operation are separate calls. Windows may reuse an
    // HWND in between. Compare every locally established identity before proceeding.
    internal static void RequireBinding(WindowTarget target, IntPtr hwnd, uint pid, uint thread)
    {
        if (hwnd != IntPtr.Zero && pid != 0 && thread != 0 &&
            (target.LastKnownHwnd == 0 || target.LastKnownHwnd == hwnd.ToInt64()) &&
            (target.ProcessId == 0 || target.ProcessId == pid) &&
            (target.WindowThreadId == 0 || target.WindowThreadId == thread)) return;
        throw new InvalidOperationException(target.ResolutionHint ?? (LocalizationService.Language == "vi"
            ? "Cửa sổ đích đã thay đổi. Hãy kết nối lại trước khi tiếp tục."
            : "The target window changed. Reconnect before continuing."));
    }

    public void RestoreLayout(WindowTarget target, IntPtr hwnd)
    {
        if (target.RecordedWidth <= 0 || target.RecordedHeight <= 0) throw new InvalidOperationException("The project has no valid recorded window layout.");
        if (!NativeMethods.IsIconic(hwnd) && IsLayoutCurrent(target, hwnd)) return;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SwShowNoActivate);
        if (!NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, target.RecordedX, target.RecordedY, target.RecordedWidth, target.RecordedHeight, NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
            throw new Win32Exception("Windows could not restore the target layout.");
    }

    public bool IsLayoutCurrent(WindowTarget target, IntPtr hwnd) =>
        NativeMethods.GetWindowRect(hwnd, out var rect) &&
        rect.Left == target.RecordedX && rect.Top == target.RecordedY &&
        rect.Width == target.RecordedWidth && rect.Height == target.RecordedHeight;

    public void Activate(IntPtr hwnd)
    {
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
        if (!NativeMethods.SetForegroundWindow(hwnd)) throw new InvalidOperationException("Windows blocked foreground activation. Select the target window once, then try Run again.");
    }

    public bool IsPointInsideTarget(IntPtr targetHwnd, POINT screenPoint)
    {
        var atPoint = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(screenPoint), NativeMethods.GaRoot);
        return atPoint != IntPtr.Zero && atPoint == NativeMethods.GetAncestor(targetHwnd, NativeMethods.GaRoot);
    }

    private static DesktopWindow? ReadDesktopWindow(IntPtr hwnd, string expectedClass)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (thread == 0 || pid == 0 || pid == Environment.ProcessId || !NativeMethods.IsWindowVisible(hwnd) ||
            NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot) != hwnd) return null;
        var className = ReadClassName(hwnd);
        if (className != expectedClass) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName + ".exe";
            var title = ReadWindowText(hwnd);
            if (NativeMethods.GetWindowThreadProcessId(hwnd, out var current) != thread || current != pid) return null;
            return new(hwnd, (int)pid, thread, name, className, title);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception) { return null; }
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        var text = new StringBuilder(1024);
        NativeMethods.GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        NativeMethods.GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static string CreateStableTitleFragment(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var separators = new[] { " - ", " — ", " – " };
        foreach (var separator in separators)
        {
            var parts = title.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 1) return parts.OrderByDescending(p => p.Length).First();
        }
        return title;
    }
}
