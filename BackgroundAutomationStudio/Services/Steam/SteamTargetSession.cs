using System.IO;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services.Steam;

public interface ISteamGameService
{
    Task<IReadOnlyList<SteamGame>> GetInstalledGamesAsync(CancellationToken cancellationToken = default);
    Task<SteamAttachResult?> TryAttachAsync(uint appId, CancellationToken cancellationToken = default);
    Task<SteamAttachResult> LaunchOrAttachAsync(uint appId, TimeSpan timeout, CancellationToken cancellationToken = default);
    bool OwnsWindow(SteamGame game, IntPtr hwnd);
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
        var target = result.Target;
        var hwnd = new IntPtr(target.LastKnownHwnd);
        if (saved.SteamAppId is not > 0 || result.Game.AppId != saved.SteamAppId ||
            !MatchesName(saved, result.Game) || hwnd == IntPtr.Zero || target.ProcessId <= 0 ||
            !steam.OwnsWindow(result.Game, hwnd)) throw Changed();

        target.SteamAppId = result.Game.AppId;
        target.SteamTitle = result.Game.Name;
        target.LaunchOnRun = saved.LaunchOnRun;
        target.SteamWarmupSeconds = saved.SteamWarmupSeconds;
        var pid = target.ProcessId;
        target.VerifySteamWindow = candidate => candidate == hwnd && target.ProcessId == pid &&
            result.Game.AppId == target.SteamAppId && steam.OwnsWindow(result.Game, candidate);
        return CarryReference(target, saved);
    }

    internal async Task<SteamConnection> ConnectAsync(WindowTarget saved, bool mayLaunch, CancellationToken token)
    {
        if (saved.SteamAppId is not > 0) throw Changed();
        token.ThrowIfCancellationRequested();
        var id = saved.SteamAppId.Value;
        var games = await steam.GetInstalledGamesAsync(token);
        token.ThrowIfCancellationRequested();
        var game = games.FirstOrDefault(entry => entry.AppId == id)
            ?? throw new InvalidOperationException(L($"Steam app {id} is unavailable. Check its library and select it again.",
                $"Không tìm thấy ứng dụng Steam {id}. Hãy kiểm tra thư viện rồi chọn lại."));
        if (!MatchesName(saved, game))
            throw new InvalidOperationException(L(
                $"Steam app {id} is now listed as {game.Name}. Select it again before running.",
                $"Steam hiện ghi ứng dụng {id} là {game.Name}. Hãy chọn lại trước khi chạy."));
        token.ThrowIfCancellationRequested();
        var result = mayLaunch && saved.LaunchOnRun
            ? await steam.LaunchOrAttachAsync(id, TimeSpan.FromSeconds(120), token)
            : await steam.TryAttachAsync(id, token);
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
        var connection = await ConnectAsync(profile, mayLaunch, token);
        token.ThrowIfCancellationRequested();
        if (!connection.LaunchRequested || profile.SteamWarmupSeconds == 0) return connection;

        for (var seconds = profile.SteamWarmupSeconds; seconds > 0; seconds--)
        {
            onWarmup?.Invoke(seconds);
            await Task.Delay(1000, token);
        }
        // A splash may have resized or been replaced. Only the saved reference should survive.
        // A second connection must attach without requesting another Steam launch.
        var ready = await ConnectAsync(profile, mayLaunch: false, token);
        token.ThrowIfCancellationRequested();
        return ready with { LaunchRequested = true };
    }

    // An explicit Open is independent of the project's future Launch on Run preference.
    internal async Task<SteamConnection> OpenAsync(WindowTarget profile, SteamGame selection, CancellationToken token)
    {
        if (profile.SteamAppId != selection.AppId || !MatchesName(profile, selection)) throw Changed();
        token.ThrowIfCancellationRequested();
        var result = await steam.LaunchOrAttachAsync(selection.AppId, TimeSpan.FromMinutes(2), token);
        return VerifiedConnection(profile, selection, result, token);
    }

    private SteamConnection VerifiedConnection(WindowTarget saved, SteamGame game, SteamAttachResult result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (game.AppId != result.Game.AppId || !string.Equals(game.Name, result.Game.Name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Canonical(game.InstallDirectory), Canonical(result.Game.InstallDirectory), StringComparison.OrdinalIgnoreCase))
            throw Changed();
        var target = Bind(saved, result);
        token.ThrowIfCancellationRequested();
        return new SteamConnection(target, result.LaunchRequested);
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
