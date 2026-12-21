using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Domain.UnitTests;

public class MoneyTests
{
    [Fact]
    public void A_positive_BDT_amount_is_money()
    {
        var money = Money.Create(5_000_001, "BDT");

        Assert.Equal(5_000_001, money.MinorUnits);
        Assert.Equal(Money.Bdt, money.Currency);
        Assert.Equal(Money.Create(5_000_001, "BDT"), money); // a value: equal by amount and currency
        Assert.NotEqual(Money.Create(5_000_000, "BDT"), money);
    }

    [Theory]
    [InlineData(0L, "BDT")]
    [InlineData(-5L, "BDT")]
    [InlineData(100L, "USD")]
    [InlineData(100L, "bdt")]
    [InlineData(100L, null)]
    public void Anything_else_is_refused(long minorUnits, string? currency)
    {
        Assert.Throws<DomainException>(() => Money.Create(minorUnits, currency));
    }
}
