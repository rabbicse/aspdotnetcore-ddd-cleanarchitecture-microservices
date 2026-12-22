#!/bin/sh
# The ha overlay's part of postgres-init (compose.postgres.ha.yml), run after init/02-services.sh on every start, over
# TCP as the superuser. Idempotent; never drops anything.
#   - role "replicator" (LOGIN REPLICATION, REPLICATION_PASSWORD): the hot standby streams the WAL as this role;
#   - physical slot STANDBY_SLOT (default standby_1): the primary keeps the WAL the standby still needs (bounded by
#     max_slot_wal_keep_size) and synchronized_standby_slots names it, so logical failover slots (Debezium) never get
#     ahead of the standby;
#   - role "postgres_exporter" (pg_monitor, POSTGRES_EXPORTER_PASSWORD): the Prometheus exporters' login.
set -eu

: "${REPLICATION_PASSWORD:?REPLICATION_PASSWORD is not set}"
: "${POSTGRES_EXPORTER_PASSWORD:?POSTGRES_EXPORTER_PASSWORD is not set}"
slot="${STANDBY_SLOT:-standby_1}"

psql -v ON_ERROR_STOP=1 -v pwd="$REPLICATION_PASSWORD" -v epwd="$POSTGRES_EXPORTER_PASSWORD" -v slot="$slot" \
  --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET password_encryption = 'scram-sha-256';
SELECT 'CREATE ROLE replicator LOGIN REPLICATION' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'replicator') \gexec
ALTER ROLE replicator WITH LOGIN REPLICATION NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'pwd';
SELECT 'CREATE ROLE postgres_exporter LOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'postgres_exporter') \gexec
ALTER ROLE postgres_exporter WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'epwd';
GRANT pg_monitor TO postgres_exporter;
SELECT pg_create_physical_replication_slot(:'slot') WHERE NOT EXISTS (SELECT FROM pg_replication_slots WHERE slot_name = :'slot');
SQL
echo "replication: role 'replicator', role 'postgres_exporter' and physical slot '$slot' ready"
