using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Sagas;
using Wallet.Infrastructure.Observability;

using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Monitoring;

/// <summary>
/// Wallet.Worker's stuck-saga metrics: counts the pending top-ups and withdrawals every <c>Sagas:Monitoring:Interval</c>
/// (<see cref="IPendingSagaStatisticsReader"/>) and reports the latest count through observable gauges on the
/// <c>Wallet</c> meter. Neither saga has a timeout (the card gateway may have charged a top-up, the bank may still pay a
/// withdrawal), so these counts are what the alerts <c>TopUpsStuckPending</c> and <c>WithdrawalsStuckPending</c>
/// watch (devops/observability/alerts/wallet.rules.yml).
/// </summary>
/// <remarks>
/// <para>The gauges' callbacks never touch the database: they report the last count. A count older than
/// <see cref="StaleAfterIntervals"/> intervals (the database has been unreachable) is not reported at all, so the
/// series go stale in Prometheus instead of repeating an old number.</para>
/// <para>Every worker replica reports the same numbers: aggregate with <c>max</c>, not <c>sum</c>.</para>
/// </remarks>
public sealed partial class PendingSagaMonitor : BackgroundService
{
    public const string TopUpsPendingName = "wallet.topups.pending.count";
    public const string TopUpsStuckName = "wallet.topups.pending.stuck.count";
    public const string TopUpsOldestAgeName = "wallet.topups.pending.oldest.age";
    public const string TopUpsThresholdName = "wallet.topups.pending.stuck.threshold";
    public const string WithdrawalsPendingName = "wallet.withdrawals.pending.count";
    public const string WithdrawalsStuckName = "wallet.withdrawals.pending.stuck.count";
    public const string WithdrawalsOldestAgeName = "wallet.withdrawals.pending.oldest.age";
    public const string WithdrawalsThresholdName = "wallet.withdrawals.pending.stuck.threshold";

    /// <summary>A count is reported for this many intervals after it was taken.</summary>
    public const int StaleAfterIntervals = 5;

    private readonly IServiceScopeFactory _scopes;
    private readonly SagaMonitoringOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PendingSagaMonitor> _logger;
    private readonly Meter _meter;
    private Snapshot? _snapshot;

    public PendingSagaMonitor(
        IServiceScopeFactory scopes,
        IOptions<SagaOptions> options,
        IMeterFactory meterFactory,
        TimeProvider timeProvider,
        ILogger<PendingSagaMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _scopes = scopes;
        _options = options.Value.Monitoring;
        _timeProvider = timeProvider;
        _logger = logger;

        _meter = meterFactory.Create(ObservabilityExtensions.MeterName);
        _meter.CreateObservableGauge(TopUpsPendingName, () => Observe(statistics => statistics.TopUpsPending),
            unit: "{topup}", description: "Top-ups waiting for the card gateway's answer.");
        _meter.CreateObservableGauge(TopUpsStuckName, () => Observe(statistics => statistics.TopUpsStuck),
            unit: "{topup}", description: "Top-ups pending longer than Sagas:Monitoring:TopUpStuckAfter.");
        _meter.CreateObservableGauge(TopUpsOldestAgeName, () => ObserveAge(statistics => statistics.OldestTopUpRequestedAt),
            unit: "s", description: "Age of the oldest pending top-up (0 without any).");
        _meter.CreateObservableGauge(TopUpsThresholdName, () => new Measurement<double>(_options.TopUpStuckAfter.TotalSeconds),
            unit: "s", description: "Sagas:Monitoring:TopUpStuckAfter.");
        _meter.CreateObservableGauge(WithdrawalsPendingName, () => Observe(statistics => statistics.WithdrawalsPending),
            unit: "{withdrawal}", description: "Withdrawals waiting for Payout; each keeps a hold open.");
        _meter.CreateObservableGauge(WithdrawalsStuckName, () => Observe(statistics => statistics.WithdrawalsStuck),
            unit: "{withdrawal}", description: "Withdrawals pending longer than Sagas:Monitoring:WithdrawalStuckAfter.");
        _meter.CreateObservableGauge(WithdrawalsOldestAgeName, () => ObserveAge(statistics => statistics.OldestWithdrawalRequestedAt),
            unit: "s", description: "Age of the oldest pending withdrawal (0 without any).");
        _meter.CreateObservableGauge(WithdrawalsThresholdName, () => new Measurement<double>(_options.WithdrawalStuckAfter.TotalSeconds),
            unit: "s", description: "Sagas:Monitoring:WithdrawalStuckAfter.");
    }

    /// <summary>The latest count; <see langword="null"/> before the first.</summary>
    public PendingSagaStatistics? Latest => Volatile.Read(ref _snapshot)?.Statistics;

    /// <summary>Counts the pending sagas now and keeps the result for the gauges.</summary>
    public async Task<PendingSagaStatistics> RefreshAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        // Shard by shard, summed: the gauges and alerts are about Wallet as a whole.
        var statistics = PendingSagaStatistics.None;
        foreach (var shard in _scopes.Shards())
        {
            await using var scope = _scopes.CreateShardScope(shard);
            var reader = scope.ServiceProvider.GetRequiredService<IPendingSagaStatisticsReader>();
            statistics = Sum(statistics, await reader
                .ReadAsync(now - _options.TopUpStuckAfter, now - _options.WithdrawalStuckAfter, cancellationToken)
                .ConfigureAwait(false));
        }

        var previous = Interlocked.Exchange(ref _snapshot, new Snapshot(statistics, now))?.Statistics;
        if (statistics.TopUpsStuck > 0 && statistics.TopUpsStuck != previous?.TopUpsStuck)
        {
            LogTopUpsStuck(_logger, statistics.TopUpsStuck, _options.TopUpStuckAfter);
        }

        if (statistics.WithdrawalsStuck > 0 && statistics.WithdrawalsStuck != previous?.WithdrawalsStuck)
        {
            LogWithdrawalsStuck(_logger, statistics.WithdrawalsStuck, _options.WithdrawalStuckAfter);
        }

        return statistics;
    }

    private static PendingSagaStatistics Sum(PendingSagaStatistics a, PendingSagaStatistics b) => new(
        a.TopUpsPending + b.TopUpsPending,
        a.TopUpsStuck + b.TopUpsStuck,
        Oldest(a.OldestTopUpRequestedAt, b.OldestTopUpRequestedAt),
        a.WithdrawalsPending + b.WithdrawalsPending,
        a.WithdrawalsStuck + b.WithdrawalsStuck,
        Oldest(a.OldestWithdrawalRequestedAt, b.OldestWithdrawalRequestedAt));

    private static DateTime? Oldest(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a < b ? a : b;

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

    private IEnumerable<Measurement<int>> Observe(Func<PendingSagaStatistics, int> value)
    {
        var snapshot = Current();
        return snapshot is null ? [] : [new Measurement<int>(value(snapshot.Statistics))];
    }

    private IEnumerable<Measurement<double>> ObserveAge(Func<PendingSagaStatistics, DateTime?> oldest)
    {
        var snapshot = Current();
        if (snapshot is null)
        {
            return [];
        }

        // Aged to the moment of the export, not of the count.
        var since = oldest(snapshot.Statistics);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Stuck} top-up(s) pending longer than {StuckAfter}: the card gateway has not answered")]
    private static partial void LogTopUpsStuck(ILogger logger, int stuck, TimeSpan stuckAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Stuck} withdrawal(s) pending longer than {StuckAfter}: Payout has not answered; their holds stay open")]
    private static partial void LogWithdrawalsStuck(ILogger logger, int stuck, TimeSpan stuckAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Counting the pending top-ups and withdrawals failed; trying again after the interval")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    private sealed record Snapshot(PendingSagaStatistics Statistics, DateTime TakenAt);
}
