#!/bin/sh
# Entrypoint of postgres-standby (compose.postgres.ha.yml), run as the postgres user. On an empty data volume it clones
# the primary with pg_basebackup -R (standby.signal + primary_conninfo + primary_slot_name), then it starts PostgreSQL
# as a hot standby with the arguments it was given. A volume that already holds a cluster just starts.
#
# Environment: PRIMARY_HOST (default postgres), PRIMARY_PORT (5432), REPLICATION_PASSWORD, STANDBY_SLOT (standby_1).
# PGDATA comes from the image (/var/lib/postgresql/<major>/docker).
set -eu

: "${PGDATA:?PGDATA is not set}"
: "${REPLICATION_PASSWORD:?REPLICATION_PASSWORD is not set}"
primary="${PRIMARY_HOST:-postgres}"
port="${PRIMARY_PORT:-5432}"
slot="${STANDBY_SLOT:-standby_1}"

if [ ! -s "$PGDATA/PG_VERSION" ]; then
  echo "standby: empty data directory, cloning $primary:$port"
  until pg_isready -q -h "$primary" -p "$port"; do sleep 1; done
  mkdir -p "$PGDATA"
  chmod 700 "$PGDATA"
  # dbname in the connection string goes into primary_conninfo (PostgreSQL 17+): the slot sync worker needs a
  # database connection to the primary to copy the failover slots (sync_replication_slots=on).
  PGPASSWORD="$REPLICATION_PASSWORD" pg_basebackup \
    -d "host=$primary port=$port user=replicator dbname=postgres application_name=$slot" \
    -D "$PGDATA" -X stream -c fast -R -S "$slot"
  echo "standby: cloned; starting as a hot standby"
fi

exec postgres "$@"
