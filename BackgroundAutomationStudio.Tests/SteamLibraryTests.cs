using System.Text;
using BackgroundAutomationStudio.Services.Steam;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamLibraryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bas-steam-");
    private string Steam => Path.Combine(_root.FullName, "Steam");
    private string Other => Path.Combine(_root.FullName, "Other Library");
    private string Vdf => Path.Combine(Steam, "steamapps", "libraryfolders.vdf");

    public SteamLibraryTests() => Directory.CreateDirectory(Path.Combine(Steam, "steamapps"));
    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Discover_ReadsEscapedAndLegacyPaths_UsesIndexedCopyAfterMove()
    {
        var oldLibrary = Path.Combine(_root.FullName, "Legacy");
        WriteGame(Steam, 42, "Old copy");
        WriteGame(Other, 42, "Bridge", name: "Cầu \"Gỗ\" // 2", flags: "6");
        WriteGame(oldLibrary, 50, "Tiny", name: "你好");
        File.WriteAllText(Vdf, $$"""
            // This fake catalog uses both file formats.
            "LibraryFolders"
            {
                "0" { "path" "{{Escape(Steam)}}" "apps" { } }
                "1" { "path" "{{Escape(Other)}}" "apps" { "42" "1024" } }
                "2" "{{oldLibrary}}"
                "3" "{{Escape(Other)}}"
                "4" "{{Escape(Path.Combine(_root.FullName, "Unavailable"))}}"
                "backup" { "path" "ignored" }
            }
            """, new UTF8Encoding(true));

        var games = SteamLibrary.Discover([Steam, Steam.ToUpperInvariant()]);
        Assert.Equal(2, games.Count);
        var bridge = Assert.Single(games, game => game.AppId == 42);
        Assert.Equal("Cầu \"Gỗ\" // 2", bridge.Name);
        Assert.Equal(Path.Combine(Other, "steamapps", "common", "Bridge"), bridge.InstallDirectory, ignoreCase: true);
        Assert.Contains(games, game => game.AppId == 50 && game.Name == "你好");
    }

    [Fact]
    public void Discover_RecoversFromMissingOrTruncatedLibraryIndex()
    {
        WriteGame(Steam, 5, "Local");
        WriteGame(Other, 6, "Spare");
        Assert.Single(SteamLibrary.Discover([Steam]));
        File.WriteAllText(Vdf, "libraryfolders { 0 { path \"truncated");
        Assert.Single(SteamLibrary.Discover([Steam]));

        var config = Directory.CreateDirectory(Path.Combine(Steam, "config"));
        File.WriteAllText(Path.Combine(config.FullName, "libraryfolders.vdf"), $"libraryfolders {{ 1 \"{Escape(Other)}\" }}");
        Assert.Equal(2, SteamLibrary.Discover([Steam]).Count);
    }

    [Fact]
    public void Discover_IgnoresBadFilesAndSharedRuntimesWithoutLosingValidNeighbors()
    {
        WriteGame(Steam, 228980, "Steamworks Shared");
        WriteGame(Steam, 0, "Zero");
        WriteGame(Steam, 7, "Deleted", createDirectory: false);
        WriteGame(Steam, 8, "BadName", "  ");
        WriteGame(Steam, 9, "Duplicated", extra: " APPID 9");
        WriteGame(Steam, 10, "Mismatch", idInFile: "11");
        WriteGame(Steam, 20, "Negative", idInFile: "-20");
        WriteGame(Steam, 25, "Url", idInFile: "25/run");
        WriteGame(Steam, 30, "Overflow", idInFile: "4294967296");
        WriteGame(Steam, 31, "Stub", extra: "SizeOnDisk 0");
        WriteGame(Steam, 32, "Empty", createDirectory: false);
        Directory.CreateDirectory(Path.Combine(Steam, "steamapps", "common", "Empty"));
        File.WriteAllText(Manifest(Steam, 40), "AppState { appid 40 installdir X name X StateFlags 4");
        File.WriteAllText(Manifest(Steam, 41), "AppState { appid 41 installdir X name X StateFlags 4 } }");
        File.WriteAllBytes(Manifest(Steam, 42), [0xff, 0xfe, 0xff]);
        File.WriteAllText(Manifest(Steam, 43), string.Concat(Enumerable.Repeat("level { ", 1024)));
        using (var file = File.Create(Manifest(Steam, 44))) file.SetLength(4 * 1024 * 1024 + 1);
        WriteGame(Steam, 99, "Real", extra: " Metadata { appid 17 name invalid }");
        var game = Assert.Single(SteamLibrary.Discover([Steam]));
        Assert.Equal(99u, game.AppId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("5")]
    [InlineData("36")]
    [InlineData("68")]
    [InlineData("132")]
    [InlineData("2052")]
    [InlineData("32772")]
    [InlineData("1048576")]
    [InlineData("4abc")]
    public void Discover_RejectsUninstalledOrIncompleteState(string state)
    {
        WriteGame(Steam, 11, "Pending", flags: state);
        Assert.Empty(SteamLibrary.Discover([Steam]));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("..\\common\\Game")]
    [InlineData("../common/Game")]
    [InlineData("Game.")]
    [InlineData("Game ")]
    [InlineData("Game\\bin")]
    [InlineData("Game:alternate")]
    [InlineData("Game/../Game")]
    [InlineData("C:\\Windows")]
    [InlineData("\\\\server\\share")]
    public void Discover_RequiresOneUnambiguousInstallFolder(string directory)
    {
        Directory.CreateDirectory(Path.Combine(Steam, "steamapps", "common", "Game", "bin"));
        WriteGame(Steam, 11, directory, createDirectory: false);
        Assert.Empty(SteamLibrary.Discover([Steam]));
    }

    [Fact]
    public void Discovery_StopsOnCancellation()
    {
        Assert.Throws<OperationCanceledException>(() => SteamLibrary.Discover([Steam], new CancellationToken(true)));
    }

    [Fact]
    public void Executable_MustExistUnderSelectedInstallation_NotJustMatchNameOrPrefix()
    {
        WriteGame(Steam, 37, "Game");
        var game = Assert.Single(SteamLibrary.Discover([Steam]));
        var executable = CreateFile(game.InstallDirectory, "bin", "x64", "Bridge.exe");
        var sibling = CreateFile(game.InstallDirectory + " demo", "Bridge.exe");
        Assert.True(SteamWindowFinder.IsGameExecutable(game, executable));
        Assert.True(SteamWindowFinder.IsGameExecutable(game, executable.ToUpperInvariant()));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, sibling));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, Path.Combine(game.InstallDirectory, "..", "Game demo", "Bridge.exe")));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, "Bridge.exe"));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, Path.Combine(game.InstallDirectory, "missing.exe")));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, CreateFile(game.InstallDirectory, "notes.txt")));
        Assert.False(SteamWindowFinder.IsGameExecutable(game, null));
    }

    [Theory]
    [InlineData("CrashReportClient.exe")]
    [InlineData("UnityCrashHandler64.exe")]
    [InlineData("game-launcher.exe")]
    [InlineData("launcher.exe")]
    [InlineData("setup.exe")]
    [InlineData("steamwebhelper.exe")]
    [InlineData("UnrealCEFSubProcess.exe")]
    public void Executable_RejectsHelpersEvenInsideTheGameDirectory(string fileName)
    {
        WriteGame(Steam, 37, "Game");
        var game = Assert.Single(SteamLibrary.Discover([Steam]));
        var helper = CreateFile(game.InstallDirectory, "bin", fileName);
        Assert.False(SteamWindowFinder.IsGameExecutable(game, helper));
    }

    [Theory]
    [InlineData("#32770", false)]
    [InlineData("ConsoleWindowClass", false)]
    [InlineData("SplashScreenClass", false)]
    [InlineData("", false)]
    [InlineData("UnityWndClass", true)]
    [InlineData("UnrealWindow", true)]
    [InlineData("SDL_app", true)]
    public void WindowClass_ExcludesDialogsSplashScreensAndConsoles(string name, bool isGame) =>
        Assert.Equal(isGame, SteamWindowFinder.IsGameClass(name));

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string Manifest(string root, uint id) => Path.Combine(root, "steamapps", $"appmanifest_{id}.acf");

    private static string CreateFile(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    private static void WriteGame(string root, uint id, string folder, string name = "Game", string flags = "4",
        bool createDirectory = true, string? idInFile = null, string extra = "")
    {
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        if (createDirectory) CreateFile(root, "steamapps", "common", folder, "data.bin");
        File.WriteAllText(Manifest(root, id), $$"""
            "AppState"
            {
                "appid" "{{idInFile ?? id.ToString()}}"
                "Name" "{{Escape(name)}}"
                "StateFlags" "{{flags}}"
                "installdir" "{{Escape(folder)}}"
                {{extra}}
            }
            """);
    }
}
