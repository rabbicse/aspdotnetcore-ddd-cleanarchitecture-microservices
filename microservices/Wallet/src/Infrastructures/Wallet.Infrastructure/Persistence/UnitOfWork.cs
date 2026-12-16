using System.Data.Common;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one use case. The domain events the changed aggregates raised are mapped to integration
/// events (<see cref="IIntegrationEventMapper"/>) and staged in the outbox, so they are saved by the same
/// <c>SaveChanges</c>, in the same transaction, as the data: published if, and only if, the change committed.
/// </summary>
/// <remarks>
/// <para><c>SaveChanges</c> is one transaction by itself, or joins the one already open (the inbox filter opens one
/// around a consumer's handlers), so this class opens none. No execution strategy with retries
/// (<c>EnableRetryOnFailure</c>): a retry would run the staging again. Domain events are cleared only after the commit.</para>
/// <para>A stale <c>wallets.version</c> (<see cref="DbUpdateConcurrencyException"/>) or a duplicate key (an idempotency
/// key, or a second wallet for one customer, stored at the same moment) becomes
/// <see cref="ConcurrencyConflictException"/>: nothing was saved, and the use case answers 409 or is retried.</para>
/// </remarks>
public sealed partial class UnitOfWork(
    WalletDbContext dbContext,
    IIntegrationEventMapper integrationEvents,
    IOutbox outbox,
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
        catch (DbUpdateConcurrencyException exception)
        {
            LogConflict(logger, "stale version");
            throw new ConcurrencyConflictException("Another request changed the data first.", exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            LogConflict(logger, "duplicate key");
            throw new ConcurrencyConflictException("Another request stored the same key first.", exception);
        }

        LogCommitted(logger, rowsAffected);

        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return true;
    }

    /// <summary>Nothing to release: the scoped <see cref="WalletDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
    }

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is DbException inner
        && (inner.SqlState == PostgresUniqueViolation
            || (inner.SqlState is null && inner.Message.Contains(SqliteUniqueViolation, StringComparison.Ordinal)));

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unit of work not committed: concurrency conflict ({Cause})")]
    private static partial void LogConflict(ILogger logger, string cause);
}
