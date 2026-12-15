using ClickHouse.Client.Utility;

namespace KYC.Analytics.ClickHouse.Infrastructure.Storage;

/// <summary>
/// Creates the analytics database and fact table if they do not exist. Idempotent; runs once per process, on the
/// first write or query (a failure is retried on the next use, so the API starts even when ClickHouse is down).
/// </summary>
/// <remarks>
/// <c>ReplacingMergeTree</c> ordered by <c>(customer_id, occurred_on, event_id)</c>: a redelivered event has the same
/// sorting key, so merges keep one copy, and queries read with <c>FINAL</c> to see the de-duplicated result before a
/// merge. Partitions are monthly. The table deliberately has no personal-data columns (see <c>Feed.KycEventRow</c>).
/// </remarks>
public sealed class ClickHouseSchema(ClickHouseConnectionFactory connections) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile bool _created;

    public string CreateDatabaseSql => $"CREATE DATABASE IF NOT EXISTS {connections.Database}";

    public string CreateTableSql => $"""
        CREATE TABLE IF NOT EXISTS {connections.QualifiedTableName}
        (
            event_id    UUID,
            customer_id UUID,
            event_type  LowCardinality(String),
            status      LowCardinality(String),
            country     LowCardinality(String),
            age_band    LowCardinality(String),
            occurred_on DateTime64(3, 'UTC')
        )
        ENGINE = ReplacingMergeTree
        PARTITION BY toYYYYMM(occurred_on)
        ORDER BY (customer_id, occurred_on, event_id)
        """;

    public async Task EnsureCreatedAsync(CancellationToken cancellationToken)
    {
        if (_created)
        {
            return;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_created)
            {
                return;
            }

            using (var server = connections.CreateForServer())
            {
                await server.ExecuteStatementAsync(CreateDatabaseSql);
            }

            using (var database = connections.Create())
            {
                await database.ExecuteStatementAsync(CreateTableSql);
            }

            _created = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();
}
