using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S1 of docs/design/11-postgres-sharding-plan.md: the two-leg transfer. <c>transfers</c> gets
    /// <c>via_clearing</c>, <c>credit_requested_on</c> and <c>credit_resends</c> and loses its foreign key to the
    /// recipient's wallet (which may live on another shard); <c>transfer_receipts</c> holds the recipient's side, on
    /// the recipient's shard. The completed transfers from before get their receipt (credited in one transaction), so
    /// every received transfer has one. Partial indexes keep the clearing reconciliation's sums to the rows that went
    /// through the clearing accounts.
    /// </summary>
    public partial class TwoLegTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_transfers_wallets_to_wallet_id",
                table: "transfers");

            migrationBuilder.AddColumn<DateTime>(
                name: "credit_requested_on",
                table: "transfers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "credit_resends",
                table: "transfers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "via_clearing",
                table: "transfers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "transfer_receipts",
                columns: table => new
                {
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sender_wallet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sender_customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_wallet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    via_clearing = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    refusal_reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    decided_on = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    vshard = table.Column<short>(type: "smallint", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transfer_receipts", x => x.transfer_id);
                });

            migrationBuilder.Sql(BackfillReceipts);

            migrationBuilder.CreateIndex(
                name: "IX_transfers_via_clearing",
                table: "transfers",
                columns: new[] { "status", "via_clearing" },
                filter: "via_clearing");

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_clearing",
                table: "ledger_entries",
                columns: new[] { "account", "amount_minor" },
                filter: "account = 'Clearing'");

            migrationBuilder.CreateIndex(
                name: "IX_transfer_receipts_recipient_wallet_id_decided_on",
                table: "transfer_receipts",
                columns: new[] { "recipient_wallet_id", "decided_on" });

            migrationBuilder.CreateIndex(
                name: "IX_transfer_receipts_via_clearing",
                table: "transfer_receipts",
                columns: new[] { "status", "via_clearing" },
                filter: "via_clearing");
        }

        // The receipt of every transfer completed before: credited in one transaction, on the recipient's virtual shard.
        internal const string BackfillReceipts = """
            INSERT INTO transfer_receipts (transfer_id, sender_wallet_id, sender_customer_id, recipient_wallet_id,
                recipient_customer_id, via_clearing, status, refusal_reason, decided_on, vshard, currency, amount_minor, version)
            SELECT id, from_wallet_id, sender_customer_id, to_wallet_id, recipient_customer_id, false, 'Credited', NULL,
                updated_on, wallet_vshard(recipient_customer_id), currency, amount_minor, 0
            FROM transfers
            WHERE status = 'Completed'
            ON CONFLICT (transfer_id) DO NOTHING;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transfer_receipts");

            migrationBuilder.DropIndex(
                name: "IX_transfers_via_clearing",
                table: "transfers");

            migrationBuilder.DropIndex(
                name: "IX_ledger_entries_clearing",
                table: "ledger_entries");

            migrationBuilder.DropColumn(
                name: "credit_requested_on",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "credit_resends",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "via_clearing",
                table: "transfers");

            migrationBuilder.AddForeignKey(
                name: "FK_transfers_wallets_to_wallet_id",
                table: "transfers",
                column: "to_wallet_id",
                principalTable: "wallets",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
