using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace BackgroundAutomationStudio.Services.Steam;

internal static class SteamLibrary
{
    public static IReadOnlyList<SteamGame> Discover(CancellationToken token) =>
        Discover(InstallRoots(), token);

    internal static IReadOnlyList<SteamGame> Discover(IEnumerable<string> roots, CancellationToken token = default)
    {
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var claims = new Dictionary<uint, string?>();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (LocalDirectory(root) is not { } steam) continue;
            libraries.Add(steam);
            var folders = SteamKeyValues.Read(Path.Combine(steam, "steamapps", "libraryfolders.vdf"))?.Section("libraryfolders")
                ?? SteamKeyValues.Read(Path.Combine(steam, "config", "libraryfolders.vdf"))?.Section("libraryfolders");
            if (folders == null) continue;
            foreach (var key in folders.Keys)
            {
                token.ThrowIfCancellationRequested();
                if (!Number(key, out _)) continue;
                var entry = folders.Section(key);
                // Older clients stored the directory directly as the value of each numbered entry.
                if (LocalDirectory(entry?.Text("path") ?? folders.Text(key), mustExist: false) is not { } directory) continue;
                if (Directory.Exists(directory)) libraries.Add(directory);
                if (entry?.Section("apps") is not { } apps) continue;
                // Keep Steam's assignment even while a drive is offline or its manifest is
                // being replaced. A stale ACF in another library must not take ownership.
                foreach (var app in apps.Keys)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Number(app, out var id) || apps.Text(app) == null) continue;
                    if (!claims.TryAdd(id, directory) && !string.Equals(claims[id], directory, StringComparison.OrdinalIgnoreCase))
                        claims[id] = null;
                }
            }
        }

        var installed = new Dictionary<uint, SteamGame>();
        var unverified = new Dictionary<uint, SteamGame>();
        var owners = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new Dictionary<uint, SteamInstallIssue>();
        foreach (var root in libraries)
        {
            token.ThrowIfCancellationRequested();
            var apps = Path.Combine(root, "steamapps");
            try
            {
                foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    token.ThrowIfCancellationRequested();
                    if (ReadGame(apps, manifest) is not { } game) continue;
                    if (claims.TryGetValue(game.AppId, out var expected) &&
                        !string.Equals(expected, root, StringComparison.OrdinalIgnoreCase))
                    {
                        unverified.TryAdd(game.AppId, game with
                        {
                            InstallIssue = expected == null ? SteamInstallIssue.Duplicate : SteamInstallIssue.IndexedCopyUnavailable
                        });
                        continue;
                    }
                    if (!installed.TryAdd(game.AppId, game)) conflicts.TryAdd(game.AppId, SteamInstallIssue.Duplicate);
                    // The executable path is the only link between a window and an AppID.
                    // Two different games sharing one folder cannot be told apart by path.
                    if (!owners.TryAdd(game.InstallDirectory, game.AppId) && owners[game.InstallDirectory] != game.AppId)
                    {
                        conflicts[owners[game.InstallDirectory]] = SteamInstallIssue.SharedFolder;
                        conflicts[game.AppId] = SteamInstallIssue.SharedFolder;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                // An unplugged or inaccessible drive must not hide the remaining libraries.
            }
        }
        token.ThrowIfCancellationRequested();
        foreach (var game in unverified.Values) installed.TryAdd(game.AppId, game);
        foreach (var (id, issue) in conflicts) installed[id] = installed[id] with { InstallIssue = issue };
        return installed.Values
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(game => game.AppId).ToArray();
    }

    private static SteamGame? ReadGame(string apps, string manifest)
    {
        var state = SteamKeyValues.Read(manifest)?.Section("AppState");
        if (state == null || !Number(state.Text("appid"), out var id) ||
            id is 0 or 228980 or 1070560 or 1391110 or 1628350 || // Common Redistributables and Steam Linux Runtimes
            !string.Equals(Path.GetFileName(manifest), FormattableString.Invariant($"appmanifest_{id}.acf"), StringComparison.OrdinalIgnoreCase))
            return null;

        const uint fullyInstalled = 4;
        const uint unusable = 1 | 8 | 16 | 32 | 64 | 128 | 2048 | 32768; // Uninstalled, encrypted, locked, missing, shared-only, corrupt, uninstalling, moving.
        if (!Number(state.Text("StateFlags"), out var flags) || (flags & fullyInstalled) == 0 || (flags & unusable) != 0)
            return null;
        if (state.Text("SizeOnDisk") is { } size &&
            (!ulong.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes == 0))
            return null;

        var name = state.Text("name")?.Trim();
        var folder = state.Text("installdir");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(folder) || folder.Length > 255 || folder.EndsWith('.') || folder.EndsWith(' ') ||
            folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;

        // Only a single direct child of steamapps\common is accepted. A manifest cannot name a
        // drive, an absolute path, a parent directory, a nested path or a link to a different app.
        var install = Path.Combine(apps, "common", folder);
        if (!IsRegularEntry(install, directory: true)) return null;
        try
        {
            // An empty folder can outlive uninstall or an interrupted move. Never infer or
            // run an executable from the directory listing; Steam itself chooses what to run.
            if (!Directory.EnumerateFileSystemEntries(install).Any()) return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
        return new SteamGame(id, name, install);
    }

    internal static bool IsRegularEntry(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) == 0 &&
                   ((attributes & FileAttributes.Directory) != 0) == directory;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? LocalDirectory(string? path, bool mustExist = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':') return null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return !mustExist || Directory.Exists(full) ? full : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool Number(string? value, out uint result) =>
        uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private static IEnumerable<string> InstallRoots()
    {
        foreach (var (key, name) in new[]
        {
            (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath")
        })
        {
            string? path;
            try { path = Registry.GetValue(key, name, null) as string; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { continue; }
            if (!string.IsNullOrWhiteSpace(path)) yield return path;
        }
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programs)) yield return Path.Combine(programs, "Steam");
    }
}
