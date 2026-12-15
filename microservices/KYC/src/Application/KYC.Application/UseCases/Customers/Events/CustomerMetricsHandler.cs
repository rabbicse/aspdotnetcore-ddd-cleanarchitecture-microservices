using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Events;

/// <summary>
/// Counts lifecycle transitions. Domain events are dispatched only after the unit of work committed, so a counted
/// customer really was registered, verified or rejected.
/// </summary>
public sealed class CustomerMetricsHandler(IKycMetrics metrics)
    : INotificationHandler<DomainEventNotification<CustomerCreatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerVerifiedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerRejectedDomainEvent>>
{
    public Task Handle(DomainEventNotification<CustomerCreatedDomainEvent> notification, CancellationToken cancellationToken)
    {
        metrics.CustomerRegistered();
        return Task.CompletedTask;
    }

    public Task Handle(DomainEventNotification<CustomerVerifiedDomainEvent> notification, CancellationToken cancellationToken)
    {
        metrics.CustomerVerified();
        return Task.CompletedTask;
    }

    public Task Handle(DomainEventNotification<CustomerRejectedDomainEvent> notification, CancellationToken cancellationToken)
    {
        metrics.CustomerRejected();
        return Task.CompletedTask;
    }
}
