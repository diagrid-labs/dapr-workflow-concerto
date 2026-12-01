namespace ConcertoWorkflow.Tests;

public class FractionParserTests
{
    [Theory]
    [InlineData("0", 0d)]
    [InlineData("1/1", 1d)]
    [InlineData("1/2", 0.5)]
    [InlineData("1/4", 0.25)]
    [InlineData("1/8", 0.125)]
    [InlineData("3/4", 0.75)]
    [InlineData("1/2.", 0.75)]
    [InlineData("1/4.", 0.375)]
    public void ParseToValue_ParsesFractionsAndDottedFractions(string fraction, double expected)
    {
        Assert.Equal(expected, FractionParser.ParseToValue(fraction), precision: 10);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ParseToValue_ThrowsOnNullOrEmpty(string? fraction)
    {
        var ex = Assert.Throws<FormatException>(() => FractionParser.ParseToValue(fraction!));
        Assert.Equal("Fraction is null or empty.", ex.Message);
    }

    [Theory]
    [InlineData("quarter")]
    [InlineData("/4")]
    [InlineData("1/")]
    [InlineData("a/4")]
    [InlineData("1/b")]
    [InlineData("1/0")]
    public void ParseToValue_ThrowsOnInvalidFractions(string fraction)
    {
        var ex = Assert.Throws<FormatException>(() => FractionParser.ParseToValue(fraction));
        Assert.Equal($"Invalid fraction: '{fraction}'.", ex.Message);
    }
}
