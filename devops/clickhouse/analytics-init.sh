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
#   CLICKHOUSE_HOSTS (default CLICKHOUSE_HOST): every replica, separated by spaces or commas. Users are local to a
#     server, so each replica gets the databases, users and grants.
#   CLICKHOUSE_REPLICATED=true (the ha overlay): the databases use the Replicated engine (path
#     /clickhouse/databases/<name> in Keeper, the replica's {shard} and {replica} macros), so their DDL replicates and
#     the services create Replicated*MergeTree tables in them. A database that already exists with another engine
#     (a volume first started without ha) stops the script: it does not convert in place.
#   KYC_CLICKHOUSE_DATABASE (default kyc): with CLICKHOUSE_REPLICATED=true also created, Replicated, for KYC's own
#     analytics (KYC creates it itself on a single server, where it stays Atomic).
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
kyc="${KYC_CLICKHOUSE_DATABASE:-kyc}"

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

kyc_database=""
if [ "${CLICKHOUSE_REPLICATED:-false}" = "true" ]; then
  kyc_database="CREATE DATABASE IF NOT EXISTS ${kyc}$(engine "$kyc");"
fi

for h in $hosts; do
clickhouse-client --host "$h" --user "$CLICKHOUSE_ADMIN_USER" --password "$CLICKHOUSE_ADMIN_PASSWORD" --multiquery <<SQL
CREATE DATABASE IF NOT EXISTS ${db}$(engine "$db");
CREATE DATABASE IF NOT EXISTS ${daily}$(engine "$daily");
${kyc_database}

CREATE USER IF NOT EXISTS analytics_writer IDENTIFIED WITH sha256_password BY '${writer_password}' DEFAULT DATABASE ${db};
ALTER USER analytics_writer IDENTIFIED WITH sha256_password BY '${writer_password}';
GRANT CREATE TABLE, INSERT, SELECT ON ${db}.* TO analytics_writer;
GRANT CREATE TABLE, CREATE VIEW, DROP TABLE, DROP VIEW, INSERT, SELECT ON ${daily}.* TO analytics_writer;

CREATE USER IF NOT EXISTS analytics_reader IDENTIFIED WITH sha256_password BY '${reader_password}' DEFAULT DATABASE ${db};
ALTER USER analytics_reader IDENTIFIED WITH sha256_password BY '${reader_password}';
GRANT SELECT ON ${db}.* TO analytics_reader;
GRANT SELECT ON ${daily}.* TO analytics_reader;
SQL
require_replicated "$h" "$db" "$daily" "$kyc"
done

echo "analytics databases '${db}', '${daily}' and users analytics_writer, analytics_reader are ready on: ${hosts}"
