using BackgroundAutomationStudio.Views;

namespace BackgroundAutomationStudio.Tests;

public sealed class ScanOptionSummaryTests
{
    [Theory]
    [InlineData("6000", "120", 3, false, "Up to 6 s   ·   every 120 ms   ·   3 checks in a row")]
    [InlineData("6500", "325", 1, true, "Chờ tối đa 6500 ms   ·   mỗi 325 ms   ·   1 lần")]
    [InlineData("0", "50", 1, false, "Up to 0 ms   ·   every 50 ms   ·   1 check")]
    [InlineData("3600000", "10000", 5, true, "Chờ tối đa 3600 s   ·   mỗi 10000 ms   ·   5 lần liên tiếp")]
    public void TimingReflectsVisibleDraft(string timeout, string interval, int count, bool vi, string expected) =>
        Assert.Equal(expected, ScanOptionSummary.Format([timeout, interval, count], true, vi));

    [Theory]
    [InlineData("", "150", 1)]
    [InlineData("9000", "49", 1)]
    [InlineData("9000", "10001", 1)]
    [InlineData("9000", "200", 6)]
    [InlineData("9000", "200", 0)]
    [InlineData("-1", "200", 2)]
    [InlineData("3600001", "200", 2)]
    public void InvalidTimingDoesNotShowPreviousSettings(string timeout, string interval, int count) =>
        Assert.StartsWith("Check scan", ScanOptionSummary.Format([timeout, interval, count], true, false));

    [Theory]
    [InlineData("0", "0", "0", "0", false, "Full client")]
    [InlineData("12", "30", "20", "100", true, "20 × 100 tại 12, 30")]
    [InlineData("0", "0", "0", "1", true, "Kiểm tra")]
    [InlineData("0", "0", "30", "0", false, "Check region")]
    [InlineData("1", "-", "40", "40", false, "Check region")]
    [InlineData("1", "2", "999999999999", "40", false, "Check region")]
    public void RegionDistinguishesFullWindowAndIncompleteSize(string x, string y, string w, string h, bool vi, string expected) =>
        Assert.StartsWith(expected, ScanOptionSummary.Format([x, y, w, h], false, vi));

    [Fact]
    public void IncompleteBindingsDoNotThrowDuringLayout()
    {
        Assert.StartsWith("Check", ScanOptionSummary.Format([], false, false));
        Assert.StartsWith("Kiểm tra", ScanOptionSummary.Format([System.Windows.DependencyProperty.UnsetValue], true, true));
    }
}
