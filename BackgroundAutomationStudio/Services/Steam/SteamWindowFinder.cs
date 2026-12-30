using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using Microsoft.Win32.SafeHandles;

namespace BackgroundAutomationStudio.Services.Steam;

internal readonly record struct SteamWindowProbe(WindowTarget? Target, bool Running, bool Ambiguous = false);

internal sealed class SteamWindowFinder(IWindowManager windows)
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint GwOwner = 4;
    private const uint DwmwaCloaked = 14;

    public SteamWindowProbe Probe(SteamGame game)
    {
        var paths = new Dictionary<uint, string?>();
        var running = false;
        var selection = new WindowSelection();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;
            if (!paths.TryGetValue(pid, out var path)) paths[pid] = path = ImagePath(pid);
            if (!IsGameExecutable(game, path))
            {
                // A publisher's launch dialog might already be waiting for the user. Never
                // attach to it, and avoid opening a second copy on a subsequent attempt.
                if (path != null && IsLauncher(Path.GetFileNameWithoutExtension(path)) &&
                    IsGameExecutable(game, path, allowLauncher: true)) running = true;
                return true;
            }

            // An existing splash or disabled game behind a modal prompt is still a running
            // game. Do not send a second launch request and do not bind to the prompt.
            running = true;
            if (!IsUsableWindow(hwnd, out var client)) return true;
            var area = (long)client.Width * client.Height;
            if (area < selection.BestArea) return true;
            try
            {
                var target = windows.GetTarget(hwnd);
                if (!MatchesSample(target, hwnd, pid, client)) return true;
                selection.Consider(target);
            }
            catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // The process exited while enumerating or Windows denied access to it.
            }
            return true;
        }, IntPtr.Zero);
        return selection.Result(running);
    }

    internal sealed class WindowSelection
    {
        private WindowTarget? _best;
        private bool _ambiguous;
        internal long BestArea { get; private set; }

        internal void Consider(WindowTarget target)
        {
            var area = (long)target.ReferenceClientWidth * target.ReferenceClientHeight;
            if (area < BestArea) return;
            if (area == BestArea && _best != null)
            {
                // Handle values do not identify the user's intended instance or monitor.
                if (_best.LastKnownHwnd != target.LastKnownHwnd || _best.ProcessId != target.ProcessId) _ambiguous = true;
                return;
            }
            _best = target;
            BestArea = area;
            _ambiguous = false;
        }

        internal SteamWindowProbe Result(bool running) => new(_ambiguous ? null : _best, running || _best != null, _ambiguous);
    }

    internal static bool MatchesSample(WindowTarget target, IntPtr hwnd, uint pid, (int Width, int Height) client) =>
        target.ProcessId == pid && target.LastKnownHwnd == hwnd.ToInt64() && IsGameClass(target.WindowClassName) &&
        (target.ReferenceClientWidth, target.ReferenceClientHeight) == client;

    public static bool OwnsWindow(SteamGame game, IntPtr hwnd, int? expectedPid = null, string? expectedClass = null)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd) ||
            NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot) != hwnd || !IsUsableWindow(hwnd, out _)) return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == Environment.ProcessId || (expectedPid.HasValue && pid != expectedPid.Value) ||
            !IsGameExecutable(game, ImagePath(pid))) return false;
        var className = new StringBuilder(256);
        if (NativeMethods.GetClassName(hwnd, className, className.Capacity) == 0) return false;
        var currentClass = className.ToString();
        if (!IsGameClass(currentClass) || (expectedClass != null && currentClass != expectedClass)) return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var current);
        return pid == current;
    }

    private static bool IsUsableWindow(IntPtr hwnd, out (int Width, int Height) size)
    {
        size = default;
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64();
        if ((style & (NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTransparent)) != 0 ||
            !IsWindowEnabled(hwnd) || IsHungAppWindow(hwnd) || NativeMethods.IsWindowVisible(GetWindow(hwnd, GwOwner)) ||
            (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) ||
            !NativeMethods.GetClientRect(hwnd, out var client) || client.Width < 300 || client.Height < 180) return false;
        size = (client.Width, client.Height);
        return true;
    }

    internal static bool IsGameClass(string className) =>
        !string.IsNullOrWhiteSpace(className) && className is not ("#32770" or "ConsoleWindowClass" or "CefBrowserWindow")
        && !className.Contains("Splash", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] PlatformSuffixes = ["win64", "win32", "x64", "x86", "64", "32"];

    private static bool IsLauncher(string name)
    {
        // An architecture suffix is common on Unity launchers and Unreal shipping stubs.
        // Do not match "launcher" in a parent directory or in the middle of a game's name.
        if (name.Equals("start_protected_game", StringComparison.OrdinalIgnoreCase)) return true;
        var stem = name.AsSpan();
        if (stem.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)) stem = stem[..^9];
        foreach (var suffix in PlatformSuffixes)
        {
            if (!stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            stem = stem[..^suffix.Length].TrimEnd("-_. ");
            break;
        }
        return stem.EndsWith("launcher", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsGameExecutable(SteamGame game, string? path, bool allowLauncher = false)
    {
        if (game.InstallationConflict || string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.InstallDirectory));
            var file = Path.GetFullPath(path);
            if (!file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            var name = Path.GetFileNameWithoutExtension(file);
            if ((!allowLauncher && IsLauncher(name)) ||
                name.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("CrashReport", StringComparison.OrdinalIgnoreCase) ||
                name.ToLowerInvariant() is "steam" or "steamwebhelper" or "crashpad_handler" or "unrealcefsubprocess"
                    or "setup" or "installer" or "dxsetup" or "unins000") return false;
            if (!SteamLibrary.IsRegularEntry(file, directory: false)) return false;
            // Reject directory junctions/symlinks beneath the install root. A lexical prefix
            // alone would otherwise also match e.g. Game\link\unrelated.exe.
            for (var parent = Path.GetDirectoryName(file); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (!SteamLibrary.IsRegularEntry(parent, directory: true)) return false;
                if (parent.Equals(directory, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        return false;
    }

    private static string? ImagePath(uint pid)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process.IsInvalid) return null;
        var size = 512;
        var buffer = new StringBuilder(size);
        if (QueryFullProcessImageName(process, 0, buffer, ref size)) return buffer.ToString();
        if (Marshal.GetLastWin32Error() != 122) return null; // ERROR_INSUFFICIENT_BUFFER
        size = 32768;
        buffer = new StringBuilder(size);
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, int size);
}
