using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S0 of the sharding plan (docs/design/11-postgres-sharding-plan.md): a <c>vshard</c> column on every Wallet
    /// table, backfilled for the rows that exist. <c>wallet_vshard(uuid)</c> is the virtual shard function of
    /// <c>VirtualShard.Of</c> in SQL (xxHash64 of the UUID's 16 bytes, seed 0, mod 64; unsigned 64-bit arithmetic in
    /// <c>numeric</c>, xor in <c>bigint</c>); it stays for checks and for the resharding tool (S3). A row belongs to
    /// its customer's shard: holds and ledger lines to their wallet's, external ledger lines to their posting's wallet
    /// line, idempotency keys to what they created (else to the wallet their key is scoped to). New rows are stamped by
    /// the application, so the column default is dropped once the rows are filled.
    /// </summary>
    public partial class ShardReady : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "withdrawals",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "wallets",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "verified_customers",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "transfers",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "top_ups",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "ledger_entries",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "idempotency_keys",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "vshard",
                table: "holds",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.Sql(VirtualShardFunctions);
            migrationBuilder.Sql(Backfill);
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE {table} ALTER COLUMN vshard DROP DEFAULT;");
            }
        }

        internal static readonly string[] Tables =
        [
            "verified_customers", "wallets", "holds", "ledger_entries", "transfers", "top_ups", "withdrawals", "idempotency_keys",
        ];

        // xxHash64 (seed 0) of 16 bytes: h = P5 + 16; two 8-byte little-endian lanes, each k = rotl(lane * P2, 31) * P1,
        // h = rotl(h ^ k, 27) * P1 + P4; then the avalanche (h ^= h >> 33; h *= P2; h ^= h >> 29; h *= P3; h ^= h >> 32).
        // All mod 2^64: rotl(x, r) = (x * 2^r mod 2^64) + x div 2^(64 - r).
        internal const string VirtualShardFunctions = """
            CREATE OR REPLACE FUNCTION wallet_xor64(a numeric, b numeric) RETURNS numeric
            LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $fn$
              SELECT CASE WHEN x < 0 THEN x::numeric + 18446744073709551616 ELSE x::numeric END
              FROM (SELECT (CASE WHEN a >= 9223372036854775808 THEN a - 18446744073709551616 ELSE a END)::bigint
                         # (CASE WHEN b >= 9223372036854775808 THEN b - 18446744073709551616 ELSE b END)::bigint AS x) AS t
            $fn$;

            CREATE OR REPLACE FUNCTION wallet_vshard(customer_id uuid) RETURNS smallint
            LANGUAGE plpgsql IMMUTABLE STRICT PARALLEL SAFE AS $fn$
            DECLARE
              two64 CONSTANT numeric := 18446744073709551616;
              p1 CONSTANT numeric := 11400714785074694791;
              p2 CONSTANT numeric := 14029467366897019727;
              p3 CONSTANT numeric := 1609587929392839161;
              p4 CONSTANT numeric := 9650029242287828579;
              p5 CONSTANT numeric := 2870177450012600261;
              bytes bytea := uuid_send(customer_id);
              h numeric := p5 + 16;
              lane numeric;
              k numeric;
            BEGIN
              FOR i IN 0..1 LOOP
                lane := 0;
                FOR j IN REVERSE 7..0 LOOP
                  lane := lane * 256 + get_byte(bytes, i * 8 + j);
                END LOOP;
                k := mod(lane * p2, two64);
                k := mod(k * 2147483648, two64) + div(k, 8589934592);
                k := mod(k * p1, two64);
                h := wallet_xor64(h, k);
                h := mod(h * 134217728, two64) + div(h, 137438953472);
                h := mod(h * p1 + p4, two64);
              END LOOP;
              h := wallet_xor64(h, div(h, 8589934592));
              h := mod(h * p2, two64);
              h := wallet_xor64(h, div(h, 536870912));
              h := mod(h * p3, two64);
              h := wallet_xor64(h, div(h, 4294967296));
              RETURN mod(h, 64)::smallint;
            END
            $fn$;
            """;

        internal const string Backfill = """
            UPDATE verified_customers SET vshard = wallet_vshard(customer_id);
            UPDATE wallets SET vshard = wallet_vshard(customer_id);
            UPDATE holds h SET vshard = w.vshard FROM wallets w WHERE w.id = h.wallet_id;
            UPDATE transfers SET vshard = wallet_vshard(sender_customer_id);
            UPDATE top_ups SET vshard = wallet_vshard(customer_id);
            UPDATE withdrawals SET vshard = wallet_vshard(customer_id);
            UPDATE ledger_entries e SET vshard = w.vshard FROM wallets w WHERE w.id = e.wallet_id;
            UPDATE ledger_entries e SET vshard = l.vshard
              FROM ledger_entries l
              WHERE e.wallet_id IS NULL AND l.posting_id = e.posting_id AND l.wallet_id IS NOT NULL;
            UPDATE idempotency_keys k SET vshard = r.vshard
              FROM (SELECT id, vshard FROM transfers
                    UNION ALL SELECT id, vshard FROM top_ups
                    UNION ALL SELECT id, vshard FROM withdrawals) r
              WHERE r.id = k.resource_id;
            UPDATE idempotency_keys k SET vshard = w.vshard
              FROM wallets w
              WHERE k.resource_id IS NULL AND split_part(k.key, ':', 2) = w.id::text;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS wallet_vshard(uuid); DROP FUNCTION IF EXISTS wallet_xor64(numeric, numeric);");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "withdrawals");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "verified_customers");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "top_ups");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "ledger_entries");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "idempotency_keys");

            migrationBuilder.DropColumn(
                name: "vshard",
                table: "holds");
        }
    }
}
