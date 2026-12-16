using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// Runs the work an <see cref="ApplicationDbContext"/> deferred until its transaction commits
/// (<see cref="ApplicationDbContext.AfterCommit"/>), and drops it when the transaction rolls back.
/// </summary>
/// <remarks>
/// Needed when the unit of work saves inside a transaction someone else owns, such as the inbox filter's in KYC.Worker:
/// the domain events must be dispatched only once that outer transaction has committed.
/// </remarks>
internal sealed class AfterCommitInterceptor : DbTransactionInterceptor
{
    public static readonly AfterCommitInterceptor Instance = new();

    public override async Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is ApplicationDbContext context)
        {
            await context.RunAfterCommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is ApplicationDbContext context)
        {
            // Every commit in this service is asynchronous; a synchronous one still runs the work.
            context.RunAfterCommitAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    public override Task TransactionRolledBackAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as ApplicationDbContext)?.DiscardAfterCommit();
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as ApplicationDbContext)?.DiscardAfterCommit();
}
