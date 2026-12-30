using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services.Steam;

public sealed record SteamGame(uint AppId, string Name, string InstallDirectory);

public sealed record SteamAttachResult(SteamGame Game, WindowTarget Target, bool LaunchRequested);

/// <summary>
/// Only the installation catalog supplies paths. A project can request an installed AppID,
/// never a command line, executable path, or arbitrary protocol URL.
/// </summary>
public sealed class SteamGameService : ISteamGameService
{
    private const int StableSamples = 4;
    private readonly Func<CancellationToken, IReadOnlyList<SteamGame>> _discover;
    private readonly Func<SteamGame, SteamWindowProbe> _probe;
    private readonly Action<string> _open;
    private readonly TimeSpan _pollInterval;

    public SteamGameService(IWindowManager windows)
        : this(SteamLibrary.Discover, new SteamWindowFinder(windows).Probe, OpenSteam, TimeSpan.FromMilliseconds(350)) { }

    internal SteamGameService(Func<CancellationToken, IReadOnlyList<SteamGame>> discover,
        Func<SteamGame, SteamWindowProbe> probe, Action<string> open, TimeSpan pollInterval)
    {
        _discover = discover;
        _probe = probe;
        _open = open;
        _pollInterval = pollInterval;
    }

    public Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => _discover(cancellationToken), cancellationToken).WaitAsync(cancellationToken);

    public bool OwnsWindow(SteamGame game, IntPtr hwnd) => SteamWindowFinder.OwnsWindow(game, hwnd);

    bool ISteamGameService.OwnsWindow(SteamGame game, IntPtr hwnd, int pid, string windowClass) =>
        SteamWindowFinder.OwnsWindow(game, hwnd, pid, windowClass);

    public Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default) =>
        AttachStableAsync(() => FindInstalled(appId, cancellationToken), cancellationToken);

    Task<SteamAttachResult?> ISteamGameService.TryReattachAsync(SteamGame installed, CancellationToken token) =>
        AttachStableAsync(() => installed, token);

    private Task<SteamAttachResult?> AttachStableAsync(Func<SteamGame> select, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var game = select();
            var stable = new StableWindow();
            for (var sample = 0; sample < StableSamples; sample++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = _probe(game).Target;
                cancellationToken.ThrowIfCancellationRequested();
                if (candidate == null) return null;
                if (stable.Observe(candidate)) return new SteamAttachResult(game, candidate, false);
                if (sample + 1 < StableSamples)
                    await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
            return null;
        }, cancellationToken).WaitAsync(cancellationToken);

    /// <summary>
    /// Reuses an existing game, including one that is still starting. Cancellation only
    /// stops the wait. This never closes a window or terminates a game or Steam.
    /// </summary>
    public async Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        try
        {
            // Registry, file and ShellExecute calls must never block the WPF dispatcher.
            return await Task.Run(async () =>
            {
                var game = FindInstalled(appId, token);
                var stable = new StableWindow();
                var probe = _probe(game);
                token.ThrowIfCancellationRequested();
                var launch = !probe.Running && probe.Target == null;
                if (launch)
                {
                    try { _open("steam://rungameid/" + appId.ToString(CultureInfo.InvariantCulture)); }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        throw new InvalidOperationException("Windows could not open Steam. Start the Steam client, sign in, and retry.", error);
                    }
                }
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (stable.Observe(probe.Target)) return new SteamAttachResult(game, probe.Target!, launch);
                    await Task.Delay(_pollInterval, token).ConfigureAwait(false);
                    probe = _probe(game);
                }
            }, token).WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("No stable game window appeared. Check Steam sign-in, updates and launch dialogs, then retry or pick the game window manually.");
        }
    }

    private SteamGame FindInstalled(uint appId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId));
        var game = _discover(token).FirstOrDefault(entry => entry.AppId == appId);
        token.ThrowIfCancellationRequested();
        return game ?? throw new InvalidOperationException("This Steam app is not installed in an available local library. Check the installation and refresh the list.");
    }

    private static void OpenSteam(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private sealed class StableWindow
    {
        private (long Handle, int Pid, string Class, int X, int Y, int Width, int Height, int ClientWidth, int ClientHeight)? _previous;
        private int _samples;

        public bool Observe(WindowTarget? target)
        {
            if (target == null)
            {
                _previous = null;
                _samples = 0;
                return false;
            }
            // Loading captions and frame counters change even on the same game window.
            var identity = (target.LastKnownHwnd, target.ProcessId, target.WindowClassName, target.RecordedX, target.RecordedY,
                target.RecordedWidth, target.RecordedHeight,
                target.ReferenceClientWidth, target.ReferenceClientHeight);
            _samples = _previous == identity ? _samples + 1 : 1;
            _previous = identity;
            return _samples >= StableSamples;
        }
    }
}
