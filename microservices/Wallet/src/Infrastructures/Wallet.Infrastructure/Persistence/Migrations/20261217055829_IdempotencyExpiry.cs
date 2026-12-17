using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IdempotencyExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ledger_entries_posting_id",
                table: "ledger_entries");

            migrationBuilder.AlterColumn<int>(
                name: "response_status",
                table: "idempotency_keys",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "response_body",
                table: "idempotency_keys",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<DateTime>(
                name: "expires_on",
                table: "idempotency_keys",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "locked_until",
                table: "idempotency_keys",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resource_id",
                table: "idempotency_keys",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "idempotency_keys",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Keys stored before this migration expire a day after they were stored (the default KeyLifetime).
            migrationBuilder.Sql("UPDATE idempotency_keys SET expires_on = created_on + interval '24 hours';");

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_posting_id_wallet_id",
                table: "ledger_entries",
                columns: new[] { "posting_id", "wallet_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_idempotency_keys_expires_on",
                table: "idempotency_keys",
                column: "expires_on");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ledger_entries_posting_id_wallet_id",
                table: "ledger_entries");

            migrationBuilder.DropIndex(
                name: "IX_idempotency_keys_expires_on",
                table: "idempotency_keys");

            migrationBuilder.DropColumn(
                name: "expires_on",
                table: "idempotency_keys");

            migrationBuilder.DropColumn(
                name: "locked_until",
                table: "idempotency_keys");

            migrationBuilder.DropColumn(
                name: "resource_id",
                table: "idempotency_keys");

            migrationBuilder.DropColumn(
                name: "version",
                table: "idempotency_keys");

            migrationBuilder.AlterColumn<int>(
                name: "response_status",
                table: "idempotency_keys",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "response_body",
                table: "idempotency_keys",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_posting_id",
                table: "ledger_entries",
                column: "posting_id");
        }
    }
}
