using Mehedi.EventBus;

namespace Screening.Application.IntegrationEvents;

// The events Screening publishes to topic "screening.results": its public contract (docs/events.md). A flag carries a
// reason code, never the matched list entry or name. ScreeningIntegrationEventMapper maps the ScreeningCheck's domain
// events to them.

/// <summary>A customer's name matched nothing. Key customerId.</summary>
[EventName("screening.customer-cleared.v1")]
public sealed record CustomerClearedIntegrationEvent(Guid ScreeningId, Guid CustomerId) : IntegrationEvent;

/// <summary>A customer's name matched the sanctions list (<c>sanctions-match</c>). Key customerId.</summary>
[EventName("screening.customer-flagged.v1")]
public sealed record CustomerFlaggedIntegrationEvent(Guid ScreeningId, Guid CustomerId, string ReasonCode) : IntegrationEvent;

/// <summary>A transfer passed both rules. Key transferId.</summary>
[EventName("screening.transfer-cleared.v1")]
public sealed record TransferClearedIntegrationEvent(Guid ScreeningId, Guid TransferId) : IntegrationEvent;

/// <summary>
/// A transfer broke a rule (<c>amount-over-limit</c> or <c>recipient-flagged</c>; <c>sender-flagged</c> is not in the
/// contract yet). Key transferId.
/// </summary>
[EventName("screening.transfer-flagged.v1")]
public sealed record TransferFlaggedIntegrationEvent(Guid ScreeningId, Guid TransferId, string ReasonCode) : IntegrationEvent;
