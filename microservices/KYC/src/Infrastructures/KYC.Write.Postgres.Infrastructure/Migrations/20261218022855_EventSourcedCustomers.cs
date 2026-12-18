using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Write.Postgres.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EventSourcedCustomers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The customers now live in their event store streams (ADR 0006). The tables are kept, renamed, for the
            // one-off import (LegacyCustomerImport) and as the way back; a later migration drops them.
            migrationBuilder.RenameTable(
                name: "CustomerDocument",
                newName: "legacy_customer_documents");

            migrationBuilder.RenameTable(
                name: "Customer",
                newName: "legacy_customers");

            migrationBuilder.CreateTable(
                name: "event_subscription_checkpoints",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: false),
                    commit_position = table.Column<long>(type: "bigint", nullable: true),
                    prepare_position = table.Column<long>(type: "bigint", nullable: true),
                    lease_owner = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: true),
                    lease_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_on = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_subscription_checkpoints", x => x.name);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "event_subscription_checkpoints");

            migrationBuilder.RenameTable(
                name: "legacy_customers",
                newName: "Customer");

            migrationBuilder.RenameTable(
                name: "legacy_customer_documents",
                newName: "CustomerDocument");
        }
    }
}
