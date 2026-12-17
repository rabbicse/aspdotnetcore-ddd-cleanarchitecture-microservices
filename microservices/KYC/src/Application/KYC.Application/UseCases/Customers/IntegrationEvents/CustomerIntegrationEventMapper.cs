using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;

namespace KYC.Application.UseCases.Customers.IntegrationEvents;

/// <summary>Maps the customer aggregate's domain events to the integration events KYC publishes.</summary>
public sealed class CustomerIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // The domain event's id and time carry over, so a replay of the same fact is recognisable as the same event.
        CustomerIntegrationEvent? integrationEvent = domainEvent switch
        {
            CustomerCreatedDomainEvent created => new CustomerCreatedIntegrationEvent(
                created.Id, created.FirstName, created.LastName, created.Status.ToString())
            { EventId = created.EventId, OccurredOnUtc = created.OccurredOn },

            CustomerUpdatedDomainEvent updated => new CustomerUpdatedIntegrationEvent(
                updated.Id, updated.FirstName, updated.LastName, updated.Status.ToString())
            { EventId = updated.EventId, OccurredOnUtc = updated.OccurredOn },

            CustomerVerifiedDomainEvent verified => new CustomerVerifiedIntegrationEvent(verified.Id, verified.OwnerId)
            { EventId = verified.EventId, OccurredOnUtc = verified.OccurredOn },

            CustomerRejectedDomainEvent rejected => new CustomerRejectedIntegrationEvent(rejected.Id)
            { EventId = rejected.EventId, OccurredOnUtc = rejected.OccurredOn },

            CustomerDocumentUploadedDomainEvent uploaded => new CustomerDocumentUploadedIntegrationEvent(
                uploaded.Id, uploaded.DocumentId, uploaded.Kind.ToString())
            { EventId = uploaded.EventId, OccurredOnUtc = uploaded.OccurredOn },

            // CustomerDocumentUploadRequestedDomainEvent stays internal (event store only): nothing has happened yet
            // that another service could act on.

            CustomerDeletedDomainEvent deleted => new CustomerDeletedIntegrationEvent(deleted.Id)
            { EventId = deleted.EventId, OccurredOnUtc = deleted.OccurredOn },

            _ => null,
        };

        // Keyed by customer: all of one customer's events land on one partition, in order.
        return integrationEvent is null
            ? null
            : new OutgoingIntegrationEvent(KycTopics.Customers, integrationEvent.CustomerId.ToString(), integrationEvent);
    }
}
