using System.Globalization;
using System.Windows.Data;
using BackgroundAutomationStudio.Infrastructure;

namespace BackgroundAutomationStudio.Tests;

public sealed class ColorHueTests
{
    private static readonly ColorHueConverter Converter = new();

    [Theory]
    [InlineData("#FF0000", 0)]
    [InlineData("ffff00", 60)]
    [InlineData("#00FF00", 120)]
    [InlineData("#00FFFF", 180)]
    [InlineData("#0000ff", 240)]
    [InlineData("#FF00FF", 300)]
    [InlineData("#2ADD8E", 154)]
    [InlineData("#833354", 335)]
    [InlineData("#808080", 0)]
    [InlineData("#000000", 0)]
    [InlineData("#FFFFFF", 0)]
    public void ReadsTintsGraysAndPrimaryColors(string hex, int expected)
    {
        Assert.Equal((double)expected, Converter.Convert(hex, typeof(double), "", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void All360SliderPositionsProduceDistinctRoundTrippableColors()
    {
        var colors = new HashSet<string>();
        for (var hue = 0; hue < 360; hue++)
        {
            var hex = Assert.IsType<string>(Converter.ConvertBack((double)hue, typeof(string), "", CultureInfo.InvariantCulture));
            Assert.True(colors.Add(hex));
            Assert.Equal((double)hue, Converter.Convert(hex, typeof(double), "", CultureInfo.InvariantCulture));
        }
        Assert.Equal(360, colors.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#23")]
    [InlineData("#G01234")]
    public void IncompleteHexInputDoesNotResetTheSlider(string text) =>
        Assert.Same(Binding.DoNothing, Converter.Convert(text, typeof(double), "", CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidSliderValuesDoNotChangeTheColor(double input) =>
        Assert.Same(Binding.DoNothing, Converter.ConvertBack(input, typeof(string), "", CultureInfo.InvariantCulture));
}
