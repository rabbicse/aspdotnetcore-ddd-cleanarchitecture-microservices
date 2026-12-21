using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Domain.SeedWork;

namespace Accounting.Domain.UnitTests;

public class ValueObjectTests
{
    [Theory]
    [InlineData("bdt")]
    [InlineData("BD")]
    [InlineData("")]
    [InlineData("BDTX")]
    [InlineData("B1T")]
    [InlineData(null)]
    public void A_bad_currency_is_refused(string? currency) =>
        Assert.Throws<DomainException>(() => Currency.Create(currency));

    [Fact]
    public void Currencies_and_money_are_equal_by_value()
    {
        Assert.Equal(Currency.Create("BDT"), Currency.Create("BDT"));
        Assert.Equal("BDT", Currency.Create("BDT").Code);
        Assert.Equal(Money.Create(100, "BDT"), Money.Create(100, Currency.Create("BDT")));
        Assert.NotEqual(Money.Create(100, "BDT"), Money.Create(100, "USD"));
    }

    [Fact]
    public void Money_is_never_negative_but_may_be_zero()
    {
        Assert.Throws<DomainException>(() => Money.Create(-1, "BDT"));
        Assert.Equal(0, Money.Create(0, "BDT").Amount);
    }

    [Fact]
    public void Entry_kinds_are_a_closed_set_of_codes()
    {
        Assert.Equal(EntryKind.All.Count, EntryKind.All.Select(kind => kind.Code).Distinct().Count());
        Assert.All(EntryKind.All, kind => Assert.Same(kind, EntryKind.Create(kind.Code)));
        Assert.Equal("top-up", EntryKind.TopUp.Code);
        Assert.Throws<DomainException>(() => EntryKind.Create("fee"));
        Assert.False(EntryKind.TryParse("fee", out _));
        Assert.False(EntryKind.TryParse(null, out _));
    }
}
