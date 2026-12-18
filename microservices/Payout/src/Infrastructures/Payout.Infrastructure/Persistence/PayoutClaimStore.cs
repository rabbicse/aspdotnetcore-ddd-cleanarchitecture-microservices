using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Persistence.Configurations;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.Persistence;

/// <summary>
/// The payouts table as a durable work queue (the idea of KYC's job store, re-implemented for one aggregate).
/// </summary>
/// <remarks>
/// <para>
/// On PostgreSQL the claim is one statement: lock the due, unleased pending rows that no other processor has locked
/// (<c>FOR UPDATE SKIP LOCKED</c>, so competing processors neither wait nor take the same row), stamp them with this
/// processor's lease and return them. A single statement is its own transaction, so it works through PgBouncer in
/// transaction mode (no session state, no advisory locks, no LISTEN). The row locks last only for that statement;
/// the lease (<c>locked_until</c>) is what keeps the payout reserved while the bank is called, and what hands it to
/// another processor if this one dies.
/// </para>
/// <para>
/// Other providers (SQLite in the tests) get the same semantics without row locks: SQLite serializes writers anyway.
/// </para>
/// </remarks>
internal sealed class PayoutClaimStore(PayoutDbContext dbContext) : IPayoutClaimStore
{
    private static readonly string Pending = nameof(PayoutStatus.Pending);

    public async Task<IReadOnlyList<PayoutClaim>> ClaimDueAsync(
        string processorId, int maxCount, TimeSpan lease, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processorId);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);

        var token = Guid.NewGuid();
        var lockedUntil = now + lease;

        return dbContext.Database.IsNpgsql()
            ? await ClaimWithSkipLockedAsync(processorId, maxCount, now, lockedUntil, token, cancellationToken).ConfigureAwait(false)
            : await ClaimPortablyAsync(processorId, maxCount, now, lockedUntil, token, cancellationToken).ConfigureAwait(false);
    }

    public Task<PayoutAggregate?> LoadClaimedAsync(PayoutClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);

        // Tracked with the claim's token as the original value of the concurrency token: every save of this payout
        // checks that the lease is still ours.
        return dbContext.Payouts.FirstOrDefaultAsync(
            payout => payout.Id == claim.PayoutId
                      && EF.Property<Guid?>(payout, PayoutConfiguration.LeaseToken) == claim.LeaseToken,
            cancellationToken);
    }

    public void Release(PayoutAggregate payout)
    {
        ArgumentNullException.ThrowIfNull(payout);

        var entry = dbContext.Entry(payout);
        entry.Property(PayoutConfiguration.LockedBy).CurrentValue = null;
        entry.Property(PayoutConfiguration.LockedUntil).CurrentValue = null;
        entry.Property(PayoutConfiguration.LeaseToken).CurrentValue = null;
    }

    public void Fence(PayoutAggregate payout)
    {
        ArgumentNullException.ThrowIfNull(payout);

        // Unleased (locked_until null, so it can be claimed again), but with a token nobody holds: the save checks the
        // token it read, so of two changes from the same read only the first commits.
        var entry = dbContext.Entry(payout);
        entry.Property(PayoutConfiguration.LockedBy).CurrentValue = null;
        entry.Property(PayoutConfiguration.LockedUntil).CurrentValue = null;
        entry.Property(PayoutConfiguration.LeaseToken).CurrentValue = Guid.NewGuid();
    }

    private async Task<IReadOnlyList<PayoutClaim>> ClaimWithSkipLockedAsync(
        string processorId, int maxCount, DateTime now, DateTime lockedUntil, Guid token, CancellationToken cancellationToken)
    {
        // ARRAY(...) makes the planner run the locking subquery exactly once, so LIMIT is honoured.
        const string sql = """
            UPDATE payouts AS p
            SET locked_by = @processor, locked_until = @locked_until, lease_token = @token
            WHERE p.id = ANY(ARRAY(
                SELECT id FROM payouts
                WHERE status = @pending
                  AND next_attempt_at <= @now
                  AND (locked_until IS NULL OR locked_until <= @now)
                ORDER BY next_attempt_at
                LIMIT @limit
                FOR UPDATE SKIP LOCKED))
            RETURNING p.id
            """;

        var connection = dbContext.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
            AddParameter(command, "processor", processorId);
            AddParameter(command, "locked_until", lockedUntil);
            AddParameter(command, "token", token);
            AddParameter(command, "pending", Pending);
            AddParameter(command, "now", now);
            AddParameter(command, "limit", maxCount);

            var claims = new List<PayoutClaim>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                claims.Add(new PayoutClaim(reader.GetGuid(0), token));
            }

            return claims;
        }
        finally
        {
            if (opened)
            {
                await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<IReadOnlyList<PayoutClaim>> ClaimPortablyAsync(
        string processorId, int maxCount, DateTime now, DateTime lockedUntil, Guid token, CancellationToken cancellationToken)
    {
        var candidates = await Due(now)
            .OrderBy(payout => payout.NextAttemptAt)
            .Select(payout => payout.Id)
            .Take(maxCount)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (candidates.Count == 0)
        {
            return [];
        }

        // The due condition again: a row someone else claimed in between is not taken.
        await Due(now)
            .Where(payout => candidates.Contains(payout.Id))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(payout => EF.Property<string?>(payout, PayoutConfiguration.LockedBy), processorId)
                    .SetProperty(payout => EF.Property<DateTime?>(payout, PayoutConfiguration.LockedUntil), lockedUntil)
                    .SetProperty(payout => EF.Property<Guid?>(payout, PayoutConfiguration.LeaseToken), token),
                cancellationToken).ConfigureAwait(false);

        var claimed = await dbContext.Payouts.AsNoTracking()
            .Where(payout => EF.Property<Guid?>(payout, PayoutConfiguration.LeaseToken) == token)
            .Select(payout => payout.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. claimed.Select(id => new PayoutClaim(id, token))];
    }

    private IQueryable<PayoutAggregate> Due(DateTime now) =>
        dbContext.Payouts.Where(payout =>
            payout.Status == PayoutStatus.Pending
            && payout.NextAttemptAt <= now
            && (EF.Property<DateTime?>(payout, PayoutConfiguration.LockedUntil) == null
                || EF.Property<DateTime?>(payout, PayoutConfiguration.LockedUntil) <= now));

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
