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

    [Fact]
    public void FullTitleWinsOverPartialMatchWithoutHidingAConflict()
    {
        var original = new SteamGame(71, "Đi qua đảo - Demo", "demo");
        var exact = new SteamGame(73, "Đi qua đảo", "base") { InstallIssue = SteamInstallIssue.SharedFolder };
        var alternate = new SteamGame(74, "Đi qua đảo", "second");
        SteamGame[] choices = [original, exact, alternate];
        Assert.Same(exact, SteamLibraryWindow.SuggestedTitle(choices, "di qua dao", original.AppId));
        Assert.Same(original, SteamLibraryWindow.SuggestedTitle(choices, "di qua", original.AppId));
        Assert.Same(alternate, SteamLibraryWindow.SuggestedTitle(choices, "Đi qua đảo", alternate.AppId));
        Assert.Same(exact, SteamLibraryWindow.SuggestedTitle(choices, "", exact.AppId));
        Assert.True(exact.NeedsReview);
        Assert.Contains("73", exact.AccessibleName);
        Assert.DoesNotContain(exact.InstallDirectory, exact.AccessibleName);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("-1", false)]
    [InlineData("1s", false)]
    [InlineData("0", true)]
    [InlineData("600", true)]
    [InlineData("601", false)]
    [InlineData("4500", false)]
    [InlineData(" 50 ", true)]
    [InlineData("3.5", false)]
    public void OnlyValidWholeSecondDelaysCanBeLinkedOrOpened(string? text, bool expected) =>
        Assert.Equal(expected, SteamLibraryWindow.ValidDelay(text, out _));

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
