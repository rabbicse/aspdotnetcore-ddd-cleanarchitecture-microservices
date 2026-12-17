using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Screening.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScreenedNameRetentionIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_screening_checks_name_retention",
                table: "screening_checks",
                column: "screened_on_utc",
                filter: "screened_name IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_screening_checks_name_retention",
                table: "screening_checks");
        }
    }
}
