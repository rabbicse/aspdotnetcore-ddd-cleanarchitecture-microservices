using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Screening.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneCheckPerCustomerDetailsVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_screening_checks_customer_id_screened_on_utc",
                table: "screening_checks");

            // Before this rule a version could be screened twice (KYC publishing one change under two event ids).
            // Keep the first check of each (customer, version); the later ones repeated it.
            migrationBuilder.Sql("""
                DELETE FROM screening_checks AS later
                USING screening_checks AS earlier
                WHERE later.customer_id IS NOT NULL
                  AND later.customer_id = earlier.customer_id
                  AND later.requested_on_utc = earlier.requested_on_utc
                  AND (later.screened_on_utc, later.id) > (earlier.screened_on_utc, earlier.id);
                """);

            migrationBuilder.CreateIndex(
                name: "ux_screening_checks_customer_id_requested_on_utc",
                table: "screening_checks",
                columns: new[] { "customer_id", "requested_on_utc" },
                unique: true,
                filter: "customer_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_screening_checks_customer_id_requested_on_utc",
                table: "screening_checks");

            migrationBuilder.CreateIndex(
                name: "ix_screening_checks_customer_id_screened_on_utc",
                table: "screening_checks",
                columns: new[] { "customer_id", "screened_on_utc" });
        }
    }
}
