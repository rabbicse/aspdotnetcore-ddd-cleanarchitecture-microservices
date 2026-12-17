using System.Data.Common;
using Accounting.Application.Abstractions;
using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Accounting.Infrastructure.Persistence;

/// <summary>
/// Commits the changes of one use case in one <c>SaveChanges</c>: its own transaction, or the one already open (the
/// inbox filter opens one around a consumer's handler). Accounting publishes nothing, so nothing is staged.
/// </summary>
/// <remarks>
/// It refuses to save a modified or deleted entry, line or settlement record: they are append-only (the database
/// refuses too). A unique-key violation (the same fact saved by a concurrent delivery) becomes
/// <see cref="DuplicateEntryException"/>. No execution strategy with retries (<c>EnableRetryOnFailure</c>).
/// </remarks>
public sealed partial class UnitOfWork(AccountingDbContext dbContext, ILogger<UnitOfWork> logger) : IUnitOfWork
{
    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var changed = dbContext.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .Select(entry => entry.Metadata.GetTableName())
            .ToList();
        if (changed.Count > 0)
        {
            throw new InvalidOperationException(
                $"The ledger is append-only; refusing to update or delete rows of {string.Join(", ", changed.Distinct())}.");
        }

        try
        {
            var rowsAffected = await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LogCommitted(logger, rowsAffected);
            return true;
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new DuplicateEntryException("A row with the same business key was saved concurrently.", exception);
        }
    }

    /// <summary>Nothing to release: the scoped <see cref="AccountingDbContext"/> is disposed by its container.</summary>
    public void Dispose()
    {
    }

    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException switch
    {
        DbException { SqlState: "23505" } => true, // PostgreSQL unique_violation
        DbException inner => inner.Message.Contains("UNIQUE constraint failed", StringComparison.Ordinal), // SQLite (tests)
        _ => false,
    };

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unit of work committed, {RowsAffected} rows affected")]
    private static partial void LogCommitted(ILogger logger, int rowsAffected);
}
