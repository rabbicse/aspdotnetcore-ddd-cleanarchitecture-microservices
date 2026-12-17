using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.UseCases.Payouts.Monitoring;
using Payout.Infrastructure.Observability;

namespace Payout.Infrastructure.Monitoring;

/// <summary>
/// Payout.Worker's stuck-payout metrics: counts the pending payouts every <c>Payout:Monitoring:Interval</c>
/// (<see cref="IPendingPayoutStatisticsReader"/>) and reports the latest count through observable gauges on the
/// <c>Payout</c> meter. A payout whose bank never answers definitively stays pending (its outcome unknown, asked again
/// with the same key) and keeps Wallet's hold open; <c>payout.pending.stuck.count</c> is what the
/// <c>PayoutsStuckPending</c> alert watches (devops/observability/alerts/payout.rules.yml).
/// </summary>
/// <remarks>
/// <para>The gauges' callbacks never touch the database: they report the last count, so a metrics export cannot be
/// slowed or failed by it. A count older than <see cref="StaleAfterIntervals"/> intervals (the database has been
/// unreachable) is not reported at all: the series go stale in Prometheus instead of repeating an old number.</para>
/// <para>Every worker replica reports the same numbers (they read the same table): aggregate with <c>max</c>, not
/// <c>sum</c>.</para>
/// </remarks>
public sealed partial class PendingPayoutMonitor : BackgroundService
{
    /// <summary>Pending payouts (status <c>Pending</c>).</summary>
    public const string PendingCountName = "payout.pending.count";

    /// <summary>Pending payouts requested longer than <c>StuckAfter</c> ago.</summary>
    public const string StuckCountName = "payout.pending.stuck.count";

    /// <summary>Pending payouts whose last bank call ended without a definitive answer.</summary>
    public const string OutcomeUnknownCountName = "payout.pending.outcome_unknown.count";

    /// <summary>Age of the oldest pending payout, in seconds (0 without any).</summary>
    public const string OldestAgeName = "payout.pending.oldest.age";

    /// <summary>The configured <c>StuckAfter</c>, in seconds, so dashboards can draw the line.</summary>
    public const string StuckThresholdName = "payout.pending.stuck.threshold";

    /// <summary>A count is reported for this many intervals after it was taken.</summary>
    public const int StaleAfterIntervals = 5;

    private readonly IServiceScopeFactory _scopes;
    private readonly PayoutMonitoringOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PendingPayoutMonitor> _logger;
    private readonly Meter _meter;
    private Snapshot? _snapshot;

    public PendingPayoutMonitor(
        IServiceScopeFactory scopes,
        IOptions<PayoutMonitoringOptions> options,
        IMeterFactory meterFactory,
        TimeProvider timeProvider,
        ILogger<PendingPayoutMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _scopes = scopes;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        _meter = meterFactory.Create(ObservabilityExtensions.MeterName);
        _meter.CreateObservableGauge(PendingCountName, () => Observe(statistics => statistics.Pending),
            unit: "{payout}", description: "Payouts not final yet.");
        _meter.CreateObservableGauge(StuckCountName, () => Observe(statistics => statistics.Stuck),
            unit: "{payout}", description: "Payouts pending longer than Payout:Monitoring:StuckAfter; each keeps a wallet hold open.");
        _meter.CreateObservableGauge(OutcomeUnknownCountName, () => Observe(statistics => statistics.OutcomeUnknown),
            unit: "{payout}", description: "Pending payouts whose last bank call ended without a definitive answer.");
        _meter.CreateObservableGauge(OldestAgeName, ObserveOldestAge,
            unit: "s", description: "Age of the oldest pending payout (0 without any).");
        _meter.CreateObservableGauge(StuckThresholdName, ObserveThreshold,
            unit: "s", description: "Payout:Monitoring:StuckAfter: how long a payout may stay pending before it counts as stuck.");
    }

    /// <summary>The latest count; <see langword="null"/> before the first.</summary>
    public PendingPayoutStatistics? Latest => Volatile.Read(ref _snapshot)?.Statistics;

    /// <summary>Counts the pending payouts now (one query) and keeps the result for the gauges.</summary>
    public async Task<PendingPayoutStatistics> RefreshAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var scope = _scopes.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IPendingPayoutStatisticsReader>();
        var statistics = await reader.ReadAsync(now - _options.StuckAfter, cancellationToken).ConfigureAwait(false);

        var previous = Interlocked.Exchange(ref _snapshot, new Snapshot(statistics, now));
        if (statistics.Stuck > 0 && statistics.Stuck != previous?.Statistics.Stuck)
        {
            LogStuck(_logger, statistics.Stuck, _options.StuckAfter, statistics.OutcomeUnknown);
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
#pragma warning disable CA1031 // A failed count must not stop the next one (the database restarting, say).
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

    private IEnumerable<Measurement<int>> Observe(Func<PendingPayoutStatistics, int> value)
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

        // Aged to the moment of the export, not of the count: the alert sees the age grow between counts.
        var oldest = snapshot.Statistics.OldestRequestedAt;
        var age = oldest is null ? TimeSpan.Zero : _timeProvider.GetUtcNow().UtcDateTime - oldest.Value;
        return [new Measurement<double>(Math.Max(age.TotalSeconds, 0))];
    }

    private Measurement<double> ObserveThreshold() => new(_options.StuckAfter.TotalSeconds);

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Stuck} payout(s) pending longer than {StuckAfter} ({OutcomeUnknown} pending with an unknown bank outcome)")]
    private static partial void LogStuck(ILogger logger, int stuck, TimeSpan stuckAfter, int outcomeUnknown);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Counting the pending payouts failed; trying again after the interval")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    private sealed record Snapshot(PendingPayoutStatistics Statistics, DateTime TakenAt);
}
