using System.Data;
using System.Text.Json;
using KYC.Application.Abstractions;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one use case in a single database transaction. The integration events the changed
/// aggregates raised are written to the outbox inside that transaction; once it has committed, the domain events are
/// published in-process (metrics) and appended to the event store.
/// </summary>
/// <remarks>
/// Domain events are collected before saving and cleared only after the commit. In-process dispatch happens after the
/// commit, so a failing handler can never roll back the write. Integration events are part of the transaction, so
/// they are published if, and only if, the change committed, and the outbox relay retries until the broker accepts
/// them. The read side (MongoDB, search, analytics, cache) is updated by KYC.Worker from those events, not here. The event store is optional: without one registered (for example in tests) the events
/// are only dispatched.
/// </remarks>
public sealed class UnitOfWork(
    ApplicationDbContext dbContext,
    IPublisher publisher,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
    ILogger<UnitOfWork> logger,
    IEventStoreRepository? eventStore = null) : IUnitOfWork
{
    /// <inheritdoc />
    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var aggregates = dbContext.ChangeTracker.Entries<IAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Count > 0)
            .ToList();
        var domainEvents = aggregates.SelectMany(aggregate => aggregate.DomainEvents).ToList();

        // Staged now, saved by the same SaveChanges as the data.
        foreach (var outgoing in domainEvents.Select(integrationEvents.Map).OfType<OutgoingIntegrationEvent>())
        {
            outbox.Add(outgoing.Topic, outgoing.Key, outgoing.Event);
        }

        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                var rowsAffected = await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                logger.LogInformation(
                    "Transaction {TransactionId} committed, {RowsAffected} rows affected",
                    transaction.TransactionId, rowsAffected);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception, "Rolling back transaction {TransactionId} after a failure", transaction.TransactionId);
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });

        // The data is committed from here on: dispatching problems must not look like a failed save.
        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        await DispatchAsync(domainEvents, cancellationToken);

        return true;
    }

    private async Task DispatchAsync(IReadOnlyList<IDomainEvent> domainEvents, CancellationToken cancellationToken)
    {
        if (domainEvents.Count == 0)
        {
            return;
        }

        foreach (var domainEvent in domainEvents)
        {
            await publisher.Publish(DomainEventNotification.Wrap(domainEvent), cancellationToken);
        }

        if (eventStore is not null)
        {
            await eventStore.StoreAsync(domainEvents.Select(domainEvent => new EventStoreEvent(
                domainEvent.AggregateId,
                domainEvent.MessageType,
                JsonSerializer.Serialize(domainEvent, domainEvent.GetType()))));
        }
    }
}
