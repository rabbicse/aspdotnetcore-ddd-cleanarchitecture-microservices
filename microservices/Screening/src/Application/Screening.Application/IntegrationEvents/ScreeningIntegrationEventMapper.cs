using Mehedi.Core.SharedKernel;
using Screening.Application.Abstractions;

namespace Screening.Application.IntegrationEvents;

/// <summary>Maps Screening's domain events to the integration events it publishes (see KYC's CustomerIntegrationEventMapper).</summary>
public sealed class ScreeningIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // TODO(screening): map the domain events once the aggregates exist, for example
        //   CustomerScreenedDomainEvent { Cleared: true } e => new OutgoingIntegrationEvent(ScreeningTopics.Results,
        //       e.CustomerId.ToString(), new CustomerClearedIntegrationEvent(e.ScreeningId, e.CustomerId)),
        //   customer events keyed by customerId, transfer events by transferId (lower-case UUID strings).
        return null;
    }
}
