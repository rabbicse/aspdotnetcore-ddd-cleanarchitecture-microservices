namespace Wallet.Domain.SeedWork;

/// <summary>
/// Reason codes come from other services (Screening, Payout): short machine-readable strings such as
/// <c>amount-over-limit</c> or <c>bank-declined</c>, never free text or personal data.
/// </summary>
public static class ReasonCode
{
    /// <summary>Used when the other service sent none.</summary>
    public const string Unknown = "unknown";

    /// <summary>Trims the code, falls back to <see cref="Unknown"/> and cuts it to <paramref name="maxLength"/>.</summary>
    public static string Normalize(string? reasonCode, int maxLength)
    {
        var code = string.IsNullOrWhiteSpace(reasonCode) ? Unknown : reasonCode.Trim();
        return code.Length <= maxLength ? code : code[..maxLength];
    }
}
