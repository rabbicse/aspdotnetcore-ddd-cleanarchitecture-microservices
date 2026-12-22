#!/bin/sh
# Creates the audit database and its two users on ClickHouse. Safe to run on every start (idempotent), and it
# resets the passwords to the current values in devops/.env.
#
#   audit_writer  CREATE TABLE, INSERT, SELECT  (audit-consumer: creates the table, appends rows)
#   audit_reader  SELECT                         (audit-api)
#
# Neither user can ALTER, DELETE, UPDATE, TRUNCATE or DROP, so the trail is append only for the services.
#
# Environment:
#   CLICKHOUSE_HOST (default clickhouse), CLICKHOUSE_ADMIN_USER, CLICKHOUSE_ADMIN_PASSWORD
#   AUDIT_CLICKHOUSE_WRITER_PASSWORD, AUDIT_CLICKHOUSE_READER_PASSWORD
#   AUDIT_CLICKHOUSE_DATABASE (default audit)
#   CLICKHOUSE_HOSTS (default CLICKHOUSE_HOST): every replica, separated by spaces or commas. Users are local to a
#     server, so each replica gets the databases, users and grants.
#   CLICKHOUSE_REPLICATED=true (the ha overlay): the databases use the Replicated engine (path
#     /clickhouse/databases/<name> in Keeper, the replica's {shard} and {replica} macros), so their DDL replicates and
#     the services create Replicated*MergeTree tables in them. A database that already exists with another engine
#     (a volume first started without ha) stops the script: it does not convert in place.
set -eu

: "${CLICKHOUSE_ADMIN_USER:?}" "${CLICKHOUSE_ADMIN_PASSWORD:?}"
: "${AUDIT_CLICKHOUSE_WRITER_PASSWORD:?}" "${AUDIT_CLICKHOUSE_READER_PASSWORD:?}"
host="${CLICKHOUSE_HOST:-clickhouse}"
db="${AUDIT_CLICKHOUSE_DATABASE:-audit}"

# Escape for a single-quoted SQL string literal.
quote() { printf '%s' "$1" | sed "s/\\\\/\\\\\\\\/g; s/'/\\\\'/g"; }
writer_password="$(quote "$AUDIT_CLICKHOUSE_WRITER_PASSWORD")"
reader_password="$(quote "$AUDIT_CLICKHOUSE_READER_PASSWORD")"

# Prints the ENGINE clause of a new database: Replicated with CLICKHOUSE_REPLICATED=true, the server's default else.
engine() {
  if [ "${CLICKHOUSE_REPLICATED:-false}" = "true" ]; then
    printf " ENGINE = Replicated('/clickhouse/databases/%s', '{shard}', '{replica}')" "$1"
  fi
}

# With CLICKHOUSE_REPLICATED=true, fails unless every named database on host $1 has the Replicated engine.
require_replicated() {
  h="$1"; shift
  [ "${CLICKHOUSE_REPLICATED:-false}" = "true" ] || return 0
  for d in "$@"; do
    e="$(clickhouse-client --host "$h" --user "$CLICKHOUSE_ADMIN_USER" --password "$CLICKHOUSE_ADMIN_PASSWORD" \
      --query "SELECT engine FROM system.databases WHERE name = '$d'" </dev/null)"
    if [ "$e" != "Replicated" ]; then
      echo "database '$d' on $h has engine '$e', not Replicated: it was created without the ha overlay." >&2
      echo "Start ha on fresh volumes (down --volumes); see devops/README.md, \"High availability\"." >&2
      exit 1
    fi
  done
}

hosts="$(printf '%s' "${CLICKHOUSE_HOSTS:-$host}" | tr ',' ' ')"

for h in $hosts; do
clickhouse-client --host "$h" --user "$CLICKHOUSE_ADMIN_USER" --password "$CLICKHOUSE_ADMIN_PASSWORD" --multiquery <<SQL
CREATE DATABASE IF NOT EXISTS ${db}$(engine "$db");

CREATE USER IF NOT EXISTS audit_writer IDENTIFIED WITH sha256_password BY '${writer_password}' DEFAULT DATABASE ${db};
ALTER USER audit_writer IDENTIFIED WITH sha256_password BY '${writer_password}';
GRANT CREATE TABLE, INSERT, SELECT ON ${db}.* TO audit_writer;

CREATE USER IF NOT EXISTS audit_reader IDENTIFIED WITH sha256_password BY '${reader_password}' DEFAULT DATABASE ${db};
ALTER USER audit_reader IDENTIFIED WITH sha256_password BY '${reader_password}';
GRANT SELECT ON ${db}.* TO audit_reader;
SQL
require_replicated "$h" "$db"
done

echo "audit database '${db}' and users audit_writer, audit_reader are ready on: ${hosts}"
