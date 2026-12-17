using System.Data;
using System.Text.Json;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Write.Infrastructure.EfConfigurations;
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
/// <para>When a new customer has an owner that another request gave a customer first (the unique owner index,
/// <see cref="CustomerConfiguration.OwnerIndexName"/>), the save is rolled back and
/// <see cref="OwnerAlreadyHasCustomerException"/> is thrown (the API answers 409). The provider's
/// <see cref="IUniqueViolationDetector"/> recognises the violation.</para>
/// </remarks>
public sealed partial class UnitOfWork(
    ApplicationDbContext dbContext,
    IPublisher publisher,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
    ILogger<UnitOfWork> logger,
    IUniqueViolationDetector uniqueViolations,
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

        // New customers with an owner: the unique owner index may refuse one of them.
        var registersOwnedCustomer = dbContext.ChangeTracker.Entries<Customer>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.OwnerId is not null);

        var strategy = dbContext.Database.CreateExecutionStrategy();
        try
        {
            await CommitAsync(strategy, cancellationToken);
        }
        catch (DbUpdateException exception) when (stagedKeys.Count > 0 || registersOwnedCustomer)
        {
            // Rolled back. The other request's row is committed by now (a unique-key insert waits for it), so it is
            // visible to a new query. The key is checked first: a retry with the same key then finds the stored response.
            if (stagedKeys.Count > 0 && await dbContext.IdempotencyKeys.AsNoTracking()
                    .AnyAsync(record => stagedKeys.Contains(record.Key), CancellationToken.None))
            {
                LogKeyInUse(logger);
                throw new IdempotencyKeyInUseException(
                    "Another request with the same idempotency key was stored first; nothing was saved.", exception);
            }

            if (registersOwnedCustomer && uniqueViolations.IsUniqueViolation(exception, CustomerConfiguration.OwnerIndexName))
            {
                LogOwnerTaken(logger);
                throw new OwnerAlreadyHasCustomerException(exception);
            }

            // Something else: rethrown as it is.
            throw;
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
            catch (DbUpdateException exception)
            {
                // Not the exception itself: a unique violation's message can carry the duplicate value (SQL Server
                // prints it), such as the owner id. The caller maps or rethrows it.
                logger.LogWarning(
                    "Rolling back transaction {TransactionId} after a failed save ({ExceptionType})",
                    transaction.TransactionId, exception.InnerException?.GetType().Name ?? exception.GetType().Name);
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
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

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Rolled back: another request registered a customer for the same owner first")]
    private static partial void LogOwnerTaken(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dispatching {Count} domain events after the commit failed")]
    private static partial void LogDispatchFailed(ILogger logger, Exception exception, int count);
}
