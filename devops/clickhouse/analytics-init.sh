#!/bin/sh
# Creates the analytics databases and their two users on ClickHouse. Safe to run on every start (idempotent), and it
# resets the passwords to the current values in devops/.env.
#
#   analytics         the facts: one row per integration event (ids, statuses, amounts, reason codes, times)
#   analytics_daily   the daily aggregates, recomputed from the facts by refreshable materialized views
#
#   analytics_writer  analytics:       CREATE TABLE, INSERT, SELECT                       (append only)
#                     analytics_daily: CREATE TABLE, CREATE VIEW, DROP TABLE, DROP VIEW, INSERT, SELECT
#                     (analytics-consumer: creates the tables and views, appends facts. A refreshable view swaps
#                     its result in through a temporary table, which needs DROP TABLE on its database; the
#                     aggregates are derived data, so the facts stay append only in a database of their own.)
#   analytics_reader  SELECT on both  (analytics-api, Grafana)
#
# Environment:
#   CLICKHOUSE_HOST (default clickhouse), CLICKHOUSE_ADMIN_USER, CLICKHOUSE_ADMIN_PASSWORD
#   ANALYTICS_CLICKHOUSE_WRITER_PASSWORD, ANALYTICS_CLICKHOUSE_READER_PASSWORD
#   ANALYTICS_CLICKHOUSE_DATABASE (default analytics), ANALYTICS_CLICKHOUSE_DAILY_DATABASE (default analytics_daily)
set -eu

: "${CLICKHOUSE_ADMIN_USER:?}" "${CLICKHOUSE_ADMIN_PASSWORD:?}"
: "${ANALYTICS_CLICKHOUSE_WRITER_PASSWORD:?}" "${ANALYTICS_CLICKHOUSE_READER_PASSWORD:?}"
host="${CLICKHOUSE_HOST:-clickhouse}"
db="${ANALYTICS_CLICKHOUSE_DATABASE:-analytics}"
daily="${ANALYTICS_CLICKHOUSE_DAILY_DATABASE:-analytics_daily}"

# Escape for a single-quoted SQL string literal.
quote() { printf '%s' "$1" | sed "s/\\\\/\\\\\\\\/g; s/'/\\\\'/g"; }
writer_password="$(quote "$ANALYTICS_CLICKHOUSE_WRITER_PASSWORD")"
reader_password="$(quote "$ANALYTICS_CLICKHOUSE_READER_PASSWORD")"

clickhouse-client --host "$host" --user "$CLICKHOUSE_ADMIN_USER" --password "$CLICKHOUSE_ADMIN_PASSWORD" --multiquery <<SQL
CREATE DATABASE IF NOT EXISTS ${db};
CREATE DATABASE IF NOT EXISTS ${daily};

CREATE USER IF NOT EXISTS analytics_writer IDENTIFIED WITH sha256_password BY '${writer_password}' DEFAULT DATABASE ${db};
ALTER USER analytics_writer IDENTIFIED WITH sha256_password BY '${writer_password}';
GRANT CREATE TABLE, INSERT, SELECT ON ${db}.* TO analytics_writer;
GRANT CREATE TABLE, CREATE VIEW, DROP TABLE, DROP VIEW, INSERT, SELECT ON ${daily}.* TO analytics_writer;

CREATE USER IF NOT EXISTS analytics_reader IDENTIFIED WITH sha256_password BY '${reader_password}' DEFAULT DATABASE ${db};
ALTER USER analytics_reader IDENTIFIED WITH sha256_password BY '${reader_password}';
GRANT SELECT ON ${db}.* TO analytics_reader;
GRANT SELECT ON ${daily}.* TO analytics_reader;
SQL

echo "analytics databases '${db}', '${daily}' and users analytics_writer, analytics_reader are ready"
