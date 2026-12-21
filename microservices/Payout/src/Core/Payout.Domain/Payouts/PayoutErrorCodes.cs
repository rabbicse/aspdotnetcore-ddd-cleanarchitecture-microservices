namespace Payout.Domain.Payouts;

/// <summary>
/// Payout's own codes for <see cref="Payout.LastError"/> (the bank's codes, such as <c>unavailable</c> or
/// <c>account-closed</c>, are stored as the bank sent them). They stay in the service: <c>payout.failed.v1</c> carries
/// the <see cref="PayoutFailureReasons"/> code only.
/// </summary>
public static class PayoutErrorCodes
{
    /// <summary>No answer by the attempt's deadline: the outcome is unknown (the bank may have paid), so the payout is
    /// asked again with the same key, never failed on it.</summary>
    public const string Timeout = "timeout";

    /// <summary>The request named no wallet.</summary>
    public const string InvalidWalletId = "invalid-wallet-id";

    /// <summary>The request's amount was zero or negative.</summary>
    public const string InvalidAmount = "invalid-amount";

    /// <summary>The request's currency was not an ISO 4217 code (three upper-case letters).</summary>
    public const string InvalidCurrency = "invalid-currency";

    /// <summary>The request's beneficiary reference was empty or longer than <see cref="Payout.MaxBeneficiaryRefLength"/>.</summary>
    public const string InvalidBeneficiaryRef = "invalid-beneficiary-ref";
}
