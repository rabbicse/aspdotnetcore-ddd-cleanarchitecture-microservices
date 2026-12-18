using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Payout.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The bank is reached through Kafka (the Partners service's fake bank): its memory, <c>fake_bank.payments</c>, moves
    /// to the partners database, and a payout records until when an attempt's answer is awaited (<c>answer_due_at</c>).
    /// Pending payouts carry over: one whose last attempt's outcome is unknown is asked again with the same key.
    /// </summary>
    public partial class BankOverKafka : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payments",
                schema: "fake_bank");

            migrationBuilder.Sql("DROP SCHEMA IF EXISTS fake_bank;");

            migrationBuilder.AddColumn<DateTime>(
                name: "answer_due_at",
                table: "payouts",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "answer_due_at",
                table: "payouts");

            migrationBuilder.EnsureSchema(
                name: "fake_bank");

            migrationBuilder.CreateTable(
                name: "payments",
                schema: "fake_bank",
                columns: table => new
                {
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    answered_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    bank_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    calls = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    first_call_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payments", x => x.idempotency_key);
                });
        }
    }
}
