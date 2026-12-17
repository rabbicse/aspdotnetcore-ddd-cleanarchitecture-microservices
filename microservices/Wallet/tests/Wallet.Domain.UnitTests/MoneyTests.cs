using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

public class MoneyTests
{
    [Fact]
    public void Money_is_minor_units_of_BDT()
    {
        var money = Money.Of(12_345);

        Assert.Equal(12_345, money.MinorUnits);
        Assert.Equal("BDT", money.Currency);
        Assert.Equal("123.45 BDT", money.ToString());
    }

    [Fact]
    public void A_negative_amount_is_refused() =>
        Assert.Throws<DomainException>(() => Money.Of(-1));

    [Fact]
    public void Only_BDT_is_supported() =>
        Assert.Throws<DomainException>(() => Money.Of(100, "USD"));

    [Fact]
    public void Money_adds_and_subtracts_but_never_goes_below_zero()
    {
        var hundred = Money.Of(100);

        Assert.Equal(Money.Of(150), hundred.Add(Money.Of(50)));
        Assert.Equal(Money.Zero, hundred.Subtract(hundred));
        Assert.Throws<DomainException>(() => hundred.Subtract(Money.Of(101)));
    }

    [Fact]
    public void Money_is_equal_by_value()
    {
        Assert.Equal(Money.Of(100), Money.Of(100));
        Assert.NotEqual(Money.Of(100), Money.Of(101));
        Assert.True(Money.Of(2).IsGreaterThan(Money.Of(1)));
        Assert.True(Money.Zero.IsZero);
    }
}
