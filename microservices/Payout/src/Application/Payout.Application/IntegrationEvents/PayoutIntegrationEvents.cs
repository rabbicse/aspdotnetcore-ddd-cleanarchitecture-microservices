using Mehedi.EventBus;

namespace Payout.Application.IntegrationEvents;

// The events Payout publishes: its public contract (docs/events.md). The outcomes go to "payout.results" (keyed by
// withdrawalId), each attempt's request to the bank to "partners.bank-payment-requests" (keyed by payoutId).
// PayoutIntegrationEventMapper maps the aggregate's domain events to them; the unit of work stages them in the outbox.

/// <summary>The bank accepted the payout.</summary>
[EventName("payout.succeeded.v1")]
public sealed record PayoutSucceededIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string BankReference)
    : IntegrationEvent;

/// <summary>
/// An attempt asks the bank to pay. <paramref name="PayoutId"/> is the bank's idempotency key, the same on every attempt;
/// the bank answers on <c>partners.bank-payment-results</c>.
/// </summary>
[EventName("payout.bank-payment-requested.v1")]
public sealed record BankPaymentRequestedIntegrationEvent(
    Guid PayoutId, int Attempt, long Amount, string Currency, string BeneficiaryRef) : IntegrationEvent;

/// <summary>The bank declined, or every attempt failed (<c>bank-declined</c> or <c>attempts-exhausted</c>).</summary>
[EventName("payout.failed.v1")]
public sealed record PayoutFailedIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string ReasonCode)
    : IntegrationEvent;
