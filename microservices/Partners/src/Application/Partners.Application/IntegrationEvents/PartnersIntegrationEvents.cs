using Mehedi.EventBus;

namespace Partners.Application.IntegrationEvents;

// The answers Partners publishes: its public contract (docs/events.md). Ids, amounts (long, minor units), currencies,
// codes and references only. PartnersIntegrationEventMapper maps the aggregates' domain events to them; the unit of work
// stages them in the outbox in the same transaction as the fake partner's memory and the inbox row.

/// <summary>The card was charged. Topic <c>partners.card-charge-results</c>, key topUpId.</summary>
[EventName(Names.CardChargeApproved)]
public sealed record CardChargeApprovedIntegrationEvent(Guid TopUpId, long Amount, string Currency, string CardReference)
    : IntegrationEvent;

/// <summary>The charge was refused (<c>card-declined</c>, <c>idempotency-key-mismatch</c>). Topic <c>partners.card-charge-results</c>, key topUpId.</summary>
[EventName(Names.CardChargeDeclined)]
public sealed record CardChargeDeclinedIntegrationEvent(Guid TopUpId, long Amount, string Currency, string ReasonCode)
    : IntegrationEvent;

/// <summary>The bank paid. Topic <c>partners.bank-payment-results</c>, key payoutId.</summary>
[EventName(Names.BankPaymentAccepted)]
public sealed record BankPaymentAcceptedIntegrationEvent(Guid PayoutId, int Attempt, string BankReference) : IntegrationEvent;

/// <summary>The bank refused for good (<c>account-closed</c>, <c>idempotency-key-reused</c>). Topic <c>partners.bank-payment-results</c>, key payoutId.</summary>
[EventName(Names.BankPaymentDeclined)]
public sealed record BankPaymentDeclinedIntegrationEvent(Guid PayoutId, int Attempt, string Code) : IntegrationEvent;

/// <summary>The bank did not process the attempt (a 503, <c>unavailable</c>). Topic <c>partners.bank-payment-results</c>, key payoutId.</summary>
[EventName(Names.BankPaymentUnavailable)]
public sealed record BankPaymentUnavailableIntegrationEvent(Guid PayoutId, int Attempt, string Code) : IntegrationEvent;

/// <summary>The wire names of the published events (also the input of their stable event ids).</summary>
public static class Names
{
    public const string CardChargeApproved = "partners.card-charge-approved.v1";
    public const string CardChargeDeclined = "partners.card-charge-declined.v1";
    public const string BankPaymentAccepted = "partners.bank-payment-accepted.v1";
    public const string BankPaymentDeclined = "partners.bank-payment-declined.v1";
    public const string BankPaymentUnavailable = "partners.bank-payment-unavailable.v1";
}
