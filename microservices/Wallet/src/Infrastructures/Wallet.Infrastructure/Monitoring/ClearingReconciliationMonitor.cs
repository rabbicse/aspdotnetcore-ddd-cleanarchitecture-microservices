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
/// Wallet.Worker's reconciliation of the clearing accounts (docs/design/11-postgres-sharding-plan.md, section 4): every
/// <c>Sagas:Monitoring:Interval</c>, shard by shard, it reads the clearing balance and what the transfers and receipts
/// say it should be (<see cref="ClearingStatistics"/>) and reports both through gauges tagged <c>shard</c>, with the
/// settling transfers and the ones settling longer than <c>Sagas:Monitoring:TransferSettlingStuckAfter</c>. Alerts
/// <c>WalletClearingMismatch</c> and <c>TransfersStuckSettling</c> watch them
/// (devops/observability/alerts/wallet-sharding.rules.yml).
/// </summary>
/// <remarks>
/// <para>It only reports. A mismatch is a lost, doubled or hand-edited clearing line: a person looks; nothing posts a
/// correction on its own. A stuck transfer is asked for again by <c>TransferCreditResendService</c>, never reversed.</para>
/// <para>The gauges report the last reading, never touch the database, and go stale (no measurement) when the reading
/// is older than <see cref="PendingSagaMonitor.StaleAfterIntervals"/> intervals. Every worker replica reports the
/// same numbers: aggregate with <c>max</c> by <c>shard</c>.</para>
/// </remarks>
public sealed partial class ClearingReconciliationMonitor : BackgroundService
{
    public const string BalanceName = "wallet.clearing.balance";
    public const string ExpectedName = "wallet.clearing.expected";
    public const string MismatchName = "wallet.clearing.mismatch";
    public const string SettlingName = "wallet.transfers.settling.count";
    public const string StuckName = "wallet.transfers.settling.stuck.count";
    public const string OldestAgeName = "wallet.transfers.settling.oldest.age";
    public const string ThresholdName = "wallet.transfers.settling.stuck.threshold";

    private readonly IServiceScopeFactory _scopes;
    private readonly SagaMonitoringOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClearingReconciliationMonitor> _logger;
    private readonly Meter _meter;
    private Snapshot? _snapshot;

    public ClearingReconciliationMonitor(
        IServiceScopeFactory scopes,
        IOptions<SagaOptions> options,
        IMeterFactory meterFactory,
        TimeProvider timeProvider,
        ILogger<ClearingReconciliationMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(meterFactory);
        _scopes = scopes;
        _options = options.Value.Monitoring;
        _timeProvider = timeProvider;
        _logger = logger;

        _meter = meterFactory.Create(ObservabilityExtensions.MeterName);
        _meter.CreateObservableGauge(BalanceName, () => Observe(statistics => statistics.Balance),
            unit: "{minor_unit}", description: "The shard's clearing account balance (sum of its Clearing ledger lines).");
        _meter.CreateObservableGauge(ExpectedName, () => Observe(statistics => statistics.Expected),
            unit: "{minor_unit}", description: "What the shard's transfers and receipts say its clearing balance should be.");
        _meter.CreateObservableGauge(MismatchName, () => Observe(statistics => statistics.Mismatch),
            unit: "{minor_unit}", description: "Clearing balance minus expected: zero unless a clearing line was lost, doubled or edited.");
        _meter.CreateObservableGauge(SettlingName, () => Observe(statistics => statistics.Settling),
            unit: "{transfer}", description: "Transfers settling in two legs: debited, the credit leg not answered yet.");
        _meter.CreateObservableGauge(StuckName, () => Observe(statistics => statistics.Stuck),
            unit: "{transfer}", description: "Transfers settling longer than Sagas:Monitoring:TransferSettlingStuckAfter.");
        _meter.CreateObservableGauge(OldestAgeName, ObserveOldestAge,
            unit: "s", description: "Age of the shard's oldest settling transfer (0 without any).");
        _meter.CreateObservableGauge(ThresholdName, () => new Measurement<double>(_options.TransferSettlingStuckAfter.TotalSeconds),
            unit: "s", description: "Sagas:Monitoring:TransferSettlingStuckAfter.");
    }

    /// <summary>The latest reading per shard; <see langword="null"/> before the first.</summary>
    public IReadOnlyDictionary<string, ClearingStatistics>? Latest => Volatile.Read(ref _snapshot)?.Shards;

    /// <summary>Reads every shard now and keeps the result for the gauges.</summary>
    public async Task<IReadOnlyDictionary<string, ClearingStatistics>> RefreshAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var shards = new Dictionary<string, ClearingStatistics>(StringComparer.Ordinal);
        foreach (var shard in _scopes.Shards())
        {
            await using var scope = _scopes.CreateShardScope(shard);
            var statistics = await scope.ServiceProvider.GetRequiredService<IClearingReconciliationReader>()
                .ReadAsync(now - _options.TransferSettlingStuckAfter, cancellationToken)
                .ConfigureAwait(false);
            shards[shard.Name] = statistics;

            var previous = Latest?.GetValueOrDefault(shard.Name);
            if (statistics.Mismatch != 0 && statistics.Mismatch != previous?.Mismatch)
            {
                LogMismatch(_logger, shard.Name, statistics.Balance, statistics.Expected);
            }

            if (statistics.Stuck > 0 && statistics.Stuck != previous?.Stuck)
            {
                LogStuck(_logger, shard.Name, statistics.Stuck, _options.TransferSettlingStuckAfter);
            }
        }

        Volatile.Write(ref _snapshot, new Snapshot(shards, now));
        return shards;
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
#pragma warning disable CA1031 // A failed reading must not stop the next one (a shard restarting, say).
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

    private IEnumerable<Measurement<long>> Observe(Func<ClearingStatistics, long> value) =>
        Current() is { } snapshot
            ? snapshot.Shards.Select(shard => new Measurement<long>(value(shard.Value), new KeyValuePair<string, object?>("shard", shard.Key)))
            : [];

    private IEnumerable<Measurement<double>> ObserveOldestAge()
    {
        if (Current() is not { } snapshot)
        {
            return [];
        }

        // Aged to the moment of the export, not of the reading.
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return snapshot.Shards.Select(shard => new Measurement<double>(
            shard.Value.OldestSettlingSince is { } since ? Math.Max((now - since).TotalSeconds, 0) : 0,
            new KeyValuePair<string, object?>("shard", shard.Key)));
    }

    private Snapshot? Current()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null)
        {
            return null;
        }

        var age = _timeProvider.GetUtcNow().UtcDateTime - snapshot.TakenAt;
        return age > _options.Interval * PendingSagaMonitor.StaleAfterIntervals ? null : snapshot;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Shard {Shard}: the clearing balance is {Balance} but the transfers and receipts say {Expected}")]
    private static partial void LogMismatch(ILogger logger, string shard, long balance, long expected);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Shard {Shard}: {Stuck} transfer(s) settling longer than {StuckAfter}: the credit leg has not answered")]
    private static partial void LogStuck(ILogger logger, string shard, int stuck, TimeSpan stuckAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the clearing accounts failed; trying again after the interval")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    private sealed record Snapshot(IReadOnlyDictionary<string, ClearingStatistics> Shards, DateTime TakenAt);
}
