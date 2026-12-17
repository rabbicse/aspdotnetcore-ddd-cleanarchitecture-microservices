namespace Payout.Application.UseCases.Payouts.Monitoring;

/// <summary>The pending payouts at one moment, for the stuck-payout metrics.</summary>
/// <param name="Pending">Payouts not final yet (status <c>Pending</c>).</param>
/// <param name="Stuck">Of those, the ones requested at or before the stuck cutoff (pending longer than
/// <see cref="PayoutMonitoringOptions.StuckAfter"/>): each keeps Wallet's hold on the withdrawn amount open.</param>
/// <param name="OutcomeUnknown">Of those, the ones whose last bank call ended without a definitive answer; they are
/// asked again with the same key and never fail on their own.</param>
/// <param name="OldestRequestedAt">When the oldest pending payout was requested (UTC); <see langword="null"/> if none.</param>
public sealed record PendingPayoutStatistics(int Pending, int Stuck, int OutcomeUnknown, DateTime? OldestRequestedAt)
{
    public static readonly PendingPayoutStatistics None = new(0, 0, 0, null);
}

/// <summary>Reads <see cref="PendingPayoutStatistics"/>: one cheap aggregate query over the pending payouts.</summary>
public interface IPendingPayoutStatisticsReader
{
    /// <param name="stuckCutoff">Pending payouts requested at or before this time (UTC) count as stuck.</param>
    Task<PendingPayoutStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken);
}
