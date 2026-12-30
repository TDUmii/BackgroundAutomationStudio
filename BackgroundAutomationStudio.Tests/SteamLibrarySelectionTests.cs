using System.Globalization;
using BackgroundAutomationStudio.Services.Steam;
using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio.Tests;

public sealed class SteamLibrarySelectionTests
{
    private const uint Id = 48321;

    [Theory]
    [InlineData(null)]
    [InlineData(148321)]
    public void FullNumericAppIdWinsOverPartialMatchesAndPreviousSelection(int? previous)
    {
        SteamGame[] choices = [new(148321, "A - Partial", "X"), new(Id, "B - Exact", "Y")];
        var filtered = choices.Where(game => SteamLibraryWindow.Matches(game, "48321")).ToArray();
        Assert.Equal(2, filtered.Length);
        Assert.Equal(Id, SteamLibraryWindow.SuggestedTitle(filtered, "48321", (uint?)previous)!.AppId);
        Assert.Equal(148321u, SteamLibraryWindow.SuggestedTitle(filtered, "483", 148321)!.AppId);
        Assert.Null(SteamLibraryWindow.SuggestedTitle([], "none", null));
    }

    [Theory]
    [InlineData("vi-VN", "duong ve nha")]
    [InlineData("en-US", "duong ve nha")]
    [InlineData("vi-VN", "dau truong")]
    [InlineData("en-US", "dau truong")]
    public void VietnameseSearchHandlesStrokeAndVowelMarks(string locale, string query)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(locale);
            var game = new SteamGame(Id, "Đấu trường - Đường về nhà", "X");
            Assert.True(SteamLibraryWindow.Matches(game, query));
            Assert.False(SteamLibraryWindow.Matches(game, "totally-unrelated"));
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }
}
