using System.Globalization;

namespace Notification.Application.UseCases.Notifications.Templates;

/// <summary>
/// Formats an amount in minor units (docs/events.md: <c>long</c>, poisha for BDT, 1 BDT = 100) for a customer:
/// <c>BDT 1,234.50</c>. Integer arithmetic only, never floating point.
/// </summary>
public static class MoneyFormatter
{
    /// <summary>Formats <paramref name="minorUnits"/> of <paramref name="currency"/> with two decimals (BDT and most ISO 4217 currencies).</summary>
    public static string Format(long minorUnits, string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);

        // decimal holds every long exactly; dividing by 100 is exact too.
        var major = minorUnits / 100m;
        return string.Create(CultureInfo.InvariantCulture, $"{currency.Trim().ToUpperInvariant()} {major:#,0.00}");
    }
}
