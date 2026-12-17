using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Accounting.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_accounts", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    Consumer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProcessedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbox_messages", x => new { x.EventId, x.Consumer });
                });

            migrationBuilder.CreateTable(
                name: "journal_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_event = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    source_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    effective_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    posted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    reverses_entry_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journal_entries", x => x.id);
                    table.CheckConstraint("ck_journal_entries_amount", "amount > 0");
                    table.ForeignKey(
                        name: "FK_journal_entries_journal_entries_reverses_entry_id",
                        column: x => x.reverses_entry_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payout_outcomes",
                columns: table => new
                {
                    withdrawal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payout_id = table.Column<Guid>(type: "uuid", nullable: false),
                    succeeded = table.Column<bool>(type: "boolean", nullable: false),
                    reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payout_outcomes", x => x.withdrawal_id);
                });

            migrationBuilder.CreateTable(
                name: "wallet_balance_reports",
                columns: table => new
                {
                    top_up_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wallet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    balance = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    as_of = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_balance_reports", x => x.top_up_id);
                });

            migrationBuilder.CreateTable(
                name: "journal_lines",
                columns: table => new
                {
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    side = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    wallet_id = table.Column<Guid>(type: "uuid", nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    effective_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journal_lines", x => new { x.entry_id, x.line_number });
                    table.CheckConstraint("ck_journal_lines_amount", "amount > 0");
                    table.CheckConstraint("ck_journal_lines_side", "side IN ('Debit', 'Credit')");
                    table.ForeignKey(
                        name: "FK_journal_lines_accounts_account_code",
                        column: x => x.account_code,
                        principalTable: "accounts",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_journal_lines_journal_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "accounts",
                columns: new[] { "code", "description", "name", "number", "type" },
                values: new object[,]
                {
                    { "bank-settlement", "The settlement account at the bank; confirmed payouts are paid from it.", "Bank settlement", 1200, "Asset" },
                    { "card-clearing", "Due from the card gateway for approved top-ups, until it settles to the bank.", "Card clearing", 1100, "Asset" },
                    { "customer-holds", "Owed to customers but on hold: transfers in screening, withdrawals waiting for the bank.", "Customer holds", 2110, "Liability" },
                    { "customer-wallets", "Owed to customers: the available balances of all wallets.", "Customer wallets", 2100, "Liability" },
                    { "payout-clearing", "Withdrawals Wallet has captured against payouts the bank has confirmed; zero when both sides agree.", "Payout clearing", 2200, "Liability" }
                });

            migrationBuilder.CreateIndex(
                name: "ux_accounts_number",
                table: "accounts",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_ProcessedOnUtc",
                table: "inbox_messages",
                column: "ProcessedOnUtc");

            migrationBuilder.CreateIndex(
                name: "ix_journal_entries_effective_at",
                table: "journal_entries",
                column: "effective_at");

            migrationBuilder.CreateIndex(
                name: "IX_journal_entries_reverses_entry_id",
                table: "journal_entries",
                column: "reverses_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_entries_source_id",
                table: "journal_entries",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "ux_journal_entries_business_key",
                table: "journal_entries",
                columns: new[] { "kind", "source_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_account_effective_at",
                table: "journal_lines",
                columns: new[] { "account_code", "effective_at" });

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_account_source",
                table: "journal_lines",
                columns: new[] { "account_code", "source_id" });

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_wallet_effective_at",
                table: "journal_lines",
                columns: new[] { "wallet_id", "effective_at" });

            migrationBuilder.CreateIndex(
                name: "ix_wallet_balance_reports_wallet_as_of",
                table: "wallet_balance_reports",
                columns: new[] { "wallet_id", "as_of" });

            // The ledger's own guards: append-only tables and balanced entries (see LedgerGuards).
            if (migrationBuilder.IsNpgsql())
            {
                migrationBuilder.Sql(LedgerGuards.CreateFunctions);
                migrationBuilder.Sql(LedgerGuards.CreateTriggers());
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.IsNpgsql())
            {
                migrationBuilder.Sql(LedgerGuards.DropTriggers());
                migrationBuilder.Sql(LedgerGuards.DropFunctions);
            }

            migrationBuilder.DropTable(
                name: "inbox_messages");

            migrationBuilder.DropTable(
                name: "journal_lines");

            migrationBuilder.DropTable(
                name: "payout_outcomes");

            migrationBuilder.DropTable(
                name: "wallet_balance_reports");

            migrationBuilder.DropTable(
                name: "accounts");

            migrationBuilder.DropTable(
                name: "journal_entries");
        }
    }
}
