using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Queries;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace KYC.Application.UseCases.Customers.Projections;

/// <summary>
/// Keeps the read side in step with the write model. Runs in KYC.Worker for each event on <see cref="KycTopics.Customers"/>:
/// loads the customer's current state, applies it to every <see cref="ICustomerProjection"/>, then drops the cached
/// query results that the change made stale.
/// </summary>
/// <remarks>
/// A failure propagates, so the consumer retries the message and dead-letters it after the last attempt. The inbox
/// filter records the event as handled only when this handler succeeds. The cache is invalidated even then, because an
/// earlier projection may already have changed what queries read. Personal data never reaches the logs.
/// </remarks>
public sealed partial class CustomerProjectionHandler(
    ICustomerSnapshotReader customers,
    IEnumerable<ICustomerProjection> projections,
    ICacheService cache,
    ILogger<CustomerProjectionHandler> logger)
    : IIntegrationEventHandler<CustomerCreatedIntegrationEvent>,
      IIntegrationEventHandler<CustomerUpdatedIntegrationEvent>,
      IIntegrationEventHandler<CustomerVerifiedIntegrationEvent>,
      IIntegrationEventHandler<CustomerRejectedIntegrationEvent>,
      IIntegrationEventHandler<CustomerDocumentUploadedIntegrationEvent>,
      IIntegrationEventHandler<CustomerDeletedIntegrationEvent>
{
    public Task HandleAsync(CustomerCreatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    public Task HandleAsync(CustomerUpdatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    public Task HandleAsync(CustomerVerifiedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    public Task HandleAsync(CustomerRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    public Task HandleAsync(CustomerDocumentUploadedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    public Task HandleAsync(CustomerDeletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        ProjectAsync(@event, context, cancellationToken);

    private async Task ProjectAsync(CustomerIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        var snapshot = await customers.GetAsync(@event.CustomerId, cancellationToken);
        var projection = new CustomerProjectionContext(@event, snapshot);
        LogProjecting(logger, context.EventName, @event.EventId, @event.CustomerId, projection.IsGone);

        try
        {
            foreach (var target in projections)
            {
                await target.ProjectAsync(projection, cancellationToken);
            }
        }
        finally
        {
            await cache.RemoveAsync(
                GetAllCustomerQueryHandler.CacheKey,
                GetCustomerByIdQueryHandler.CacheKeyFor(@event.CustomerId));
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Projecting {EventName} {EventId} for customer {CustomerId} (gone: {IsGone})")]
    private static partial void LogProjecting(ILogger logger, string eventName, Guid eventId, Guid customerId, bool isGone);
}
