using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Screening.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SanctionsListAndIdempotencyKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "match_score",
                table: "screening_checks",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "matched_sanctions_entry_id",
                table: "screening_checks",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "idempotency_keys",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status_code = table.Column<int>(type: "integer", nullable: true),
                    response_body = table.Column<string>(type: "text", nullable: true),
                    created_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    expires_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_idempotency_keys", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "sanctions_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    full_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    normalised_name = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    aliases = table.Column<string[]>(type: "text[]", nullable: false),
                    list_source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    program = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    added_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    removed_on_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sanctions_entries", x => x.id);
                });

            migrationBuilder.InsertData(
                table: "sanctions_entries",
                columns: new[] { "id", "added_on_utc", "aliases", "full_name", "is_active", "list_source", "normalised_name", "program", "removed_on_utc", "updated_on_utc", "version" },
                values: new object[,]
                {
                    { new Guid("0193d5a0-0000-7000-8000-000000000001"), new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), new string[0], "Ivan Sanctioned", true, "DEMO", "ivan sanctioned", "DEMO-FICTIONAL", null, new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), 1L },
                    { new Guid("0193d5a0-0000-7000-8000-000000000002"), new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), new string[0], "Olga Embargo", true, "DEMO", "olga embargo", "DEMO-FICTIONAL", null, new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), 1L },
                    { new Guid("0193d5a0-0000-7000-8000-000000000003"), new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), new string[0], "Boris Blacklist", true, "DEMO", "boris blacklist", "DEMO-FICTIONAL", null, new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), 1L },
                    { new Guid("0193d5a0-0000-7000-8000-000000000004"), new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), new string[0], "Mallory Watchlist", true, "DEMO", "mallory watchlist", "DEMO-FICTIONAL", null, new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), 1L },
                    { new Guid("0193d5a0-0000-7000-8000-000000000005"), new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), new[] { "Viktor Frozenassets" }, "Victor Frozen-Assets", true, "DEMO", "victor frozen assets", "DEMO-FICTIONAL", null, new DateTime(2026, 12, 17, 0, 0, 0, 0, DateTimeKind.Utc), 1L }
                });

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_keys_expires_on_utc",
                table: "idempotency_keys",
                column: "expires_on_utc");

            migrationBuilder.CreateIndex(
                name: "ix_sanctions_entries_normalised_name",
                table: "sanctions_entries",
                column: "normalised_name");

            // CDC: the publication Debezium reads (publication.autocreate.mode=disabled), owned with the tables it lists, so
            // it exists as soon as they do. The replication role screening_cdc (devops/postgres/init/02-services.sh) may
            // read these two tables only; where it does not exist (tests, a database without CDC) nothing is granted.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF NOT EXISTS (SELECT FROM pg_publication WHERE pubname = 'screening_cdc') THEN
                    CREATE PUBLICATION screening_cdc FOR TABLE sanctions_entries, screening_checks;
                  END IF;
                  IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'screening_cdc') THEN
                    GRANT SELECT ON sanctions_entries, screening_checks TO screening_cdc;
                  END IF;
                END
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP PUBLICATION IF EXISTS screening_cdc;");

            migrationBuilder.DropTable(
                name: "idempotency_keys");

            migrationBuilder.DropTable(
                name: "sanctions_entries");

            migrationBuilder.DropColumn(
                name: "match_score",
                table: "screening_checks");

            migrationBuilder.DropColumn(
                name: "matched_sanctions_entry_id",
                table: "screening_checks");
        }
    }
}
