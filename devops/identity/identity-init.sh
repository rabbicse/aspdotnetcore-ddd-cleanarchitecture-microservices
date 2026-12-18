#!/bin/sh
# Prepares Chabi (the identity provider) for the wallet platform. Safe to run on every start (idempotent): it creates
# what is missing and resets the operator role's permissions to the list below. It never deletes anything.
#
#   tenant       slug "wallet"
#   permissions  kyc:read kyc:review screening:read screening:admin wallet:read wallet:operate payout:read analytics:read accounting:read accounting:adjust realtime:read
#   role         operator  (back office: every permission above)
#                Only permissions an endpoint checks are granted. screening:review was dropped (no endpoint used it);
#                on an existing tenant the role loses it on the next run, and the unused permission itself stays.
#   application  wallet-app, public (no secret): the web and mobile clients, and how you get a dev token.
#                Its client_id is the audience every API accepts (Auth:Audiences). Chabi generates it on the first run;
#                this script prints it on every run (docker compose logs identity-init).
#
# Customers need no role: a customer is any user signed in through wallet-app, and a service lets them act only on
# resources whose owner is the token's "sub".
#
# Runs in the curlimages/curl image (sh, curl, sed, tr; no jq), like Chabi's own examples/setup.sh.
#
# Environment: CHABI_URL (default http://chabi:8080), CHABI_ADMIN_KEY,
#              IDENTITY_TENANT_SLUG (default wallet), IDENTITY_APP_ORIGINS (JSON array, default ["http://localhost:3000"])
set -eu

: "${CHABI_ADMIN_KEY:?}"
chabi="${CHABI_URL:-http://chabi:8080}"
slug="${IDENTITY_TENANT_SLUG:-wallet}"
origins="${IDENTITY_APP_ORIGINS:-[\"http://localhost:3000\"]}"
operator_permissions="kyc:read kyc:review screening:read screening:admin wallet:read wallet:operate payout:read analytics:read accounting:read accounting:adjust realtime:read"
body="$(mktemp)"
trap 'rm -f "$body"' EXIT

# api METHOD PATH [JSON]: the body goes to $body, the HTTP status to stdout.
api() {
  curl -sS -o "$body" -w '%{http_code}' -X "$1" "$chabi$2" \
    -H "Authorization: Bearer $CHABI_ADMIN_KEY" -H "Content-Type: application/json" ${3:+-d "$3"}
}
# field NAME: the first "NAME":"value" in stdin.
field() { sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p" | head -n 1; }
# find_id NAME_FIELD VALUE: the id of the list item in $body whose NAME_FIELD is VALUE.
find_id() { tr '{' '\n' < "$body" | grep "\"$1\":\"$2\"" | field id; }
fail() { echo "identity-init: $*" >&2; cat "$body" >&2; echo >&2; exit 1; }

attempt=1
until curl -sSf -o /dev/null "$chabi/readyz" 2> /dev/null; do
  [ "$attempt" -ge 60 ] && { echo "identity-init: $chabi is not ready" >&2; exit 1; }
  attempt=$((attempt + 1))
  sleep 2
done

# ---- tenant ------------------------------------------------------------------------------------------------------
status="$(api POST /api/v1/tenants "{\"slug\":\"$slug\",\"name\":\"Digital wallet\"}")"
case "$status" in
  201) tenant="$(field id < "$body")"; echo "identity-init: created tenant '$slug'" ;;
  409) [ "$(api GET '/api/v1/tenants?limit=100')" = 200 ] || fail "listing tenants failed"
       tenant="$(find_id slug "$slug")" ;;
  *)   fail "creating tenant '$slug' returned $status" ;;
esac
[ -n "$tenant" ] || fail "tenant '$slug' not found"
t="/api/v1/tenants/$tenant"

# ---- permissions and the operator role ---------------------------------------------------------------------------
for permission in $operator_permissions; do
  status="$(api POST "$t/permissions" "{\"name\":\"$permission\"}")"
  case "$status" in 201|409) ;; *) fail "creating permission '$permission' returned $status" ;; esac
done

list=""
for permission in $operator_permissions; do list="$list${list:+,}\"$permission\""; done
status="$(api POST "$t/roles" "{\"name\":\"operator\",\"description\":\"Back office: KYC review, screening checks, sanctions list\",\"permissions\":[$list]}")"
case "$status" in
  201) echo "identity-init: created role 'operator'" ;;
  409) [ "$(api GET "$t/roles?limit=100")" = 200 ] || fail "listing roles failed"
       role="$(find_id name operator)"
       [ -n "$role" ] || fail "role 'operator' not found"
       status="$(api PUT "$t/roles/$role/permissions" "{\"permissions\":[$list]}")"
       case "$status" in 200|204) ;; *) fail "updating the operator role's permissions returned $status" ;; esac ;;
  *)   fail "creating role 'operator' returned $status" ;;
esac

# ---- application ---------------------------------------------------------------------------------------------------
[ "$(api GET "$t/applications?limit=100")" = 200 ] || fail "listing applications failed"
client_id="$(tr '{' '\n' < "$body" | grep '"name":"wallet-app"' | field client_id)"
if [ -z "$client_id" ]; then
  status="$(api POST "$t/applications" "{\"name\":\"wallet-app\",\"type\":\"public\",\"allowed_origins\":$origins}")"
  [ "$status" = 201 ] || fail "creating application 'wallet-app' returned $status"
  client_id="$(field client_id < "$body")"
  echo "identity-init: created application 'wallet-app'"
fi
[ -n "$client_id" ] || fail "application 'wallet-app' has no client_id"

echo "identity-init: ready. tenant=$tenant"
echo "identity-init: WALLET_APP_CLIENT_ID=$client_id   (put it in devops/.env: the APIs' Auth:Audiences)"
