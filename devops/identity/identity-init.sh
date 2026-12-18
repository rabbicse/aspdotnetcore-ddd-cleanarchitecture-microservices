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
#                Patched on every run, so a changed setting reaches an existing app: allowed_origins, the WebAuthn
#                relying party (webauthn_rp_id, webauthn_origins: security keys and passkeys) and track_devices
#                (known devices: device tokens, the new-device email, "remember this device" at the MFA step).
#   tenant       mfa_remember_days (days a device chosen at the MFA step may skip it; 0 turns that off), every run.
#
# Customers need no role: a customer is any user signed in through wallet-app, and a service lets them act only on
# resources whose owner is the token's "sub".
#
# Runs in the curlimages/curl image (sh, curl, sed, tr; no jq), like Chabi's own examples/setup.sh.
#
# Environment: CHABI_URL (default http://chabi:8080), CHABI_ADMIN_KEY,
#              IDENTITY_TENANT_SLUG (default wallet),
#              IDENTITY_APP_ORIGINS        JSON array: browser origins of wallet-app (allowed_origins)
#                                          default ["http://localhost:13080","http://localhost:3000"]
#              IDENTITY_WEBAUTHN_RP_ID     relying party ID (default localhost: http:// origins are allowed only then)
#              IDENTITY_WEBAUTHN_ORIGINS   JSON array: where WebAuthn answers may come from (webauthn_origins)
#                                          default ["http://localhost:13080","http://localhost:3000"] (web, npm run dev)
#              IDENTITY_TRACK_DEVICES      true | false (default true)
#              IDENTITY_MFA_REMEMBER_DAYS  0 to 30 (default 14)
set -eu

: "${CHABI_ADMIN_KEY:?}"
chabi="${CHABI_URL:-http://chabi:8080}"
slug="${IDENTITY_TENANT_SLUG:-wallet}"
default_origins='["http://localhost:13080","http://localhost:3000"]'
origins="${IDENTITY_APP_ORIGINS:-$default_origins}"
rp_id="${IDENTITY_WEBAUTHN_RP_ID:-localhost}"
webauthn_origins="${IDENTITY_WEBAUTHN_ORIGINS:-$default_origins}"
track_devices="${IDENTITY_TRACK_DEVICES:-true}"
remember_days="${IDENTITY_MFA_REMEMBER_DAYS:-14}"
case "$track_devices" in true|false) ;; *) echo "identity-init: IDENTITY_TRACK_DEVICES must be true or false" >&2; exit 1 ;; esac
case "$remember_days" in ''|*[!0-9]*) echo "identity-init: IDENTITY_MFA_REMEMBER_DAYS must be 0 to 30" >&2; exit 1 ;; esac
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

# Remembered devices skip the MFA step for this many days (only through applications that track devices).
status="$(api PATCH "$t" "{\"mfa_remember_days\":$remember_days}")"
[ "$status" = 200 ] || fail "setting the tenant's mfa_remember_days returned $status"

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
app_line="$(tr '{' '\n' < "$body" | grep '"name":"wallet-app"' || true)"
client_id="$(printf '%s' "$app_line" | field client_id)"
app_id="$(printf '%s' "$app_line" | field id)"
if [ -z "$client_id" ]; then
  status="$(api POST "$t/applications" "{\"name\":\"wallet-app\",\"type\":\"public\",\"allowed_origins\":$origins}")"
  [ "$status" = 201 ] || fail "creating application 'wallet-app' returned $status"
  client_id="$(field client_id < "$body")"
  app_id="$(tr ',' '\n' < "$body" | field id)"
  echo "identity-init: created application 'wallet-app'"
fi
[ -n "$client_id" ] || fail "application 'wallet-app' has no client_id"
[ -n "$app_id" ] || fail "application 'wallet-app' has no id"

# Every run: the settings below win over whatever the app had (PATCH keeps the fields it does not name).
settings="{\"allowed_origins\":$origins,\"webauthn_rp_id\":\"$rp_id\",\"webauthn_origins\":$webauthn_origins,\"track_devices\":$track_devices}"
status="$(api PATCH "$t/applications/$app_id" "$settings")"
[ "$status" = 200 ] || fail "updating application 'wallet-app' returned $status"

echo "identity-init: ready. tenant=$tenant webauthn_rp_id=$rp_id track_devices=$track_devices mfa_remember_days=$remember_days"
echo "identity-init: WALLET_APP_CLIENT_ID=$client_id   (put it in devops/.env: the APIs' Auth:Audiences)"
