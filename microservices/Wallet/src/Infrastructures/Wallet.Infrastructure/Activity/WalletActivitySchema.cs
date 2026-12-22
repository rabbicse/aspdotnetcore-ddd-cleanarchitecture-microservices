using System.Globalization;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// The feed's CQL schema. <c>scylla-init</c> applies the same statements from devops/scylla/wallet-activity.cql (a unit
/// test keeps the two equal); the integration tests apply these.
/// </summary>
/// <remarks>
/// <para><c>activity_by_wallet</c>: one partition per wallet and month (<see cref="Application.UseCases.Activity.ActivityMonth"/>),
/// rows newest first, then by event id. A month bucket bounds a partition (a busy merchant wallet adds rows forever; a
/// partition stays a month of them), and a page reads one partition at a time. The primary key is the event's id and
/// time, so the projection's writes are idempotent upserts. No TTL: the feed mirrors the ledger's history, which is
/// kept, so it is never older than the ledger by design (a TTL would make old pages disagree with it).</para>
/// <para><c>activity_months</c>: the months a wallet has rows in, newest first, so a page that crosses a month knows
/// where to go next without probing empty months. Written before the row, so a month is never missing.</para>
/// </remarks>
public static class WalletActivitySchema
{
    public static string CreateKeyspace(string keyspace, string datacenter, int replicationFactor) =>
        string.Create(CultureInfo.InvariantCulture,
            $"CREATE KEYSPACE IF NOT EXISTS {keyspace} WITH replication = {{'class': 'NetworkTopologyStrategy', '{datacenter}': {replicationFactor}}}");

    public static IReadOnlyList<string> CreateTables(string keyspace) =>
    [
        $"""
        CREATE TABLE IF NOT EXISTS {keyspace}.activity_by_wallet (
            wallet_id uuid,
            month int,
            occurred_at timestamp,
            event_id uuid,
            kind text,
            reference_id uuid,
            counterparty_wallet_id uuid,
            amount bigint,
            balance_change bigint,
            currency text,
            balance_after bigint,
            reason_code text,
            PRIMARY KEY ((wallet_id, month), occurred_at, event_id)
        ) WITH CLUSTERING ORDER BY (occurred_at DESC, event_id ASC)
        """,
        $"""
        CREATE TABLE IF NOT EXISTS {keyspace}.activity_months (
            wallet_id uuid,
            month int,
            PRIMARY KEY (wallet_id, month)
        ) WITH CLUSTERING ORDER BY (month DESC)
        """,
    ];
}
