#!/usr/bin/env bash
# Compose the KYC stack from overlays and run a docker compose command against it.
#
#   devops/scripts/up.sh [overlay ...] [-- <docker compose args>]
#
# Overlays: postgres (default) | mssql | redis | search | minio | identity | analytics | audit | observability | loadtest | all
#   "redis" switches the cache from DistCache (default) to Redis.
#   "mssql" implies "postgres" (background jobs always live in PostgreSQL).
#   "minio" adds MinIO object storage (bucket kyc-documents).
#   "identity" adds Chabi, the identity provider (+ identity-init: tenant, operator role, wallet-app).
#   "audit" adds the audit trail (Go consumer + API on ClickHouse).
#   "all"   = postgres search minio analytics audit observability (identity is opt-in: "all identity" turns KYC auth on)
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

want_postgres=0 want_mssql=0 want_redis=0 want_search=0 want_minio=0 want_identity=0 want_analytics=0 want_audit=0 want_observability=0 want_loadtest=0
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
    analytics)     want_analytics=1 ;;
    audit)         want_audit=1 ;;
    observability) want_observability=1 ;;
    loadtest)      want_loadtest=1 ;;
    all)           want_postgres=1 want_search=1 want_minio=1 want_analytics=1 want_audit=1 want_observability=1 ;;
    -h|--help)     sed -n '2,23p' "$0"; exit 0 ;;
    *)             break ;;  # first non-overlay word starts the docker compose arguments
  esac
  any=1
  shift
done

# Default write store, and the jobs database that SQL Server mode still needs.
if [[ $any -eq 0 || $want_mssql -eq 1 ]]; then want_postgres=1; fi
if [[ $want_postgres -eq 0 && $want_mssql -eq 0 ]]; then want_postgres=1; fi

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
[[ $want_identity -eq 1 ]]      && files+=(-f "$compose_dir/compose.identity.yml")
# ClickHouse serves both analytics and the audit trail.
[[ $want_analytics -eq 1 || $want_audit -eq 1 ]] && files+=(-f "$compose_dir/compose.clickhouse.yml")
[[ $want_analytics -eq 1 ]]     && files+=(-f "$compose_dir/compose.analytics.yml")
[[ $want_audit -eq 1 ]]         && files+=(-f "$compose_dir/compose.audit.yml")
[[ $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.observability.yml")
[[ $want_audit -eq 1 && $want_observability -eq 1 ]] && files+=(-f "$compose_dir/compose.audit.observability.yml")
[[ $want_loadtest -eq 1 ]]      && files+=(-f "$compose_dir/compose.loadtest.yml")

if [[ $# -eq 0 ]]; then set -- up --build --detach --wait; fi

echo "+ docker compose --env-file $env_file ${files[*]} $*" >&2
exec docker compose --env-file "$env_file" "${files[@]}" "$@"
