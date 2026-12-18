using Mehedi.Core.SharedKernel;

namespace Partners.Domain.CardCharges;

// The fake card gateway's answers. PartnersIntegrationEventMapper sends them to partners.card-charge-results (key
// topUpId). OccurredOn is the time the answer was decided, also when it is re-sent.

/// <summary>The card was charged.</summary>
public sealed record CardChargeApprovedDomainEvent : BaseDomainEvent
{
    public CardChargeApprovedDomainEvent(Guid topUpId, long amount, string currency, string reference, DateTime occurredOn)
        : base(nameof(CardChargeApprovedDomainEvent), topUpId.ToString())
    {
        TopUpId = topUpId;
        Amount = amount;
        Currency = currency;
        Reference = reference;
        OccurredOn = occurredOn;
    }

    public Guid TopUpId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string Reference { get; }
}

/// <summary>
/// The charge was refused. <see cref="Stored"/> is true for the gateway's kept answer (re-sent under a stable event
/// id) and false for a refused mismatch, which is not kept.
/// </summary>
public sealed record CardChargeDeclinedDomainEvent : BaseDomainEvent
{
    public CardChargeDeclinedDomainEvent(Guid topUpId, long amount, string currency, string reasonCode, bool stored, DateTime occurredOn)
        : base(nameof(CardChargeDeclinedDomainEvent), topUpId.ToString())
    {
        TopUpId = topUpId;
        Amount = amount;
        Currency = currency;
        ReasonCode = reasonCode;
        Stored = stored;
        OccurredOn = occurredOn;
    }

    public Guid TopUpId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string ReasonCode { get; }

    public bool Stored { get; }
}
