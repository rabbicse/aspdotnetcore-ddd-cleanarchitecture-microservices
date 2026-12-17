using Mehedi.Core.SharedKernel;
using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Wallets;

/// <summary>
/// An amount of money in minor units (whole poisha) of one currency. The showcase has one currency, <c>BDT</c>
/// (docs/wallet/README.md), so <see cref="Of"/> is the usual way to make one.
/// </summary>
public sealed class Money : ValueObject
{
    /// <summary>The only currency the wallet supports.</summary>
    public const string Bdt = "BDT";

    private Money(long minorUnits, string currency)
    {
        MinorUnits = minorUnits;
        Currency = currency;
    }

    /// <summary>The amount in minor units (1 BDT = 100 poisha). Never negative.</summary>
    public long MinorUnits { get; }

    /// <summary>ISO 4217 code; always <see cref="Bdt"/>.</summary>
    public string Currency { get; }

    public static Money Zero { get; } = new(0, Bdt);

    /// <summary>An amount in BDT minor units.</summary>
    /// <exception cref="DomainException">The amount is negative.</exception>
    public static Money Of(long minorUnits) => Of(minorUnits, Bdt);

    /// <exception cref="DomainException">The amount is negative, or the currency is not <see cref="Bdt"/>.</exception>
    public static Money Of(long minorUnits, string currency)
    {
        if (minorUnits < 0)
        {
            throw new DomainException("An amount of money cannot be negative.");
        }

        if (!string.Equals(currency, Bdt, StringComparison.Ordinal))
        {
            throw new DomainException($"Only {Bdt} is supported.");
        }

        return new Money(minorUnits, currency);
    }

    public bool IsZero => MinorUnits == 0;

    public Money Add(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new Money(checked(MinorUnits + other.MinorUnits), Currency);
    }

    /// <exception cref="DomainException">The result would be negative.</exception>
    public Money Subtract(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.MinorUnits > MinorUnits)
        {
            throw new DomainException("The result would be negative.");
        }

        return new Money(MinorUnits - other.MinorUnits, Currency);
    }

    public bool IsGreaterThan(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return MinorUnits > other.MinorUnits;
    }

    protected override IEnumerable<object> GetEqualityComponents()
    {
        yield return MinorUnits;
        yield return Currency;
    }

    public override string ToString() => $"{MinorUnits / 100}.{MinorUnits % 100:00} {Currency}";
}
