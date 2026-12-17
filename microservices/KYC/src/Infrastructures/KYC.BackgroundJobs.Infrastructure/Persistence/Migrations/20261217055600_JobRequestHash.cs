using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.BackgroundJobs.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobRequestHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "request_hash",
                schema: "jobs",
                table: "jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_idempotency_keys",
                schema: "jobs",
                table: "jobs",
                column: "created_at",
                filter: "idempotency_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_jobs_idempotency_keys",
                schema: "jobs",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "request_hash",
                schema: "jobs",
                table: "jobs");
        }
    }
}
