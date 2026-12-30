using System.IO;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services.Steam;

public interface ISteamGameService
{
    Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default);
    Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default);
    Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default);
    bool OwnsWindow(SteamGame game, IntPtr hwnd);

    // The native provider also checks the refreshed install folder before its first
    // window probe or ShellExecute. The result is independently checked after launch.
    internal Task<SteamAttachResult?> TryAttachSelectedAsync(SteamGame selected, CancellationToken token) =>
        TryAttachAsync(selected.AppId, token);
    internal Task<SteamAttachResult> LaunchOrAttachSelectedAsync(SteamGame selected, TimeSpan timeout, CancellationToken token) =>
        LaunchOrAttachAsync(selected.AppId, timeout, token);

    // Only the post-launch path may reuse the selection just checked against the local catalog.
    // Providers without a native window probe can use their ordinary attach-only operation.
    internal Task<SteamAttachResult?> TryReattachAsync(SteamGame installed, CancellationToken token) =>
        TryAttachAsync(installed.AppId, token);

    internal bool OwnsWindow(SteamGame game, IntPtr hwnd, int pid, string windowClass) => OwnsWindow(game, hwnd);
}

public sealed record SteamConnection(WindowTarget Target, bool LaunchRequested);

/// <summary>Resolves a portable Steam profile against the local catalog on each explicit Run.</summary>
internal sealed class SteamTargetSession(ISteamGameService steam)
{
    internal static WindowTarget Select(SteamGame game, WindowTarget? previous, bool launchOnRun, int warmupSeconds)
    {
        if (game.AppId == 0 || string.IsNullOrWhiteSpace(game.Name)) throw new ArgumentException(nameof(game));
        return CarryReference(new WindowTarget
        {
            SteamAppId = game.AppId, SteamTitle = game.Name, WindowTitle = game.Name,
            LaunchOnRun = launchOnRun, SteamWarmupSeconds = Math.Clamp(warmupSeconds, 0, 600)
        }, previous);
    }

    internal WindowTarget Bind(WindowTarget saved, SteamAttachResult result)
    {
        result.Game.RequireUniqueInstallation();
        var target = result.Target;
        var hwnd = new IntPtr(target.LastKnownHwnd);
        var pid = target.ProcessId;
        var windowClass = target.WindowClassName;
        if (saved.SteamAppId is not > 0 || result.Game.AppId != saved.SteamAppId ||
            !MatchesName(saved, result.Game) || hwnd == IntPtr.Zero || pid <= 0 ||
            !steam.OwnsWindow(result.Game, hwnd, pid, windowClass)) throw Changed();

        target.SteamAppId = result.Game.AppId;
        target.SteamTitle = result.Game.Name;
        target.LaunchOnRun = saved.LaunchOnRun;
        target.SteamWarmupSeconds = saved.SteamWarmupSeconds;
        target.VerifySteamWindow = candidate => candidate == hwnd && target.LastKnownHwnd == hwnd.ToInt64() &&
            target.ProcessId == pid && target.WindowClassName == windowClass && result.Game.AppId == target.SteamAppId &&
            steam.OwnsWindow(result.Game, candidate, pid, windowClass);
        return CarryReference(target, saved);
    }

    internal async Task<SteamConnection> ConnectAsync(WindowTarget saved, bool mayLaunch, CancellationToken token)
    {
        var game = await ResolveSelectionAsync(saved, token);
        return await ConnectAsync(saved, game, mayLaunch, token);
    }

    private async Task<SteamGame> ResolveSelectionAsync(WindowTarget saved, CancellationToken token)
    {
        if (saved.SteamAppId is not > 0) throw Changed();
        token.ThrowIfCancellationRequested();
        var id = saved.SteamAppId.Value;
        // Let a cooperative catalog finish its cancellation cleanup before the editor closes.
        var games = await steam.GetInstalledGamesAsync(token);
        token.ThrowIfCancellationRequested();
        var game = games.FirstOrDefault(entry => entry.AppId == id)
            ?? throw new InvalidOperationException(L($"Steam app {id} is unavailable. Check its library and select it again.",
                $"Không tìm thấy ứng dụng Steam {id}. Hãy kiểm tra thư viện rồi chọn lại."));
        game.RequireUniqueInstallation();
        if (!MatchesName(saved, game))
            throw new InvalidOperationException(L(
                $"Steam app {id} is now listed as {game.Name}. Select it again before running.",
                $"Steam hiện ghi ứng dụng {id} là {game.Name}. Hãy chọn lại trước khi chạy."));
        return game;
    }

    private async Task<SteamConnection> ConnectAsync(WindowTarget saved, SteamGame game, bool mayLaunch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = mayLaunch && saved.LaunchOnRun
            ? await steam.LaunchOrAttachSelectedAsync(game, TimeSpan.FromSeconds(120), token)
            : await steam.TryAttachSelectedAsync(game, token);
        token.ThrowIfCancellationRequested();
        if (result == null) throw new InvalidOperationException(L(
            "Open this game from the Steam library or enable Launch on Run.",
            "Hãy mở game từ thư viện Steam hoặc bật Mở game khi chạy."));
        return VerifiedConnection(saved, game, result, token);
    }

    /// <summary>Keep the post-launch verification identical in Studio and the local integration tool.</summary>
    internal async Task<SteamConnection> ConnectForPlaybackAsync(WindowTarget profile, bool mayLaunch,
        Action<int>? onWarmup, CancellationToken token)
    {
        var game = await ResolveSelectionAsync(profile, token);
        var connection = await ConnectAsync(profile, game, mayLaunch, token);
        return await FinishLaunchAsync(profile, game, connection, onWarmup, token);
    }

    private async Task<SteamConnection> FinishLaunchAsync(WindowTarget profile, SteamGame game,
        SteamConnection connection, Action<int>? onWarmup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!connection.LaunchRequested || profile.SteamWarmupSeconds == 0) return connection;

        for (var seconds = profile.SteamWarmupSeconds; seconds > 0; seconds--)
        {
            onWarmup?.Invoke(seconds);
            await Task.Delay(1000, token);
        }
        return await ReattachAsync(profile, game, TimeSpan.FromSeconds(8), token);
    }

    // A launcher may close before the game's first real window is visible. Pin the original
    // installation across that gap and use the saved reference, never the launcher's geometry.
    internal async Task<SteamConnection> ReattachAsync(WindowTarget profile, SteamGame original, TimeSpan budget, CancellationToken token)
    {
        if (budget <= TimeSpan.Zero || budget.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(budget));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(budget);
        var pending = deadline.Token;
        try
        {
            var installed = await ResolveSelectionAsync(profile, pending).WaitAsync(pending);
            RequireSameInstallation(original, installed);
            while (true)
            {
                pending.ThrowIfCancellationRequested();
                var result = await steam.TryReattachAsync(installed, pending).WaitAsync(pending);
                pending.ThrowIfCancellationRequested();
                if (result != null)
                {
                    // A launcher may alter Steam's library assignment while it hands
                    // off to the game. Refresh once on success, never on a missed poll.
                    var current = await ResolveSelectionAsync(profile, pending).WaitAsync(pending);
                    RequireSameInstallation(original, current);
                    var ready = VerifiedConnection(profile, original, result, pending);
                    return ready with { LaunchRequested = true };
                }
                await Task.Delay(350, pending);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException(L(
                "The game window did not settle after launch. Finish any launcher prompts or increase the startup delay and try again.",
                "Cửa sổ game chưa ổn định sau khi mở. Hãy hoàn tất yêu cầu của trình khởi chạy hoặc tăng thời gian chờ rồi thử lại."));
        }
    }

    // An explicit Open is independent of the project's future Launch on Run preference.
    internal async Task<SteamConnection> OpenProfileAsync(WindowTarget profile, Action<int>? onWarmup, CancellationToken token)
    {
        var game = await ResolveSelectionAsync(profile, token);
        return await OpenAsync(profile, game, token, onWarmup);
    }

    internal async Task<SteamConnection> OpenAsync(WindowTarget profile, SteamGame selection, CancellationToken token,
        Action<int>? onWarmup = null)
    {
        if (profile.SteamAppId != selection.AppId || !MatchesName(profile, selection)) throw Changed();
        token.ThrowIfCancellationRequested();
        selection.RequireUniqueInstallation();
        var result = await steam.LaunchOrAttachSelectedAsync(selection, TimeSpan.FromMinutes(2), token);
        var connection = VerifiedConnection(profile, selection, result, token);
        return await FinishLaunchAsync(profile, selection, connection, onWarmup, token);
    }

    private SteamConnection VerifiedConnection(WindowTarget saved, SteamGame game, SteamAttachResult result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireSameInstallation(game, result.Game);
        var target = Bind(saved, result);
        token.ThrowIfCancellationRequested();
        return new SteamConnection(target, result.LaunchRequested);
    }

    internal static void RequireSameInstallation(SteamGame original, SteamGame current)
    {
        original.RequireUniqueInstallation();
        current.RequireUniqueInstallation();
        if (original.AppId != current.AppId || !string.Equals(original.Name, current.Name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Canonical(original.InstallDirectory), Canonical(current.InstallDirectory), StringComparison.OrdinalIgnoreCase))
            throw Changed();
    }

    private static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool MatchesName(WindowTarget saved, SteamGame game) => !string.IsNullOrWhiteSpace(game.Name) &&
        (string.IsNullOrWhiteSpace(saved.SteamTitle) ||
         string.Equals(game.Name, saved.SteamTitle.Trim(), StringComparison.OrdinalIgnoreCase));

    private static WindowTarget CarryReference(WindowTarget target, WindowTarget? previous)
    {
        if (previous is { HasReferenceSize: true } && previous.SteamAppId == target.SteamAppId)
        {
            target.ReferenceClientWidth = previous.ReferenceClientWidth;
            target.ReferenceClientHeight = previous.ReferenceClientHeight;
            target.ScaleToClient = previous.ScaleToClient;
        }
        return target;
    }

    private static InvalidOperationException Changed() => new(L(
        "Steam returned a different game window. Select the target again.",
        "Cửa sổ Steam đã thay đổi. Hãy chọn lại game đích."));
    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
