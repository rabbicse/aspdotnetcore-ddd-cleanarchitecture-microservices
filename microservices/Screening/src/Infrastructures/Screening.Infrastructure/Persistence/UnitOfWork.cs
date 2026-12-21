using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Screening.Application.Abstractions;
using Screening.Application.Idempotency;
using Screening.Domain.SeedWork;

namespace Screening.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one use case. The domain events the changed aggregates raised are mapped to integration
/// events (<see cref="IIntegrationEventMapper"/>) and staged in the outbox, so they are saved by the same
/// <c>SaveChanges</c>, in the same transaction, as the data: published if, and only if, the change committed.
/// </summary>
/// <remarks>
/// <c>SaveChanges</c> is one transaction by itself, or joins the one already open (the inbox filter opens one around a
/// consumer's handlers), so this class opens none. No execution strategy with retries (<c>EnableRetryOnFailure</c>):
/// a retry would run the staging again. Domain events are cleared only after the commit.
/// <para>
/// Results have stable event ids (the check's id), so a result re-sent (<c>ScreeningCheck.ResendResult</c>) may find
/// its event id in <c>outbox_messages</c> already (the primary key). Then the row is re-armed instead of added: still
/// pending, it is left alone (it goes out anyway); published or dead-lettered, it is queued again with a fresh attempt
/// count. Deleted by the retention cleanup, it is staged anew.
/// </para>
/// </remarks>
public sealed partial class UnitOfWork(
    ScreeningDbContext dbContext,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
    TimeProvider timeProvider,
    ILogger<UnitOfWork> logger) : IUnitOfWork
{
    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var aggregates = dbContext.ChangeTracker.Entries<IAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Any())
            .ToList();

        // Staged now, saved by the same SaveChanges as the data.
        foreach (var outgoing in aggregates
                     .SelectMany(aggregate => aggregate.DomainEvents)
                     .Select(integrationEvents.Map)
                     .OfType<OutgoingIntegrationEvent>()
                     .ToList())
        {
            var staged = await dbContext.Set<OutboxMessage>()
                .FindAsync([outgoing.Event.EventId], cancellationToken)
                .ConfigureAwait(false);

            if (staged is null)
            {
                outbox.Add(outgoing.Topic, outgoing.Key, outgoing.Event);
            }
            else if (staged.PublishedOnUtc is not null || staged.DeadLetteredOnUtc is not null)
            {
                Rearm(staged, timeProvider.GetUtcNow().UtcDateTime);
                LogRearmed(logger, staged.Id, staged.EventName);
            }
        }

        int rowsAffected;
        try
        {
            rowsAffected = await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException conflict)
        {
            // A row's concurrency token (sanctions_entries.version, screening_checks.screened_name) moved under us:
            // another request changed it first. Nothing of this unit of work was saved.
            throw new ConcurrencyConflictException("Another request changed the same data first.", conflict);
        }
        catch (DbUpdateException failed) when (failed.Entries.Any(entry => entry.Entity is IdempotencyRecord && entry.State == EntityState.Added))
        {
            // The same Idempotency-Key was stored by a request that committed first (the primary key).
            throw new IdempotencyKeyConflictException("The same idempotency key was stored by another request.", failed);
        }

        LogCommitted(logger, rowsAffected);

        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return true;
    }

    private static void Rearm(OutboxMessage message, DateTime now)
    {
        message.PublishedOnUtc = null;
        message.DeadLetteredOnUtc = null;
        message.Attempts = 0;
        message.LastError = null;
        message.NextAttemptOnUtc = now;
        message.LockId = null;
        message.LockedUntilUtc = null;
    }

    /// <summary>Nothing to release: the scoped <see cref="ScreeningDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox message {EventId} ({EventName}) queued again for the relay")]
    private static partial void LogRearmed(ILogger logger, Guid eventId, string eventName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);
}
