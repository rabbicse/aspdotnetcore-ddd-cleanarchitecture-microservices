using System.Data;
using System.Text.Json;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
/// <para>When a transaction is already open on the context (KYC.Worker's inbox filter opens one around each consumed
/// message), the unit of work joins it instead of starting its own: the changes, the outbox messages and the inbox mark
/// then commit together, and the domain events are dispatched only after that outer transaction commits (see
/// <see cref="ApplicationDbContext.AfterCommit"/>); a rollback drops them.</para>
/// <para>When the use case staged an idempotency key (<see cref="IIdempotencyStore"/>) and another request stored the
/// same key first, the save is rolled back and <see cref="IdempotencyKeyInUseException"/> is thrown (the API answers
/// 409); a retry then finds the stored response.</para>
/// </remarks>
public sealed partial class UnitOfWork(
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

        if (dbContext.Database.CurrentTransaction is { } ambient)
        {
            var rows = await dbContext.SaveChangesAsync(cancellationToken);
            LogJoinedTransaction(logger, rows, ambient.TransactionId);

            aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
            dbContext.AfterCommit(async ct =>
            {
                try
                {
                    await DispatchAsync(domainEvents, ct);
                }
                catch (Exception exception)
                {
                    // Committed already: a failure here must not make the consumer retry a message it has handled.
                    LogDispatchFailed(logger, exception, domainEvents.Count);
                }
            });
            return true;
        }

        // Idempotency keys staged by the use case: a duplicate means another request stored the same key first.
        var stagedKeys = dbContext.ChangeTracker.Entries<IdempotencyRecord>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity.Key)
            .ToList();

        var strategy = dbContext.Database.CreateExecutionStrategy();
        try
        {
            await CommitAsync(strategy, cancellationToken);
        }
        catch (DbUpdateException exception) when (stagedKeys.Count > 0)
        {
            // Rolled back. The other request's row is committed by now (a unique-key insert waits for it), so it is
            // visible to a new query; if it is not there, the failure was something else and is rethrown as it is.
            var taken = await dbContext.IdempotencyKeys.AsNoTracking()
                .AnyAsync(record => stagedKeys.Contains(record.Key), CancellationToken.None);
            if (!taken)
            {
                throw;
            }

            LogKeyInUse(logger);
            throw new IdempotencyKeyInUseException(
                "Another request with the same idempotency key was stored first; nothing was saved.", exception);
        }

        // The data is committed from here on: dispatching problems must not look like a failed save.
        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        await DispatchAsync(domainEvents, cancellationToken);

        return true;
    }

    private async Task CommitAsync(IExecutionStrategy strategy, CancellationToken cancellationToken) =>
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

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Saved {RowsAffected} rows in transaction {TransactionId}; it commits with its owner")]
    private static partial void LogJoinedTransaction(ILogger logger, int rowsAffected, Guid transactionId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Rolled back: another request stored the same idempotency key first")]
    private static partial void LogKeyInUse(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dispatching {Count} domain events after the commit failed")]
    private static partial void LogDispatchFailed(ILogger logger, Exception exception, int count);
}
