using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounting.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExclusiveOutcomeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // One outcome per transfer or withdrawal, enforced by the database. This fails on a ledger that already
            // holds both outcomes for one source id (possible before, when two consumers raced). Check first:
            //   SELECT source_id FROM journal_entries
            //   WHERE kind IN ('transfer-completed', 'transfer-released', 'withdrawal-completed', 'withdrawal-released')
            //   GROUP BY source_id, kind LIKE 'transfer-%' HAVING count(*) > 1;
            // A row back means the ledger already holds a contradiction. A reversal does not clear it (the reversed entry
            // stays, append only), so decide by hand before deploying; a fresh database has none.
            migrationBuilder.CreateIndex(
                name: "ux_journal_entries_transfer_outcome",
                table: "journal_entries",
                column: "source_id",
                unique: true,
                filter: "kind IN ('transfer-completed', 'transfer-released')");

            migrationBuilder.CreateIndex(
                name: "ux_journal_entries_withdrawal_outcome",
                table: "journal_entries",
                column: "source_id",
                unique: true,
                filter: "kind IN ('withdrawal-completed', 'withdrawal-released')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_journal_entries_transfer_outcome",
                table: "journal_entries");

            migrationBuilder.DropIndex(
                name: "ux_journal_entries_withdrawal_outcome",
                table: "journal_entries");
        }
    }
}
