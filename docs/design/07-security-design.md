# 7. Security design

This chapter describes how the Digital Wallet System protects identities, money movements and personal data: who is
trusted with what, how callers are authenticated and authorised, which threats each boundary faces and what the code
does about them, and what is still open. Everything here is taken from the code and the compose files; where a control
exists only in a document or only with an opt-in overlay, the text says so.

Sources: [`docs/identity.md`](../identity.md), [`docs/manual/07-security-identity.md`](../manual/07-security-identity.md),
[`docs/events.md`](../events.md), [`docs/idempotency.md`](../idempotency.md),
[`microservices/KYC/docs/review-findings.md`](../../microservices/KYC/docs/review-findings.md), each service's README.

## 7.1 Security objectives

| # | Objective | Main controls |
|---|---|---|
| SO-1 | Only a verified user reaches an API, and only the token's owner or an operator with the right permission reaches a resource | Chabi RS512 access tokens verified locally; permission policies; ownership through `ICurrentCaller` |
| SO-2 | Money is never created, lost or moved twice | Idempotency keys, inbox deduplication, optimistic concurrency, double-entry ledger, database-enforced balanced journal entries |
| SO-3 | Personal data stays where it is needed and leaves no traces elsewhere | Events carry ids and statuses only (name for Screening, `ownerId` once); no personal data in logs; retention and erasure jobs |
| SO-4 | Each component holds the least privilege it needs | One PostgreSQL role per database, `CONNECT` revoked from `PUBLIC`; read-only CDC role; ClickHouse writer and reader users; MinIO user per bucket |
| SO-5 | No secret is committed | `.env` (git-ignored), user-secrets, environment variables; `CHANGE_ME` placeholders in committed files |
| SO-6 | Failures are safe | Unknown outcomes are retried with the same key, never failed; Screening never returns a false "cleared" while its index is behind |

Out of scope for this showcase: card data (the card gateway is a fake), real sanctions lists, real banks, multi-tenant
isolation beyond Chabi's tenant `wallet`, and production hardening of the local stack (see 7.11).

## 7.2 Trust boundaries

```mermaid
flowchart LR
  subgraph Untrusted["Untrusted: user devices"]
    Web["Web client (Next.js)"]
    Mobile["Mobile client (Flutter)"]
    Curl["Any HTTP client"]
  end

  subgraph Identity["Identity provider"]
    Chabi["Chabi (JWKS, RS512)"]
  end

  subgraph Edge["Edge"]
    GW["Gateway (YARP) :18090"]
  end

  subgraph Services["Service network (compose network, host ports on 127.0.0.1)"]
    KYC["KYC API / Worker"]
    WAL["Wallet API / Worker"]
    SCR["Screening API / Worker"]
    PAY["Payout API / Worker"]
    ACC["Accounting API / Worker"]
    NOT["Notification Worker"]
    PAR["Partners Worker (fake card gateway, fake bank)"]
    GO["Analytics, Audit, Realtime (Go)"]
  end

  subgraph Bus["Event backbone"]
    Kafka["Kafka (PLAINTEXT, no ACLs)"]
  end

  subgraph Stores["Data stores"]
    PG["PostgreSQL via PgBouncer"]
    ES["EventStoreDB, MongoDB, Elasticsearch"]
    CH["ClickHouse"]
    S3["MinIO (private bucket)"]
    Cache["DistCache / Redis"]
  end

  subgraph Fakes["External fakes"]
    SMTP["Message sandbox (SMTP + inbox)"]
  end

  Web -- "TB1: bearer token" --> GW
  Mobile -- "TB1" --> GW
  Curl -- "TB1 (direct to API ports today)" --> KYC
  Web -. "sign-in" .-> Chabi
  Web -- "TB5: presigned URL" --> S3
  GW -- "TB2" --> KYC & WAL & SCR & PAY & ACC & GO
  KYC & WAL & SCR & PAY & ACC & NOT & PAR & GO -- "TB3" --> Kafka
  KYC & WAL & SCR & PAY & ACC & NOT & PAR & GO -- "TB4" --> PG & ES & CH & Cache
  KYC -- "TB4" --> S3
  Kafka -- "TB6: requests and results" --> PAR
  NOT -- "TB6" --> SMTP
  KYC & WAL & SCR & PAY & ACC & GW & GO -. "TB7: JWKS fetch" .-> Chabi
```

| Boundary | Between | Trust assumption |
|---|---|---|
| TB1 | User devices and the edge (gateway or an API) | Nothing from the client is trusted: token, body, headers, `Idempotency-Key`, correlation id |
| TB2 | Gateway and services | The gateway is a convenience and a first filter; every service verifies the token again and makes its own permission and ownership decisions |
| TB3 | Services and Kafka | Inside the compose network; events are trusted by contract, but consumers validate payloads and deduplicate by event id |
| TB4 | Services and their stores | Each service reaches only its own database with its own role |
| TB5 | Client and object storage | Only through short-lived presigned URLs minted by KYC for one object |
| TB6 | Services and external partners (fakes) | Partners may time out or lie about outcomes; every request carries an idempotency key. The card gateway and the bank (Partners) are reached only through Kafka request and result topics; SMTP directly |
| TB7 | Services and Chabi | Only the public JWKS is fetched; no service calls Chabi per request |

The web and mobile clients reach the APIs only through the gateway (web through its own server-side proxy
`/backend/{kyc,wallet}`, which forwards the session's token as `Authorization`; the message sandbox, a dev tool, and
Chabi are reached directly). The Audit API is not routed through the gateway at all.

## 7.3 Authentication

[Chabi](https://github.com/rabbicse/chabi) issues RS512-signed JWT access tokens (15 minutes by default) and opaque,
single-use, rotating refresh tokens. The APIs never call Chabi per request; they verify tokens locally.

```mermaid
sequenceDiagram
  participant C as Client
  participant Ch as Chabi
  participant A as Service API
  C->>Ch: POST /api/v1/auth/login (client_id, email, password)
  Ch-->>C: access token (RS512, kid) + refresh token
  C->>A: Authorization: Bearer <access token>
  A->>Ch: GET /.well-known/jwks.json (cached; re-read on unknown kid, at most every 30 s)
  A->>A: alg = RS512, signature, iss, aud, exp/nbf (5 s skew), token_use = access
  alt any check fails
    A-->>C: 401
  else valid
    A->>A: permission policy, then ownership through ICurrentCaller
    A-->>C: 200 / 403 / 404
  end
```

What the .NET APIs check (`KYC.Identity.Infrastructure/AuthenticationExtensions.cs`, and the same wiring in
`Infrastructure/Authentication/AuthenticationExtensions.cs` of Wallet, Screening, Payout and Accounting, and
`Gateway.API/Authentication/EdgeAuthenticationExtensions.cs`):

- `ValidAlgorithms` pinned to `Auth:Algorithms` (`RS512`), `RequireSignedTokens`, issuer, audience
  (`Auth:Audiences` = the `wallet-app` client id), lifetime with `RequireExpirationTime` and `Auth:ClockSkew`.
- `token_use` must be `access`: an OpenID Connect ID token, signed by the same keys with the same audience, is refused
  in `OnTokenValidated`.
- JWKS is read from `{Authority}/.well-known/jwks.json` directly (not discovery), cached, refreshed on an unknown `kid`
  (`RefreshOnIssuerKeyNotFound`) at most every 30 seconds; `Auth:RequireHttpsMetadata` refuses an `http://` authority
  (set to `false` only for the local stack).
- `MapInboundClaims = false`, so `sub`, `roles` and `permissions` keep Chabi's names.
- With auth on, a fallback policy requires an authenticated user on every endpoint; `/health/*` and (outside
  Production) `/openapi` are explicitly anonymous. Startup fails if the authority or audiences are missing.

The Go services use their own verifiers with the same rules: Analytics (`ANALYTICS_AUTH_*`) and Realtime
(`REALTIME_AUTH_*`; token from `Authorization`, subprotocol `access_token.<jwt>` or `?access_token=`; the WebSocket is
closed when the token expires). Audit has no authentication.

**When auth is on.** `Auth:Enabled` is `false` in `Development`, `Docker` and `Testing`. The opt-in compose overlay
`identity` (not part of `all`) starts Chabi and adds `compose.<svc>.identity.yml`, which turns auth on for KYC, Wallet,
Screening, Payout, Accounting, Realtime and the gateway, and switches the web client to Chabi sign-in. With auth off
every caller has full access (`HttpCurrentCaller.HasFullAccess` / `FullAccess`), which is why E2E and k6 run on a
stack without `identity`.

Client-side token handling: the web client keeps tokens in two `httpOnly`, `SameSite=Lax` cookies
(`clients/web/lib/server/session.ts`), so browser JavaScript never sees them; the mobile client uses
`flutter_secure_storage`. A refused refresh (`401`) signs the user out; an unreachable Chabi keeps the session.

## 7.4 Authorization

Two mechanisms combine:

1. **Permission policies.** A token's `permissions` claim is matched by a policy of the same name
   (`RequireAuthenticatedUser().RequireClaim("permissions", <permission>)`). With auth off the policies exist but allow
   everyone. The Chabi role `operator` (created by `devops/identity/identity-init.sh`) carries every permission;
   customers have no role.
2. **Ownership.** KYC and Wallet decide access in the Application layer through `ICurrentCaller`
   (`HttpCurrentCaller` in the API; workers, jobs and tests use a system caller with full access). The owner is the
   token `sub` that registered the customer (`Customer.OwnerId`), published once as `ownerId` in
   `kyc.customer-verified.v1` and stored by Wallet as `wallets.owner_id`. An unknown id is `404`; an existing resource
   that is not the caller's is `403`. On `POST`s the ownership check runs before the idempotency replay, so another
   user's `Idempotency-Key` never returns the owner's stored answer.

### Authorization matrix

"Auth" means an authenticated caller (fallback policy). Policies were checked in the controllers and endpoint groups;
ownership rules in the handlers.

| Service | Endpoint | Requirement |
|---|---|---|
| KYC | `POST /api/customers`, `POST /api/customers/async` | Auth; the token `sub` becomes the owner; a second live customer for the same `sub` is `409` (reservation stream `customerowner-{ownerId}`) |
| KYC | `GET /api/customers/me` | Auth; the caller's own customer |
| KYC | `GET /api/customers/{id}`, `PUT /api/customers/{id}` | Owner, or `kyc:read` / `kyc:review` (either one gives full access in `HttpCurrentCaller`) |
| KYC | `GET /api/customers` (list) | `kyc:read` |
| KYC | `GET /api/customers/search` | `kyc:read` |
| KYC | `GET /api/analytics/*` (`funnel`, `verification-time`, `daily`, `by-country`, `by-age-band`) | `kyc:read` |
| KYC | `POST /api/customers/{id}/verify`, `.../reject`, `DELETE /api/customers/{id}` | `kyc:review` |
| KYC | `POST .../documents`, `POST .../documents/{id}/complete`, `GET .../documents/{id}/download-url` | Owner of the customer, or `kyc:read` / `kyc:review` |
| KYC | `GET /api/jobs/{id}` (and the legacy redirect `/api/customers/jobs/{id}`) | The user who queued the job, or `kyc:read` / `kyc:review` (`caller.CanAccess(job.Owner)`) |
| Wallet | `GET /api/wallets/me` | Auth; the wallet whose owner is the caller's `sub` |
| Wallet | `GET /api/wallets?customerId=` | Auth; a caller who is neither owner nor operator sees only `{walletId, customerId, currency}` (to address a transfer) |
| Wallet | `GET /api/wallets/{id}`, `GET /api/wallets/{id}/ledger` | Owner, or `wallet:read` / `wallet:operate` |
| Wallet | `POST /api/wallets/{id}/top-ups` | Owner, or `wallet:operate` |
| Wallet | `POST /api/transfers` | Owner of the source wallet, or `wallet:operate` |
| Wallet | `GET /api/transfers/{id}` | Sender's owner, recipient's owner, or `wallet:read` / `wallet:operate` |
| Wallet | `POST /api/withdrawals`, `GET /api/withdrawals/{id}` | Owner (or `wallet:operate` to withdraw, `wallet:read` to read) |
| Screening | `GET /api/screenings`, `/api/screenings/search`, `/api/screenings/{id}` | `screening:read` |
| Screening | `/api/sanctions` (GET list, search, by id; POST, PUT, DELETE) | `screening:admin` |
| Payout | `GET /api/payouts`, `GET /api/payouts/{id}` | `payout:read` (beneficiary reference masked to the last four characters) |
| Accounting | `GET /api/accounts`, `accounts/{code}/balance`, `balances`, `trial-balance`, `reconciliation`, `journal-entries`, `journal-entries/{id}` | `accounting:read` |
| Accounting | `POST /api/journal-entries/{id}/reversal` | `accounting:adjust` only (its own `JournalAdjustmentsController`; fixed: it used to need `accounting:read` too through the ledger controller's attribute) |
| Wallet, Screening, Payout, Accounting | `GET /api/me` | Auth; echoes `sub`, `client_id`, `tid`, roles, permissions |
| Analytics (Go) | `GET /api/analytics/*` | `analytics:read`, only when its auth is configured (identity overlay) |
| Realtime (Go) | `GET /ws` | Customer: own events only (`owner:<sub>`, through the customer → owner index); `realtime:read`: everything or filtered by `customerId` / `walletId`; filters without the permission are `403`. Auth off: anyone, filters allowed |
| Audit (Go) | `GET /api/audit`, `GET /api/audit/{eventId}` | No authentication; host port bound to `127.0.0.1:8090`, not routed by the gateway |
| Gateway | every route | With `Auth:Enabled`: a valid access token (same checks as the APIs), except `/health/*` and the `Anonymous` route `/realtime` (browsers cannot send headers on a WebSocket; Realtime checks its own token); the `operator` role on `/screening`, `/payout`, `/analytics`, `/accounting` (`403` otherwise). Finer permissions and ownership stay with the services |
| All .NET APIs | `/health/live`, `/health/ready`, `/openapi` (outside Production) | Anonymous |

`screening:review` is no longer granted (fixed): no endpoint checked it, so `identity-init` dropped it from `operator`.

| Caller | KYC | Wallet reads | Wallet money movements |
|---|---|---|---|
| Owner (token `sub` = owner) | Own customer, documents, jobs | Own wallet, ledger, transfers sent or received, withdrawals | Own wallet |
| `kyc:read` or `kyc:review` | Every customer | — | — |
| `wallet:read` | — | Any wallet | Only their own |
| `wallet:operate` | — | Any wallet | Any wallet |
| Any other signed-in user | `403` | `403` (lookup by customer id returns the minimal view) | `403` |
| Anyone, auth off | Everything | Everything | Everything |

A customer or wallet registered with auth off has no owner; with auth on only operators can use it.

## 7.5 Threat model (STRIDE)

S = spoofing, T = tampering, R = repudiation, I = information disclosure, D = denial of service, E = elevation of
privilege. "Residual" lists what is not mitigated or depends on deployment.

### TB1: clients to edge and APIs

| | Threat | Mitigation in the code | Residual |
|---|---|---|---|
| S | Forged or replayed token; ID token used as access token; token for another application | RS512 pinned, signature against JWKS, `iss`, `aud`, `exp`/`nbf`, `token_use=access` (`AuthTests` in every API and the gateway) | A stolen access token is valid until it expires (15 min); no revocation check per request by design |
| S | Spoofed `X-Forwarded-*` or correlation id at the gateway | `X-Forwarded-*` believed only from trusted proxies (`KnownProxies`, `KnownNetworks`, `KnownProxyHosts`: in compose the web app and the HAProxy), walked from the right; HAProxy drops a client's `X-Forwarded-For`; an unsafe correlation id is replaced (`EdgeTests`, `ProxyTests`) | Next.js keeps a client-sent `X-Forwarded-For` when nothing sits in front of the web app, so a browser can pick its own address bucket there (not its `sub` bucket) |
| T | Replayed or modified `POST` with the same `Idempotency-Key` | Key scoped per caller and operation, payload hash: another body is `422`, in flight `409`; ownership checked before replay | Keys expire after 24 h; a replay after that is a new operation |
| T | Lost update on a wallet or customer | `wallets.version` concurrency token; event store expected revision (`409`) | — |
| R | User denies an operation | Every state change is an event with `event-id`, `occurred-on`, trace context; the Audit service records every envelope; KYC's stream is append-only | Audit does not store the caller's `sub`; events carry no actor id (only `ownerId` on verification) |
| I | Reading another user's customer, wallet, documents, jobs | Ownership through `ICurrentCaller`, `403` vs `404` (`OwnershipTests`, `OwnershipApiTests`) | `403` vs `404` reveals that an id exists; ids are GUIDs |
| I | Error details leak internals | `GlobalExceptionHandler` / problem details; Analytics returns 500 without details (`TestStoreFailureIsA500WithoutDetails`) | — |
| D | Request flood, large bodies, retry storms on money movements | Gateway: in-memory flood guard per address, token bucket per verified `sub` or client address shared by all replicas (100 tokens, 50/s), a `strict` bucket on money-moving POSTs (20, 10/min), concurrent requests and WebSockets per client, `429` with `Retry-After`; a keyless money movement is `400` at the edge; `Limits:MaxRequestBodySize` 1 MiB (`413`); per-route timeouts; CORS allow-list. A Valkey outage falls back to local limits, never to none | APIs reached directly (not through the gateway, e.g. on their loopback host ports) have no rate limiter; concurrency caps are per gateway replica |
| E | Customer calls operator endpoints | Permission policies (`kyc:review`, `wallet:operate`, `screening:admin`, `accounting:adjust`, …) | With auth off (default in `Development`/`Docker`) everyone is an operator |

### TB2: gateway to services

| | Threat | Mitigation | Residual |
|---|---|---|---|
| S | Bypassing the gateway | Every service verifies tokens itself (defence in depth) | — |
| T | Gateway rewrites `Authorization` or `Idempotency-*` | Forwarded unchanged (`ProxyTests.Authorization_idempotency_and_trace_headers_pass_through_unchanged`) | — |
| I | Service internals in errors | A missing service is a `502` problem body | — |
| D | One slow service affects others | YARP active health checks per cluster; `/health/ready` | No per-route timeouts or circuit breakers configured beyond YARP defaults |

### TB3: services to Kafka

| | Threat | Mitigation | Residual |
|---|---|---|---|
| S / T | A process on the network publishes forged events (for example a fake `screening.results` cleared or `payout.results` succeeded) | None at the broker in the local stack | Kafka listeners are `PLAINTEXT` with no SASL or ACLs; anyone on the compose network can produce. A deployment needs TLS, SASL and per-topic ACLs |
| T | Redelivery or duplicate events move money twice | Inbox per consumer group, keyed by event id; business keys (transfer, withdrawal, top-up id) and state-based idempotency; Accounting one entry per `(kind, source id)` | Mehedi.EventBus takes the inbox key from the payload's `eventId`, not the `event-id` header (review finding 12) |
| T | Out-of-order or stale results | KYC ignores screening results older than `DetailsChangedAt` using the `occurred-on` header; Wallet ignores results for settled transfers and withdrawals | Staleness compares two services' clocks (review finding 10) |
| I | Personal data in events | Contract (`docs/events.md`): ids, statuses, times only; name only in `kyc.customer-created/updated.v1`; `ownerId` only in `kyc.customer-verified.v1`; Audit reads only the envelope; Analytics drops name, `ownerId`, `beneficiaryRef`, `bankReference` without decoding | Kafka retains 7 days; the topics with names are readable by any consumer on the network |
| D | Poison message blocks a partition | Retries then dead-letter topics (`<s>.dlq`, `kyc.customers.dlq`, `audit.dlq`, `analytics.dlq`, `accounting.dlq`) | No automated DLQ replay |
| R | Who produced an event | `event-id`, `event-name`, `occurred-on`, W3C trace context headers; Audit trail | Not cryptographically signed |

### TB4: services to data stores

| | Threat | Mitigation | Residual |
|---|---|---|---|
| E / I | A compromised service reads another service's data | One database and role per service; `REVOKE CONNECT, TEMPORARY ... FROM PUBLIC` (`devops/postgres/init/02-services.sh`) | All PostgreSQL databases share one server |
| E | CDC role abused | `screening_cdc`: `LOGIN REPLICATION NOSUPERUSER NOCREATEDB NOCREATEROLE`, `CONNECT` on `screening` only, `SELECT` on `sanctions_entries` and `screening_checks` only; password through Kafka Connect's `EnvVarConfigProvider` | Replication privilege still lets it read the WAL stream of the database |
| T | Ledger or journal history altered | Wallet ledger `(posting_id, wallet_id)` unique; Accounting tables append-only by PostgreSQL triggers and a deferred debits = credits check (`LedgerGuardTests`); corrections are reversals | A superuser can still drop triggers |
| T | Audit or analytics facts altered | ClickHouse `audit_writer` has `CREATE TABLE, INSERT, SELECT`; `audit_reader` and `analytics_reader` `SELECT` only; `analytics_writer` cannot alter or delete facts in `analytics` (it may drop and recreate views and tables in the daily aggregate database, which are recomputed) | — |
| I | Stores without authentication on the local stack | Host ports bound to `127.0.0.1` | Local stack only: Elasticsearch `xpack.security.enabled: false`, EventStoreDB `EVENTSTORE_INSECURE: true`, MongoDB without credentials, Kafka `PLAINTEXT` |
| D | Connection exhaustion | PgBouncer in transaction mode; no session state on the write side | — |

### TB5: client to object storage

| | Threat | Mitigation | Residual |
|---|---|---|---|
| I | Guessing or listing documents | Private, versioned bucket `kyc-documents`; object keys are ids only; presigned upload URLs valid 15 min, download 5 min (`DocumentStorageOptions`), minted only after the ownership check | A presigned URL is a bearer credential until it expires |
| T | Uploading another type or size than declared | `.../complete` checks the stored size and content type before raising `kyc.customer-document-uploaded.v1` | No malware scanning |
| E | API holds root credentials | The API uses the least-privilege user `kyc-documents`; root credentials only for people and `minio-init` | — |

### TB6: services to external partners (fakes)

| | Threat | Mitigation | Residual |
|---|---|---|---|
| T | Double payout or double charge on retry or crash | The top-up, its key and the charge request (keyed by top-up id) commit in one transaction; each payout attempt and its bank request commit together; Partners keeps its idempotency durable (`fake_card.charges`, `fake_bank.payments`) and re-sends the first answer; an unknown outcome is asked again with the same key, never failed (`PayoutIdempotencyTests`, Partners' `FakeBankTests`, `CardGatewayTests`) | Real partners may not honour idempotency keys the same way |
| D | Partner slow or failing | Answer deadline (`BankTimeout`), exponential backoff with jitter, `SKIP LOCKED` claims with leases; Prometheus alerts `PayoutsStuckPending`, `TopUpsStuckPending`, `WithdrawalsStuckPending` | — |
| S | A forged answer on a `partners.*-results` topic | Inside the compose network only; Payout ignores an answer for an unknown payout and a 503 for an older attempt; a finished top-up or payout ignores later answers | Kafka has no ACLs or authentication (TB3) |
| I | Emails to real people | Notifications go to the synthetic `customer-{customerId}@wallet.example` through the message sandbox; the sandbox renders HTML in a sandboxed `<iframe>` under a strict CSP | — |

### TB7: services to Chabi

| | Threat | Mitigation | Residual |
|---|---|---|---|
| S | JWKS spoofing | `RequireHttpsMetadata` (true by default; `false` only on the local stack), keys fetched from the configured authority only | — |
| D | Chabi down | JWKS cached; no per-request call; refresh at most every 30 s | New signing keys cannot be learned while Chabi is unreachable |
| E | Permission change not effective | — | Permissions in a token are a snapshot until it expires (at most 15 min) |

## 7.6 Data protection and privacy

### Personal data inventory

| Data | Where it is stored | Who receives it | Retention / erasure |
|---|---|---|---|
| Name, birth date, address | KYC event stream `customer-{id}` (EventStoreDB), MongoDB read model | KYC only | Soft delete (`Customer.Delete`, `IsDeleted`); projections drop the customer (`ICustomerProjection.IsGone`); the event stream keeps the history |
| Name, status, city, country | Elasticsearch alias `kyc-customers` | KYC search (`kyc:read`) | Never birth date, street, zip or rejection reason |
| Name (first, last) | Event payload of `kyc.customer-created/updated.v1` | Screening (and any consumer of `kyc.customers`) | Kafka retention 7 days |
| Normalised name | Screening `screening_checks` | Screening only | Erased (set to NULL) 30 days after the check by `ScreenedNamePurgeService` (`NameRetention:Retention` = `30.00:00:00`, hourly, batch 500); `ScreenedName.ToString()` never returns it |
| Owner id (Chabi `sub`, pseudonymous) | KYC stream, `kyc.customer-verified.v1`, Wallet `wallets.owner_id`, compacted topic `realtime.owners` | Wallet, Realtime | Lives with the customer and wallet |
| Job payload (registration data) | KYC job store `jobs.jobs` | KYC | Cleared to `{}` as soon as the job succeeds; finished jobs deleted after 7 days |
| Documents and photos | MinIO bucket `kyc-documents` (ids-only keys); metadata in the customer | Owner and KYC operators through presigned URLs | Lives with the customer |
| Beneficiary reference | Payout database | Payout | Masked in the API (last four characters); dropped by Analytics |
| Email address | Synthetic `customer-{customerId}@wallet.example` | Message sandbox | Not personal data |
| Credentials, sessions | Chabi only | — | Chabi's own policy |

### Events

Integration events carry ids, statuses and times. Two deliberate exceptions, both from KYC: `kyc.customer-created.v1`
and `kyc.customer-updated.v1` carry `firstName` and `lastName` for Screening; `kyc.customer-verified.v1` carries the
nullable `ownerId` for Wallet. No event carries a birth date, address or rejection reason. The event store's internal
`CustomerCreated` / `CustomerImported` events hold the owner id but are never published as such. Audit stores only the
envelope (key and `event-*` headers); Analytics stores facts without name, `ownerId`, `beneficiaryRef` or
`bankReference`. Realtime pushes ids and statuses only, never names or amounts.

### Logs

No personal data in logs: ids, statuses and reason codes only. Name-carrying types override `ToString` (Screening's
`ScreenedName`). A screening flag carries a reason code, never the matched personal data
(`ScreeningFlowTests.A_new_customer_on_the_sanctions_list_is_flagged_without_the_name_leaving_the_service`).

### Gaps

- **Event-sourced personal data is not erasable.** A soft delete removes the customer from the read models, but the
  stream `customer-{id}` keeps every name and address change; there is no crypto-shredding or stream scavenging.
- **Screening erases on deletion (fixed).** Screening.Worker consumes `kyc.customer-deleted.v1` and erases the stored
  name of that customer's checks at once, behind the inbox; the 30-day purge stays as the backstop. The event stream
  limitation above is KYC review finding 14 (options: crypto-shredding, stream truncation and scavenge).
- **History contains old development passwords** (review finding, Fixed table): rotate wherever they were used.

## 7.7 Secrets management

- Committed configuration carries no secrets: `appsettings*.json` use `CHANGE_ME` placeholders, and
  `devops/.env.example` only `CHANGE_ME_*` placeholders. `.env` is git-ignored.
- Docker: passwords come from `devops/.env` through `--env-file`. Compose interpolation uses `${VAR:?Set VAR in devops/.env}`,
  so a missing secret stops Compose with a message instead of starting with a default.
- Local runs: `dotnet user-secrets` or environment variables (`:` becomes `__`).
- PgBouncer renders `userlist.txt` from the environment inside the container; Debezium receives the replication password
  through `EnvVarConfigProvider`; the MinIO root credentials are not given to the API.
- Chabi's root key (`CHABI_ADMIN_KEY`) is generated by the operator (`openssl rand -hex 32`) and kept in `.env`.
- Real deployments map the platform's secret store to environment variables.

## 7.8 Transport and edge controls

Gateway (`microservices/Gateway/src/Gateway.API`, `appsettings.json`):

| Control | Setting | Default |
|---|---|---|
| Rate limiting | `RateLimiting:*`; flood guard per address, token bucket partitioned by verified `sub`, else client address, shared in Valkey (`Redis:Configuration`), concurrency per client, route policies `strict` and `sockets`; `429` with `Retry-After` and a problem body | 100 tokens, 50 per second; strict 20, 10 per minute |
| Idempotency-Key | `Idempotency:RequiredOn`; `400` before forwarding | top-ups, transfers, withdrawals |
| Security headers | `SecurityHeaders:*`: `nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` unless set, no `Server`, HSTS over TLS only | On |
| Back office | `AuthorizationPolicy: operator` (Chabi role `operator`) on screening, payout, analytics, accounting | With edge auth |
| Body size | `Limits:MaxRequestBodySize`; `413` before forwarding (`RequestSizeGuardMiddleware`) | 1,048,576 bytes |
| CORS | `Cors:AllowedOrigins` | `http://localhost:13080` (the web client) |
| Forwarded headers | `ForwardedHeaders:*` with known proxies, networks and host names (re-resolved) | Off; compose: on, trusting `web` (and `gateway-lb` with `scale`) |
| Edge authentication | `Auth:*` (same shape as the APIs) | On in `appsettings.json`, off in `Development`, `Docker`, `Testing` |
| Correlation and tracing | `X-Correlation-Id` (unsafe values replaced), W3C trace context, OpenTelemetry | — |

Realtime checks the WebSocket `Origin` against the request host plus `REALTIME_ALLOWED_ORIGINS`
(`TestOriginCheck`). All compose host ports bind to `127.0.0.1`. TLS is not terminated anywhere in the local stack;
a deployment terminates TLS at the gateway or a load balancer and sets `Auth:RequireHttpsMetadata=true`.

## 7.9 Supply chain

- **Central package management**: versions only in each service's `Directory.Packages.props`; `PackageReference`s
  carry no version. Go services pin modules in `go.mod`/`go.sum`; the web client installs with `npm ci` from
  `package-lock.json`.
- **Shared code from NuGet**: `Mehedi.*` packages (shared kernels, mediator, event bus, outbox) are the author's own,
  versioned and pinned (Mehedi.EventBus.Abstractions/Kafka 3.2.0, Mehedi.EventBus.Outbox 1.0.0). MediatR and Hangfire
  were removed; the Hangfire `TypeNameHandling.All` deserialisation risk went with it (job payloads are plain
  System.Text.Json bound to a registered kind).
- **Images**: pinned by tag (for example `apache/kafka:3.9.0`, `postgres:19-alpine`, `edoburu/pgbouncer:v1.26.1-p1`,
  `quay.io/debezium/connect:3.7.1.Final`, `clickhouse/clickhouse-server:25.8`, `grafana/k6:1.8.3`). Not pinned by
  digest; `redis:7-alpine`, `mongo:7` and `mcr.microsoft.com/mssql/server:2022-latest` float. Chabi publishes no image
  and is built from source at `CHABI_GIT_REF`. Service Dockerfiles run as non-root.
- **CI**: one workflow per service (section 7.10 and the test plan). Dependabot (`.github/dependabot.yml`) updates
  NuGet and Docker for `microservices/KYC` and GitHub Actions weekly; the other services, Go modules, npm and pub are
  not covered. There is no SAST, dependency vulnerability scan or image scan in CI (`npm ci --no-audit`).

## 7.10 Security testing

| What | Tests |
|---|---|
| Token validation (no token, wrong audience, ID token, expired, valid) | `AuthTests` in `KYC.API.Tests`, `Wallet.API.Tests`, `Screening.API.Tests`, `Payout.API.Tests`, `Accounting.API.Tests`, `Gateway.API.Tests` (auth switched on in-process with a test RSA key) |
| Permission policies | `KYC.API.Tests/AuthTests` (`kyc:read`, `kyc:review`), `Screening.API.Tests/AuthTests` (`screening:read`, `screening:admin`), `Payout.API.Tests/AuthTests` (`payout:read`), `Accounting.API.Tests/AuthTests` (`accounting:read`, `accounting:adjust`), Analytics `internal/api/api_test.go` (`TestAuth`) |
| Ownership | `KYC.API.Tests/OwnershipTests`, `KYC.API.Tests/HttpCurrentCallerTests`, `KYC.Application.UnitTests/OwnershipHandlerTests`, `Wallet.API.Tests/OwnershipApiTests`, `Wallet.Application.UnitTests/OwnershipHandlerTests`, `Wallet.Worker.Tests/ConsumerTests` (owner from `kyc.customer-verified.v1`, kept out of `wallet.opened`) |
| Realtime | `internal/auth/auth_test.go` (accepts a Chabi token, refuses bad ones, token from header/subprotocol/query), `internal/ws/handler_test.go` (customer gets only own events, operator sees everything, origin check, closes on expiry) |
| Edge | `Gateway.API.Tests/ProxyTests` (forwarded-header spoofing, unsafe correlation id, `413`, CORS), `EdgeTests` (trusted proxies, security headers, `Idempotency-Key`, tiers, timeouts), `RateLimitTests` (`429`), `SharedRateLimitTests` (shared budget, fallback), `AuthTests` (realtime anonymous, `operator` role, rate limit per verified subject) |
| Idempotency and replay | `IdempotencyApiTests` (KYC, Wallet), `OwnershipApiTests.A_replayed_key_never_shows_a_stranger_the_owners_answer` |
| Privacy | `Screening.Domain.UnitTests/ScreenedNameTests`, `NameRetentionPolicyTests`, `ScreenedNamePurgeTests` (unit and integration), `ScreeningFlowTests` (name never leaves the service), `CustomerIntegrationEventMapperTests` (KYC event payloads) |
| Ledger integrity | `Accounting.Infrastructure.IntegrationTests/LedgerGuardTests`, `Wallet.Infrastructure.IntegrationTests/WriteStoreTests` |
| Architecture rules | `DomainDependencyTests` in every .NET service |

There is no penetration test, fuzzing or dynamic scan.

## 7.11 Known security findings and status

From [`microservices/KYC/docs/review-findings.md`](../../microservices/KYC/docs/review-findings.md) and the identity
and service docs.

| # | Finding | Status |
|---|---|---|
| RF-Fixed | Passwords committed in `appsettings*.json` and compose files | Fixed (placeholders, `.env`); still in git history, rotate |
| RF-Fixed | Personal data written to logs | Fixed |
| RF-Fixed | Raw exceptions leaked to clients | Fixed (problem details) |
| RF-1 | No authentication or authorization | Resolved: Chabi tokens, policies, ownership |
| RF-4 | Hangfire `TypeNameHandling.All` | Resolved: Hangfire removed |
| RF-8 | Hangfire dashboard without authorization | Resolved: dashboard removed; `GET /api/jobs/{id}` with ownership |
| RF-11 | One customer per user checked, not constrained | Resolved: reservation stream per owner |
| RF-10 | Stale screening results recognised by time only (two clocks) | Open: add `sourceEventId` to results |
| RF-12 | Inbox key taken from the payload `eventId`, not the `event-id` header | Open: fix in Mehedi.EventBus.Abstractions |
| ID-1 | Chabi publishes no image; built from source at a pinned commit | Open |
| ID-2 | Client-credentials tokens carry no roles or scopes | Open (no service-to-service HTTP today) |
| ID-3 | Self-registered users get no default role | By design: customers are recognised by audience and ownership |
| LS-1 | Local stack runs Kafka `PLAINTEXT` without ACLs, Elasticsearch without security, EventStoreDB insecure, MongoDB without credentials, no TLS | Accepted for the local stack; must change for any shared deployment |
| LS-2 | Auth off by default (`Development`, `Docker`); `identity` is opt-in | Accepted: E2E and k6 rely on it; never expose such a stack |
| LS-3 | Audit API has no authentication; Analytics and Realtime auth are optional | Open |
| PR-1 | Event-sourced personal data cannot be erased (KYC review finding 14); Screening now erases on `kyc.customer-deleted.v1` (fixed) | Open (event stream only) |
| SC-1 | Dependabot covers only KYC and Actions; no vulnerability or image scanning | Open |
