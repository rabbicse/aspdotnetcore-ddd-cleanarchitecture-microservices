namespace Payout.Application.UseCases.Payouts.Monitoring;

/// <summary>
/// The stuck-payout metrics (<c>Payout:Monitoring</c>): Payout.Worker counts the pending payouts every
/// <see cref="Interval"/> and reports the ones pending longer than <see cref="StuckAfter"/>.
/// </summary>
public sealed class PayoutMonitoringOptions
{
    public const string SectionName = "Payout:Monitoring";

    /// <summary>Runs the periodic count (Payout.Worker). Off in Testing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How long a payout may stay pending before it counts as stuck (<c>payout.pending.stuck.count</c>, the
    /// <c>PayoutsStuckPending</c> alert). A healthy payout ends within the retry policy's backoff (a few minutes at the
    /// defaults); only one whose bank never answers definitively stays pending much longer.
    /// </summary>
    public TimeSpan StuckAfter { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How often the pending payouts are counted. The gauges report the latest count.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
}
