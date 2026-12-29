using Microsoft.EntityFrameworkCore.Migrations;
using Wallet.Infrastructure.Sharding;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S3, resharding: the inbox gets the virtual shard of the message it records (so a move takes it along), and every
    /// shard gets the catalog tables (used on the legacy shard: the shard map's versions and acknowledgements, the old
    /// ids' virtual shards, the moves) and the fence, a row trigger on every table with a <c>vshard</c> column.
    /// </summary>
    public partial class Resharding : Migration
    {
        internal static readonly string[] FencedTables =
        [
            "verified_customers", "wallets", "holds", "ledger_entries", "transfers", "top_ups", "withdrawals", "idempotency_keys",
            "transfer_receipts", "inbox_messages",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "inbox_messages",
                type: "smallint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_vshard",
                table: "inbox_messages",
                column: "vshard");

            migrationBuilder.Sql(ShardCatalogSchema.Tables);
            migrationBuilder.Sql(ShardCatalogSchema.FenceFunction);
            foreach (var table in FencedTables)
            {
                migrationBuilder.Sql(ShardCatalogSchema.FenceTrigger(table));
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in FencedTables)
            {
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS wallet_reshard_fence ON {table};");
            }

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS wallet_reshard_fence();
                DROP TABLE IF EXISTS reshard_fences, reshard_marks, reshard_moves, legacy_ids, shard_map_acks, shard_maps;
                """);

            migrationBuilder.DropIndex(
                name: "IX_inbox_messages_vshard",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "inbox_messages");
        }
    }
}
