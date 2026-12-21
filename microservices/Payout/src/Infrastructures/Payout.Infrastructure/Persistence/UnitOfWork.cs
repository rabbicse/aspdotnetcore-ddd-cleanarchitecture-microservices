using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Payout.Application.Abstractions;
using Payout.Domain.SeedWork;

namespace Payout.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one use case. The domain events the changed aggregates raised are mapped to integration
/// events (<see cref="IIntegrationEventMapper"/>) and staged in the outbox, so they are saved by the same
/// <c>SaveChanges</c>, in the same transaction, as the data: published if, and only if, the change committed.
/// </summary>
/// <remarks>
/// <c>SaveChanges</c> is one transaction by itself, or joins the one already open (the inbox filter opens one around a
/// consumer's handlers), so this class opens none. No execution strategy with retries (<c>EnableRetryOnFailure</c>):
/// a retry would run the staging again. Domain events are cleared only after the commit. A concurrency check that
/// fails (the payout's <c>Version</c> or its lease token is not the one read) becomes a
/// <see cref="ConcurrencyConflictException"/>, so callers need not know EF Core.
/// </remarks>
public sealed partial class UnitOfWork(
    PayoutDbContext dbContext,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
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
                     .OfType<OutgoingIntegrationEvent>())
        {
            outbox.Add(outgoing.Topic, outgoing.Key, outgoing.Event);
        }

        int rowsAffected;
        try
        {
            rowsAffected = await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException conflict)
        {
            throw new ConcurrencyConflictException(ConcurrencyConflictException.DefaultMessage, conflict);
        }

        LogCommitted(logger, rowsAffected);

        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return true;
    }

    /// <summary>Nothing to release: the scoped <see cref="PayoutDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);
}
