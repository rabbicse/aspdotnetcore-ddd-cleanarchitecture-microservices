namespace Partners.Domain.SeedWork;

/// <summary>
/// The amount of a partner request: positive minor units (whole poisha) of an ISO 4217 currency (three upper-case
/// letters). Two amounts are equal when both parts are, so "the same key with another amount or currency" is
/// <c>amount != stored</c>.
/// </summary>
public sealed record Money
{
    /// <summary>The length of a currency code (ISO 4217), the column's length.</summary>
    public const int CurrencyLength = 3;

    private Money(long minorUnits, string currency)
    {
        MinorUnits = minorUnits;
        Currency = currency;
    }

    /// <summary>The amount in minor units (1 BDT = 100 poisha). Always positive.</summary>
    public long MinorUnits { get; }

    /// <summary>ISO 4217 code, for example <c>BDT</c>.</summary>
    public string Currency { get; }

    /// <summary>A positive amount in minor units and a three-letter upper-case currency code.</summary>
    /// <exception cref="DomainException">The amount is not positive, or the currency is not an ISO 4217 code.</exception>
    public static Money Create(long minorUnits, string? currency)
    {
        if (minorUnits <= 0)
        {
            throw new DomainException("An amount must be positive (minor units).");
        }

        if (!IsCurrencyCode(currency))
        {
            throw new DomainException("The currency must be an ISO 4217 code (three upper-case letters).");
        }

        return new Money(minorUnits, currency!);
    }

    /// <summary>
    /// Rebuilds a stored amount without the rules: it was valid when it was written. (EF Core binds the private
    /// constructor itself; this is for any other reader of stored values.)
    /// </summary>
    internal static Money Restore(long minorUnits, string currency) => new(minorUnits, currency);

    /// <summary>Whether <paramref name="currency"/> is three upper-case letters (validators reuse the rule).</summary>
    public static bool IsCurrencyCode(string? currency) =>
        currency is { Length: CurrencyLength } && currency.All(char.IsAsciiLetterUpper);

    public override string ToString() => $"{MinorUnits} {Currency} (minor units)";
}
