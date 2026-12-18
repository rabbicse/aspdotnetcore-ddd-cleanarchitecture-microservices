using System.Text.RegularExpressions;

namespace Partners.Domain.SeedWork;

/// <summary>The checks every partner request's amount and currency must pass (minor units, ISO 4217).</summary>
public static partial class MoneyRules
{
    /// <summary>A positive amount in minor units and a three-letter upper-case currency code.</summary>
    /// <exception cref="DomainException">The amount is not positive, or the currency is not an ISO 4217 code.</exception>
    public static void Validate(long amount, string? currency)
    {
        if (amount <= 0)
        {
            throw new DomainException("An amount must be positive (minor units).");
        }

        if (currency is null || !CurrencyCode().IsMatch(currency))
        {
            throw new DomainException("The currency must be an ISO 4217 code (three upper-case letters).");
        }
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyCode();
}
