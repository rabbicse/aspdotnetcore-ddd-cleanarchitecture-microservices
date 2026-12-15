using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Logging;

namespace KYC.Read.Mongo.Infrastructure.EventHandlers;

/// <summary>
/// Projects the customer domain events into the MongoDB read model and invalidates the cached query results
/// each change makes stale.
/// </summary>
/// <remarks>
/// A projection failure is logged and swallowed: the write has already been committed, so failing the
/// request would be misleading. The read model can therefore lag behind the write model; see
/// docs/architecture.md ("Consistency") for the trade-off and the outbox option.
/// Personal data (names, date of birth, rejection reasons) is deliberately NOT written to the logs.
/// </remarks>
public sealed class CustomerEventHandler(
    IReadDbContext readDb,
    ICacheService cacheService,
    ILogger<CustomerEventHandler> logger)
    : INotificationHandler<DomainEventNotification<CustomerCreatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerUpdatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerVerifiedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerRejectedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerDeletedDomainEvent>>
{
    public Task Handle(
        DomainEventNotification<CustomerCreatedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => UpsertAsync(notification.DomainEvent));

    public Task Handle(
        DomainEventNotification<CustomerUpdatedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => UpsertAsync(notification.DomainEvent));

    public Task Handle(
        DomainEventNotification<CustomerVerifiedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => SetStatusAsync(notification.DomainEvent.Id, "Verified", null));

    public Task Handle(
        DomainEventNotification<CustomerRejectedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () =>
            SetStatusAsync(notification.DomainEvent.Id, "Rejected", notification.DomainEvent.Reason));

    public Task Handle(
        DomainEventNotification<CustomerDeletedDomainEvent> notification, CancellationToken cancellationToken)
    {
        var id = notification.DomainEvent.Id;
        return ProjectAsync(notification.DomainEvent, () => readDb.DeleteAsync<CustomerQueryModel>(model => model.Id == id));
    }

    /// <summary>The read model, built from an event that carries the customer's full state.</summary>
    public static CustomerQueryModel ToQueryModel(CustomerBaseDomainEvent domainEvent) => new(
        domainEvent.Id,
        domainEvent.FirstName,
        domainEvent.LastName,
        // A date of birth has no time zone; store midnight UTC so no client or driver shifts the day.
        domainEvent.Dob.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        domainEvent.Status.ToString());

    private Task UpsertAsync(CustomerBaseDomainEvent domainEvent)
    {
        var queryModel = ToQueryModel(domainEvent);
        return readDb.UpsertAsync(queryModel, filter => filter.Id == queryModel.Id);
    }

    private async Task SetStatusAsync(Guid id, string status, string? rejectionReason)
    {
        var current = await readDb.GetByIdAsync<CustomerQueryModel, Guid>(id);
        if (current is null)
        {
            logger.LogWarning("Customer {CustomerId} is missing from the read database; status not projected", id);
            return;
        }

        var updated = current.WithStatus(status, rejectionReason);
        await readDb.UpsertAsync(updated, filter => filter.Id == id);
    }

    private async Task ProjectAsync(Domain.SeedWork.IDomainEvent domainEvent, Func<Task> project)
    {
        logger.LogInformation(
            "Projecting {EventName} for customer {CustomerId}", domainEvent.MessageType, domainEvent.AggregateId);

        try
        {
            await project();

            await cacheService.RemoveAsync(
                GetAllCustomerQueryHandler.CacheKey,
                GetCustomerByIdQueryHandler.CacheKeyFor(domainEvent.AggregateId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex, "Failed to project {EventName} for customer {CustomerId} into the read database",
                domainEvent.MessageType, domainEvent.AggregateId);
        }
    }
}
