using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace KYC.Search.Elasticsearch.Infrastructure.EventHandlers;

/// <summary>
/// Keeps the customer search index in step with the write model: each customer domain event, dispatched in-process
/// after the SQL commit, is applied to the index.
/// </summary>
/// <remarks>
/// Same consistency model as the MongoDB projection: a failure is logged and swallowed, because the write has already
/// been committed and failing the request would be misleading. The index can therefore lag or miss a change until the
/// customer changes again (or the index is rebuilt). Every operation is keyed by the customer id, so replaying an
/// event is harmless. Personal data (names) is deliberately NOT written to the logs.
/// </remarks>
public sealed class CustomerSearchProjection(
    ICustomerSearchIndex index,
    ILogger<CustomerSearchProjection> logger)
    : INotificationHandler<DomainEventNotification<CustomerCreatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerUpdatedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerVerifiedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerRejectedDomainEvent>>,
      INotificationHandler<DomainEventNotification<CustomerDeletedDomainEvent>>
{
    public Task Handle(
        DomainEventNotification<CustomerCreatedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => index.UpsertAsync(ToDocument(notification.DomainEvent), cancellationToken));

    public Task Handle(
        DomainEventNotification<CustomerUpdatedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => index.UpsertAsync(ToDocument(notification.DomainEvent), cancellationToken));

    public Task Handle(
        DomainEventNotification<CustomerVerifiedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () =>
            SetStatusAsync(notification.DomainEvent, KYCStatus.Verified, cancellationToken));

    public Task Handle(
        DomainEventNotification<CustomerRejectedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () =>
            SetStatusAsync(notification.DomainEvent, KYCStatus.Rejected, cancellationToken));

    public Task Handle(
        DomainEventNotification<CustomerDeletedDomainEvent> notification, CancellationToken cancellationToken) =>
        ProjectAsync(notification.DomainEvent, () => index.DeleteAsync(notification.DomainEvent.Id, cancellationToken));

    /// <summary>The search document for an event that carries the customer's full state. Only searchable fields are copied.</summary>
    public static CustomerSearchDocument ToDocument(CustomerBaseDomainEvent domainEvent) => new()
    {
        Id = domainEvent.Id.ToString(),
        FirstName = domainEvent.FirstName,
        LastName = domainEvent.LastName,
        FullName = $"{domainEvent.FirstName} {domainEvent.LastName}".Trim(),
        Status = domainEvent.Status.ToString(),
        City = NullIfBlank(domainEvent.Address.City),
        Country = NullIfBlank(domainEvent.Address.Country),
        UpdatedOn = domainEvent.OccurredOn
    };

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private async Task SetStatusAsync(DomainEvent domainEvent, KYCStatus status, CancellationToken cancellationToken)
    {
        if (!await index.UpdateStatusAsync(domainEvent.AggregateId, status.ToString(), domainEvent.OccurredOn, cancellationToken))
        {
            logger.LogWarning(
                "Customer {CustomerId} is missing from the search index; status not projected", domainEvent.AggregateId);
        }
    }

    private async Task ProjectAsync(IDomainEvent domainEvent, Func<Task> project)
    {
        try
        {
            await project();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex, "Failed to project {EventName} for customer {CustomerId} into the search index",
                domainEvent.MessageType, domainEvent.AggregateId);
        }
    }
}
