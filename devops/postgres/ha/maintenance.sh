#!/bin/sh
# PostgreSQL 19 maintenance of the high-churn messaging tables (the ha overlay's one-shot "pg-maintenance",
# compose.postgres.ha.yml, profile "maintenance"):
#
#   devops/scripts/up.sh all ha -- --profile maintenance run --rm pg-maintenance
#
# For every database in PG_MAINTENANCE_DATABASES and each of its outbox_messages / inbox_messages tables (the
# Mehedi.EventBus.Outbox tables: every row is inserted, updated once or twice and later deleted):
#   1. tune autovacuum per table: vacuum after 2% dead rows instead of 20%, and up to 2 parallel autovacuum workers for
#      the index passes (PostgreSQL 19: storage parameter autovacuum_parallel_workers, capped server-wide by
#      autovacuum_max_parallel_workers; the outbox has three indexes, the inbox two, and parallel index vacuuming needs
#      at least two). Idempotent.
#   2. REPACK (CONCURRENTLY) the table when its dead rows exceed PG_REPACK_DEAD_RATIO of all rows, or always with
#      PG_REPACK_FORCE=1. PostgreSQL 19's REPACK replaces VACUUM FULL / CLUSTER; CONCURRENTLY rebuilds the table while
#      reads and writes go on (ACCESS EXCLUSIVE only for the final swap), capturing concurrent changes through a
#      temporary logical slot from the max_repack_replication_slots pool. Needs a primary key (both tables have one)
#      and runs outside a transaction block. Not MVCC-safe for a snapshot taken before it started: a transaction older
#      than the repack sees the table empty (no service keeps one open that long).
#
# Environment: PGHOST, PGPORT, PGUSER (a superuser or a role with MAINTAIN on the tables), PGPASSWORD;
#   PG_MAINTENANCE_DATABASES (default: kyc wallet screening payout notification accounting partners),
#   PG_REPACK_DEAD_RATIO (default 0.2), PG_REPACK_FORCE (default 0), PG_AUTOVACUUM_PARALLEL_WORKERS (default 2).
set -eu

databases="${PG_MAINTENANCE_DATABASES:-kyc wallet screening payout notification accounting partners}"
ratio="${PG_REPACK_DEAD_RATIO:-0.2}"
force="${PG_REPACK_FORCE:-0}"
parallel="${PG_AUTOVACUUM_PARALLEL_WORKERS:-2}"

for db in $databases; do
  tables="$(psql -X -At -d "$db" -c "SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relname IN ('outbox_messages', 'inbox_messages') ORDER BY 1" 2>/dev/null || true)"
  if [ -z "$tables" ]; then
    echo "maintenance: $db: no outbox/inbox tables (not migrated yet, or not a messaging service)"
    continue
  fi
  for t in $tables; do
    psql -X -q -v ON_ERROR_STOP=1 -d "$db" -c "ALTER TABLE public.$t SET (
        autovacuum_vacuum_scale_factor = 0.02,
        autovacuum_vacuum_insert_scale_factor = 0.02,
        autovacuum_analyze_scale_factor = 0.05,
        autovacuum_parallel_workers = $parallel)"
    stats="$(psql -X -At -F ' ' -d "$db" -c "SELECT coalesce(s.n_live_tup, 0), coalesce(s.n_dead_tup, 0),
        pg_total_relation_size('public.$t') FROM pg_stat_user_tables s WHERE s.relid = 'public.$t'::regclass")"
    live="$(echo "$stats" | cut -d ' ' -f 1)"
    dead="$(echo "$stats" | cut -d ' ' -f 2)"
    before="$(echo "$stats" | cut -d ' ' -f 3)"
    due="$(awk -v l="$live" -v d="$dead" -v r="$ratio" 'BEGIN { print ((l + d) > 0 && d / (l + d) > r) ? 1 : 0 }')"
    if [ "$force" = "1" ] || [ "$due" = "1" ]; then
      psql -X -q -v ON_ERROR_STOP=1 -d "$db" -c "REPACK (CONCURRENTLY, ANALYZE) public.$t"
      after="$(psql -X -At -d "$db" -c "SELECT pg_total_relation_size('public.$t')")"
      echo "maintenance: $db.$t: autovacuum tuned; repacked concurrently ($live live, $dead dead rows; $before -> $after bytes)"
    else
      echo "maintenance: $db.$t: autovacuum tuned; $dead of $((live + dead)) rows dead, below the repack ratio $ratio ($before bytes)"
    fi
  done
done
