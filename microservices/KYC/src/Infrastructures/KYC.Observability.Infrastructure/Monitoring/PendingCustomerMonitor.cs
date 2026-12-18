using System.Diagnostics.Metrics;
using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Observability.Infrastructure.Monitoring;

/// <summary>
/// KYC.Worker's stuck-onboarding metrics: counts the Pending customers in the read model every
/// <c>Monitoring:PendingCustomers:Interval</c> (<see cref="IPendingCustomerStatisticsReader"/>) and reports the latest
/// count through observable gauges on the <c>KYC</c> meter. Nothing times a Pending customer out (verifying or
/// rejecting on a timer would be wrong either way), so these counts are what the alert <c>CustomersStuckPending</c>
/// watches (devops/observability/alerts/kyc.rules.yml).
/// </summary>
/// <remarks>
/// <para>The same pattern as Wallet's <c>PendingSagaMonitor</c>: the gauges' callbacks never touch MongoDB, they
/// report the last count; a count older than <see cref="StaleAfterIntervals"/> intervals (MongoDB unreachable) is not
/// reported at all, so the series go stale in Prometheus instead of repeating an old number.</para>
/// <para>The read model lags the event store by the projection (seconds), which is far below the threshold.</para>
/// <para>Every worker replica reports the same numbers: aggregate with <c>max</c>, not <c>sum</c>.</para>
/// </remarks>
public sealed partial class PendingCustomerMonitor : BackgroundService
{
    public const string PendingName = "kyc.customers.pending.count";
    public const string StuckName = "kyc.customers.pending.stuck.count";
    public const string OldestAgeName = "kyc.customers.pending.oldest.age";
    public const string ThresholdName = "kyc.customers.pending.stuck.threshold";

    /// <summary>A count is reported for this many intervals after it was taken.</summary>
    public const int StaleAfterIntervals = 5;

    private readonly IPendingCustomerStatisticsReader _reader;
    private readonly PendingCustomerMonitoringOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PendingCustomerMonitor> _logger;
    private readonly Meter _meter;
    private Snapshot? _snapshot;

    public PendingCustomerMonitor(
        IPendingCustomerStatisticsReader reader,
        IOptions<PendingCustomerMonitoringOptions> options,
        IMeterFactory meterFactory,
        TimeProvider timeProvider,
        ILogger<PendingCustomerMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _reader = reader;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        _meter = meterFactory.Create(KycDiagnostics.MeterName);
        _meter.CreateObservableGauge(PendingName, () => Observe(statistics => statistics.Pending),
            unit: "{customer}", description: "Customers Pending (waiting for Screening's result or an operator).");
        _meter.CreateObservableGauge(StuckName, () => Observe(statistics => statistics.Stuck),
            unit: "{customer}", description: "Customers Pending longer than Monitoring:PendingCustomers:StuckAfter.");
        _meter.CreateObservableGauge(OldestAgeName, ObserveOldestAge,
            unit: "s", description: "How long the longest-waiting Pending customer has waited (0 without any).");
        _meter.CreateObservableGauge(ThresholdName, () => new Measurement<double>(_options.StuckAfter.TotalSeconds),
            unit: "s", description: "Monitoring:PendingCustomers:StuckAfter.");
    }

    /// <summary>The latest count; <see langword="null"/> before the first.</summary>
    public PendingCustomerStatistics? Latest => Volatile.Read(ref _snapshot)?.Statistics;

    /// <summary>Counts the Pending customers now and keeps the result for the gauges.</summary>
    public async Task<PendingCustomerStatistics> RefreshAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var statistics = await _reader.ReadAsync(now - _options.StuckAfter, cancellationToken).ConfigureAwait(false);

        var previous = Interlocked.Exchange(ref _snapshot, new Snapshot(statistics, now))?.Statistics;
        if (statistics.Stuck > 0 && statistics.Stuck != previous?.Stuck)
        {
            LogStuck(_logger, statistics.Stuck, _options.StuckAfter);
        }

        return statistics;
    }

    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.Interval, _timeProvider);
        do
        {
            try
            {
                await RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed count must not stop the next one (MongoDB restarting, say).
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogRefreshFailed(_logger, exception);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private IEnumerable<Measurement<int>> Observe(Func<PendingCustomerStatistics, int> value)
    {
        var snapshot = Current();
        return snapshot is null ? [] : [new Measurement<int>(value(snapshot.Statistics))];
    }

    private IEnumerable<Measurement<double>> ObserveOldestAge()
    {
        var snapshot = Current();
        if (snapshot is null)
        {
            return [];
        }

        // Aged to the moment of the export, not of the count.
        var since = snapshot.Statistics.OldestPendingSince;
        var age = since is null ? TimeSpan.Zero : _timeProvider.GetUtcNow().UtcDateTime - since.Value;
        return [new Measurement<double>(Math.Max(age.TotalSeconds, 0))];
    }

    private Snapshot? Current()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null)
        {
            return null;
        }

        var age = _timeProvider.GetUtcNow().UtcDateTime - snapshot.TakenAt;
        return age > _options.Interval * StaleAfterIntervals ? null : snapshot;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Stuck} customer(s) Pending longer than {StuckAfter}: no screening result or review yet")]
    private static partial void LogStuck(ILogger logger, int stuck, TimeSpan stuckAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Counting the Pending customers failed; trying again after the interval")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    private sealed record Snapshot(PendingCustomerStatistics Statistics, DateTime TakenAt);
}
