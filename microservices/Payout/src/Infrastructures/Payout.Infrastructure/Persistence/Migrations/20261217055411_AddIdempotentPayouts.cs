using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Payout.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIdempotentPayouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "fake_bank");

            migrationBuilder.AddColumn<bool>(
                name: "outcome_unknown",
                table: "payouts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Pending payouts whose last attempt has no definitive answer (it timed out, failed unexpectedly, or its
            // processor died mid-call) may have been paid: ask the bank again instead of failing them.
            migrationBuilder.Sql(
                "UPDATE payouts SET outcome_unknown = TRUE " +
                "WHERE status = 'Pending' AND attempts > 0 AND (last_error IS NULL OR last_error IN ('timeout', 'error'));");

            migrationBuilder.CreateTable(
                name: "payments",
                schema: "fake_bank",
                columns: table => new
                {
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    calls = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    bank_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    first_call_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    answered_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payments", x => x.idempotency_key);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payments",
                schema: "fake_bank");

            migrationBuilder.DropColumn(
                name: "outcome_unknown",
                table: "payouts");
        }
    }
}
