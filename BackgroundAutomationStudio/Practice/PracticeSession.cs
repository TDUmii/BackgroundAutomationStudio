using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Practice;

/// <summary>Own exactly one child and its original room window. There is no title-only
/// search and no input until the user explicitly presses Run in Studio.</summary>
internal sealed class PracticeSession : IDisposable
{
    private readonly Process _child;
    private readonly PracticeActivation _request;
    private readonly IWindowManager _windows;
    private readonly IntPtr _handle;
    private readonly uint _thread;
    private bool _disposed;
    internal WindowTarget Target { get; }

    private PracticeSession(Process child, PracticeActivation request, IWindowManager windows, WindowTarget target)
    {
        _child = child;
        _request = request;
        _windows = windows;
        Target = target;
        _handle = new IntPtr(target.LastKnownHwnd);
        _thread = target.WindowThreadId;
    }

    internal bool Verify(IntPtr handle) => handle == _handle && IsAvailable;

    internal bool IsAvailable
    {
        get
        {
            if (_disposed || _thread == 0 || _handle == IntPtr.Zero) return false;
            try
            {
                if (_child.HasExited || NativeMethods.GetWindowThreadProcessId(_handle, out var pid) != _thread ||
                    pid != _child.Id || !NativeMethods.IsWindowVisible(_handle)) return false;
                var current = _windows.GetTarget(_handle);
                return current.LastKnownHwnd == _handle.ToInt64() && current.WindowThreadId == _thread &&
                    PracticeRoomProject.MatchesLaunch(current, _child.Id, _request.Id, _request.Vietnamese);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception or NotSupportedException)
            {
                return false;
            }
        }
    }

    internal static ProcessStartInfo StartInfo(PracticeActivation request)
    {
        var exe = Environment.ProcessPath ?? throw StartupError(request.Vietnamese);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        // Also support a developer starting the managed DLL with the .NET host.
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "BackgroundAutomationStudio.dll"));
        else if (!Path.GetFileName(exe).Equals("BackgroundAutomationStudio.exe", StringComparison.OrdinalIgnoreCase) &&
                 !ReferenceEquals(System.Reflection.Assembly.GetEntryAssembly(), typeof(App).Assembly))
            throw StartupError(request.Vietnamese);
        foreach (var argument in request.Arguments()) start.ArgumentList.Add(argument);
        return start;
    }

    internal static async Task<PracticeSession> LaunchAsync(IWindowManager windows, bool vietnamese, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = PracticeActivation.Create(vietnamese);
        var child = Process.Start(StartInfo(request)) ?? throw StartupError(vietnamese);
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (!child.HasExited && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(25))
            {
                token.ThrowIfCancellationRequested();
                child.Refresh();
                var handle = child.MainWindowHandle;
                if (handle != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(handle, out var pid) != 0 &&
                    pid == child.Id && NativeMethods.IsWindowVisible(handle))
                {
                    var target = windows.GetTarget(handle);
                    if (target is { HasReferenceSize: true } &&
                        PracticeRoomProject.MatchesLaunch(target, child.Id, request.Id, vietnamese))
                    {
                        var session = new PracticeSession(child, request, windows, target);
                        token.ThrowIfCancellationRequested();
                        if (session.IsAvailable) return session;
                    }
                }
                await Task.Delay(120, token);
            }
            throw StartupError(vietnamese);
        }
        catch
        {
            // This cannot be a saved target. The process object came from this launch.
            try { if (!child.HasExited) child.CloseMainWindow(); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
            child.Dispose();
            throw;
        }
    }

    private static InvalidOperationException StartupError(bool vietnamese) => new(vietnamese
        ? "Không mở được phòng tập. Hãy đóng bản tập cũ nếu còn và thử lại."
        : "The practice room could not open. Close any previous practice window and try again.");

    public void Dispose()
    {
        if (_disposed) return;
        try
        {
            if (IsAvailable && _child.MainWindowHandle == _handle)
                _child.CloseMainWindow();
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
        finally { _disposed = true; _child.Dispose(); }
    }
}
