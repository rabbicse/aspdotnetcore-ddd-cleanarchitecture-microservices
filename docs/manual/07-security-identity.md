# 7. Security and identity

## 7.1 Chabi, the identity provider

[Chabi](https://github.com/rabbicse/chabi) (Go) owns users, passwords, sessions, roles and permissions. The services
own none of that: each API only **verifies the access tokens** Chabi issues, locally, against Chabi's public keys. No
service calls Chabi on a request.

| | |
|---|---|
| Access token | JWT signed **RS512**, `kid` in the header, 15 minutes by default |
| Claims | `iss`, `sub` (user id), `aud` and `client_id` (the application), `tid` (tenant), `sid` (session), `roles`, `permissions`, `token_use: "access"` |
| Keys | `GET /.well-known/jwks.json`; discovery at `/.well-known/openid-configuration` |
| Refresh token | Opaque `chr_…`, single use, rotated on every refresh; presenting a used one revokes the whole session (`refresh_token_reused`) |
| Grants | Direct login (`POST /api/v1/auth/login`), authorization code + PKCE, refresh, client credentials |
| Refresh | `POST /api/v1/auth/refresh` (JSON `{client_id, refresh_token}`), or the OAuth token endpoint `POST /api/v1/oauth/token` |

ID tokens (`token_use: "id"`) are signed by the same keys; the APIs refuse them.

```text
client --email+password, client_id--> Chabi /api/v1/auth/login --> access + refresh token
client --client_id, refresh token--> Chabi /api/v1/auth/refresh --> new access + new refresh token (old one spent)
       refused (401) --> the client signs the user out; Chabi unreachable or 5xx --> the session is kept, retried later
client --Authorization: Bearer <access token>--> KYC / Wallet / Screening / Payout / Accounting / Analytics API
API: signature (JWKS, cached; re-read on an unknown kid, at most every 30 s), alg = RS512, iss, aud, exp/nbf,
     token_use = access  -->  401 if any fails; then the endpoint checks permissions or ownership --> 403
```

Everything goes through the public application **`wallet-app`** (no client secret: web and mobile clients cannot keep
one). Its `client_id` is the `aud` of every user token and the one audience the APIs accept.

![KYC onboarding: sign in with Chabi, register with the token sub as owner, screening loop, wallet opened for the owner](../system-design/kyc-onboarding.svg)

## 7.2 Roles, permissions and policies

`identity-init` (`devops/identity/identity-init.sh`, every start, idempotent) creates tenant `wallet`, these
permissions, and the role **`operator`** that carries all of them:

`kyc:read kyc:review screening:read screening:admin wallet:read wallet:operate payout:read analytics:read accounting:read accounting:adjust realtime:read`

A **customer** is any user signed in through `wallet-app` with no role; customers are recognised by audience and
ownership, not by a role.

| Service | Customer | Operator permission |
|---|---|---|
| KYC | Registers one customer (owned by their `sub`; a second is `409`), reads and updates it (`/api/customers/me`), uploads and downloads its documents, reads their own jobs | `kyc:read` (list, search, analytics); `kyc:review` (verify, reject, delete); either reaches every customer, document and job |
| Wallet | Their own wallet (`/api/wallets/me`), its ledger, top-ups, transfers out and withdrawals; transfers they receive; any customer's wallet id and currency (to address a transfer) | `wallet:read` (read any wallet, ledger, transfer, withdrawal); `wallet:operate` (also move money on any wallet) |
| Screening | — | `screening:read` (`/api/screenings`); `screening:admin` (`/api/sanctions`); no `screening:review` (no endpoint overrides a decision, so it is not granted) |
| Payout | — (withdrawals go through Wallet) | `payout:read` (`/api/payouts`) |
| Accounting | — | `accounting:read` (all reads); `accounting:adjust` (reversals) |
| Analytics (Go) | — | `analytics:read` (`/api/analytics/*`, checked only with the `identity` overlay) |
| Realtime (Go) | Their own events (`owner:<sub>`) | `realtime:read` (everything, optional filters) |
| Audit (Go) | — | No auth yet |

An endpoint asks for a permission with
`.RequireAuthorization(policy => policy.RequireClaim("permissions", "kyc:review"))`. Roles and permissions in a token
are a snapshot: a change shows in the next token (at the latest after 15 minutes).

## 7.3 Ownership rules

Every customer and wallet belongs to the user who registered it:

1. `POST /api/customers` records the token's `sub` as `Customer.OwnerId` (and `/async` records it on the job).
2. KYC publishes it as `ownerId` in `kyc.customer-verified.v1` and in no other event.
3. Wallet.Worker stores it on the wallet (`wallets.owner_id`) and on `verified_customers`.
4. Both services decide access through `ICurrentCaller` in the Application layer (the API's implementation is
   `HttpCurrentCaller`; workers, jobs and tests use a system caller with full access).

| Caller | KYC | Wallet reads | Wallet money movements |
|---|---|---|---|
| The owner (token `sub` = owner) | own customer, documents, jobs | yes | yes |
| Operator with `kyc:read`/`kyc:review` | every customer | — | — |
| Operator with `wallet:read` | — | any wallet | only their own |
| Operator with `wallet:operate` | — | any wallet | any wallet |
| Any other signed-in user | `403` | `403` | `403` |
| Anyone, auth off | yes | yes | yes |

- An unknown id is `404` for everyone; an existing one that is not the caller's is `403`.
- On `POST`s the ownership check comes **before** the idempotency replay, so another user's `Idempotency-Key` never
  returns the owner's stored answer. Keys are scoped per caller.
- **One customer per user** is enforced by the event store: a reservation stream per owner
  (`customerowner-{ownerId}`), appended with an expected revision before the customer, and released on delete. The
  loser of a race gets the same `409`.
- A customer registered with auth off has no owner, and neither has its wallet: only operators can use them.
- `GET /api/wallets?customerId=` lets any signed-in user look up a wallet to address a transfer; a caller who is
  neither owner nor operator gets only `{walletId, customerId, currency}`.

## 7.4 How the APIs are configured

Wallet, Screening, Payout and Accounting share `Infrastructure/Authentication/AuthenticationExtensions.cs`
(`builder.AddAuth()`); KYC has its copy in `KYC.Identity.Infrastructure`, which also registers `kyc:read` and
`kyc:review` (allow-all when auth is off). All read the `Auth` section:

| Setting | Meaning | Compose value with `identity` |
|---|---|---|
| `Auth:Enabled` | Require a token on every endpoint but `/health/*` (and `/openapi` outside Production) | `true`; `false` in `Development`, `Docker`, `Testing` |
| `Auth:Authority` | Chabi's base URL as the service reaches it; JWKS = `{Authority}/.well-known/jwks.json` | `http://chabi:8080` |
| `Auth:Issuer` | Expected `iss`; defaults to the authority | `http://localhost:18080` (`CHABI_ISSUER`) |
| `Auth:Audiences` | Accepted `aud` values | `[ WALLET_APP_CLIENT_ID ]` (`Auth__Audiences__0`) |
| `Auth:Algorithms` | Pinned algorithms | `[ "RS512" ]` |
| `Auth:ClockSkew` | Tolerance on `exp`/`nbf` | `00:00:05` |
| `Auth:RequireHttpsMetadata` | Refuse an `http://` authority | `false` (local stack only) |

Startup fails when auth is on and the authority or audiences are missing. `GET /api/me` (Wallet, Screening, Payout,
Accounting) returns the caller's `sub`, `client_id`, `tid`, roles and permissions: a quick check of a token. The Go
services use `ANALYTICS_AUTH_*` and `REALTIME_AUTH_*` variables with the same rules. The gateway can check tokens at
the edge too (`Auth:Enabled`), but permissions and ownership (`403`) stay with the services: defence in depth.

## 7.5 Run with identity and get a dev token

```bash
# in devops/.env: CHABI_ADMIN_KEY (openssl rand -hex 32), IDENTITY_DB_PASSWORD, and for the first start only
# WALLET_APP_CLIENT_ID=pending (the overlay requires a value)
devops/scripts/up.sh identity                          # PostgreSQL + PgBouncer + Chabi (built from source the first time)
devops/scripts/up.sh identity -- logs identity-init    # prints WALLET_APP_CLIENT_ID=app_…; copy it to devops/.env
devops/scripts/up.sh all identity                      # again: every API now accepts wallet-app tokens

CHABI=http://localhost:18080 CLIENT_ID=app_…
curl -s -X POST $CHABI/api/v1/auth/register -H 'Content-Type: application/json' \
  -d "{\"client_id\":\"$CLIENT_ID\",\"email\":\"ada@example.com\",\"password\":\"dev-password-1\",\"name\":\"Ada\"}"
TOKEN=$(curl -s -X POST $CHABI/api/v1/auth/login -H 'Content-Type: application/json' \
  -d "{\"client_id\":\"$CLIENT_ID\",\"email\":\"ada@example.com\",\"password\":\"dev-password-1\"}" \
  | sed -n 's/.*"access_token":"\([^"]*\)".*/\1/p')
curl -s -H "Authorization: Bearer $TOKEN" http://localhost:18081/api/me
```

To make a user an operator, use the root key to find the tenant and the `operator` role and assign it
(`PUT $CHABI/api/v1/tenants/$T/users/<user id>/roles/<role id>` with `Authorization: Bearer $CHABI_ADMIN_KEY`), then
log in again for a token with the permissions. Run the E2E tests and k6 on a stack **without** `identity`: with auth
on, every API answers `401` to an anonymous caller.

Known gaps: Chabi publishes no image (Compose builds it at a pinned commit); the `client_id` is generated, so the
audience is known only after the first start; self-registered users get no default role; client-credentials tokens
carry no roles or scopes.

## 7.6 Secrets handling

- **Nothing sensitive is committed.** `appsettings.*.json` contain `CHANGE_ME` placeholders on purpose; the
  `.env.example` template contains only `CHANGE_ME_*` placeholders.
- **Docker**: passwords come from `devops/.env` (git-ignored), passed to Compose with `--env-file`. A missing secret
  stops Compose with *Set … in devops/.env*.
- **Local runs**: `dotnet user-secrets` or environment variables (`:` becomes `__`).
- **Real deployments**: the platform's secret store, mapped to environment variables.
- PgBouncer renders its configuration and `userlist.txt` from the environment inside the container: no password is
  committed or bind-mounted. Debezium receives the replication password through Kafka Connect's
  `EnvVarConfigProvider`, never stored in the connector config. The MinIO root credentials are for people and
  `minio-init` only; the API uses the least-privilege user `kyc-documents`.
- **History**: earlier revisions committed development passwords in `appsettings.*.json`. They are removed from the
  current files but remain in git history: treat them as compromised and rotate them wherever they were used.

## 7.7 Data protection by design

| Measure | Where |
|---|---|
| Least privilege per database | Each role owns its database; `CONNECT` revoked from `PUBLIC`; Debezium's role reads two tables only |
| Least privilege in ClickHouse | Writer/reader users per service; neither can alter or delete facts or audit rows |
| No personal data in logs | Ids, statuses and reason codes only; Screening overrides `ToString` on name-carrying types |
| No personal data in events | Except the name for Screening (chapter 4) |
| Minimal search index | KYC indexes names, status, city, country only; never birth date, street, zip or rejection reason |
| Retention | Screening erases names after 30 days; KYC clears a succeeded job's payload at once; Kafka keeps 7 days |
| Documents | Private, versioned bucket; ids-only object keys; short-lived presigned URLs |
| Browser | Tokens in httpOnly cookies (web); the sandbox renders HTML inside a sandboxed `<iframe>` under a strict CSP |
