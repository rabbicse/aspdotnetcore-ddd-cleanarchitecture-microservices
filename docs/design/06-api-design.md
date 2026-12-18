# 06 API design

The conventions every HTTP API of the Digital Wallet System follows, the endpoint catalogue per service, the Realtime
WebSocket contract and a summary of the asynchronous (Kafka) API. Each service's own document stays the detailed
reference; this page is the overview and links to it.

Related: [event contract](../events.md), [idempotency](../idempotency.md), [identity](../identity.md),
[data design](05-data-design.md).

## Conventions

### Resources and naming

- Every resource lives under `/api/`, in the plural and in kebab case: `/api/customers`, `/api/wallets`,
  `/api/journal-entries`, `/api/trial-balance`.
- Ids are UUIDs in the path (`/api/customers/{id}`, `/api/wallets/{walletId}`); child resources are nested
  (`/api/customers/{customerId}/documents/{documentId}`, `/api/wallets/{walletId}/ledger`).
- `GET .../me` returns the caller's own resource (`/api/customers/me`, `/api/wallets/me`). Wallet, Screening, Payout and
  Accounting also have `GET /api/me`, which echoes the verified token (`subject`, `clientId`, `tenantId`, `roles`,
  `permissions`).
- Lookups by another key are query filters on the collection: `GET /api/wallets?customerId=`,
  `GET /api/payouts?withdrawalId=`, `GET /api/screenings?customerId=|transferId=`.
- State transitions that are not plain updates are sub-resources taken with `POST`: `.../verify`, `.../reject`,
  `.../complete`, `.../reversal`.
- Long work is accepted with `202 Accepted` and a `Location` to poll: `POST /api/customers/async` → `/api/jobs/{id}`,
  `POST /api/wallets/{id}/top-ups` → `/api/top-ups/{id}`, `POST /api/transfers` → `/api/transfers/{id}`,
  `POST /api/withdrawals` → `/api/withdrawals/{id}`.
- Search is a separate read model with its own route: `/api/customers/search`, `/api/screenings/search`,
  `/api/sanctions/search`.
- A moved route answers `308 Permanent Redirect` (KYC's old `GET /api/customers/jobs/{id}` → `/api/jobs/{id}`).
- JSON bodies use camelCase (System.Text.Json web defaults). Money is `amount` in minor units (integer) plus `currency`.

### Versioning

- **No version in URLs or headers.** No service uses an API versioning package or a version segment.
- The OpenAPI document of each .NET API is served at `/openapi/v1.json` outside Production.
- Versioned names exist where consumers are not under the producer's control: event names (`<area>.<event>.v<n>`) and
  the Realtime subprotocol `realtime.v1`.

### Errors: RFC 9457 problem details

All .NET APIs register `AddProblemDetails()` and a `GlobalExceptionHandler`; expected failures travel as `Result<T>`
and are mapped to HTTP in `ResultExtensions` (Screening: `Http/HttpResults.cs`). Wallet, Screening, Payout and
Accounting also call `UseStatusCodePages()`, so a bare 4xx or 5xx gets a problem body; KYC does not, so its `401` has an
empty body with `WWW-Authenticate: Bearer`. The Go services (Analytics, Audit) write `{type, title, status, detail,
instance}` themselves. KYC adds `instance` and a `traceId` extension.

| Status | When |
|---|---|
| `400` | FluentValidation failure (`ValidationProblemDetails` with an `errors` map per field); a missing or invalid `Idempotency-Key` where it is required (`errors["Idempotency-Key"]`); an out-of-range paging value where the service rejects it |
| `401` | No token or an invalid one (auth on) |
| `403` | Authenticated, but not the owner and without the operator permission |
| `404` | Unknown resource |
| `409` | Business conflict returned by a use case; `ConcurrencyConflictException` (KYC stream revision, Wallet `version`); one customer per user; idempotency key still in flight |
| `413` | Gateway: request body over `Limits:MaxRequestBodySize` |
| `422` | Idempotency key reused with another body ("The idempotency key does not match the request."); a `DomainException` that escaped a use case |
| `429` | Gateway rate limit, or Realtime per-user connection limit (`Retry-After`) |
| `499` | The client disconnected |
| `500` | Unhandled error (exception detail only in Development and Testing) |
| `502` / `503` / `504` | Gateway could not reach the service ("The '{cluster}' service could not be reached through the gateway.", extension `service`) |
| `503` | A dependency is not configured or down: KYC documents without `Documents:S3:*`, KYC analytics off, search when Elasticsearch is down |

### Idempotency

From [docs/idempotency.md](../idempotency.md):

- Request header `Idempotency-Key`, 1 to 200 characters, scoped to the caller and the operation (Wallet: also to the
  wallet, for example `top-up:{walletId}:{key}`).
- **Optional** on KYC's creating `POST`s (register, `/async`, document upload URL, complete); **required** on Wallet's
  three money `POST`s (top-ups, transfers, withdrawals) and on Screening's `POST /api/sanctions`.
- Same key and body: the stored status and body again, with response header `Idempotency-Replayed: true`.
- Same key, other body: `422`. Same key while the first request runs: `409` (with `Retry-After: 1` in Screening); Wallet
  stores the key with its change in one transaction, so a racing second request is a `409` conflict, retried with the same key.
- Keys expire after 24 hours (`Idempotency:KeyLifetime`) and are deleted by a cleanup service.
- Ownership is checked before a replay, so a key never returns another user's response.
- `PUT`, `DELETE` and state transitions are idempotent by state (verify on verified, delete on deleted, an unchanged
  update: `204`); Accounting's reversal returns the existing reversal (`200`) instead of a second one.

### Ownership

Use cases decide access through `ICurrentCaller` from the token's `sub` (`403` otherwise):

- KYC: a customer reaches only their own customer, documents and jobs; one customer per user (`409`). Operators
  (`kyc:read` or `kyc:review`) reach everything.
- Wallet: the wallet's owner is the `ownerId` from `kyc.customer-verified.v1`. The owner may read and move money;
  `wallet:read` reads any wallet; `wallet:operate` also moves money on any wallet. `GET /api/wallets?customerId=`
  returns only `{walletId, customerId, currency}` to anyone else (a recipient lookup).

### Pagination

There is no single convention; each list follows its store:

| Endpoint | Parameters | Limits | Response |
|---|---|---|---|
| KYC `GET /api/customers` | `page`, `pageSize` | page 1–100,000; pageSize 1–100, default 20; out of range is `400` | `{total, page, pageSize, items}` |
| KYC `GET /api/customers/search` | `q`, `status`, `page`, `pageSize` | as above | `{total, page, pageSize, hits}` |
| Screening `GET /api/screenings/search` | `q`, `outcome`, `from`, `to`, `page`, `pageSize` | pageSize 1–100, default 20 | `{total, page, pageSize, items}` |
| Screening `GET /api/sanctions/search` | `q`, `includeRemoved`, `limit` | limit 1–100, default 20 | `{total, hits}` |
| Accounting `GET /api/journal-entries` | `kind`, `account`, `walletId`, `sourceId`, `from`, `to`, `page`, `pageSize` | page ≥ 1, pageSize clamped to 1–200, default 50 | `{items, page, pageSize, total}` |
| Wallet `GET /api/wallets/{id}/ledger` | `limit` | 1–500, default 50; out of range is `400` | array, newest first |
| Audit `GET /api/audit` | `subjectId`, `source`, `eventName`, `from`, `to`, `limit`, `cursor` | limit 1–500, default 50; opaque cursor | `{items, nextCursor}` (no `nextCursor` on the last page) |

Unpaged: Payout, Analytics, KYC analytics, `GET /api/screenings` and `GET /api/sanctions` (at most 500 entries).
Analytics and KYC analytics take a date range (`from`, `to`; default the last 30 days, at most 366 days).

### Correlation and tracing

- **W3C trace context** (`traceparent`, `tracestate`) is propagated by every service and by the gateway (YARP and
  OpenTelemetry), and into Kafka headers, so one trace follows a request across services in Jaeger.
- **`X-Correlation-Id`** is owned by the gateway: it keeps a caller's value of 1–128 characters from
  `[A-Za-z0-9._:-]`, otherwise uses the trace id (or a new GUID), sends it to the service, writes it on the response
  and tags the span `correlation.id`. The services behind it neither read nor echo it.

### Authentication and scopes

The APIs verify RS512 access tokens issued by Chabi (JWKS at `{Authority}/.well-known/jwks.json`, `token_use=access`,
name claim `sub`, `Auth:*`). A policy name is the permission it requires in the token's `permissions` claim, and the
fallback policy requires an authenticated user. Auth is off in `Development`, `Docker` and `Testing` (every policy
passes) and on with the `identity` compose overlay. The Go services read `Authorization: Bearer` only (Realtime also
accepts the token in the subprotocol or the query string). Details: [docs/identity.md](../identity.md).

| Scope | KYC | Wallet | Screening | Payout | Accounting | Analytics | Realtime |
|---|---|---|---|---|---|---|---|
| authenticated user | register, `me`, own customer, documents, jobs | own wallet, top-ups, transfers, withdrawals | `GET /api/me` | `GET /api/me` | `GET /api/me` | — | own events (`owner` scope) |
| `kyc:read` | list, search, analytics, any customer | | | | | | |
| `kyc:review` | verify, reject, delete, any customer | | | | | | |
| `wallet:read` | | read any wallet | | | | | |
| `wallet:operate` | | read and move money on any wallet | | | | | |
| `screening:read` | | | screenings, screenings search | | | | |
| `screening:admin` | | | sanctions list (read, search, create, update, delete) | | | | |
| `payout:read` | | | | payouts | | | |
| `accounting:read` | | | | | every endpoint | | |
| `accounting:adjust` | | | | | `POST .../reversal` (alone; no `accounting:read` needed) | | |
| `analytics:read` | | | | | | every endpoint (when `ANALYTICS_AUTH_ENABLED`) | |
| `realtime:read` | | | | | | | every event, optionally filtered |

Audit's API has no authentication and no gateway route. The gateway checks tokens only for authentication (no scopes);
`/realtime` is anonymous at the edge because the WebSocket handshake carries its token in a subprotocol.

### Gateway

`microservices/Gateway` is a YARP reverse proxy on `:18090` ([README](../../microservices/Gateway/README.md)). Routes
come from `ReverseProxy` configuration; each strips its prefix (`PathRemovePrefix`).

| Gateway path | Service | Example |
|---|---|---|
| `/kyc/**` | KYC | `/kyc/api/customers/me` → `/api/customers/me` |
| `/wallet/**` | Wallet | `/wallet/api/wallets/me` → `/api/wallets/me` |
| `/screening/**` | Screening | `/screening/api/screenings` |
| `/payout/**` | Payout | `/payout/api/payouts?withdrawalId=` |
| `/analytics/**` | Analytics | `/analytics/api/analytics/overview` |
| `/accounting/**` | Accounting | `/accounting/api/trial-balance` |
| `/realtime/**` | Realtime (WebSockets) | `/realtime/ws` |

- A relative `Location` (`/api/...`), or an absolute one on the service's own host, is rewritten back to
  `{prefix}/api/...`. The gateway sets `X-Forwarded-Prefix`, `X-Forwarded-For`, `-Proto` and `-Host` and removes
  `Forwarded`. `Authorization` and `Idempotency-*` headers pass unchanged.
- Rate limiting: a token bucket per verified `sub` (partition `sub:{sub}`), otherwise per client address
  (`ip:{address}`). Defaults `RateLimiting:TokenLimit=100`, `TokensPerPeriod=50`, `ReplenishmentPeriod=00:00:01`,
  `QueueLimit=0`; rejection is `429` with `Retry-After`. The gateway's own `/health` is never limited.
- `Limits:MaxRequestBodySize` = 1 MiB by default (`413`).
- CORS (`Cors:AllowedOrigins`, default the web client on `http://localhost:13080`): request headers `Authorization`,
  `Content-Type`, `Accept`, `Idempotency-Key`, `X-Correlation-Id`, `traceparent`, `tracestate`; exposed headers
  `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`; no credentials.
- Health: active checks on every cluster's `/health/live` every 15 s; the gateway's `/health/ready` reports them.
- The web and mobile clients reach KYC, Wallet and Realtime only through the gateway (web: server-side, from its
  `/backend` proxy; mobile: one `GATEWAY_URL`).

### Health

Every service exposes anonymous `GET /health/live` and `GET /health/ready`.

## Endpoint catalogue

Ports are the compose host ports. Detail (bodies, examples, error cases) is in each service's document.

| Service | Port | Endpoints | Reference |
|---|---|---|---|
| KYC | 8080 | `POST /api/customers` (201), `POST /api/customers/async` (202), `GET /api/customers/me`, `GET /api/customers/{id}`, `GET /api/customers`, `PUT /api/customers/{id}` (204), `POST /api/customers/{id}/verify` (204), `POST /api/customers/{id}/reject` (204), `DELETE /api/customers/{id}` (204), `POST /api/customers/{customerId}/documents` (201), `POST .../documents/{documentId}/complete` (204), `GET .../documents/{documentId}/download-url`, `GET /api/jobs/{id}`, `GET /api/customers/search`, `GET /api/analytics/{funnel,verification-time,daily,by-country,by-age-band}` | [KYC api.md](../../microservices/KYC/docs/api.md) |
| Wallet | 18081 | `GET /api/wallets/me`, `GET /api/wallets?customerId=`, `GET /api/wallets/{walletId}`, `GET /api/wallets/{walletId}/ledger`, `POST /api/wallets/{walletId}/top-ups` (202), `GET /api/top-ups/{topUpId}`, `POST /api/transfers` (202), `GET /api/transfers/{transferId}`, `POST /api/withdrawals` (202), `GET /api/withdrawals/{withdrawalId}`, `GET /api/me` | [Wallet api.md](../../microservices/Wallet/docs/api.md) |
| Screening | 18082 | `GET /api/screenings`, `GET /api/screenings/search`, `GET /api/screenings/{id}`, `GET /api/sanctions`, `GET /api/sanctions/search`, `GET /api/sanctions/{id}`, `POST /api/sanctions` (201), `PUT /api/sanctions/{id}`, `DELETE /api/sanctions/{id}` (204, soft delete), `GET /api/me` | [Screening README](../../microservices/Screening/README.md) |
| Payout | 18083 | `GET /api/payouts/{payoutId}`, `GET /api/payouts?withdrawalId=`, `GET /api/me` | [Payout README](../../microservices/Payout/README.md) |
| Accounting | 18087 | `GET /api/accounts`, `GET /api/accounts/{code}/balance?asOf=`, `GET /api/balances?asOf=`, `GET /api/trial-balance?asOf=`, `GET /api/reconciliation`, `GET /api/journal-entries`, `GET /api/journal-entries/{entryId}`, `POST /api/journal-entries/{entryId}/reversal` (201 new, 200 existing, 409 for a reversal), `GET /api/me` | [Accounting README](../../microservices/Accounting/README.md) |
| Analytics (Go) | 18085 | `GET /api/analytics/{overview,volumes,transfers/outcomes,kyc/funnel,payouts,screenings}` with `from`, `to`, `currency` | [Analytics README](../../microservices/Analytics/README.md) |
| Audit (Go) | 8090 | `GET /api/audit`, `GET /api/audit/{eventId}` | [Audit README](../../microservices/Audit/README.md) |
| Realtime (Go) | 18086 | `GET /ws` (WebSocket) | [Realtime README](../../microservices/Realtime/README.md) |
| Gateway | 18090 | the routes above, plus its own health | [Gateway README](../../microservices/Gateway/README.md) |
| Notification | — | no HTTP API (worker only) | [Notification README](../../microservices/Notification/README.md) |
| Partners | — | no HTTP API (worker only; reached through Kafka) | [Partners README](../../microservices/Partners/README.md) |

## Realtime WebSocket contract

`GET /ws` (`ws://localhost:18086/ws`, or `/realtime/ws` through the gateway). Sources:
[handler.go](../../microservices/Realtime/internal/ws/handler.go), [route.go](../../microservices/Realtime/internal/push/route.go).

- **Handshake:** the server selects subprotocol `realtime.v1`. With auth on (`REALTIME_AUTH_ENABLED`, off by default,
  on with the `identity` overlay) the token is read from `Authorization: Bearer`, then subprotocol
  `access_token.<jwt>`, then `?access_token=`; missing or invalid is `401`. Origins: the request's own host plus
  `REALTIME_ALLOWED_ORIGINS`.
- **Scope:** `realtime:read` without filters sees everything (`all`); with filters, only those (`filtered`). Without the
  permission the caller sees their own events (`owner`); filters without the permission are `403`. Filters
  `customerId` and `walletId` are UUIDs, comma-separated or repeated, at most 20 in total (`400` otherwise).
- **Limits:** `REALTIME_MAX_CONNECTIONS` (10,000, `503`) and `REALTIME_MAX_CONNECTIONS_PER_USER` (10, `429`), both with
  `Retry-After: 5`. Read limit 1 KiB: clients only listen, and a data frame from a client closes the connection.
- **Messages** (text JSON): first `{"type":"hello","scope":"owner|all|filtered"}`, meaning "(re)connected: re-read your
  state". Then one notification per event: `type` (event name without `.v1`), `event` (wire name), `eventId`,
  `occurredOn`, `status`, and the ids that apply (`customerId`, `walletId`, `topUpId`, `transferId`, `senderWalletId`,
  `recipientWalletId`, `withdrawalId`). Never names, amounts or owner ids.

| Event | `status` | Ids |
|---|---|---|
| `kyc.customer-verified.v1` | `Verified` | `customerId` |
| `kyc.customer-rejected.v1` | `Rejected` | `customerId` |
| `kyc.customer-deleted.v1` | not pushed (removes the customer from the owner index) | — |
| `wallet.opened.v1` | `Opened` | `walletId`, `customerId` |
| `wallet.topped-up.v1`, `wallet.top-up-declined.v1` | `Completed`, `Declined` | `walletId`, `customerId`, `topUpId` |
| `wallet.transfer-completed.v1` | `Completed` (to both sides) | `transferId`, `senderWalletId`, `recipientWalletId` |
| `wallet.transfer-rejected.v1` | `Rejected` (sender only) | `transferId`, `senderWalletId` |
| `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1` | `Completed`, `Failed` | `withdrawalId`, `walletId`, `customerId` |

- **Keepalive and close:** a ping every `REALTIME_PING_INTERVAL` (25 s), closed if no pong within
  `REALTIME_WRITE_TIMEOUT` (10 s). Close codes: `1008` token expired, `1013` slow consumer (send buffer of 32 full),
  `1001` server shutting down.
- **Delivery is best effort:** nothing missed is replayed; clients re-read through the HTTP APIs after `hello`. The web
  client gets the URL (the gateway's `/realtime/ws`) and token from its own `GET /api/realtime` (`REALTIME_PUBLIC_URL`) and reconnects with backoff
  from 1 s up to 30 s with jitter.

## Asynchronous API

The Kafka contract is [docs/events.md](../events.md); this is a summary.

| Topic | Key | Producer | Events |
|---|---|---|---|
| `kyc.customers` | customerId | KYC | `kyc.customer-created.v1`, `-updated.v1`, `-verified.v1`, `-rejected.v1`, `-document-uploaded.v1`, `-deleted.v1` |
| `screening.requests` | transferId | Wallet | `wallet.transfer-screening-requested.v1` |
| `screening.results` | customerId or transferId | Screening | `screening.customer-cleared.v1`, `screening.customer-flagged.v1`, `screening.transfer-cleared.v1`, `screening.transfer-flagged.v1` |
| `wallet.events` | walletId (transfers: sender's wallet) | Wallet | `wallet.opened.v1`, `wallet.topped-up.v1`, `wallet.top-up-declined.v1`, `wallet.transfer-completed.v1`, `wallet.transfer-rejected.v1`, `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1` |
| `payout.requests` | withdrawalId | Wallet | `wallet.payout-requested.v1` |
| `payout.results` | withdrawalId | Payout | `payout.succeeded.v1`, `payout.failed.v1` |
| `partners.card-charge-requests` | topUpId | Wallet | `wallet.card-charge-requested.v1` |
| `partners.card-charge-results` | topUpId | Partners | `partners.card-charge-approved.v1`, `partners.card-charge-declined.v1` |
| `partners.bank-payment-requests` | payoutId | Payout | `payout.bank-payment-requested.v1` |
| `partners.bank-payment-results` | payoutId | Partners | `partners.bank-payment-accepted.v1`, `-declined.v1`, `-unavailable.v1` |

Domain topics have 3 partitions and 7 days of retention; one dead-letter topic per consuming service (`<service>.dlq`,
1 partition, 30 days). CDC topics and `realtime.owners` are internal and not part of the contract.

**Envelope.** Every message carries the headers `event-name` (`<area>.<event>.v<n>`), `event-id` (UUID, the
idempotency key), `occurred-on` (business time, ISO 8601 UTC) and optionally `traceparent` and `tracestate`. Payloads
are UTF-8 JSON in camelCase; money is `amount` in minor units plus `currency`. Consumers dispatch on `event-name`, never
on a type name. Dead letters keep key, payload and headers and add `dlq-error`, `dlq-error-type`, `dlq-source-topic`,
`dlq-source-position`, `dlq-consumer` and `dlq-attempts`.

**Versioning rules.**

- Additive changes (a new optional field) keep the name; consumers must ignore unknown fields.
- A breaking change (remove or rename a field, change a type or a meaning, make a field required) is a new event
  `…v2`, published side by side with `…v1` until every consumer has moved.
- Topics are never renamed or repartitioned in place.
- A contract change updates `docs/events.md`, `devops/kafka/topics.txt` (new topic), the producer's event classes, the
  consumers, and the Audit and Analytics topic lists in the same change.

**Personal data.** Only `kyc.customer-created.v1` and `kyc.customer-updated.v1` carry the name; only
`kyc.customer-verified.v1` carries the `ownerId`. Every other event carries ids, statuses, reason codes, amounts and
times only ([data design](05-data-design.md#personal-data)).
