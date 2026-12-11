using TurniejePro.Blazor.Services;

namespace TurniejePro.Blazor.Tests;

public class PointsFormatterTests
{
    [Theory]
    [InlineData("3", "3")]
    [InlineData("3.00", "3")]
    [InlineData("0.5", "0,5")]
    [InlineData("2.50", "2,5")]
    [InlineData("1.25", "1,25")]
    [InlineData("0", "0")]
    public void Format_ShowsWholeNumbersWithoutDecimals_AndFractionsWithComma(string value, string expected)
    {
        Assert.Equal(expected, PointsFormatter.Format(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
