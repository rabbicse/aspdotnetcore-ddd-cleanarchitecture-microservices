using KYC.Application.Abstractions;
using KYC.EventDriven.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.MsSql.Infrastructure.Outbox;

/// <summary>
/// The relay's view of the outbox table. Claiming is optimistic and works with any relational provider:
/// pick the due ids, then lock them with one conditional UPDATE. A competing relay's UPDATE matches no rows.
/// </summary>
public sealed class EfOutboxStore<TDbContext>(TDbContext dbContext) : IOutboxStore
    where TDbContext : DbContext
{
    private DbSet<OutboxMessage> Messages => dbContext.Set<OutboxMessage>();

    public async Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(
        int batchSize, TimeSpan lease, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var candidates = await Messages
            .Where(message => message.PublishedOnUtc == null
                              && message.DeadLetteredOnUtc == null
                              && message.NextAttemptOnUtc <= nowUtc
                              && (message.LockedUntilUtc == null || message.LockedUntilUtc < nowUtc))
            .OrderBy(message => message.OccurredOnUtc).ThenBy(message => message.Id)
            .Select(message => message.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return [];
        }

        var lockId = Guid.NewGuid();
        var lockedUntil = nowUtc + lease;

        await Messages
            .Where(message => candidates.Contains(message.Id)
                              && message.PublishedOnUtc == null
                              && (message.LockedUntilUtc == null || message.LockedUntilUtc < nowUtc))
            .ExecuteUpdateAsync(
                set => set.SetProperty(message => message.LockId, lockId)
                          .SetProperty(message => message.LockedUntilUtc, lockedUntil),
                cancellationToken);

        return await Messages.AsNoTracking()
            .Where(message => message.LockId == lockId && message.PublishedOnUtc == null)
            .OrderBy(message => message.OccurredOnUtc).ThenBy(message => message.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task MarkPublishedAsync(OutboxMessage message, DateTime nowUtc, CancellationToken cancellationToken) =>
        await Messages.Where(stored => stored.Id == message.Id)
            .ExecuteUpdateAsync(
                set => set.SetProperty(stored => stored.PublishedOnUtc, nowUtc)
                          .SetProperty(stored => stored.LastError, (string?)null)
                          .SetProperty(stored => stored.LockId, (Guid?)null)
                          .SetProperty(stored => stored.LockedUntilUtc, (DateTime?)null),
                cancellationToken);

    public async Task MarkFailedAsync(
        OutboxMessage message, string errorMessage, DateTime nowUtc, DateTime nextAttemptUtc, int maxAttempts,
        CancellationToken cancellationToken)
    {
        var shortError = errorMessage.Length <= OutboxMessage.MaxErrorLength ? errorMessage : errorMessage[..OutboxMessage.MaxErrorLength];

        await Messages.Where(stored => stored.Id == message.Id)
            .ExecuteUpdateAsync(
                set => set.SetProperty(stored => stored.Attempts, stored => stored.Attempts + 1)
                          .SetProperty(stored => stored.LastError, shortError)
                          .SetProperty(stored => stored.NextAttemptOnUtc, nextAttemptUtc)
                          .SetProperty(
                              stored => stored.DeadLetteredOnUtc,
                              stored => stored.Attempts + 1 >= maxAttempts ? nowUtc : (DateTime?)null)
                          .SetProperty(stored => stored.LockId, (Guid?)null)
                          .SetProperty(stored => stored.LockedUntilUtc, (DateTime?)null),
                cancellationToken);
    }

    public async Task<OutboxBacklog?> GetBacklogAsync(CancellationToken cancellationToken)
    {
        var pending = Messages.Where(message => message.PublishedOnUtc == null && message.DeadLetteredOnUtc == null);

        return new OutboxBacklog(
            await pending.LongCountAsync(cancellationToken),
            await Messages.LongCountAsync(message => message.DeadLetteredOnUtc != null, cancellationToken),
            await pending.MinAsync(message => (DateTime?)message.OccurredOnUtc, cancellationToken));
    }
}
