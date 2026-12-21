using System.Data.Common;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Partners.Application.Abstractions;
using Partners.Domain.SeedWork;

namespace Partners.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one request. The answers the fakes raised are mapped to integration events
/// (<see cref="IIntegrationEventMapper"/>) and staged in the outbox, so they are saved by the same <c>SaveChanges</c>,
/// in the same transaction, as the fake's memory: an answer leaves if, and only if, it was kept.
/// </summary>
/// <remarks>
/// <para><c>SaveChanges</c> is one transaction by itself, or joins the one already open (the inbox filter opens one
/// around a consumer's handlers), so this class opens none. No execution strategy with retries
/// (<c>EnableRetryOnFailure</c>): a retry would run the staging again. Domain events are cleared only after the commit.</para>
/// <para>Stored answers have stable event ids, so an answer re-sent for a repeated request may find its event id in
/// <c>outbox_messages</c> already (the primary key). Then the row is re-armed instead of added, as in Screening: still
/// pending, it is left alone (it goes out anyway); published or dead-lettered, it is queued again with a fresh attempt
/// count. Deleted by the retention cleanup, it is staged anew.</para>
/// <para>A stale <c>version</c> (<see cref="DbUpdateConcurrencyException"/>: another request for the same key committed
/// first) or a duplicate key (two first requests for one key at once) becomes <see cref="ConcurrencyConflictException"/>:
/// nothing was saved, the inbox transaction rolls back and the consumer retries the request, which then answers from what
/// the other one stored.</para>
/// </remarks>
public sealed partial class UnitOfWork(
    PartnersDbContext dbContext,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
    TimeProvider timeProvider,
    ILogger<UnitOfWork> logger) : IUnitOfWork
{
    /// <summary>PostgreSQL's <c>unique_violation</c>.</summary>
    private const string PostgresUniqueViolation = "23505";

    /// <summary>How SQLite (the tests' in-memory database, no SQLSTATE) reports a unique violation.</summary>
    private const string SqliteUniqueViolation = "UNIQUE constraint failed";

    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var aggregates = dbContext.ChangeTracker.Entries<IAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Any())
            .ToList();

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
        catch (DbUpdateConcurrencyException exception)
        {
            LogConflict(logger, "stale version");
            throw new ConcurrencyConflictException(ConcurrencyConflictException.DefaultMessage, exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            LogConflict(logger, "duplicate key");
            throw new ConcurrencyConflictException("Another request stored the same key first; nothing was saved.", exception);
        }

        LogCommitted(logger, rowsAffected);

        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return true;
    }

    /// <summary>Nothing to release: the scoped <see cref="PartnersDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
    }

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is DbException inner
        && (inner.SqlState == PostgresUniqueViolation
            || (inner.SqlState is null && inner.Message.Contains(SqliteUniqueViolation, StringComparison.Ordinal)));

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox message {EventId} ({EventName}) queued again for the relay")]
    private static partial void LogRearmed(ILogger logger, Guid eventId, string eventName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unit of work not committed: concurrency conflict ({Cause})")]
    private static partial void LogConflict(ILogger logger, string cause);
}
