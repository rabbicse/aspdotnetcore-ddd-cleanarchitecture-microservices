#!/usr/bin/env bash
# Compose the KYC stack from overlays and run a docker compose command against it.
#
#   devops/scripts/up.sh [overlay ...] [-- <docker compose args>]
#
# Overlays: postgres (default) | mssql | redis | search | minio | identity | wallet | screening | payout | partners | notification | accounting | web | realtime
#           | gateway | analytics | audit | observability | loadtest | scylla | shard | scale | ha | all
#   "scale" runs every API and worker as several replicas (compose.scale.yml plus compose.<overlay>.scale.yml);
#             only the gateway keeps a host port, so reach the services through it.
#   "ha"    replicates the infrastructure (compose.ha.yml, compose.eventstore.ha.yml, compose.<overlay>.ha.yml): Kafka,
#             PostgreSQL, EventStoreDB, ...
#             "all" includes neither; add them: devops/scripts/up.sh all scale ha
#   "redis" switches the cache from DistCache (default) to Redis.
#   "mssql" implies "postgres" (background jobs always live in PostgreSQL).
#   "minio" adds MinIO object storage (bucket kyc-documents).
#   "identity" adds Chabi, the identity provider (+ identity-init: tenant, operator role, wallet-app); with
#             "notification" too, Chabi's emails go to the message sandbox.
#   "analytics" adds KYC's ClickHouse analytics and the Analytics service (Go consumer + API on :18085).
#   "audit" adds the audit trail (Go consumer + API on ClickHouse).
#   "wallet", "screening", "payout" add each service's API (:18081, :18082, :18083) and worker.
#   "partners" adds Partners.Worker (fake card gateway + fake bank, reached only through Kafka); "wallet" and
#             "payout" imply it.
#   "screening" implies "search" (sanctions matching on Elasticsearch) and adds Kafka Connect/Debezium (:18084).
#   "accounting" adds the general ledger: Accounting API (:18087) and worker.
#   "notification" adds Notification.Worker and the message sandbox (http://localhost:18099, SMTP localhost:11025).
#   "web" adds the Next.js web client (http://localhost:13080) and implies "gateway" (its only way to the APIs).
#   "realtime" adds the WebSocket push service (ws://localhost:18086/ws).
#   "gateway" adds the YARP API gateway (http://localhost:18090): /kyc, /wallet, /screening, /payout, /analytics, ...
#   "scylla" adds ScyllaDB (CQL localhost:19042) for Wallet's activity feed (GET /api/wallets/{id}/activity) and
#             turns the feed on in wallet; with "ha", three nodes and RF 3. Opt-in, not in "all".
#   "shard" puts Wallet on two physical shards (postgres-shard-2 with database wallet_02, virtual shards 32-63; with
#             "ha" its own standby); implies "wallet". Opt-in, not in "all". Over an existing stack the rows of
#             32-63 stay on "wallet" until wallet-reshard moves them ("-- run --rm wallet-reshard move ...").
#   "all"   = postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability
#             (identity is opt-in: "all identity" turns auth on)
# Without "-- ...", the command is: up --build --detach --wait
# The first argument that is not an overlay name also starts the compose arguments ("--" is optional).
#
# Examples:
#   devops/scripts/up.sh                                           # API + base + PostgreSQL/PgBouncer
#   devops/scripts/up.sh postgres search analytics observability   # everything
#   devops/scripts/up.sh mssql search                              # SQL Server write store
#   devops/scripts/up.sh all -- up -d postgres pgbouncer           # infrastructure only, no API
#   devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6
#   devops/scripts/up.sh all -- down --volumes                     # stop and delete data
#
# Environment: KYC_ENV_FILE overrides the env file (default devops/.env).
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
devops_dir="$(cd "$script_dir/.." && pwd)"
compose_dir="$devops_dir/compose"
env_file="${KYC_ENV_FILE:-$devops_dir/.env}"

want_postgres=0 want_mssql=0 want_redis=0 want_search=0 want_minio=0 want_identity=0 want_wallet=0 want_screening=0 want_payout=0 want_partners=0 want_notification=0 want_accounting=0 want_web=0 want_realtime=0 want_gateway=0 want_analytics=0 want_audit=0 want_observability=0 want_loadtest=0 want_scylla=0 want_shard=0 want_scale=0 want_ha=0
any=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --) shift; break ;;
    postgres)      want_postgres=1 ;;
    mssql)         want_mssql=1 ;;
    redis)         want_redis=1 ;;
    search)        want_search=1 ;;
    minio)         want_minio=1 ;;
    identity)      want_identity=1 ;;
    wallet)        want_wallet=1 ;;
    screening)     want_screening=1 ;;
    payout)        want_payout=1 ;;
    partners)      want_partners=1 ;;
    notification)  want_notification=1 ;;
    accounting)    want_accounting=1 ;;
    web)           want_web=1 ;;
    realtime)      want_realtime=1 ;;
    gateway)       want_gateway=1 ;;
    analytics)     want_analytics=1 ;;
    audit)         want_audit=1 ;;
    observability) want_observability=1 ;;
    loadtest)      want_loadtest=1 ;;
    scylla)        want_scylla=1 ;;
    shard)         want_shard=1 ;;
    scale)         want_scale=1 ;;
    ha)            want_ha=1 ;;
    all)           want_postgres=1 want_search=1 want_minio=1 want_wallet=1 want_screening=1 want_payout=1 want_partners=1 want_notification=1 want_accounting=1 want_web=1 want_realtime=1 want_gateway=1
                   want_analytics=1 want_audit=1 want_observability=1 ;;
    -h|--help)     sed -n '2,46p' "$0"; exit 0 ;;
    *)             break ;;  # first non-overlay word starts the docker compose arguments
  esac
  any=1
  shift
done

# Default write store, and the jobs database that SQL Server mode still needs.
if [[ $any -eq 0 || $want_mssql -eq 1 ]]; then want_postgres=1; fi
if [[ $want_postgres -eq 0 && $want_mssql -eq 0 ]]; then want_postgres=1; fi
# Screening matches names on Elasticsearch, which the search overlay provides.
if [[ $want_screening -eq 1 ]]; then want_search=1; fi
# Top-ups (wallet) and payouts (payout) reach the card gateway and the bank only through Partners, over Kafka.
if [[ $want_wallet -eq 1 || $want_payout -eq 1 ]]; then want_partners=1; fi
# The web client reaches KYC, Wallet and Realtime through the API gateway.
if [[ $want_web -eq 1 ]]; then want_gateway=1; fi
# The second shard is Wallet's (and Wallet needs Partners for its top-ups).
if [[ $want_shard -eq 1 ]]; then want_wallet=1 want_partners=1; fi

if [[ ! -f "$env_file" ]]; then
  echo "Missing $env_file. Create it first:  cp devops/.env.example devops/.env  (then replace CHANGE_ME values)" >&2
  exit 1
fi

# Order matters: later files override earlier ones (mssql must follow postgres).
files=(-f "$compose_dir/compose.yml")
[[ $want_postgres -eq 1 ]]      && files+=(-f "$compose_dir/compose.postgres.yml")
[[ $want_mssql -eq 1 ]]         && files+=(-f "$compose_dir/compose.mssql.yml")
[[ $want_redis -eq 1 ]]         && files+=(-f "$compose_dir/compose.redis.yml")
[[ $want_search -eq 1 ]]        && files+=(-f "$compose_dir/compose.search.yml")
[[ $want_minio -eq 1 ]]         && files+=(-f "$compose_dir/compose.minio.yml")
[[ $want_wallet -eq 1 ]]        && files+=(-f "$compose_dir/compose.wallet.yml")
[[ $want_screening -eq 1 ]]     && files+=(-f "$compose_dir/compose.screening.yml")
[[ $want_payout -eq 1 ]]        && files+=(-f "$compose_dir/compose.payout.yml")
[[ $want_partners -eq 1 ]]      && files+=(-f "$compose_dir/compose.partners.yml")
[[ $want_notification -eq 1 ]]  && files+=(-f "$compose_dir/compose.notification.yml")
[[ $want_accounting -eq 1 ]]    && files+=(-f "$compose_dir/compose.accounting.yml")
[[ $want_web -eq 1 ]]           && files+=(-f "$compose_dir/compose.web.yml")
[[ $want_realtime -eq 1 ]]      && files+=(-f "$compose_dir/compose.realtime.yml")
[[ $want_gateway -eq 1 ]]       && files+=(-f "$compose_dir/compose.gateway.yml")
# ScyllaDB for Wallet's activity feed; the wallet file turns the feed on (after compose.wallet.yml).
[[ $want_scylla -eq 1 ]]        && files+=(-f "$compose_dir/compose.scylla.yml")
[[ $want_scylla -eq 1 && $want_wallet -eq 1 ]] && files+=(-f "$compose_dir/compose.wallet.scylla.yml")
# Wallet's second physical shard (after compose.postgres.yml and compose.wallet.yml: it adds to pgbouncer and wallet-*).
[[ $want_shard -eq 1 ]]         && files+=(-f "$compose_dir/compose.shard.yml")
# identity after the services: it switches their auth on.
[[ $want_identity -eq 1 ]]      && files+=(-f "$compose_dir/compose.identity.yml")
if [[ $want_identity -eq 1 ]]; then
  for svc in wallet screening payout accounting web realtime gateway; do
    var="want_$svc"; [[ ${!var} -eq 1 ]] && files+=(-f "$compose_dir/compose.$svc.identity.yml")
  done
fi
# Chabi's emails to the message sandbox (SMTP) instead of its log.
[[ $want_identity -eq 1 && $want_notification -eq 1 ]] && files+=(-f "$compose_dir/compose.identity.notification.yml")
# ClickHouse serves both analytics and the audit trail (with ha also compose.clickhouse.ha.yml: two replicas, Keeper).
want_clickhouse=0
[[ $want_analytics -eq 1 || $want_audit -eq 1 ]] && want_clickhouse=1
[[ $want_clickhouse -eq 1 ]]    && files+=(-f "$compose_dir/compose.clickhouse.yml")
[[ $want_analytics -eq 1 ]]     && files+=(-f "$compose_dir/compose.analytics.yml")
[[ $want_audit -eq 1 ]]         && files+=(-f "$compose_dir/compose.audit.yml")
[[ $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.observability.yml")
# Each service's OTLP export, after compose.observability.yml (the collector) and the service's own file.
if [[ $want_observability -eq 1 ]]; then
  for svc in wallet screening payout partners notification accounting; do
    var="want_$svc"; [[ ${!var} -eq 1 ]] && files+=(-f "$compose_dir/compose.$svc.observability.yml")
  done
fi
[[ $want_audit -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.audit.observability.yml")
[[ $want_analytics -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.analytics.observability.yml")
[[ $want_realtime -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.realtime.observability.yml")
[[ $want_gateway -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.gateway.observability.yml")
[[ $want_scylla -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.observability.scylla.yml")
# After compose.analytics.yml, which defines analytics-api.
[[ $want_analytics -eq 1 && $want_identity -eq 1 ]] && files+=(-f "$compose_dir/compose.analytics.identity.yml")
# Replicated infrastructure, then replicated services: a base file, then each chosen overlay's own file if it has one.
for mode in ha scale; do
  var="want_$mode"; [[ ${!var} -eq 1 ]] || continue
  files+=(-f "$compose_dir/compose.$mode.yml")
  # Parts of the base stack (compose.yml) with a file of their own for this mode: compose.eventstore.ha.yml.
  for base in eventstore; do
    f="$compose_dir/compose.$base.$mode.yml"
    if [[ -f "$f" ]]; then files+=(-f "$f"); fi
  done
  for svc in postgres redis search minio wallet screening payout partners notification accounting web realtime gateway clickhouse analytics audit observability identity scylla shard; do
    var="want_$svc"; f="$compose_dir/compose.$svc.$mode.yml"
    if [[ ${!var} -eq 1 && -f "$f" ]]; then files+=(-f "$f"); fi
    # The overlay's exporters and alerts for this mode (e.g. compose.search.observability.ha.yml), with observability.
    f="$compose_dir/compose.$svc.observability.$mode.yml"
    if [[ ${!var} -eq 1 && $want_observability -eq 1 && -f "$f" ]]; then files+=(-f "$f"); fi
  done
done
# Three ScyllaDB nodes: Wallet lists them all, Prometheus scrapes them all.
if [[ $want_ha -eq 1 && $want_scylla -eq 1 ]]; then
  [[ $want_wallet -eq 1 ]]        && files+=(-f "$compose_dir/compose.wallet.scylla.ha.yml")
  [[ $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.observability.scylla.ha.yml")
fi
[[ $want_loadtest -eq 1 ]]      && files+=(-f "$compose_dir/compose.loadtest.yml")

if [[ $# -eq 0 ]]; then set -- up --build --detach --wait; fi

echo "+ docker compose --env-file $env_file ${files[*]} $*" >&2
exec docker compose --env-file "$env_file" "${files[@]}" "$@"
