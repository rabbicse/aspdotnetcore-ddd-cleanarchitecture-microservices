using System.Diagnostics.Metrics;
using Wallet.Infrastructure.Observability;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// The activity feed's metrics on the <c>Wallet</c> meter: <c>wallet.activity.entries.written</c> (rows upserted),
/// <c>wallet.activity.store.unavailable</c> (requests that found no replica in time: the API answered 503, the
/// projection waited) and <c>wallet.activity.projection.lag</c> (seconds from an event's <c>occurred-on</c> to its rows
/// being written: how far the feed trails the ledger).
/// </summary>
public sealed class WalletActivityMetrics
{
    public const string WrittenName = "wallet.activity.entries.written";
    public const string UnavailableName = "wallet.activity.store.unavailable";
    public const string LagName = "wallet.activity.projection.lag";

    private readonly Counter<long> _written;
    private readonly Counter<long> _unavailable;
    private readonly Histogram<double> _lag;

    public WalletActivityMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        var meter = meterFactory.Create(ObservabilityExtensions.MeterName);
        _written = meter.CreateCounter<long>(WrittenName, unit: "{entry}", description: "Activity feed rows upserted.");
        _unavailable = meter.CreateCounter<long>(UnavailableName, unit: "{request}",
            description: "Activity feed requests that found no ScyllaDB replica in time.");
        _lag = meter.CreateHistogram<double>(LagName, unit: "s",
            description: "Time from an event's occurred-on to its activity rows being written.");
    }

    public void Written(int entries) => _written.Add(entries);

    public void Unavailable() => _unavailable.Add(1);

    public void Projected(TimeSpan lag) => _lag.Record(Math.Max(0, lag.TotalSeconds));
}
