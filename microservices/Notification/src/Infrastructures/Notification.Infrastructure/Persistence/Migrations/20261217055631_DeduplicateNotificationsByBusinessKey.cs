using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeduplicateNotificationsByBusinessKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_notifications_SourceEventId_CustomerId_Template",
                table: "notifications");

            migrationBuilder.AddColumn<string>(
                name: "DeduplicationKey",
                table: "notifications",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            // Rows from before the business key: their facts' ids were never stored, so they keep the old identity
            // (event, customer, template) in a form no new key takes ("{Template}:event:...").
            migrationBuilder.Sql("""
                UPDATE notifications
                SET "DeduplicationKey" = "Template" || ':event:' || "SourceEventId"::text || ':' || "CustomerId"::text
                WHERE "DeduplicationKey" = '';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_notifications_DeduplicationKey",
                table: "notifications",
                column: "DeduplicationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_notifications_SourceEventId",
                table: "notifications",
                column: "SourceEventId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_notifications_DeduplicationKey",
                table: "notifications");

            migrationBuilder.DropIndex(
                name: "IX_notifications_SourceEventId",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "DeduplicationKey",
                table: "notifications");

            migrationBuilder.CreateIndex(
                name: "IX_notifications_SourceEventId_CustomerId_Template",
                table: "notifications",
                columns: new[] { "SourceEventId", "CustomerId", "Template" },
                unique: true);
        }
    }
}
