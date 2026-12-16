namespace Payout.Domain.Payouts;

/// <summary>Where a payout is in its lifecycle: <c>Pending → Succeeded | Failed</c>. Both outcomes are final.</summary>
public enum PayoutStatus
{
    /// <summary>Waiting for (the next) attempt against the bank.</summary>
    Pending = 0,

    /// <summary>The bank accepted the payout. Final.</summary>
    Succeeded = 1,

    /// <summary>The bank declined it, or every attempt failed. Final; Wallet releases the hold (compensation).</summary>
    Failed = 2,
}
