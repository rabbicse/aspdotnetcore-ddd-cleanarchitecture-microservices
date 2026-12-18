using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WalletHistoryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_withdrawals_wallet_id",
                table: "withdrawals");

            migrationBuilder.DropIndex(
                name: "IX_transfers_from_wallet_id",
                table: "transfers");

            migrationBuilder.DropIndex(
                name: "IX_transfers_to_wallet_id",
                table: "transfers");

            migrationBuilder.CreateIndex(
                name: "IX_withdrawals_wallet_id_created_on",
                table: "withdrawals",
                columns: new[] { "wallet_id", "created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_transfers_from_wallet_id_created_on",
                table: "transfers",
                columns: new[] { "from_wallet_id", "created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_transfers_to_wallet_id_created_on",
                table: "transfers",
                columns: new[] { "to_wallet_id", "created_on" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_withdrawals_wallet_id_created_on",
                table: "withdrawals");

            migrationBuilder.DropIndex(
                name: "IX_transfers_from_wallet_id_created_on",
                table: "transfers");

            migrationBuilder.DropIndex(
                name: "IX_transfers_to_wallet_id_created_on",
                table: "transfers");

            migrationBuilder.CreateIndex(
                name: "IX_withdrawals_wallet_id",
                table: "withdrawals",
                column: "wallet_id");

            migrationBuilder.CreateIndex(
                name: "IX_transfers_from_wallet_id",
                table: "transfers",
                column: "from_wallet_id");

            migrationBuilder.CreateIndex(
                name: "IX_transfers_to_wallet_id",
                table: "transfers",
                column: "to_wallet_id");
        }
    }
}
