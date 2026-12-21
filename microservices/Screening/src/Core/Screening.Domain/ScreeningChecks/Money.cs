using Screening.Domain.SeedWork;

namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// A transfer's amount as Screening sees it: a positive number of minor units (poisha, 1 BDT = 100) in the one currency
/// the wallet knows (<see cref="Bdt"/>, docs/events.md). Built with <see cref="Create"/>, which refuses anything else;
/// a transfer check stores it as its <c>amount</c> and <c>currency</c> columns (<see cref="ScreeningCheck.TransferAmount"/>).
/// </summary>
public sealed record Money
{
    /// <summary>The only currency the wallet knows.</summary>
    public const string Bdt = "BDT";

    private Money(long minorUnits, string currency)
    {
        MinorUnits = minorUnits;
        Currency = currency;
    }

    /// <summary>The amount in minor units (poisha).</summary>
    public long MinorUnits { get; }

    /// <summary>The ISO 4217 code, always <see cref="Bdt"/>.</summary>
    public string Currency { get; }

    /// <exception cref="DomainException">The amount is not positive or the currency is not exactly <see cref="Bdt"/>.</exception>
    public static Money Create(long minorUnits, string? currency)
    {
        if (minorUnits <= 0)
        {
            throw new DomainException("A transfer's amount must be positive.");
        }

        if (!string.Equals(currency, Bdt, StringComparison.Ordinal))
        {
            throw new DomainException($"Only {Bdt} transfers can be screened.");
        }

        return new Money(minorUnits, Bdt);
    }

    /// <summary>Rebuilds an amount <see cref="Create"/> accepted before, as stored; no validation.</summary>
    internal static Money Restore(long minorUnits, string currency) => new(minorUnits, currency);

    public override string ToString() => $"{MinorUnits} {Currency}";
}
