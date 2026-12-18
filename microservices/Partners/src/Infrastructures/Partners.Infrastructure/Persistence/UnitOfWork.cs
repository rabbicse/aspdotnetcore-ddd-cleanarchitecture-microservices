using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.Logging;
using Partners.Application.Abstractions;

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
/// </remarks>
public sealed partial class UnitOfWork(
    PartnersDbContext dbContext,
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

        var rowsAffected = await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LogCommitted(logger, rowsAffected);

        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return true;
    }

    /// <summary>Nothing to release: the scoped <see cref="PartnersDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox message {EventId} ({EventName}) queued again for the relay")]
    private static partial void LogRearmed(ILogger logger, Guid eventId, string eventName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);
}
