using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Screening.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScreeningChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "screening_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    screened_name = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sender_customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recipient_customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<long>(type: "bigint", nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    source_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    screened_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    name_erased_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_screening_checks", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_screening_checks_customer_id_screened_on_utc",
                table: "screening_checks",
                columns: new[] { "customer_id", "screened_on_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_screening_checks_source_event_id",
                table: "screening_checks",
                column: "source_event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_screening_checks_transfer_id",
                table: "screening_checks",
                column: "transfer_id",
                unique: true,
                filter: "transfer_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "screening_checks");
        }
    }
}
