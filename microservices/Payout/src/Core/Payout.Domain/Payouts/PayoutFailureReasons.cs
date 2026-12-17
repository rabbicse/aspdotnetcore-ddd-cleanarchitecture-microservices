namespace Payout.Domain.Payouts;

/// <summary>Why a payout failed: the <c>reasonCode</c> of <c>payout.failed.v1</c> (docs/events.md).</summary>
public static class PayoutFailureReasons
{
    /// <summary>The bank refused the payout for good (for example a closed account). Never retried.</summary>
    public const string BankDeclined = "bank-declined";

    /// <summary>Every attempt failed with a transient error (timeout, bank unavailable).</summary>
    public const string AttemptsExhausted = "attempts-exhausted";
}
