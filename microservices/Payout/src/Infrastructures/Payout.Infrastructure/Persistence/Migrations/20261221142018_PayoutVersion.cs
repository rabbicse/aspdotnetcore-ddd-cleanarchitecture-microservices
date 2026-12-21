using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Payout.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayoutVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "payouts",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "version",
                table: "payouts");
        }
    }
}
