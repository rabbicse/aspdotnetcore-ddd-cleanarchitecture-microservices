using ClickHouse.Client.ADO;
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
/// <para>
/// On a <c>Replicated</c> database (the ha overlay: <c>devops/clickhouse/analytics-init.sh</c> creates it on every
/// replica before KYC starts) the table is a <c>ReplicatedReplacingMergeTree</c> with the server's default path, and
/// the DDL reaches the other replica through the database's log. A plain <c>ReplacingMergeTree</c> there would keep
/// separate rows on each replica. A retried insert sends the same rows in one block, which a replicated table
/// recognises by its checksum and skips (insert deduplication), so a retry adds no copy even before a merge.
/// </para>
/// </remarks>
public sealed class ClickHouseSchema(ClickHouseConnectionFactory connections) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile bool _created;

    public string CreateDatabaseSql => $"CREATE DATABASE IF NOT EXISTS {connections.Database}";

    public string CreateTableSql => CreateTableSqlFor(replicated: false);

    /// <summary>The table's DDL: <c>ReplicatedReplacingMergeTree</c> in a <c>Replicated</c> database.</summary>
    public string CreateTableSqlFor(bool replicated) => $"""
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
        ENGINE = {(replicated ? "ReplicatedReplacingMergeTree" : "ReplacingMergeTree")}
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

            bool replicated;
            using (var server = connections.CreateForServer())
            {
                await server.ExecuteStatementAsync(CreateDatabaseSql);
                replicated = await IsReplicatedAsync(server);
            }

            using (var database = connections.Create())
            {
                await database.ExecuteStatementAsync(CreateTableSqlFor(replicated));
            }

            _created = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<bool> IsReplicatedAsync(ClickHouseConnection server)
    {
        using var command = server.CreateCommand();
        command.CommandText = "SELECT engine FROM system.databases WHERE name = {db:String}";
        command.AddParameter("db", connections.Database);
        return await command.ExecuteScalarAsync() is "Replicated";
    }

    public void Dispose() => _lock.Dispose();
}
