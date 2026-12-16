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
set -eu

: "${CLICKHOUSE_ADMIN_USER:?}" "${CLICKHOUSE_ADMIN_PASSWORD:?}"
: "${AUDIT_CLICKHOUSE_WRITER_PASSWORD:?}" "${AUDIT_CLICKHOUSE_READER_PASSWORD:?}"
host="${CLICKHOUSE_HOST:-clickhouse}"
db="${AUDIT_CLICKHOUSE_DATABASE:-audit}"

# Escape for a single-quoted SQL string literal.
quote() { printf '%s' "$1" | sed "s/\\\\/\\\\\\\\/g; s/'/\\\\'/g"; }
writer_password="$(quote "$AUDIT_CLICKHOUSE_WRITER_PASSWORD")"
reader_password="$(quote "$AUDIT_CLICKHOUSE_READER_PASSWORD")"

clickhouse-client --host "$host" --user "$CLICKHOUSE_ADMIN_USER" --password "$CLICKHOUSE_ADMIN_PASSWORD" --multiquery <<SQL
CREATE DATABASE IF NOT EXISTS ${db};

CREATE USER IF NOT EXISTS audit_writer IDENTIFIED WITH sha256_password BY '${writer_password}' DEFAULT DATABASE ${db};
ALTER USER audit_writer IDENTIFIED WITH sha256_password BY '${writer_password}';
GRANT CREATE TABLE, INSERT, SELECT ON ${db}.* TO audit_writer;

CREATE USER IF NOT EXISTS audit_reader IDENTIFIED WITH sha256_password BY '${reader_password}' DEFAULT DATABASE ${db};
ALTER USER audit_reader IDENTIFIED WITH sha256_password BY '${reader_password}';
GRANT SELECT ON ${db}.* TO audit_reader;
SQL

echo "audit database '${db}' and users audit_writer, audit_reader are ready"
