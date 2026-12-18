using Mehedi.Core.SharedKernel;

namespace Payout.Domain.Payouts;

// What happens to a payout. Every state change raises one; PayoutIntegrationEventMapper decides which leave the service
// (the two outcomes on payout.results, and each attempt's bank request on partners.bank-payment-requests). OccurredOn comes from the aggregate's clock (TimeProvider).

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

/// <summary>
/// An attempt started: the bank is asked to pay (topic <c>partners.bank-payment-requests</c>), with the payout id as
/// its idempotency key, the same on every attempt.
/// </summary>
public sealed record PayoutBankPaymentRequestedDomainEvent : BaseDomainEvent
{
    public PayoutBankPaymentRequestedDomainEvent(
        Guid payoutId, Guid withdrawalId, int attempt, long amount, string currency, string beneficiaryRef, DateTime occurredOn)
        : base(nameof(PayoutBankPaymentRequestedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        WithdrawalId = withdrawalId;
        Attempt = attempt;
        Amount = amount;
        Currency = currency;
        BeneficiaryRef = beneficiaryRef;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public Guid WithdrawalId { get; }

    /// <summary>The attempt's number, 1 for the first.</summary>
    public int Attempt { get; }

    public long Amount { get; }

    public string Currency { get; }

    /// <summary>The opaque destination reference; never logged.</summary>
    public string BeneficiaryRef { get; }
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
