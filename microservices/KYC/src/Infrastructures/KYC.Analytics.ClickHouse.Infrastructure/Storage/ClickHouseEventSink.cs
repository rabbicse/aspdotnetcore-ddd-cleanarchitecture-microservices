using ClickHouse.Client.Copy;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;

namespace KYC.Analytics.ClickHouse.Infrastructure.Storage;

/// <summary>Writes batches of fact rows to ClickHouse with a bulk insert (one HTTP request per batch).</summary>
public sealed class ClickHouseEventSink(ClickHouseConnectionFactory connections, ClickHouseSchema schema) : IAnalyticsEventSink
{
    private static readonly string[] Columns =
        ["event_id", "customer_id", "event_type", "status", "country", "age_band", "occurred_on"];

    public async Task InsertAsync(IReadOnlyCollection<KycEventRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await schema.EnsureCreatedAsync(cancellationToken);

        using var connection = connections.Create();
        using var bulkCopy = new ClickHouseBulkCopy(connection)
        {
            DestinationTableName = connections.QualifiedTableName,
            ColumnNames = Columns,
            BatchSize = Math.Max(rows.Count, 1),
            MaxDegreeOfParallelism = 1,
        };

        await bulkCopy.InitAsync();
        await bulkCopy.WriteToServerAsync(rows.Select(ToValues), cancellationToken);
    }

    private static object[] ToValues(KycEventRow row) =>
    [
        row.EventId,
        row.CustomerId,
        row.EventType,
        row.Status,
        row.Country,
        row.AgeBand,
        row.OccurredOn,
    ];
}
