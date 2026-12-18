using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AsyncTopUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Top-ups are asynchronous now: every idempotency record is stored with its response. A record left in
            // flight by the old synchronous top-up (no response) would only ever answer "in progress"; drop it, so its
            // key is free again.
            migrationBuilder.Sql("DELETE FROM idempotency_keys WHERE response_status IS NULL;");

            migrationBuilder.DropColumn(
                name: "locked_until",
                table: "idempotency_keys");

            migrationBuilder.CreateTable(
                name: "top_ups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    wallet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    decline_reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    card_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_on = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_on = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_top_ups", x => x.id);
                    table.ForeignKey(
                        name: "FK_top_ups_wallets_wallet_id",
                        column: x => x.wallet_id,
                        principalTable: "wallets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_withdrawals_status_created_on",
                table: "withdrawals",
                columns: new[] { "status", "created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_transfers_status_created_on",
                table: "transfers",
                columns: new[] { "status", "created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_top_ups_status_created_on",
                table: "top_ups",
                columns: new[] { "status", "created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_top_ups_wallet_id",
                table: "top_ups",
                column: "wallet_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "top_ups");

            migrationBuilder.DropIndex(
                name: "IX_withdrawals_status_created_on",
                table: "withdrawals");

            migrationBuilder.DropIndex(
                name: "IX_transfers_status_created_on",
                table: "transfers");

            migrationBuilder.AddColumn<DateTime>(
                name: "locked_until",
                table: "idempotency_keys",
                type: "timestamp with time zone",
                nullable: true);
        }
    }
}
