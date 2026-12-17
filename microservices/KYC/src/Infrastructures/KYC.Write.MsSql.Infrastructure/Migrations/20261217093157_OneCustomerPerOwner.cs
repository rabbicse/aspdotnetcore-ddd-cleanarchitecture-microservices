using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Write.MsSql.Infrastructure.Migrations
{
    /// <summary>
    /// One customer per user as a database guarantee: replaces the plain owner index with a unique index on the owner of
    /// the customers that are not deleted (deleted customers keep their owner; the user may register again).
    /// </summary>
    /// <remarks>
    /// Existing duplicates (an owner with two live customers, possible before this migration when two registrations
    /// raced) are not changed: the migration stops first with an error that says so, and nothing of it is applied.
    /// Resolve them by hand (soft delete all but one, see docs/review-findings.md item 11), then migrate again.
    /// </remarks>
    public partial class OneCustomerPerOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Refuse, with a clear message, rather than fail on the index or change customers (see the remarks).
            migrationBuilder.Sql("""
                DECLARE @duplicated int = (
                    SELECT COUNT(*) FROM (
                        SELECT 1 AS owner FROM [Customer]
                        WHERE [OwnerId] IS NOT NULL AND [IsDeleted] = 0
                        GROUP BY [OwnerId] HAVING COUNT(*) > 1) AS owners);
                IF @duplicated > 0
                BEGIN
                    DECLARE @message nvarchar(400) = CONCAT(N'OneCustomerPerOwner: ', @duplicated,
                        N' owner(s) have more than one customer that is not deleted; soft delete all but one of each (docs/review-findings.md, item 11), then migrate again.');
                    THROW 50001, @message, 1;
                END
                """);

            migrationBuilder.DropIndex(
                name: "IX_Customer_OwnerId",
                table: "Customer");

            migrationBuilder.CreateIndex(
                name: "UX_Customer_OwnerId_Live",
                table: "Customer",
                column: "OwnerId",
                unique: true,
                filter: "[OwnerId] IS NOT NULL AND [IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Customer_OwnerId_Live",
                table: "Customer");

            migrationBuilder.CreateIndex(
                name: "IX_Customer_OwnerId",
                table: "Customer",
                column: "OwnerId");
        }
    }
}
