using System.Diagnostics.Metrics;
using Wallet.Infrastructure.Observability;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// Read-your-writes metrics on the <c>Wallet</c> meter: <c>wallet.read_consistency.fallbacks</c> counts the GETs that
/// read from the primary because the standby had not replayed their position in time (<c>reason=timeout</c>) or the
/// wait failed (<c>reason=error</c>); <c>wallet.read_consistency.wait.duration</c> is how long the waits took, by
/// <c>outcome</c>. A rising fallback rate means the standby lags (or is down) and the primary carries the reads.
/// <c>wallet.read_consistency.standby_misses</c> counts the single-row reads the standby did not have, asked again on
/// the primary (<see cref="StandbyMissFallback"/>), by <c>found</c>: <c>true</c> when the primary had the row (the
/// standby was behind), <c>false</c> for a real 404.
/// </summary>
public sealed class ReadConsistencyMetrics
{
    public const string FallbacksName = "wallet.read_consistency.fallbacks";
    public const string WaitDurationName = "wallet.read_consistency.wait.duration";
    public const string StandbyMissesName = "wallet.read_consistency.standby_misses";

    private readonly Counter<long> _fallbacks;
    private readonly Histogram<double> _waits;
    private readonly Counter<long> _misses;

    public ReadConsistencyMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        var meter = meterFactory.Create(ObservabilityExtensions.MeterName);
        _fallbacks = meter.CreateCounter<long>(FallbacksName, unit: "{request}",
            description: "Reads sent to the primary because the standby had not replayed X-Read-After in time.");
        _waits = meter.CreateHistogram<double>(WaitDurationName, unit: "s",
            description: "Time spent in WAIT FOR LSN on the standby before a read.");
        _misses = meter.CreateCounter<long>(StandbyMissesName, unit: "{request}",
            description: "Single-row reads the standby did not have, asked again on the primary; found=true: the standby was behind.");
    }

    public void Waited(string outcome, TimeSpan elapsed) =>
        _waits.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("outcome", outcome));

    public void FellBack(string reason) => _fallbacks.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void StandbyMissed(bool foundOnPrimary) =>
        _misses.Add(1, new KeyValuePair<string, object?>("found", foundOnPrimary ? "true" : "false"));
}
