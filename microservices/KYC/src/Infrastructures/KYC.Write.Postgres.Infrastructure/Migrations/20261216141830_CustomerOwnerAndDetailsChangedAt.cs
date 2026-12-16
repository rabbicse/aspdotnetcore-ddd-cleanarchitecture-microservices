using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Write.Postgres.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerOwnerAndDetailsChangedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DetailsChangedAt",
                table: "Customer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "Customer",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customer_OwnerId",
                table: "Customer",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Customer_OwnerId",
                table: "Customer");

            migrationBuilder.DropColumn(
                name: "DetailsChangedAt",
                table: "Customer");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Customer");
        }
    }
}
