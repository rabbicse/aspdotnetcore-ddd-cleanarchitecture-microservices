using Microsoft.EntityFrameworkCore;
using Wallet.Application.Sagas;
using Wallet.Domain.TopUps;
using Wallet.Domain.Withdrawals;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// Two aggregate statements, one over the pending top-ups and one over the pending withdrawals (on PostgreSQL:
/// <c>count(*)</c>, a filtered count and <c>min(created_on)</c>, grouped by a constant), each on its
/// <c>(status, created_on)</c> index. Pending sagas are few (each ends within seconds to minutes), so the queries stay
/// cheap however many are finished. Plain reads, no locks: fine through PgBouncer in transaction mode.
/// </summary>
internal sealed class PendingSagaStatisticsReader(WalletDbContext dbContext) : IPendingSagaStatisticsReader
{
    public async Task<PendingSagaStatistics> ReadAsync(
        DateTime topUpCutoff, DateTime withdrawalCutoff, CancellationToken cancellationToken)
    {
        var topUps = await dbContext.Set<TopUp>().AsNoTracking()
            .Where(topUp => topUp.Status == TopUpStatus.Pending)
            .GroupBy(_ => 1)
            .Select(pending => new Counts(
                pending.Count(),
                pending.Count(topUp => topUp.CreatedOn <= topUpCutoff),
                pending.Min(topUp => (DateTime?)topUp.CreatedOn)))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? Counts.None;

        var withdrawals = await dbContext.Set<Withdrawal>().AsNoTracking()
            .Where(withdrawal => withdrawal.Status == WithdrawalStatus.PayoutPending)
            .GroupBy(_ => 1)
            .Select(pending => new Counts(
                pending.Count(),
                pending.Count(withdrawal => withdrawal.CreatedOn <= withdrawalCutoff),
                pending.Min(withdrawal => (DateTime?)withdrawal.CreatedOn)))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? Counts.None;

        return new PendingSagaStatistics(
            topUps.Pending, topUps.Stuck, topUps.Oldest, withdrawals.Pending, withdrawals.Stuck, withdrawals.Oldest);
    }

    private sealed record Counts(int Pending, int Stuck, DateTime? Oldest)
    {
        public static readonly Counts None = new(0, 0, null);
    }
}
