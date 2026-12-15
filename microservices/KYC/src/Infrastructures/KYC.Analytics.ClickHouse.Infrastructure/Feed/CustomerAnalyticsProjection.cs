using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// Feeds the analytics fact table: turns each customer domain event, dispatched after the SQL commit, into a row and
/// queues it for <see cref="AnalyticsEventWriter"/>. It does no I/O, so it adds nothing noticeable to a request.
/// </summary>
/// <remarks>
/// Best effort, like the Mongo projection: a full buffer or a failed insert loses rows (logged, not thrown), so the
/// analytics can under-count. A replayable feed from the outbox or Kafka is the documented next step; the table
/// already de-duplicates redelivered events by id. Personal data never reaches the logs or the table.
/// </remarks>
public sealed partial class CustomerAnalyticsProjection(
    AnalyticsEventBuffer buffer,
    ILogger<CustomerAnalyticsProjection> logger)
    : INotificationHandler<DomainEventNotification<CustomerCreatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerUpdatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerVerifiedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerRejectedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerDeletedDomainEvent>>
{
    public Task Handle(DomainEventNotification<CustomerCreatedDomainEvent> notification, CancellationToken cancellationToken) =>
        Enqueue(notification.DomainEvent);

    public Task Handle(DomainEventNotification<CustomerUpdatedDomainEvent> notification, CancellationToken cancellationToken) =>
        Enqueue(notification.DomainEvent);

    public Task Handle(DomainEventNotification<CustomerVerifiedDomainEvent> notification, CancellationToken cancellationToken) =>
        Enqueue(notification.DomainEvent);

    public Task Handle(DomainEventNotification<CustomerRejectedDomainEvent> notification, CancellationToken cancellationToken) =>
        Enqueue(notification.DomainEvent);

    public Task Handle(DomainEventNotification<CustomerDeletedDomainEvent> notification, CancellationToken cancellationToken) =>
        Enqueue(notification.DomainEvent);

    private Task Enqueue(IDomainEvent domainEvent)
    {
        try
        {
            if (KycEventRowMapper.ToRow(domainEvent) is { } row && !buffer.TryWrite(row))
            {
                LogBufferFull(logger, domainEvent.MessageType, domainEvent.AggregateId);
            }
        }
        catch (Exception exception)
        {
            LogMappingFailed(logger, exception, domainEvent.MessageType, domainEvent.AggregateId);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Analytics buffer is full; {EventName} for customer {CustomerId} was not recorded")]
    private static partial void LogBufferFull(ILogger logger, string eventName, Guid customerId);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Failed to record {EventName} for customer {CustomerId} in analytics")]
    private static partial void LogMappingFailed(ILogger logger, Exception exception, string eventName, Guid customerId);
}
