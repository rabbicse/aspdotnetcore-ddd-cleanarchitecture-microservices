namespace KYC.Application.UseCases.Customers.Monitoring;

/// <summary>
/// The stuck-onboarding metrics (<c>Monitoring:PendingCustomers</c>): KYC.Worker counts the Pending customers in the
/// read model every <see cref="Interval"/> and reports the ones Pending longer than <see cref="StuckAfter"/> (alert
/// <c>CustomersStuckPending</c>, devops/observability/alerts/kyc.rules.yml).
/// </summary>
/// <remarks>
/// A Pending customer waits for Screening (<c>screening.results</c>) or an operator; neither is timed out, because
/// verifying or rejecting someone on a timer would be wrong either way. A long wait is an alert for a person instead.
/// </remarks>
public sealed class PendingCustomerMonitoringOptions
{
    public const string SectionName = "Monitoring:PendingCustomers";

    /// <summary>Runs the periodic count in KYC.Worker. Off in Testing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often the Pending customers are counted. The gauges report the latest count.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A customer Pending longer than this counts as stuck. Default 15 minutes: Screening answers within seconds, so a
    /// longer wait means the customer's events or Screening's result are not flowing.
    /// </summary>
    public TimeSpan StuckAfter { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>The Pending customers at one moment, for the stuck-onboarding metrics.</summary>
/// <param name="Pending">Customers whose KYC status is <c>Pending</c> (deleted customers are not in the read model).</param>
/// <param name="Stuck">Of those, the ones Pending since the cutoff or earlier.</param>
/// <param name="OldestPendingSince">Since when the longest-waiting one has been Pending (UTC); null if none is known.</param>
public sealed record PendingCustomerStatistics(int Pending, int Stuck, DateTime? OldestPendingSince)
{
    public static readonly PendingCustomerStatistics None = new(0, 0, null);
}

/// <summary>Reads <see cref="PendingCustomerStatistics"/> from the read model: one aggregate over the Pending customers.</summary>
public interface IPendingCustomerStatisticsReader
{
    /// <param name="stuckCutoff">Customers Pending since this time (UTC) or earlier count as stuck.</param>
    Task<PendingCustomerStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken);
}
