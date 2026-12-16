using Mehedi.EventBus;

namespace Payout.Application.IntegrationEvents;

// The events Payout publishes to topic "payout.results": its public contract (docs/events.md). Keyed by withdrawalId.
// PayoutIntegrationEventMapper maps the aggregate's outcome events to them; the unit of work stages them in the outbox.

/// <summary>The bank accepted the payout.</summary>
[EventName("payout.succeeded.v1")]
public sealed record PayoutSucceededIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string BankReference)
    : IntegrationEvent;

/// <summary>The bank declined, or every attempt failed (<c>bank-declined</c> or <c>attempts-exhausted</c>).</summary>
[EventName("payout.failed.v1")]
public sealed record PayoutFailedIntegrationEvent(Guid PayoutId, Guid WithdrawalId, int Attempts, string ReasonCode)
    : IntegrationEvent;
