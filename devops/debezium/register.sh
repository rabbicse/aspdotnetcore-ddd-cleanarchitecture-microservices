#!/bin/sh
# One-shot (debezium-init, compose.screening.yml): registers or updates every connector in this folder with Kafka
# Connect, then waits until each connector and its task run. Idempotent: PUT /connectors/<name>/config creates the
# connector or replaces its config, and a config that did not change restarts nothing.
#
# <name>.json holds the connector config (no secrets: the password is "${env:...}", resolved by the Connect worker's
# EnvVarConfigProvider, so it is never stored in the connect-configs topic or shown by GET /connectors/<name>/config).
#
# Environment:
#   CONNECT_URL        (default http://kafka-connect:8083)
#   CONNECTORS_DIR     (default /debezium)
#   CONNECT_WAIT_SECS  (default 120) how long to wait for RUNNING
#   CONNECTOR_EXTRA_CONFIG  (default empty) JSON members added to every connector config, e.g. '"slot.failover": "true"'
#                      (the ha overlay, compose.screening.ha.yml: a PostgreSQL 17+ failover slot that the standby keeps
#                      in sync). Each <name>.json must open with "{" alone on its first line.
set -eu

url="${CONNECT_URL:-http://kafka-connect:8083}"
dir="${CONNECTORS_DIR:-/debezium}"
wait_secs="${CONNECT_WAIT_SECS:-120}"
extra="${CONNECTOR_EXTRA_CONFIG:-}"

for file in "$dir"/*.json; do
  name="$(basename "$file" .json)"
  if [ -n "$extra" ]; then
    { printf '{\n  %s,\n' "$extra"; sed '1d' "$file"; } > "/tmp/$name.json"
    file="/tmp/$name.json"
  fi
  code="$(curl -sS -o /tmp/put.out -w '%{http_code}' -X PUT -H 'Content-Type: application/json' \
    --data-binary "@$file" "$url/connectors/$name/config")"
  case "$code" in
    200|201) echo "debezium-init: connector $name registered (HTTP $code)" ;;
    *) echo "debezium-init: registering $name failed (HTTP $code)" >&2; cat /tmp/put.out >&2; exit 1 ;;
  esac

  waited=0
  while :; do
    status="$(curl -sS "$url/connectors/$name/status" || true)"
    # Compact JSON: {"name":..,"connector":{"state":"RUNNING",..},"tasks":[{"id":0,"state":"RUNNING",..}],..}
    connector_state="$(printf '%s' "$status" | sed -n 's/.*"connector":{"state":"\([A-Z]*\)".*/\1/p')"
    task_states="$(printf '%s' "$status" | sed -n 's/.*"tasks":\[\(.*\)\].*/\1/p' | grep -o '"state":"[A-Z]*"' | sort -u | tr '\n' ' ')"
    if [ "$connector_state" = "RUNNING" ] && [ "$task_states" = '"state":"RUNNING" ' ]; then
      echo "debezium-init: connector $name and its task are RUNNING"
      break
    fi
    if printf '%s' "$task_states $connector_state" | grep -q 'FAILED'; then
      echo "debezium-init: connector $name FAILED:" >&2
      printf '%s\n' "$status" >&2
      exit 1
    fi
    if [ "$waited" -ge "$wait_secs" ]; then
      echo "debezium-init: connector $name not RUNNING after ${wait_secs}s: $status" >&2
      exit 1
    fi
    sleep 2
    waited=$((waited + 2))
  done
done
