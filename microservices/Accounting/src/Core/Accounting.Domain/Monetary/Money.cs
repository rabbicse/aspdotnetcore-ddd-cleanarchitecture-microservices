using Accounting.Domain.SeedWork;

namespace Accounting.Domain.Monetary;

/// <summary>
/// An amount of one currency in minor units (poisha; 1 BDT = 100), never negative: an entry's size, a line's amount, a
/// wallet's reported balance. Which side it moves an account is the line's <c>EntrySide</c>, not a sign.
/// </summary>
public sealed record Money
{
    private Money(long amount, Currency currency)
    {
        Amount = amount;
        Currency = currency;
    }

    /// <summary>Minor units, zero or more.</summary>
    public long Amount { get; }

    public Currency Currency { get; }

    /// <exception cref="DomainException">The amount is negative.</exception>
    public static Money Create(long amount, Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (amount < 0)
        {
            throw new DomainException("An amount of money cannot be negative.");
        }

        return new Money(amount, currency);
    }

    /// <exception cref="DomainException">The amount is negative, or the currency is not an ISO 4217 code.</exception>
    public static Money Create(long amount, string? currency) => Create(amount, Currency.Create(currency));

    /// <summary>Rebuilds an amount that was validated before it was stored.</summary>
    internal static Money Restore(long amount, Currency currency) => new(amount, currency);

    public override string ToString() => $"{Amount} {Currency.Code}";
}
