using Mehedi.Core.SharedKernel;
using Screening.Application.Abstractions;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.ScreeningChecks.Events;

namespace Screening.Application.IntegrationEvents;

/// <summary>
/// Maps Screening's domain events to the integration events it publishes on <see cref="ScreeningTopics.Results"/>
/// (docs/events.md): customer results keyed by customer id, transfer results keyed by transfer id (lower-case UUIDs).
/// A flag carries its reason code only, never the screened name or the matched entry.
/// </summary>
/// <remarks>
/// The event id is the check's id (<c>ScreeningId</c>), not a fresh one: a check has exactly one result, so the same
/// result re-sent (a transfer asked about again) carries the same <c>event-id</c> and a consumer's inbox drops it if it
/// already has it.
/// </remarks>
public sealed class ScreeningIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return domainEvent switch
        {
            CustomerScreenedDomainEvent screened => new OutgoingIntegrationEvent(
                ScreeningTopics.Results,
                screened.CustomerId.ToString(),
                screened.Status == ScreeningStatus.Flagged
                    ? new CustomerFlaggedIntegrationEvent(screened.ScreeningId, screened.CustomerId, screened.ReasonCode!)
                    { EventId = screened.ScreeningId, OccurredOnUtc = screened.OccurredOn }
                    : new CustomerClearedIntegrationEvent(screened.ScreeningId, screened.CustomerId)
                    { EventId = screened.ScreeningId, OccurredOnUtc = screened.OccurredOn }),

            TransferScreenedDomainEvent screened => new OutgoingIntegrationEvent(
                ScreeningTopics.Results,
                screened.TransferId.ToString(),
                screened.Status == ScreeningStatus.Flagged
                    ? new TransferFlaggedIntegrationEvent(screened.ScreeningId, screened.TransferId, screened.ReasonCode!)
                    { EventId = screened.ScreeningId, OccurredOnUtc = screened.OccurredOn }
                    : new TransferClearedIntegrationEvent(screened.ScreeningId, screened.TransferId)
                    { EventId = screened.ScreeningId, OccurredOnUtc = screened.OccurredOn }),

            _ => null,
        };
    }
}
