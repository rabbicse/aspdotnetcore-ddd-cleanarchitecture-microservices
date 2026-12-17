using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Write.MsSql.Infrastructure.Migrations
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
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "Customer",
                type: "nvarchar(200)",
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
