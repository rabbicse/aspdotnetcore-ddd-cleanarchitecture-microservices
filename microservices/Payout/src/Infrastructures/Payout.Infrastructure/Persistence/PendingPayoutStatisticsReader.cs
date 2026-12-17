using Microsoft.EntityFrameworkCore;
using Payout.Application.UseCases.Payouts.Monitoring;
using Payout.Domain.Payouts;

namespace Payout.Infrastructure.Persistence;

/// <summary>
/// One aggregate statement over the pending payouts (on PostgreSQL: <c>count(*) FILTER (WHERE ...)</c> and
/// <c>min(created_at)</c>, grouped by a constant). Pending payouts are few (each ends within minutes unless the bank
/// never answers), and the partial index <c>ix_payouts_due</c> covers exactly them, so the query stays cheap however
/// many payouts are final. A plain read, no locks, no transaction: fine through PgBouncer in transaction mode.
/// </summary>
internal sealed class PendingPayoutStatisticsReader(PayoutDbContext dbContext) : IPendingPayoutStatisticsReader
{
    public async Task<PendingPayoutStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken)
    {
        var statistics = await dbContext.Payouts.AsNoTracking()
            .Where(payout => payout.Status == PayoutStatus.Pending)
            .GroupBy(_ => 1)
            .Select(pending => new PendingPayoutStatistics(
                pending.Count(),
                pending.Count(payout => payout.CreatedAt <= stuckCutoff),
                pending.Count(payout => payout.OutcomeUnknown),
                pending.Min(payout => (DateTime?)payout.CreatedAt)))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return statistics ?? PendingPayoutStatistics.None;
    }
}
