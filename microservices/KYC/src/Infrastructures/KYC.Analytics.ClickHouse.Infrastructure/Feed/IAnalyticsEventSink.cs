namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>Where <see cref="AnalyticsEventWriter"/> writes its batches (ClickHouse in production).</summary>
public interface IAnalyticsEventSink
{
    Task InsertAsync(IReadOnlyCollection<KycEventRow> rows, CancellationToken cancellationToken);
}
