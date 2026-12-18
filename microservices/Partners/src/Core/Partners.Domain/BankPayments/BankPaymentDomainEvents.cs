using Mehedi.Core.SharedKernel;

namespace Partners.Domain.BankPayments;

// The fake bank's answers. PartnersIntegrationEventMapper sends them to partners.bank-payment-results (key payoutId).
// OccurredOn is the time the answer was decided, also when a definitive answer is re-sent.

/// <summary>The bank paid. Definitive for the key.</summary>
public sealed record BankPaymentAcceptedDomainEvent : BaseDomainEvent
{
    public BankPaymentAcceptedDomainEvent(Guid payoutId, int attempt, string bankReference, DateTime occurredOn)
        : base(nameof(BankPaymentAcceptedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        Attempt = attempt;
        BankReference = bankReference;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public int Attempt { get; }

    public string BankReference { get; }
}

/// <summary>
/// The bank refused. <see cref="Stored"/> is true for the definitive decline (re-sent under a stable event id) and false
/// for a refused key reuse, which is not kept.
/// </summary>
public sealed record BankPaymentDeclinedDomainEvent : BaseDomainEvent
{
    public BankPaymentDeclinedDomainEvent(Guid payoutId, int attempt, string code, bool stored, DateTime occurredOn)
        : base(nameof(BankPaymentDeclinedDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        Attempt = attempt;
        Code = code;
        Stored = stored;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public int Attempt { get; }

    public string Code { get; }

    public bool Stored { get; }
}

/// <summary>A 503 for one attempt: nothing was paid, try later. Not remembered.</summary>
public sealed record BankPaymentUnavailableDomainEvent : BaseDomainEvent
{
    public BankPaymentUnavailableDomainEvent(Guid payoutId, int attempt, string code, DateTime occurredOn)
        : base(nameof(BankPaymentUnavailableDomainEvent), payoutId.ToString())
    {
        PayoutId = payoutId;
        Attempt = attempt;
        Code = code;
        OccurredOn = occurredOn;
    }

    public Guid PayoutId { get; }

    public int Attempt { get; }

    public string Code { get; }
}
