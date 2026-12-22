using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerLifecycleAndVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "withdrawals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Every wallet that exists today belongs to a verified customer: it starts Active (the enum's name, as
            // HasConversion<string> stores it). EF's generated default "" would not parse back into WalletStatus.
            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "wallets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Active");

            migrationBuilder.AddColumn<DateTime>(
                name: "status_as_of",
                table: "wallets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "status_changed_on",
                table: "wallets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_reason",
                table: "wallets",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "verified_customers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "transfers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "charge_resends",
                table: "top_ups",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "charge_resent_on",
                table: "top_ups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "top_ups",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "version",
                table: "withdrawals");

            migrationBuilder.DropColumn(
                name: "status",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "status_as_of",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "status_changed_on",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "status_reason",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "version",
                table: "verified_customers");

            migrationBuilder.DropColumn(
                name: "version",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "charge_resends",
                table: "top_ups");

            migrationBuilder.DropColumn(
                name: "charge_resent_on",
                table: "top_ups");

            migrationBuilder.DropColumn(
                name: "version",
                table: "top_ups");
        }
    }
}
