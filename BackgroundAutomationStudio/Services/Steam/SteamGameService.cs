using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services.Steam;

internal enum SteamInstallIssue { None, Duplicate, IndexedCopyUnavailable, SharedFolder }

public sealed record SteamGame(uint AppId, string Name, string InstallDirectory)
{
    internal SteamInstallIssue InstallIssue { get; init; }
    internal bool InstallationConflict => InstallIssue != SteamInstallIssue.None;
    public bool NeedsReview => InstallationConflict;
    public string AccessibleName => $"{Name}, AppID {AppId}" +
        (InstallationConflict ? ". " + InstallationHint(LocalizationService.Language == "vi") : "");

    internal string InstallationHint(bool vi) => InstallIssue switch
    {
        SteamInstallIssue.Duplicate => vi
            ? $"Nhiều thư viện cùng khai báo Steam {AppId}. Hãy kiểm tra trong Steam, hoàn tất di chuyển rồi làm mới."
            : $"Multiple libraries list Steam {AppId}. Check the Steam libraries, finish any move and refresh.",
        SteamInstallIssue.IndexedCopyUnavailable => vi
            ? $"Không đọc được bản cài Steam {AppId} đang dùng. Hãy kiểm tra ổ đĩa, hoàn tất cập nhật rồi làm mới."
            : $"The active installation of Steam {AppId} is unavailable. Check the drive, finish any update and refresh.",
        SteamInstallIssue.SharedFolder => vi
            ? $"Steam {AppId} dùng chung thư mục với ứng dụng khác. Hãy mở game và chọn cửa sổ thủ công trong một dự án mới."
            : $"Steam {AppId} shares its folder with another app. Open the game and pick its window manually in a new project.",
        _ => string.Empty
    };

    internal void RequireUniqueInstallation()
    {
        if (InstallationConflict) throw new InvalidOperationException(InstallationHint(LocalizationService.Language == "vi"));
    }
}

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

    Task<SteamAttachResult?> ISteamGameService.TryAttachSelectedAsync(SteamGame selected, CancellationToken token) =>
        AttachStableAsync(() => FindInstalled(selected.AppId, token, selected), token);

    Task<SteamAttachResult?> ISteamGameService.TryReattachAsync(SteamGame installed, CancellationToken token) =>
        AttachStableAsync(() => installed, token, handoff: true);

    private Task<SteamAttachResult?> AttachStableAsync(Func<SteamGame> select, CancellationToken cancellationToken, bool handoff = false) =>
        Task.Run(async () =>
        {
            var game = select();
            game.RequireUniqueInstallation();
            var stable = new StableWindow();
            for (var sample = 0; sample < StableSamples; sample++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var probe = _probe(game);
                cancellationToken.ThrowIfCancellationRequested();
                // The bounded startup loop will retry a launcher/game overlap.
                if (probe.Target == null && (!probe.Ambiguous || handoff)) return null;
                if (stable.Observe(probe))
                {
                    // A handoff already uses a freshly pinned selection within its short
                    // grace period. Do not re-read all libraries on every handoff retry.
                    if (!handoff) game = FindInstalled(game.AppId, cancellationToken, game);
                    return new SteamAttachResult(game, probe.Target!, false);
                }
                if (sample + 1 < StableSamples)
                    await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
            return null;
        }, cancellationToken).WaitAsync(cancellationToken);

    /// <summary>
    /// Reuses an existing game, including one that is still starting. Cancellation only
    /// stops the wait. This never closes a window or terminates a game or Steam.
    /// </summary>
    public Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        LaunchOrAttachAsync(appId, timeout, cancellationToken, null);

    Task<SteamAttachResult> ISteamGameService.LaunchOrAttachSelectedAsync(SteamGame selected, TimeSpan timeout,
        CancellationToken token) => LaunchOrAttachAsync(selected.AppId, timeout, token, selected);

    private async Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout,
        CancellationToken cancellationToken, SteamGame? selected)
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
                var game = FindInstalled(appId, token, selected);
                var stable = new StableWindow();
                var probe = _probe(game);
                token.ThrowIfCancellationRequested();
                var launch = !probe.Running && probe.Target == null && !probe.Ambiguous;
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
                    if (stable.Observe(probe, handoff: launch))
                    {
                        // Steam may have moved or updated the installation during startup.
                        // Check again only once, after the window has settled.
                        var current = FindInstalled(appId, token, game);
                        return new SteamAttachResult(current, probe.Target!, launch);
                    }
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

    private SteamGame FindInstalled(uint appId, CancellationToken token, SteamGame? selected = null)
    {
        token.ThrowIfCancellationRequested();
        if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId));
        var game = _discover(token).FirstOrDefault(entry => entry.AppId == appId);
        token.ThrowIfCancellationRequested();
        if (game == null) throw new InvalidOperationException(LocalizationService.Language == "vi"
            ? "Không thấy bản cài trong thư viện Steam trên máy. Hãy kiểm tra cài đặt và làm mới danh sách."
            : "This Steam app is not installed in an available local library. Check the installation and refresh the list.");
        game.RequireUniqueInstallation();
        if (selected != null) SteamTargetSession.RequireSameInstallation(selected, game);
        return game;
    }

    private static void OpenSteam(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private sealed class StableWindow
    {
        private (long Handle, int Pid, string Class, int X, int Y, int Width, int Height, int ClientWidth, int ClientHeight)? _previous;
        private int _samples;
        private int _ambiguousSamples;

        public bool Observe(SteamWindowProbe probe, bool handoff = false)
        {
            // A just-launched game may share its launcher's bounds until it takes over.
            // For existing sessions only report a tie after the normal stability interval.
            _ambiguousSamples = probe.Ambiguous && !handoff ? _ambiguousSamples + 1 : 0;
            if (_ambiguousSamples >= StableSamples)
                throw new InvalidOperationException(LocalizationService.Language == "vi"
                    ? "Nhiều cửa sổ game có cùng diện tích lớn nhất. Hãy đóng cửa sổ thừa hoặc chọn cửa sổ đích thủ công."
                    : "Several game windows share the largest area. Close extra windows or select the intended window manually.");
            var target = probe.Ambiguous ? null : probe.Target;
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
