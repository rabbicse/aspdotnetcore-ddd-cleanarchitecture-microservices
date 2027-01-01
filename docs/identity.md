# Identity: Chabi

The platform's identity provider is [Chabi](https://github.com/rabbicse/chabi), a Go identity server. It owns users,
passwords, sessions, roles and permissions. The services own none of that: each API only **verifies the access tokens**
Chabi issues, locally, against Chabi's public keys. No service calls Chabi on a request.

New to Chabi? [Watch: getting started (13 min)](https://youtu.be/1h99Wk0FDQ8): start it in Docker, sign in from seven
languages, protect an API (ASP.NET Core included) and try five attacks.

## What Chabi issues

| | |
|---|---|
| Access token | JWT signed **RS512** (`CHABI_ACCESS_TOKEN_ALG`), `kid` in the header, 15 minutes by default |
| Claims | `iss` (= `CHABI_ISSUER`), `sub` (user id), `aud` and `client_id` (the application signed in through), `tid` (tenant), `sid` (session), `roles`, `permissions`, `token_use: "access"` |
| Keys | `GET /.well-known/jwks.json` (each key listed once per algorithm); discovery at `/.well-known/openid-configuration` |
| Refresh token | Opaque `chr_…`, single use, rotated on every refresh; presenting a used one revokes the whole session (`refresh_token_reused`) |
| Grants | Direct login (`POST /api/v1/auth/login`), authorization code + PKCE, refresh, client credentials |
| Refresh | Two equivalent endpoints (same service call): `POST /api/v1/auth/refresh`, JSON `{client_id, refresh_token}` → `{"data": tokens}`, refused with `401` `{"error": {"code": "invalid_refresh_token" \| "refresh_token_reused"}}`; and the OAuth token endpoint `POST /api/v1/oauth/token`, form `grant_type=refresh_token`, → bare tokens, refused with `400` `{"error": "invalid_grant"}`. Both clients use `/api/v1/auth/refresh`, next to `/login` and `/logout` |

An ID token (OpenID Connect, `token_use: "id"`) is signed by the same keys and has the same issuer and audience; the
APIs refuse it.

## Token flow

```text
client (web, mobile, curl) --email+password, client_id--> Chabi /api/v1/auth/login --> access + refresh token
client --client_id, refresh token--> Chabi /api/v1/auth/refresh --> new access + new refresh token (old one spent)
       refused (401) --> the client signs the user out; Chabi unreachable or 5xx --> the session is kept, retried later
client --Authorization: Bearer <access token>--> KYC / Wallet / Screening / Payout API
API: signature (JWKS, cached; re-read on an unknown kid, at most every 30 s), alg = RS512, iss, aud, exp/nbf,
     token_use = access  -->  401 if any fails; then the endpoint checks permissions or ownership --> 403
```

Everything goes through the public application **`wallet-app`** (no client secret: web and mobile clients cannot keep
one). Its `client_id` is the `aud` of every user token and the one audience the APIs accept.

## Roles and permissions

Tenant `wallet`, created by `identity-init` (`devops/identity/identity-init.sh`):

| Who | How they are recognised | Can |
|---|---|---|
| Customer | Any user signed in through `wallet-app`; no role | Act on their own resources only: the API compares the token's `sub` with the resource's owner |
| Operator (back office) | Role `operator` | `kyc:read`, `kyc:review` (verify, reject), `screening:read`, `screening:admin`, `wallet:read`, `wallet:operate`, `payout:read`, `analytics:read`, `accounting:read`, `accounting:adjust`, `realtime:read` |
| Service | Not used | Services talk over Kafka only; none calls another over HTTP |

Per service:

| Service | Customer | Operator permission |
|---|---|---|
| KYC | registers one customer record (owned by their `sub`; a second is `409`), reads it (`GET /api/customers/me`) and updates it, uploads and downloads its documents, reads their own jobs; anyone else's is `403` | `kyc:read` (list, search, analytics), `kyc:review` (verify, reject, delete); either one reaches every customer, document and job |
| Wallet | their own wallet (`GET /api/wallets/me`), its ledger, top-ups, transfers out of it and withdrawals; the transfers they receive; any customer's wallet id and currency (to address a transfer) | `wallet:read` (read any wallet, ledger, transfer, withdrawal), `wallet:operate` (also top up, transfer from and withdraw from any wallet) |
| Screening | — | `screening:read` (`GET /api/screenings`, search), `screening:admin` (`/api/sanctions` changes). There is no `screening:review`: no endpoint overrides a screening decision, so the permission is not granted (removed from `identity-init`; a role that had it loses it on the next start) |
| Payout | — (withdrawals go through Wallet) | `payout:read` (`GET /api/payouts`) |
| Analytics (Go) | — | `analytics:read` (`GET /api/analytics/*`; checked only with the `identity` overlay, see `microservices/Analytics/README.md`) |

All four APIs verify tokens. KYC and Wallet limit a customer's token to their own resources: KYC records the `sub` of
the token that registered the customer as its owner (`Customer.OwnerId`, checked through `ICurrentCaller`), publishes
it in `kyc.customer-verified.v1` (`ownerId`), and Wallet gives the wallet the same owner. Both expose the caller's own
resource at `.../me`. The permission and ownership tables are in KYC's
[API reference](../microservices/KYC/docs/api.md#authentication) and Wallet's [API reference](../microservices/Wallet/docs/api.md#auth).

An endpoint asks for a permission with
`.RequireAuthorization(policy => policy.RequireClaim("permissions", "kyc:review"))`. Roles and permissions in a token
are a snapshot: a change shows in the next token (at the latest after 15 minutes).

## In the services

Wallet, Screening and Payout share the same wiring, `Infrastructure/Authentication/AuthenticationExtensions.cs`
(`builder.AddAuth()`); KYC has a copy in `KYC.Identity.Infrastructure` that also registers the policies `kyc:read` and
`kyc:review` (allow-all when auth is off). Wallet's also registers `wallet:read` and `wallet:operate`, and like KYC's
provides the application's `ICurrentCaller` (`sub`, operator or not) for the ownership checks. All are configured by the `Auth` section:

| Setting | Meaning | Compose value |
|---|---|---|
| `Auth:Enabled` | Require a token on every endpoint but `/health/*` (and `/openapi` outside Production) | `true`; `false` in `Development`, `Docker` and `Testing` (the `identity` overlay sets `Auth__*` on the APIs) |
| `Auth:Authority` | Chabi's base URL as the service reaches it; JWKS = `{Authority}/.well-known/jwks.json` | `http://chabi:8080` |
| `Auth:Issuer` | Expected `iss` (Chabi's `CHABI_ISSUER`); defaults to the authority | `http://localhost:18080` |
| `Auth:Audiences` | Accepted `aud` values | `[ WALLET_APP_CLIENT_ID ]` (`Auth__Audiences__0`) |
| `Auth:Algorithms` | Pinned algorithms | `[ "RS512" ]` |
| `Auth:ClockSkew` | Tolerance on `exp`/`nbf` | `00:00:05` |
| `Auth:RequireHttpsMetadata` | Refuse an `http://` authority | `false` (local stack only) |

`GET /api/me` (Wallet, Screening, Payout) returns the caller's `sub`, `client_id`, `tid`, roles and permissions: a quick check of a token. The
startup fails when auth is on and the authority or the audiences are missing. Each API's `AuthTests` proves a request
without a token gets `401` with auth on and passes in `Testing`.

## Run it and get a dev token

```bash
cp devops/.env.example devops/.env        # set CHABI_ADMIN_KEY (openssl rand -hex 32) and IDENTITY_DB_PASSWORD
                                          # first start only: WALLET_APP_CLIENT_ID=pending (the overlay requires a value)
devops/scripts/up.sh identity             # PostgreSQL + PgBouncer + Chabi (built from source the first time)
devops/scripts/up.sh identity -- logs identity-init   # prints WALLET_APP_CLIENT_ID=app_…; copy it to devops/.env
devops/scripts/up.sh identity             # again: the KYC API now accepts wallet-app tokens

CHABI=http://localhost:18080 CLIENT_ID=app_…
curl -s -X POST $CHABI/api/v1/auth/register -H 'Content-Type: application/json' \
  -d "{\"client_id\":\"$CLIENT_ID\",\"email\":\"ada@example.com\",\"password\":\"dev-password-1\",\"name\":\"Ada\"}"
TOKEN=$(curl -s -X POST $CHABI/api/v1/auth/login -H 'Content-Type: application/json' \
  -d "{\"client_id\":\"$CLIENT_ID\",\"email\":\"ada@example.com\",\"password\":\"dev-password-1\"}" \
  | sed -n 's/.*"access_token":"\([^"]*\)".*/\1/p')
curl -s -H "Authorization: Bearer $TOKEN" http://localhost:<api-port>/api/me
```

Make Ada an operator (root key; the role id comes from the roles list), then log in again for a token with the
permissions:

```bash
T=$(curl -s $CHABI/api/v1/tenants -H "Authorization: Bearer $CHABI_ADMIN_KEY" | tr '{' '\n' | grep '"slug":"wallet"' | sed -n 's/.*"id":"\([^"]*\)".*/\1/p')
curl -s "$CHABI/api/v1/tenants/$T/roles" -H "Authorization: Bearer $CHABI_ADMIN_KEY"          # find "operator"
curl -s -X PUT "$CHABI/api/v1/tenants/$T/users/<user id>/roles/<role id>" -H "Authorization: Bearer $CHABI_ADMIN_KEY"
```

To run an API from the IDE against the stack: `Auth__Enabled=true Auth__Authority=http://localhost:18080
Auth__Audiences__0=$CLIENT_ID Auth__RequireHttpsMetadata=false`.

## Compose overlay

`devops/compose/compose.identity.yml` (overlay `identity`, opt-in: not part of `all`; use `up.sh all identity`): Chabi on `127.0.0.1:18080`, built from its
repository at `CHABI_GIT_REF` because it publishes no image yet; database `identity` on the shared PostgreSQL through
PgBouncer; signing keys in volume `kyc-chabi-data`; emails go to the log, or to the message sandbox when the
`notification` overlay is on too (`compose.identity.notification.yml`, SMTP to `message-sandbox:1025`, added by the
helper scripts). `identity-init` runs on every start. It also
switches the KYC API's auth on (`Auth__*` on service `api`, audience `WALLET_APP_CLIENT_ID`), and the helper scripts
add `compose.<svc>.identity.yml` for each of the `wallet`, `screening`, `payout` and `web` overlays that is on: the
three APIs then require tokens too, and the web client signs users in through Chabi. A stack with this overlay needs
tokens; the KYC E2E tests and k6 run without it (as `kyc-ci.yml` does). See
[devops/README.md](../devops/README.md#chabi-identity-provider).

## What the stack switches on

The `identity` overlay turns on the Chabi features below; the web client uses all of them
([clients/web/README.md](../clients/web/README.md#sign-in)), the mobile app the ones it supports. The settings are
shared by both clients, so their names stay put:

| Feature | Chabi setting (compose) | Set by |
|---|---|---|
| Two-step sign-in: TOTP with 10 recovery codes, security keys as a second factor | `CHABI_MFA_KEY` (required, 32+ characters, `devops/.env`; never change it while anyone uses MFA) | `compose.identity.yml` |
| Passwordless passkeys (browser apps) | `CHABI_PASSKEYS=true` | `compose.identity.yml` |
| WebAuthn relying party of `wallet-app` (security keys and passkeys) | `webauthn_rp_id` = `IDENTITY_WEBAUTHN_RP_ID` (`localhost`), `webauthn_origins` = `IDENTITY_WEBAUTHN_ORIGINS` (`["http://localhost:13080","http://localhost:3000"]`; `http://` only with the ID `localhost`, `android:apk-key-hash:…` for an Android app) | `identity-init`, PATCH on every run |
| Browser origins of `wallet-app` | `allowed_origins` = `IDENTITY_APP_ORIGINS` (same default) | `identity-init`, every run |
| Known devices: device tokens, new-device email, "remember this device" at the MFA step | `track_devices` = `IDENTITY_TRACK_DEVICES` (`true`); tenant `mfa_remember_days` = `IDENTITY_MFA_REMEMBER_DAYS` (`14`, 0 turns remembering off) | `identity-init`, every run |
| Password reset (`/api/v1/auth/password/forgot`, `/reset`; `chp_…`, 1 hour) | `CHABI_PASSWORD_RESET_URL` = `${IDENTITY_WEB_URL}/reset-password?token={token}` | `compose.identity.yml` |
| Email verification (`/api/v1/auth/email-verification/request`, `/confirm`; `chv_…`, 24 hours) | `CHABI_EMAIL_VERIFICATION_URL` = `${IDENTITY_WEB_URL}/verify-email?token={token}`; `CHABI_REQUIRE_EMAIL_VERIFICATION` (`false`) | `compose.identity.yml` |
| Emails visible in the message sandbox | `CHABI_MAILER=smtp`, `CHABI_SMTP_HOST=message-sandbox`, port 1025, `CHABI_SMTP_FROM` | `compose.identity.notification.yml` (identity + notification) |
| Per-IP rate limit on sign-in and account routes | `CHABI_RATE_LIMIT_PER_MINUTE` / `CHABI_RATE_LIMIT_BURST` (`120` / `40`; the web app calls Chabi from its server, so all web users share one IP) | `compose.identity.yml` |

Notes for clients:

- The link templates are global in Chabi (not per application): a mobile user's reset email links to the web app's
  page too (`IDENTITY_WEB_URL`, default `http://localhost:13080`).
- With `track_devices` on, a client that does not keep and send the `device.token` of its first sign-in makes a new
  device at every sign-in, and from the second device on each one sends the user a new-device email. The web app keeps
  it in an httpOnly cookie; the mobile app keeps it in secure storage (`chabi_device_token`) and sends it as
  `device_token` on `/auth/login` and `/auth/login/mfa`. Both keep it across sign-out (it names the device, not the
  session), replace it when an answer carries a new one, and offer "Remember this device" (`remember_device`) at the
  MFA step.
- A server-side caller (the web app's route handlers) sends no `Origin`, so `allowed_origins` do not apply to it; the
  WebAuthn answers carry the page's origin, which Chabi checks against `webauthn_origins`. Serving the web app on
  another origin needs `IDENTITY_WEBAUTHN_ORIGINS` (and `IDENTITY_WEB_URL`) to match.
- An existing `devops/.env` needs `CHABI_MFA_KEY` added before the `identity` overlay starts again (Compose stops with
  *Set CHABI_MFA_KEY*).

## Known gaps (Chabi)

- **No published image**: Compose builds from source at a pinned commit.
- **The `client_id` is generated**, so the audience is known only after the first start (copy it to `devops/.env`).
- **No default role for self-registered users**: customers are recognised by audience and ownership, not by a role.
- **Client-credentials tokens carry no roles or scopes, and `aud` is the caller itself**: fine today (no HTTP between
  services); a gateway or a back-office job would need audience and scopes for machine clients.
- **MFA is opt-in per user** (TOTP with recovery codes, security keys as a second factor; switched on in the stack,
  enrolled on the web app's Security page): a tenant or app cannot require it, and the access token has no
  `amr`/`acr`, so an API cannot ask for MFA before moving money (no step-up).
- **Passkeys are browser-only**: passwordless sign-in (`CHABI_PASSKEYS=true`) is supported for browser apps; native
  Android/iOS/Flutter passkeys are a later stage in Chabi, and an account always starts with a password.
- **API only, no hosted login page**: clients build their own sign-in screens, so both use direct login rather than
  code + PKCE (the password is typed into our UI either way).

The change list for Chabi is in [development-todo.md](development-todo.md#chabi-change-list-for-you).
