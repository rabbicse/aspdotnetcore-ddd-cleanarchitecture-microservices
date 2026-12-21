namespace Payout.Domain.Payouts;

/// <summary>Why a payout failed: the <c>reasonCode</c> of <c>payout.failed.v1</c> (docs/events.md).</summary>
public static class PayoutFailureReasons
{
    /// <summary>The bank refused the payout for good (for example a closed account). Never retried.</summary>
    public const string BankDeclined = "bank-declined";

    /// <summary>Every attempt failed with a transient error (timeout, bank unavailable).</summary>
    public const string AttemptsExhausted = "attempts-exhausted";

    /// <summary>
    /// The request itself could never be paid (no wallet, a non-positive amount, a bad currency, an empty or too long
    /// beneficiary reference): failed at once, without asking the bank, so Wallet releases the hold. Which rule it
    /// broke is the payout's <see cref="Payout.LastError"/> (<see cref="PayoutErrorCodes"/>).
    /// </summary>
    public const string InvalidRequest = "invalid-request";
}
