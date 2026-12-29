#!/usr/bin/env bash
# The resharding drill (docs/design/11-postgres-sharding-plan.md, section 7, S3): moves virtual shards 32-63 from
# "wallet" to "wallet_02" with wallet-reshard while load.py keeps money moving and the storyline runs, then checks that
# no money was lost or made twice and that only the moving virtual shards saw 503s.
#
# Start the stack first with every virtual shard on "wallet" (from the repository root):
#
#   WALLET_SHARD_1_VSHARDS=0-63 WALLET_SHARD_2_VSHARDS= devops/scripts/up.sh all scale ha shard
#   WALLET_SHARD_1_VSHARDS=0-63 WALLET_SHARD_2_VSHARDS= devops/drills/wallet-reshard/drill.sh
#
# Settings (environment): OVERLAYS (all scale ha shard), DC (the compose command; default
# "devops/scripts/up.sh $OVERLAYS --"), GATEWAY (http://localhost:18090), SANDBOX (http://localhost:18099), VSHARDS
# (32-63), TO (wallet_02), CUSTOMERS (32), WORKERS (2), PAUSE (0.4 s between a worker's operations), WARM (30 s of
# load before the move), AFTER (60 s after it), STORYLINE (1: run tests/Storyline.EndToEndTests during and after the
# move, in the .NET SDK image),
# STORYLINE_DOCKER_ARGS (extra docker run arguments, a NuGet cache volume say), OUT (the report folder).
#
# Exit 0 when everything held: the move done, load.py's money check, ledgers at zero, 503s only on the moving virtual
# shards, the storyline passed (both runs).
set -uo pipefail

cd "$(dirname "$0")/../../.."
OVERLAYS="${OVERLAYS:-all scale ha shard}"
DC="${DC:-devops/scripts/up.sh $OVERLAYS --}"
GATEWAY="${GATEWAY:-http://localhost:18090}"
SANDBOX="${SANDBOX:-http://localhost:18099}"
VSHARDS="${VSHARDS:-32-63}"
TO="${TO:-wallet_02}"
CUSTOMERS="${CUSTOMERS:-32}"
WORKERS="${WORKERS:-2}"
PAUSE="${PAUSE:-0.4}"
WARM="${WARM:-30}"
AFTER="${AFTER:-60}"
STORYLINE="${STORYLINE:-1}"
STORYLINE_DOCKER_ARGS="${STORYLINE_DOCKER_ARGS:-}"
OUT="${OUT:-devops/drills/wallet-reshard/out/$(date +%Y%m%d-%H%M%S)}"
mkdir -p "$OUT"
NAME="wallet-reshard-drill-$$"
LOAD_PID=""
STOP="$OUT/stop"

say() { echo "$(date +%T) $*" | tee -a "$OUT/drill.log"; }
dc() { $DC "$@"; }
psql_on() { # psql_on <service> <database> <sql>
  dc exec -T "$1" psql -X -q -U postgres -d "$2" -P pager=off -c "$3"
}
finish() {
  touch "$STOP"
  [ -n "$LOAD_PID" ] && { timeout 400 tail --pid="$LOAD_PID" -f /dev/null 2>/dev/null || kill "$LOAD_PID" 2>/dev/null; }
  docker rm -f "$NAME-storyline-during" "$NAME-storyline-after" >/dev/null 2>&1 || true
}
trap finish EXIT

storyline() { # storyline <name>: the cross-service E2E against the gateway, in the SDK image
  docker run --rm --name "$NAME-storyline-$1" --network host $STORYLINE_DOCKER_ARGS -v "$PWD":/src -w /src \
    -e STORYLINE_KYC_URL="$GATEWAY/kyc" -e STORYLINE_WALLET_URL="$GATEWAY/wallet" -e STORYLINE_SCREENING_URL="$GATEWAY/screening" \
    -e STORYLINE_PAYOUT_URL="$GATEWAY/payout" -e STORYLINE_ACCOUNTING_URL="$GATEWAY/accounting" -e STORYLINE_SANDBOX_URL="$SANDBOX" \
    mcr.microsoft.com/dotnet/sdk:10.0 dotnet test tests/Storyline.EndToEndTests --logger "console;verbosity=normal" > "$OUT/storyline-$1.log" 2>&1
}

# Rows per table and virtual shard, the money, per database (only the virtual shards the map gives it).
SNAPSHOT="
SELECT 'wallets' AS t, count(*) AS rows, coalesce(sum(balance_minor), 0) AS amount FROM wallets
UNION ALL SELECT 'ledger (sum, must be 0)', count(*), coalesce(sum(amount_minor), 0) FROM ledger_entries
UNION ALL SELECT 'ledger Wallet lines', count(*), coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Wallet'
UNION ALL SELECT 'ledger CardGateway', count(*), coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'CardGateway'
UNION ALL SELECT 'ledger Bank', count(*), coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Bank'
UNION ALL SELECT 'ledger Clearing', count(*), coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing'
UNION ALL SELECT 'wallets whose balance is not their ledger', count(*), 0 FROM wallets w
  WHERE w.balance_minor <> coalesce((SELECT sum(amount_minor) FROM ledger_entries e WHERE e.wallet_id = w.id AND e.account = 'Wallet'), 0)
UNION ALL SELECT 'clearing mismatch (balance - Settling - two-leg sent + two-leg received)', 0,
  (SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing')
  - (SELECT coalesce(sum(amount_minor), 0) FROM transfers WHERE via_clearing AND status IN ('Settling', 'Completed'))
  + (SELECT coalesce(sum(amount_minor), 0) FROM transfer_receipts WHERE via_clearing AND status = 'Credited')
UNION ALL SELECT 'transfers', count(*), coalesce(sum(amount_minor), 0) FROM transfers
UNION ALL SELECT 'transfers via clearing', count(*), coalesce(sum(amount_minor), 0) FROM transfers WHERE via_clearing
UNION ALL SELECT 'transfers settling', count(*), coalesce(sum(amount_minor), 0) FROM transfers WHERE status = 'Settling'
UNION ALL SELECT 'receipts', count(*), coalesce(sum(amount_minor), 0) FROM transfer_receipts
UNION ALL SELECT 'top-ups', count(*), coalesce(sum(amount_minor), 0) FROM top_ups
UNION ALL SELECT 'withdrawals', count(*), coalesce(sum(amount_minor), 0) FROM withdrawals;"
VSHARD_ROWS="SELECT vshard, count(*) AS wallets, sum(balance_minor) AS balance FROM wallets GROUP BY vshard ORDER BY vshard;"

snapshot() { # snapshot <label>
  for target in "postgres wallet" "postgres-shard-2 $TO"; do
    set -- $target
    { echo "== $1/$2"; psql_on "$1" "$2" "$SNAPSHOT"; psql_on "$1" "$2" "$VSHARD_ROWS"; } >> "$OUT/snapshot-$label.txt" 2>&1
  done
}

say "drill: move virtual shards $VSHARDS to $TO under load; report in $OUT"
say "map before:"; dc run --rm --no-deps -T wallet-reshard status 2>&1 | tee "$OUT/status-before.txt" | sed -n '1,3p'

say "load: $CUSTOMERS customers, $WORKERS workers"
rm -f "$STOP"
python3 devops/drills/wallet-reshard/load.py --gateway "$GATEWAY" --out "$OUT/load" --stop-file "$STOP" \
  --customers "$CUSTOMERS" --workers "$WORKERS" --pause "$PAUSE" --moving "$VSHARDS" > "$OUT/load.log" 2>&1 &
LOAD_PID=$!
for _ in $(seq 1 600); do [ -f "$OUT/load/steady" ] && break; kill -0 "$LOAD_PID" 2>/dev/null || break; sleep 1; done
[ -f "$OUT/load/steady" ] || { say "load did not reach steady state"; cat "$OUT/load.log"; exit 1; }
say "load steady; $WARM s before the move"; sleep "$WARM"

label=before; snapshot
STORY_PID=""
if [ "$STORYLINE" = 1 ]; then
  storyline during & STORY_PID=$!
  # The move's freeze comes some 25 s after the tool starts (container, copy); the storyline's tests take about a
  # minute once built. Start the move when they start, so the freeze lands in the middle of them.
  for _ in $(seq 1 300); do grep -q "Starting: *Storyline" "$OUT/storyline-during.log" 2>/dev/null && break; sleep 1; done
  say "storyline (during): tests started"
fi

say "plan"; dc run --rm --no-deps -T wallet-reshard plan --vshards "$VSHARDS" --to "$TO" > "$OUT/reshard-plan.txt" 2>&1; cat "$OUT/reshard-plan.txt" | tee -a "$OUT/drill.log"
say "move"
started=$(date +%s.%N)
dc run --rm --no-deps -T wallet-reshard move --vshards "$VSHARDS" --to "$TO" > "$OUT/reshard-move.txt" 2>&1
MOVE_EXIT=$?
ended=$(date +%s.%N)
cat "$OUT/reshard-move.txt" | tee -a "$OUT/drill.log"
say "move exit $MOVE_EXIT in $(awk "BEGIN{printf \"%.1f\", $ended - $started}") s (container start included)"

STORY_DURING=skipped
if [ -n "$STORY_PID" ]; then
  timeout 900 tail --pid="$STORY_PID" -f /dev/null; wait "$STORY_PID"; STORY_DURING=$?
  say "storyline during: exit $STORY_DURING (its tests ended at $(date -r "$OUT/storyline-during.log" +%T))"; grep -E "Passed!|Failed!|^\s+Failed " "$OUT/storyline-during.log" | tee -a "$OUT/drill.log"
fi

say "$AFTER s of load after the move"; sleep "$AFTER"
touch "$STOP"; timeout 600 tail --pid="$LOAD_PID" -f /dev/null; wait "$LOAD_PID"; LOAD_EXIT=$?; LOAD_PID=""
tail -n 4 "$OUT/load.log" | tee -a "$OUT/drill.log"

label=after; snapshot
dc run --rm --no-deps -T wallet-reshard status > "$OUT/status-after.txt" 2>&1; cat "$OUT/status-after.txt" | tee -a "$OUT/drill.log"

STORY_AFTER=skipped
if [ "$STORYLINE" = 1 ]; then
  storyline after; STORY_AFTER=$?
  say "storyline after: exit $STORY_AFTER"; grep -E "Passed!|Failed!|^\s+Failed " "$OUT/storyline-after.log" | tee -a "$OUT/drill.log"
fi

# ---- report ----
python3 - "$OUT" <<'PY' | tee -a "$OUT/drill.log"
import json, re, sys, datetime
out = sys.argv[1]
s = json.load(open(f"{out}/load/summary.json"))
move = open(f"{out}/reshard-move.txt").read()
def at(pattern):
    m = re.search(r"^(\d\d:\d\d:\d\d\.\d+) .*" + pattern, move, re.M)
    return m.group(1) if m else None
fmt = lambda t: datetime.datetime.fromtimestamp(t, datetime.timezone.utc).strftime("%H:%M:%S.%f")[:-3] if t else "-"
print("== report")
print(f"move: copy from {at('move [0-9a-f]+: virtual shards')} ; frozen at {at('freeze: map version')} ; unfrozen at {at('unfreezes')} ; done at {at(': done')}")
print(f"503 window seen by the load: {(s['status_503_last'] - s['status_503_first']):.1f} s" if s['status_503'] else "no 503")
print(f"requests {s['requests']}; 503: {s['status_503']} ({s['status_503_wallets']} wallets, first {fmt(s['status_503_first'])}, last {fmt(s['status_503_last'])} UTC), off the moving virtual shards: {s['status_503_off_the_moving_vshards']}; 429: {s['status_429']}; 409 (retried): {s['status_409_retried']}; other errors: {s['other_errors']}")
print(f"load by op and status: {json.dumps(s['load_requests_by_op_and_status'])}")
print(f"operations {s['operations']}: {json.dumps(s['outcomes'])}; without an outcome: {s['without_outcome']}")
print(f"money (load.py): {json.dumps(s['money'])}")
PY
for label in before after; do echo "== snapshot $label"; cat "$OUT/snapshot-$label.txt"; done >> "$OUT/drill.log"

ok=0
[ "$MOVE_EXIT" = 0 ] || ok=1
[ "$LOAD_EXIT" = 0 ] || ok=1
[ "$STORY_DURING" = 0 ] || [ "$STORY_DURING" = skipped ] || ok=1
[ "$STORY_AFTER" = 0 ] || [ "$STORY_AFTER" = skipped ] || ok=1
for target in "postgres wallet" "postgres-shard-2 $TO"; do
  set -- $target
  sums=$(dc exec -T "$1" psql -X -At -U postgres -d "$2" -c "SELECT (SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries) || ' ' || ((SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing') - (SELECT coalesce(sum(amount_minor), 0) FROM transfers WHERE via_clearing AND status IN ('Settling', 'Completed')) + (SELECT coalesce(sum(amount_minor), 0) FROM transfer_receipts WHERE via_clearing AND status = 'Credited')) || ' ' || (SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing')")
  say "$2: ledger sum, clearing mismatch, clearing balance: $sums"
  set -- $sums
  [ "$1" = 0 ] && [ "$2" = 0 ] || ok=1
done
say "move $MOVE_EXIT, load $LOAD_EXIT, storyline during $STORY_DURING, after $STORY_AFTER: $([ $ok = 0 ] && echo DRILL OK || echo DRILL FAILED)"
exit $ok
