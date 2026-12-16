using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.BackgroundJobs.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_jobs_kind_idempotency_key",
                schema: "jobs",
                table: "jobs");

            migrationBuilder.AddColumn<string>(
                name: "owner",
                schema: "jobs",
                table: "jobs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "ux_jobs_kind_owner_idempotency_key",
                schema: "jobs",
                table: "jobs",
                columns: new[] { "kind", "owner", "idempotency_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_jobs_kind_owner_idempotency_key",
                schema: "jobs",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "owner",
                schema: "jobs",
                table: "jobs");

            migrationBuilder.CreateIndex(
                name: "ux_jobs_kind_idempotency_key",
                schema: "jobs",
                table: "jobs",
                columns: new[] { "kind", "idempotency_key" },
                unique: true);
        }
    }
}
