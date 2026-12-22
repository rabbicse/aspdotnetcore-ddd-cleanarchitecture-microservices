using KYC.Analytics.ClickHouse.Infrastructure.Storage;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class ClickHouseSchemaTests
{
    private static ClickHouseSchema Schema() =>
        new(new ClickHouseConnectionFactory("Host=clickhouse;Port=8123;Username=kyc;Password=x;Database=kyc"));

    [Fact]
    public void A_single_server_gets_a_replacing_merge_tree()
    {
        using var schema = Schema();

        Assert.Contains("ENGINE = ReplacingMergeTree\n", schema.CreateTableSql.ReplaceLineEndings("\n"));
        Assert.Equal(schema.CreateTableSql, schema.CreateTableSqlFor(replicated: false));
    }

    [Fact]
    public void A_replicated_database_gets_a_replicated_table_with_the_same_key()
    {
        using var schema = Schema();

        var replicated = schema.CreateTableSqlFor(replicated: true).ReplaceLineEndings("\n");

        // No path arguments: the server's default (/clickhouse/tables/{uuid}/{shard}, {replica}) is the same on every replica.
        Assert.Contains("ENGINE = ReplicatedReplacingMergeTree\n", replicated);
        Assert.Contains("ORDER BY (customer_id, occurred_on, event_id)", replicated);
        Assert.Equal(
            schema.CreateTableSql.ReplaceLineEndings("\n"),
            replicated.Replace("ReplicatedReplacingMergeTree", "ReplacingMergeTree"));
    }
}
