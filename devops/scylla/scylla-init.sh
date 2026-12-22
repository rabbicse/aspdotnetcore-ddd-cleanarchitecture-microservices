#!/usr/bin/env bash
# scylla-init (compose.scylla.yml): creates Wallet's activity keyspace and tables, idempotently, on every start.
#   SCYLLA_HOST (scylla)       node to talk to
#   SCYLLA_DC   (datacenter1)  the datacenter of the replication map (NetworkTopologyStrategy)
#   SCYLLA_RF   (1)            replicas in it: 1 on one node, 3 with compose.scylla.ha.yml
# An existing keyspace with another RF is altered one step at a time (tablet keyspaces change RF by at most one per
# datacenter per ALTER), so a single-node volume can be grown into the three-node cluster.
set -euo pipefail

host="${SCYLLA_HOST:-scylla}"
dc="${SCYLLA_DC:-datacenter1}"
rf="${SCYLLA_RF:-1}"
keyspace=wallet_activity

cql() { cqlsh "$host" 9042 --request-timeout=120 "$@"; }

for attempt in $(seq 1 90); do
  if cql -e "SELECT now() FROM system.local" > /dev/null 2>&1; then break; fi
  [[ $attempt -eq 90 ]] && { echo "scylla-init: $host does not answer CQL" >&2; exit 1; }
  sleep 2
done

cql -e "CREATE KEYSPACE IF NOT EXISTS $keyspace WITH replication = {'class': 'NetworkTopologyStrategy', '$dc': $rf}"

current="$(cql -e "SELECT replication FROM system_schema.keyspaces WHERE keyspace_name = '$keyspace'" \
  | grep -o "'$dc': '[0-9]*'" | grep -o "[0-9]*'$" | tr -d "'")"
while [[ -n "$current" && "$current" != "$rf" ]]; do
  if (( current < rf )); then next=$((current + 1)); else next=$((current - 1)); fi
  echo "scylla-init: $keyspace replication $dc $current -> $next"
  cql -e "ALTER KEYSPACE $keyspace WITH replication = {'class': 'NetworkTopologyStrategy', '$dc': $next}"
  current="$next"
done

cql -f /scylla/wallet-activity.cql
echo "scylla-init: keyspace $keyspace ready ($dc: $rf replicas), tables: $(cql -e "SELECT table_name FROM system_schema.tables WHERE keyspace_name = '$keyspace'" | grep -c activity_)"
