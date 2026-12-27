#!/usr/bin/env bash
# Drill: one Wallet shard's primary down (docs/design/11-postgres-sharding-plan.md, section 8).
#
#   devops/scripts/up.sh all scale ha shard            # a running stack with the shard overlay (ha, scale optional)
#   devops/drills/shard-primary-down.sh                # from the repository root
#
# 1. Registers customers until each physical shard ("wallet": virtual shards 0-31, "wallet_02": 32-63) holds two
#    wallets, and funds them (devops/drills/shard_traffic.py, in a container on the stack's network).
# 2. Starts traffic on both shards: top-ups, transfers inside each shard and between them both ways, wallet reads,
#    straight to every wallet-api replica (the gateway's money bucket would answer 429 to a drill), plus every second
#    a wallet read per shard and /wallet/health/ready through the gateway and /health/ready and /health/shards on each
#    replica, every 5 s Prometheus' alerts, and every 3 s which accepted operations have become final.
# 3. After WARMUP_SECONDS stops postgres-shard-2 (the second shard's primary) for DOWN_SECONDS, then starts it again.
#    The standby is not promoted: promotion is manual and meant for a primary lost for good
#    (docs/manual/11-operations.md, 11.10.2).
# 4. AFTER_SECONDS later stops the traffic, waits until every accepted top-up and transfer is final, and reports per
#    shard and phase (before / down / after): status codes, readiness, how long shard 2 took to answer again, the
#    alerts and when they fired, every wallet's balance against the operations it accepted.
# 5. Checks both databases: every wallet's ledger lines sum to its balance, every posting and each shard's ledger sum
#    to zero, no duplicate ledger line or receipt, the clearing accounts net to zero over the shards, no transfer still
#    settling, every completed two-leg transfer credited on the other shard and nothing credited for one that is not.
# 6. Runs the storyline (STORYLINE=1) through the gateway.
#
# Environment:
#   DC              compose command prefix, word-split (default: "devops/scripts/up.sh all scale ha shard --"); any
#                   "docker compose -p <project> -f ..." prefix that reaches the stack works
#   DOWN_SECONDS    how long the primary stays stopped (default 120: past PostgresDown's "for: 1m" plus a scrape)
#   WARMUP_SECONDS  traffic before the stop (default 30); AFTER_SECONDS traffic after the start (default 90)
#   SETTLE_TIMEOUT  seconds to wait for open top-ups and transfers afterwards (default 480; a top-up whose answer was
#                   lost is asked for again after Sagas:TopUpResendAfter, 5 min)
#   OUT             folder for marks, logs and the report (default: a new folder under ${TMPDIR:-/tmp})
#   PYTHON_IMAGE    image for the traffic (default python:3.13-alpine)
#   STORYLINE       1 (default) runs tests/Storyline.EndToEndTests afterwards in mcr.microsoft.com/dotnet/sdk:10.0
#                   (NuGet cache: volume NUGET_VOLUME, default ddd-nuget); GATEWAY_URL is the gateway from this host
#                   (default http://localhost:18090), SANDBOX_URL the message sandbox (default http://localhost:18099)
set -uo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo"
DC=${DC:-"devops/scripts/up.sh all scale ha shard --"}
DOWN_SECONDS=${DOWN_SECONDS:-120}
WARMUP_SECONDS=${WARMUP_SECONDS:-30}
AFTER_SECONDS=${AFTER_SECONDS:-90}
SETTLE_TIMEOUT=${SETTLE_TIMEOUT:-480}
PYTHON_IMAGE=${PYTHON_IMAGE:-python:3.13-alpine}
STORYLINE=${STORYLINE:-1}
GATEWAY_URL=${GATEWAY_URL:-http://localhost:18090}
SANDBOX_URL=${SANDBOX_URL:-http://localhost:18099}
NUGET_VOLUME=${NUGET_VOLUME:-ddd-nuget}
OUT=${OUT:-$(mktemp -d "${TMPDIR:-/tmp}/shard-primary-down-XXXXXX")}
mkdir -p "$OUT"
traffic="shard-drill-traffic-$$"

# shellcheck disable=SC2086 # DC is a command prefix
dc() { $DC "$@" 2> >(grep -v '^+ docker compose' >&2); }
now() { date +%s.%N; }
mark() { echo "$1 $(now)" >> "$OUT/marks"; echo "== $(date +%T) $1"; }
psql_on() { dc exec -T "$1" psql -X -At -F ' ' -U postgres -d "$2" -c "$3"; }

stopped=0
cleanup() {
  if [[ $stopped -eq 1 ]]; then echo "== cleanup: starting postgres-shard-2 again"; dc start postgres-shard-2 > /dev/null; stopped=0; fi
  touch "$OUT/stop"
  if docker ps -q --filter "name=^${traffic}$" | grep -q .; then
    timeout 30 docker wait "$traffic" > /dev/null 2>&1 || true
    docker rm -f "$traffic" > /dev/null 2>&1 || true
  fi
}
trap cleanup EXIT
trap 'exit 143' TERM INT

echo "== results in $OUT"
for svc in postgres-shard-2 wallet-api gateway; do
  dc ps --status running --format '{{.Service}}' | grep -qx "$svc" || { echo "$svc is not running: start the stack with the shard overlay first" >&2; exit 2; }
done
ha=0; dc ps --status running --format '{{.Service}}' | grep -qx postgres-shard-2-standby && ha=1
gw=$(dc ps -q gateway | head -n 1)
net=$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{"\n"}}{{end}}' "$gw" | grep -m1 kyc-net || true)
[[ -n "$net" ]] || net=$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{"\n"}}{{end}}' "$gw" | head -n 1)
wallet_api=$(dc ps --format '{{.Name}}' wallet-api | sed 's#.*#http://&:8080#' | paste -sd, -)
echo "== network $net; wallet-api replicas: $wallet_api; standby: $ha"

docker run -d --name "$traffic" --user "$(id -u):$(id -g)" --network "$net" -v "$OUT":/out -v "$repo/devops/drills":/drill:ro \
  -e OUT=/out -e WALLET_API="$wallet_api" -e KYC_API=http://api:8080 -e GATEWAY=http://gateway:8080 \
  -e PROMETHEUS=http://prometheus:9090 -e SETTLE_TIMEOUT="$SETTLE_TIMEOUT" \
  "$PYTHON_IMAGE" python -u /drill/shard_traffic.py > /dev/null || exit 1

echo "== $(date +%T) setup: customers, wallets on both shards, funding"
for _ in $(seq 1 600); do
  [[ -f "$OUT/ready" ]] && break
  docker ps -q --filter "name=^${traffic}$" | grep -q . || { docker logs "$traffic" 2>&1 | tail -n 20; exit 1; }
  sleep 1
done
[[ -f "$OUT/ready" ]] || { echo "setup did not finish in 600 s" >&2; docker logs "$traffic" 2>&1 | tail -n 20; exit 1; }
echo "   wallets: $(cat "$OUT/wallets.json")"

mark warmup; sleep "$WARMUP_SECONDS"
mark stop; stopped=1; dc stop postgres-shard-2 > /dev/null; mark stopped
sleep "$DOWN_SECONDS"
mark start; dc start postgres-shard-2 > /dev/null; stopped=0; mark started
for _ in $(seq 1 120); do
  [[ "$(docker inspect -f '{{.State.Health.Status}}' "$(dc ps -q postgres-shard-2)")" == healthy ]] && { mark healthy; break; }
  sleep 1
done
if [[ $ha -eq 1 ]]; then
  for _ in $(seq 1 120); do
    [[ "$(psql_on postgres-shard-2 postgres "SELECT count(*) FROM pg_stat_replication WHERE state = 'streaming'" 2>/dev/null)" -ge 1 ]] 2>/dev/null && { mark standby_streaming; break; }
    sleep 1
  done
fi
sleep "$AFTER_SECONDS"
mark traffic_stop; touch "$OUT/stop"

echo "== $(date +%T) settling (at most $SETTLE_TIMEOUT s)"
timeout $((SETTLE_TIMEOUT + 180)) docker wait "$traffic" > /dev/null 2>&1
docker logs "$traffic" > "$OUT/traffic.log" 2>&1
docker rm -f "$traffic" > /dev/null 2>&1
[[ -f "$OUT/report.txt" ]] || { echo "no report; traffic log:" >&2; tail -n 30 "$OUT/traffic.log"; exit 1; }

echo "== databases"
q="SELECT current_database(),
  (SELECT count(*) FROM wallets),
  (SELECT count(*) FROM wallets w WHERE w.balance_minor <> coalesce((SELECT sum(l.amount_minor) FROM ledger_entries l WHERE l.wallet_id = w.id AND l.account = 'Wallet'), 0)),
  (SELECT count(*) FROM (SELECT posting_id FROM ledger_entries GROUP BY posting_id HAVING sum(amount_minor) <> 0) p),
  (SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries),
  (SELECT count(*) FROM (SELECT posting_id, wallet_id FROM ledger_entries WHERE wallet_id IS NOT NULL GROUP BY 1, 2 HAVING count(*) > 1) d),
  (SELECT count(*) FROM (SELECT transfer_id FROM transfer_receipts GROUP BY 1 HAVING count(*) > 1) r),
  (SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing'),
  (SELECT count(*) FROM transfers WHERE status IN ('Screening', 'Settling')),
  (SELECT count(*) FROM wallets WHERE wallet_vshard(customer_id) <> vshard)"
printf "   %-10s %8s %18s %20s %10s %15s %18s %9s %5s %10s\n" shard wallets ledger_ne_balance unbalanced_postings ledger_sum duplicate_lines duplicate_receipts clearing open misplaced
fail=0; clearing=0
for pair in "postgres wallet" "postgres-shard-2 wallet_02"; do
  set -- $pair
  row=$(psql_on "$1" "$2" "$q") || { echo "   $2: query failed"; fail=1; continue; }
  read -r db wallets ne unbal lsum dupl dupr clr open misplaced <<< "$row"
  printf "   %-10s %8s %18s %20s %10s %15s %18s %9s %5s %10s\n" "$db" "$wallets" "$ne" "$unbal" "$lsum" "$dupl" "$dupr" "$clr" "$open" "$misplaced"
  clearing=$((clearing + clr))
  [[ "$ne$unbal$lsum$dupl$dupr$open$misplaced" == 0000000 ]] || fail=1
done
echo "   clearing over both shards: $clearing"; [[ $clearing -eq 0 ]] || fail=1
# Every completed two-leg transfer has a credited receipt on the other shard, and every credited receipt belongs to a
# completed transfer (a refused credit's transfer is Rejected, its receipt Refused).
sent=$( { psql_on postgres wallet "SELECT id, status FROM transfers WHERE via_clearing"; psql_on postgres-shard-2 wallet_02 "SELECT id, status FROM transfers WHERE via_clearing"; } | sort)
recv=$( { psql_on postgres wallet "SELECT transfer_id, status FROM transfer_receipts WHERE via_clearing"; psql_on postgres-shard-2 wallet_02 "SELECT transfer_id, status FROM transfer_receipts WHERE via_clearing"; } | sort)
legs=$(join -a1 -a2 -e none -o 0,1.2,2.2 <(echo "$sent") <(echo "$recv") | awk '{print $2 "/" $3}' | sort | uniq -c | tr '\n' ' ')
echo "   two-leg transfers (sender status / receipt status): $legs"
echo "$legs" | grep -Eq "Completed/(none|Refused)|Rejected/Credited|none/" && fail=1
grep -q "MISMATCH" "$OUT/report.txt" && fail=1
grep -q "still open: {'top-ups': \[\], 'transfers': \[\]}" "$OUT/report.txt" || fail=1
echo "   correctness: $([[ $fail -eq 0 ]] && echo OK || echo FAILED)"

if [[ "$STORYLINE" == 1 ]]; then
  echo "== $(date +%T) storyline through the gateway"
  G=$GATEWAY_URL
  docker run --rm --name "shard-drill-storyline-$$" --network host -v "$NUGET_VOLUME":/root/.nuget/packages -v "$repo":/src -w /src \
    -e STORYLINE_KYC_URL=$G/kyc -e STORYLINE_WALLET_URL=$G/wallet -e STORYLINE_SCREENING_URL=$G/screening \
    -e STORYLINE_PAYOUT_URL=$G/payout -e STORYLINE_ACCOUNTING_URL=$G/accounting -e STORYLINE_SANDBOX_URL="$SANDBOX_URL" \
    mcr.microsoft.com/dotnet/sdk:10.0 dotnet test tests/Storyline.EndToEndTests --logger "console;verbosity=normal" > "$OUT/storyline.log" 2>&1
  echo "   storyline exit $?: $(grep -E "^ *(Total tests|Passed|Failed):" "$OUT/storyline.log" | tr -s ' ' | tr '\n' ' ')"
fi
echo "== report: $OUT/report.txt"
exit $fail
