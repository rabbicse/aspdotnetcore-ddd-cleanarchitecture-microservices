using Notification.Application.UseCases.Notifications.Templates;

namespace Notification.Application.UnitTests;

public class MoneyFormatterTests
{
    [Theory]
    [InlineData(0L, "BDT 0.00")]
    [InlineData(1L, "BDT 0.01")]
    [InlineData(50L, "BDT 0.50")]
    [InlineData(100L, "BDT 1.00")]
    [InlineData(123450L, "BDT 1,234.50")]
    [InlineData(100000000L, "BDT 1,000,000.00")]
    [InlineData(-2550L, "BDT -25.50")]
    [InlineData(long.MaxValue, "BDT 92,233,720,368,547,758.07")]
    public void Minor_units_are_shown_with_two_decimals_and_grouping(long minorUnits, string expected) =>
        Assert.Equal(expected, MoneyFormatter.Format(minorUnits, "BDT"));

    [Fact]
    public void The_currency_code_is_normalised() =>
        Assert.Equal("BDT 5.00", MoneyFormatter.Format(500, " bdt "));

    [Fact]
    public void The_format_does_not_depend_on_the_current_culture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("BDT 1,234.50", MoneyFormatter.Format(123450, "BDT"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_currency_is_required(string currency) =>
        Assert.Throws<ArgumentException>(() => MoneyFormatter.Format(100, currency));
}
