using Mehedi.Core.SharedKernel;

namespace Payout.Domain.Payouts;

// What happens to a payout. Every state change raises one; PayoutIntegrationEventMapper decides which leave the service
// (only the two outcomes, on payout.results). OccurredOn comes from the aggregate's clock (TimeProvider).

/// <summary>A withdrawal was accepted for payout (first sight of the withdrawal id).</summary>
public sealed record PayoutRequestedDomainEvent : BaseDomainEvent
{
    public PayoutRequestedDomainEvent(Guid payoutId, Guid withdrawalId, DateTime occurredOn)
        : base(nameof(PayoutRequestedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        WithdrawalId = withdrawalId;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public Guid WithdrawalId { get; }
}

/// <summary>An attempt failed with a transient error; the payout is tried again at <see cref="NextAttemptAt"/>.</summary>
public sealed record PayoutAttemptFailedDomainEvent : BaseDomainEvent
{
    public PayoutAttemptFailedDomainEvent(Guid payoutId, Guid withdrawalId, int attempts, string errorCode, DateTime nextAttemptAt, DateTime occurredOn)
        : base(nameof(PayoutAttemptFailedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        WithdrawalId = withdrawalId;
        Attempts = attempts;
        ErrorCode = errorCode;
        NextAttemptAt = nextAttemptAt;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public Guid WithdrawalId { get; }

    public int Attempts { get; }

    public string ErrorCode { get; }

    public DateTime NextAttemptAt { get; }
}

/// <summary>The bank accepted the payout.</summary>
public sealed record PayoutSucceededDomainEvent : BaseDomainEvent
{
    public PayoutSucceededDomainEvent(Guid payoutId, Guid withdrawalId, int attempts, string bankReference, DateTime occurredOn)
        : base(nameof(PayoutSucceededDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        WithdrawalId = withdrawalId;
        Attempts = attempts;
        BankReference = bankReference;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public Guid WithdrawalId { get; }

    public int Attempts { get; }

    public string BankReference { get; }
}

/// <summary>The payout failed for good: <see cref="PayoutFailureReasons"/>.</summary>
public sealed record PayoutFailedDomainEvent : BaseDomainEvent
{
    public PayoutFailedDomainEvent(Guid payoutId, Guid withdrawalId, int attempts, string reasonCode, DateTime occurredOn)
        : base(nameof(PayoutFailedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        WithdrawalId = withdrawalId;
        Attempts = attempts;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public Guid WithdrawalId { get; }

    public int Attempts { get; }

    public string ReasonCode { get; }
}
