# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository shape

A showcase of DDD, Clean Architecture, CQRS, event sourcing and event-driven microservices in ASP.NET Core / .NET 10.
Each service under `microservices/` is self-contained (its own solution, `global.json`, `Directory.Build.props`,
`Directory.Packages.props`, Dockerfile and docs). Local/CI infrastructure (Compose files, env template, Postgres/PgBouncer,
observability configs, helper scripts) lives in the root `devops/` folder; see `devops/README.md`. **KYC** is the complete reference service; the
commands below run from `microservices/KYC`. Identity is not a service in this repo: [Chabi](https://github.com/rabbicse/chabi) (Go) is the
identity provider, run by the compose overlay `identity`; the APIs only verify its RS512 JWTs (`docs/identity.md`). `microservices/Audit` is the audit trail, written in **Go** (its own `go.mod`, README and
`audit-ci.yml`): it consumes every integration event's envelope (never the payload) into ClickHouse database `audit`;
run `go test ./...` and `go test -tags integration ./internal/...` from there. `microservices/Analytics` is the business-analytics
service, also **Go** on ClickHouse (own `go.mod`, README, `analytics-ci.yml`; same layout and test commands as Audit):
group `analytics` reads every domain topic's payloads (from the event contract, never another service's database),
drops the name, `ownerId`, `beneficiaryRef` and `bankReference` (never decoded), stores facts in database `analytics`
(`ReplacingMergeTree` by event id, append only) and lets refreshable materialized views recompute daily aggregates
per business id in `analytics_daily` (so nothing double counts); read API `/api/analytics/*` on :18085 (optional
`analytics:read`), Grafana dashboard *Wallet business*; dead letters `analytics.dlq`; users from
`devops/clickhouse/analytics-init.sh`; analytics-api also computes case 1's gap (verified, no `wallet.opened.v1`:
alert `VerifiedCustomersWithoutWallet`; kyc-worker's Pending gauges drive `CustomersStuckPending`). KYC's own `/api/analytics/*` (database `kyc`) is a separate, internal projection.

`microservices/Realtime` (**Go**, own `go.mod`, README, `realtime-ci.yml`; same test commands) pushes live updates over
WebSocket (`GET /ws`, :18086; the gateway's `/realtime/ws`): ids and statuses of a user's own KYC and wallet events,
never names or amounts; clients re-read through the API (best effort, nothing replayed; re-read on reconnect). It maps
events to the Chabi `sub` through a customer → owner index kept in the compacted topic `realtime.owners` (group
`realtime` writes it from `kyc.customer-verified.v1`, every replica reads it on start; no database); the dispatcher
reads `kyc.customers` and `wallet.events` from the end without a group. Auth (RS512, token as `Authorization`,
subprotocol `access_token.<jwt>` or `?access_token=`) is off by default, on with `identity`; `realtime:read` sees
everything. Clients connect through the gateway's `/realtime/ws`: web `lib/client/use-realtime.ts` (URL from
`/api/realtime`, `REALTIME_PUBLIC_URL`, default `ws://localhost:18090/realtime/ws`), mobile `lib/features/realtime`
(derived from `GATEWAY_URL`; `REALTIME_URL` dart-define overrides, empty turns it off).

Screening, Wallet, Payout, Partners and Notification form a small digital wallet around KYC; each is implemented for its core
cases (`docs/wallet/README.md`) and documented in its own README:

- **Wallet** (cases 1, 3, 4–5, 6): opens a wallet on `kyc.customer-verified.v1`; top-ups are asynchronous (`POST
  .../top-ups` → `202` Pending + `wallet.card-charge-requested.v1`; the card gateway in Partners answers over Kafka and
  Wallet.Worker credits it or marks it Declined, `wallet.top-up-declined.v1`; `GET /api/top-ups/{id}`);
  transfer saga (hold → Screening) and withdrawal saga (hold → Payout) with compensation; a transfer Screening has not
  answered within `Sagas:TransferTimeout` is rejected (`screening-timeout`, hold released); stuck top-ups and
  withdrawals are never failed on a timeout but reported (gauges, alerts `TopUpsStuckPending` /
  `WithdrawalsStuckPending`); double-entry ledger,
  `wallets.version` concurrency, idempotency keys per operation and wallet (expire after 24 h, `Idempotency:KeyLifetime`,
  deleted by Wallet.API's `IdempotencyKeyCleanupService`; a top-up commits its key, the Pending top-up and the charge
  request in one transaction, and the top-up id is the gateway's idempotency key; ledger `(posting_id, wallet_id)` is
  unique). HTTP contract `microservices/Wallet/docs/api.md`.
  Ownership: the wallet's owner is the `ownerId` (token `sub`) from `kyc.customer-verified.v1`; `ICurrentCaller` checks
  it (owner, or `wallet:read` to read / `wallet:operate` to move money on any wallet; 403 otherwise); `GET /api/wallets/me`;
  history `GET /api/wallets/{id}/transfers` (sent and received) and `.../withdrawals` (newest first, `limit`/`offset`).
- **Screening**: screens names from `kyc.customer-created/updated.v1` against a fictional sanctions list and transfers from
  `screening.requests` (over 50,000 BDT, recipient flagged, sender flagged); results on `screening.results`; read API
  `GET /api/screenings` (`screening:read`). Stores the normalised name only; Screening.API's `ScreenedNamePurgeService` erases it (NULL) 30 days after the check (`NameRetention:*`), and the worker at once on `kyc.customer-deleted.v1` (`ForgetCustomerNameCommand`). No `screening:review` (not granted). One check
  per customer details version (KYC `occurred-on`); result `event-id` = `screeningId`; a repeated transfer request
  re-sends the stored result. The list is table `sanctions_entries` (demo seed; admin API `/api/sanctions`,
  `screening:admin`, idempotent POST); names are matched via `ISanctionsMatcher` on Elasticsearch (candidates) and the
  domain's `SanctionsMatchRule` (decision: one typo in words of 6+ letters, score >= 0.9). Debezium (Kafka Connect,
  `devops/debezium`, role `screening_cdc`, straight to postgres:5432) streams the table and `screening_checks` to the
  internal topics `screening.cdc.*` (not events; never consumed by other services); Screening.Worker indexes them with
  the LSN as external version. Customer screening throws (consumer retries) while the index is behind or ES is down:
  never a false "cleared". Search: `GET /api/screenings/search`, `GET /api/sanctions/search`.
- **Payout**: `Payout` aggregate; the bank is Partners' fake bank, reached only through Kafka: each attempt publishes
  `payout.bank-payment-requested.v1` (`partners.bank-payment-requests`, key and idempotency key = payout id, the same on
  every attempt) and the answer arrives on `partners.bank-payment-results` (accepted / declined / unavailable). Retries
  with exponential backoff and jitter, `SKIP LOCKED` claims with leases (no `LISTEN`, so it works through PgBouncer);
  no answer within `Payout:Processor:BankTimeout` is an unknown outcome, asked again with the same key and never
  failing the payout; results on `payout.results` (stable event ids from the payout id); read API `GET /api/payouts`
  (`payout:read`); payout-worker's `payout.pending.*` gauges drive the Prometheus alert `PayoutsStuckPending`
  (`devops/observability/alerts`, threshold `Payout:Monitoring:StuckAfter`).
- **Partners** (`microservices/Partners/README.md`, design and ADR there): the external partners, faked, so every hop
  between components goes through Kafka. Worker only (no API): consumer group `partners` on
  `partners.card-charge-requests` and `partners.bank-payment-requests` behind the inbox, answers on
  `partners.card-charge-results` / `partners.bank-payment-results` through its own outbox relay, dead letters
  `partners.dlq`. Fake card gateway (approves; `DeclineRate`) and fake bank (`FAIL-`/`FLAKY-`/`OK-` beneficiary
  prefixes, else `FailureRate`; a "timeout" pays and sends nothing), idempotent per key in database `partners`
  (`fake_card.charges` by top-up id, `fake_bank.payments` by payout id); definitive answers are stored and re-sent
  under the same stable event id. CI `partners-ci.yml`.
- **Notification**: worker only; emails `customer-{customerId}@wallet.example` over SMTP (MailKit) on `wallet.events` and
  `kyc.customer-rejected.v1`. Its notifications log commits outside the inbox transaction and is keyed by a business
  key (template + wallet/top-up/transfer/withdrawal id), so a sent email is never re-sent even under a new event id;
  `Sending` is recorded before SMTP (at least once in that crash window, stable `Message-ID`).
- **Accounting**: general ledger (not a wallet case; `microservices/Accounting/README.md`). Worker group `accounting`
  posts balanced journal entries from the money events of `wallet.events`, `screening.requests`, `payout.requests` and
  `payout.results` (inbox only, publishes nothing; dead letters `accounting.dlq`). One entry per `(kind, source id)`
  with a stable id; append-only tables and a deferred debits = credits check are PostgreSQL triggers (in the
  migration); corrections are reversals. Read API (:18087) `accounts`, `balances?asOf`, `journal-entries`,
  `trial-balance`, `reconciliation` (`accounting:read`); `POST journal-entries/{id}/reversal` (`accounting:adjust` only: its own `JournalAdjustmentsController`).

They share KYC's slim layout (`<S>.slnx`, Domain / Application / Infrastructure / API / Worker, tests, `<s>-ci.yml`;
Notification and Partners have no API); build and test with `dotnet test <S>.slnx` from `microservices/<S>`. Their APIs verify Chabi
tokens (`Infrastructure/Authentication`, `Auth:*`, off in `Development`, `Docker` and `Testing`). Unlike KYC, they build
on the shared kernels: the Domain's only dependency is `Mehedi.Core.SharedKernel` (a thin local SeedWork keeps
`AggregateRoot` and `DomainException`), and the Application uses `Mehedi.Application.SharedKernel`'s `LoggingBehavior`
(`ValidationBehavior` stays local). Messaging is wired like KYC's, on Mehedi.EventBus.Abstractions/Kafka 3.2.0 and
Mehedi.EventBus.Outbox 1.0.0: a `<S>DbContext` on the service's PostgreSQL database with the outbox and inbox tables
(Notification: inbox only), EF migrations (`dotnet ef ... --output-dir Persistence/Migrations`), a unit of work that
stages mapped domain events through `IOutbox`, the relay in the API, and the Worker consuming its topics behind the
inbox (dead letters to `<s>.dlq`). `Testing` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`)
and the test factories use SQLite.

`microservices/Gateway` is the API gateway: one YARP project (`Gateway.slnx`, `src/Gateway.API`, tests, `gateway-ci.yml`),
routes and clusters from config (`ReverseProxy`): `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`,
`/realtime` (WebSockets), prefix stripped (`/wallet/api/wallets/me` → `/api/wallets/me`), `Location` rewritten back, a
missing service is a 502 problem. Edge: `X-Correlation-Id`, W3C trace context, token bucket per verified `sub` or client
address (`RateLimiting:*`), `Limits:MaxRequestBodySize`, `Cors:AllowedOrigins`, `/health/ready` from YARP's active
health checks, OpenTelemetry. It forwards `Authorization` and `Idempotency-*` unchanged; `Auth:*` (same shape as the
APIs, off in Development/Docker/Testing) adds an edge token check, `/realtime` stays anonymous there. Overlay `gateway`
(:18090, in `all`; `compose.gateway.{identity,observability}.yml`). Tests run the gateway on Kestrel in front of fake
services (`dotnet test Gateway.slnx`, no Docker). All client traffic goes through it: the web proxy sends `/backend/kyc`
and `/backend/wallet` to `{GATEWAY_URL}/kyc|/wallet` (and turns the rewritten `Location` into `/backend/...`), the
browser's and the app's WebSocket use `/realtime/ws`, the mobile app derives every API from `GATEWAY_URL`. The
message sandbox (a dev tool) and Chabi stay direct; `KYC_API_URL` / `WALLET_API_URL` bypass the gateway per service.

Clients and tools: `clients/web` is a Next.js app (server-side proxy `/backend/{kyc,wallet,sandbox}`: kyc and wallet to
the gateway (`GATEWAY_URL`), sandbox direct; overlay `web` depends on `gateway` and the scripts add it; `AUTH_MODE` `none|chabi`
(chabi: MFA step, passkeys, `/security`, reset/verify pages, `proxy.ts` guards pages; `e2e/auth.spec.ts` with `E2E_AUTH_MODE=chabi`);
`npm run lint` / `typecheck` / `test` / `build`; `web-ci.yml`; Playwright browser E2E of the six cases in `e2e/`,
`E2E_WEB_URL=http://localhost:13080 npm run test:e2e`, skips if unset, accessible locators only; `web-e2e.yml`). `clients/mobile` is a Flutter app (Riverpod,
`package:http`, feature folders `data/domain/application/presentation`; `flutter analyze`, `flutter test` (no backend),
`flutter build apk --debug`, `flutter build ios --debug --no-codesign` on macOS; `GATEWAY_URL` (default `http://10.0.2.2:18090`), `SANDBOX_URL`, `CHABI_URL` and `AUTH_MODE`/`CLIENT_ID`
via `--dart-define`; `mobile-ci.yml`, whose iOS job runs only on a manual dispatch; with `AUTH_MODE=chabi` it has the
MFA step at sign-in (TOTP or recovery code), forgot/reset password and a Security screen (TOTP enrolment, recovery
codes, change password, opt-in `local_auth` app lock behind `DeviceAuthenticator`); no mobile passkeys). `tools/message-sandbox` (Go) is a fake SMTP + SMS provider with an inbox page and `GET /api/messages?to=`.
`tests/Storyline.EndToEndTests` (own `global.json`/props) is the cross-service E2E of the six wallet cases: it skips unless a `STORYLINE_*_URL` var is set (`STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests`; CI `storyline-e2e.yml` on overlays `postgres search wallet screening payout partners notification accounting`).
The event contract (topics, keys, payloads, headers, DLQs, versioning) is `docs/events.md`; `kafka-init` creates the
topics up front from `devops/kafka/topics.txt`. Each service has its own PostgreSQL database and role (`wallet`,
`screening`, `payout`, `notification`, `accounting`, `partners`, and `identity` for Chabi; `devops/postgres/init/02-services.sh`), reached through PgBouncer in transaction
mode. `docs/wiki/How-to-add-a-service.md` is the checklist for a new service. `docs/wallet/README.md` is the wallet design (core cases, sagas, topics, event names) and `docs/wallet/diagrams/` holds the
Archify diagrams (`<name>.json` source → `.html` + `.svg`; Archify is installed as a project skill in `.claude/skills`).
`docs/system-design/` holds the whole-system diagrams the README shows (architecture, event backbone, sagas, idempotency
layers, onboarding, Clean Architecture), indexed by its `README.md`; regenerate the `.html`/`.svg` when a `.json` changes.

KYC's own docs are thorough; consult them rather than guessing: `docs/architecture.md`, `docs/testing.md`,
`docs/configuration.md`, `docs/api.md`, `docs/review-findings.md` (known open issues), and `docs/adr/`.

## Commands (from `microservices/KYC`)

Use `KYC.slnx` (the new XML solution format); `KYC.sln` is legacy.

```bash
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests, no Docker
dotnet test  tests/KYC.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet test  tests/KYC.Domain.UnitTests --filter "FullyQualifiedName~CustomerTests"   # single class/test

# full stack (compose lives in <repo>/devops/compose; scripts layer the overlays; up.ps1 on Windows)
cp ../../devops/.env.example ../../devops/.env && ../../devops/scripts/up.sh all   # API on :8080
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests   # E2E skips itself if the var is unset
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6    # k6 smoke (K6_SCENARIO=load|stress|spike)
../../devops/scripts/up.sh all down --volumes                                # stop, delete data

# Every model change needs a migration for BOTH write providers (a unit test per provider checks the snapshot):
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.Postgres.Infrastructure \
  --startup-project src/Presentation/KYC.API
Database__Provider=SqlServer dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.MsSql.Infrastructure \
  --startup-project src/Presentation/KYC.API
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.BackgroundJobs.Infrastructure --output-dir Persistence/Migrations   # job store (PostgreSQL)
```

- Package versions live only in `Directory.Packages.props` (central package management); `PackageReference`s carry no `Version`.
- The mediator is [Mehedi.Mediator](https://github.com/rabbicse/mehedi.mediator) (MediatR-style API, no license key); never add
  MediatR or Hangfire back. `AddMediator` is safe to call once per assembly (infrastructure projects register their own
  notification handlers); behaviors are added in order with `AddOpenBehavior` and must constrain `TRequest : IRequest<TResponse>`.
  Domain-event envelopes are plain records: Mehedi.Mediator needs no `INotification` marker.
- Tag Docker-dependent test classes `[Trait("Category", "Integration")]` (or `"E2E"`) so the fast filter excludes them.
- CI (`.github/workflows/kyc-ci.yml`) builds in Release, runs fast + integration tests, then E2E and k6 smoke against the
  `devops/compose` stack (postgres + search + analytics overlays).
- Compose overlays: `postgres` (default write store, PgBouncer), `mssql` (layered on postgres; jobs stay in Postgres), `redis` (cache), `search`,
  `analytics` (KYC's ClickHouse analytics plus the Go Analytics service, API :18085), `audit` (Go audit trail; it and
  `analytics` share `compose.clickhouse.yml`, added by the scripts), `observability` (with it the scripts add
  `compose.<svc>.observability.yml` for wallet/screening/payout/partners/notification/accounting/audit/analytics),
  `minio` (S3 object storage for documents and photos: private bucket `kyc-documents`, a least-privilege user),
  `identity` (Chabi, built from source; database `identity`; `identity-init` creates tenant, `operator` role, app `wallet-app` and PATCHes its WebAuthn/`track_devices` settings and the tenant's `mfa_remember_days` every run; MFA (`CHABI_MFA_KEY`, required), passkeys, reset/verification links to the web app; with `notification` Chabi mails the sandbox: `compose.identity.notification.yml`), `gateway` (YARP, :18090),
  `wallet` (wallet-api `127.0.0.1:18081` + wallet-worker), `screening` (:18082; implies `search`, adds Kafka Connect/Debezium REST :18084 + `debezium-init`), `payout` (:18083), `partners` (partners-worker, no port; `wallet` and `payout` imply it), `notification`
  (Notification.Worker + message sandbox: UI/API :18099, SMTP :11025), `accounting` (:18087 + accounting-worker), `web` (Next.js on :13080, implies `gateway`; Grafana keeps :13000),
  `realtime` (WebSocket push, :18086), `gateway` (YARP, :18090), `loadtest`. `all` = postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability;
  `identity` stays opt-in, and with it `compose.<svc>.identity.yml` turns auth on for wallet/screening/payout/accounting/realtime/gateway and
  switches web to Chabi sign-in. One-shot init containers (`postgres-init`, `kafka-init`, `minio-init`, `audit-init`, `identity-init`, `debezium-init`) run on every start and are
  idempotent. Pass the same overlay list to every compose command; host ports are non-default.

## Architecture (KYC)

Dependencies point inward: `KYC.API` / `KYC.Worker` → Infrastructures → `KYC.Application` → `KYC.Domain`. The two hosts share
`KYC.Hosting` (write-database and cache-server selection, and the readiness checks `AddKycReadinessChecks`: event store,
MongoDB, Kafka, cache, 5 s timeout each). Both serve `/health/live` (no checks; the container probe) and `/health/ready`;
KYC.Worker is a web host only for that (port 8080 in the image).

- **The Domain has no package dependencies** (its own `SeedWork`: `AggregateRoot`, `Entity`, `ValueObject`, `IDomainEvent`,
  `IUnitOfWork`; `ICustomerRepository` is the aggregate's port). Domain events are not mediator notifications: the unit of work
  (`KYC.Write.Infrastructure`) wraps each one in `KYC.Application.Abstractions.DomainEventNotification<T>` to publish it
  in-process after the commit (only `CustomerMetricsHandler` listens; projections run in KYC.Worker). `DomainDependencyTests` fails if the Domain gains a dependency.
- **The rest of the shared kernel comes from NuGet, not this repo.** Application-side types (`Result<T>`,
  query-side repository ports, event bus abstractions) come from `Mehedi.*` packages
  (`Mehedi.Core.SharedKernel` for the query side, `Mehedi.Application.SharedKernel`, `Mehedi.EventBus.*`).
  Don't look for their source here.
- **Domain** (`src/Core/KYC.Domain`): the `Customer` aggregate is the sole authority on validity and runs the KYC lifecycle
  (`Register` → Pending → `Verify`/`Reject`; `UpdateDetails` resets to Pending; `Delete` is a soft delete). `PersonName`,
  `DateOfBirth` (`DateOnly`) and `Address` are self-validating value objects; broken business rules throw `DomainException`, which
  use cases return as `409`. Every state change raises an event. See "Domain model" in `docs/architecture.md`.
- **Application**: Mehedi.Mediator commands/queries under `UseCases/<Feature>/{Commands,Queries,DTOs,Events,Repositories}`.
  Pipeline is `LoggingBehavior → ValidationBehavior → handler` (both in `KYC.Application/Behaviors`); FluentValidation failures become RFC 9457 `400`s via
  `GlobalExceptionHandler`. Expected failures return `Result<T>` (mapped to HTTP in `API/Http/ResultExtensions.cs`);
  exceptions are for programmer/infrastructure errors.
- **Infrastructure**: one project per technology, each with a `DependencyInjection.cs` `Add*InfrastructureServices`
  extension that `Program.cs` composes. **The customer is event sourced** (ADR 0006): its stream `customer-{id}` in
  EventStoreDB is the source of truth. `KYC.Write.Infrastructure/EventSourcing` holds `IEventStreamStore` (in-memory
  implementation for tests; `KurrentEventStreamStore` on KurrentDB.Client in `KYC.EventStore.EventStoreDB.Infrastructure`,
  required by both hosts), the event serializer, repository, unit of work, owner reservations, idempotency store and
  index, snapshot reader, the publisher and the legacy import. The relational write database (provider-agnostic
  `ApplicationDbContext`) keeps only `idempotency_keys`, `event_subscription_checkpoints` and the
  `outbox_messages`/`inbox_messages` tables of Mehedi.EventBus.Outbox (plus the renamed `legacy_customers` /
  `legacy_customer_documents`), with one thin project per database with `Use*` and its own migrations:
  `KYC.Write.Postgres.Infrastructure` (default) and `KYC.Write.MsSql.Infrastructure`. `Database:Provider` (`Postgres` |
  `SqlServer`) picks one in `KYC.Hosting/WriteStoreRegistration.cs` (`AddWriteInfrastructureServices`). Never add
  `EnableRetryOnFailure` (the publisher, index and inbox run their own transactions); Postgres is reached through
  PgBouncer in transaction mode, so keep the write side free of session state.

### Write and read paths (CQRS)

- Write: handler loads (rehydrates) or builds the aggregate → the unit of work appends its new events to
  `customer-{id}` with the aggregate's `Version` as expected revision (a concurrent change: `ConcurrencyConflictException`,
  `409`; a new owned customer first appends `CustomerOwnerReserved` to `customerowner-{ownerId}`) → in-process dispatch.
  `CustomerEventPublisher` (hosted in the API, one replica by lease) follows `$all` (prefix `customer-`) and, per event,
  maps it (`IIntegrationEventMapper` → topic, key, event; outbox id = stored event id) and stages it with
  Mehedi.EventBus.Outbox's `IOutbox` in one transaction with its checkpoint. The package's relay (hosted in the API)
  publishes to Kafka topic `kyc.customers` through Mehedi.EventBus.Kafka, keyed by customer id, with leases, ordering
  and backoff. The event store's `CustomerCreated`/`CustomerImported` events also hold the owner id internally; they are
  never published as such. Integration events derive from `Mehedi.EventBus.IntegrationEvent` with
  versioned `[EventName("kyc.customer-*.v1")]`; headers carry `event-name`, `event-id`, `occurred-on` and the W3C trace
  context. Integration events carry ids, statuses and times only, with one deliberate exception:
  `kyc.customer-created.v1` and `kyc.customer-updated.v1` also carry the customer's name (`firstName`, `lastName`) so
  Screening can screen it. No other event may carry the name, and no event carries any other personal data (birth date,
  address, rejection reason). `kyc.customer-verified.v1` alone also carries the nullable `ownerId` (the Chabi `sub`
  that registered the customer, a pseudonymous id) so Wallet can tie the wallet to its user; no other event carries
  the owner id. A consumer that stores the name (Screening) owns its retention; the Audit service reads
  only the envelope (key and `event-*` headers), never the payload.
- Projections: **KYC.Worker** consumes `kyc.customers` (group `kyc-projections`) behind the package's inbox filter
  (`inbox_messages` in the write DB). `CustomerProjectionHandler` (Application) rebuilds the customer's current state from
  its stream (`ICustomerSnapshotReader`) and runs every `ICustomerProjection` (Mongo, Elasticsearch, ClickHouse), then
  invalidates the cache. Projections must be idempotent and must throw on failure (retry, then `kyc.customers.dlq`).
- Screening results: KYC.Worker also consumes `screening.results` (group `kyc-screening`, `Messaging:ScreeningConsumer`,
  dead letters `kyc.dlq`): cleared → `Verify`, flagged → `Reject`. No shared transaction: the append comes first, then
  the inbox mark; a redelivery is absorbed by the transitions' idempotency by state. Results with `occurred-on` before `Customer.DetailsChangedAt` are stale and
  ignored. See "Screening results" in `docs/architecture.md`.
- Ownership: `Customer.OwnerId` is the registering token's `sub`; use cases decide access through `ICurrentCaller`.
  Customers reach only their own customer, documents and jobs (`403` otherwise); operators (`kyc:read` or `kyc:review`)
  reach everything. `GET /api/customers/me` returns the caller's customer; one customer per user (`409`). See "Ownership"
  in `docs/architecture.md`.
- Idempotency (all services follow `docs/idempotency.md`): every creating POST takes an optional `Idempotency-Key`
  (1–200 chars, per caller + operation), stored in `idempotency_keys` (write DB, both providers) with the change; replay
  with `Idempotency-Replayed: true`, 422 on another body, 409 in flight; keys expire after 24 h (`IdempotencyKeyCleanup`
  in the API, `Idempotency:*`). `/async` keeps the key and a payload hash on the job row; `CreateCustomerJob` registers
  under `job:{jobId}`. Transitions are idempotent by state (verify on verified, reject with the same reason, delete on
  deleted, unchanged update: 204, no event). See "Idempotency" in `docs/architecture.md`.
- Read: queries never touch the write database. Cache-aside: cache → on miss MongoDB → populate the cache. The cache server is
  picked by `Cache:Provider` in `KYC.Hosting/CacheRegistration.cs`: DistCache (default,
  https://github.com/rabbicse/distcache) or Redis. Both speak the Redis protocol, so the shared `KYC.Cache.Infrastructure`
  uses the StackExchange.Redis `IDistributedCache` and the provider projects (`KYC.Cache.DistCache/Redis.Infrastructure`)
  are thin. `CacheTests` runs once per server (real `ghcr.io/rabbicse/distcache` and `redis` images); compose overlay `redis`.
- Consistency is eventual (ADR 0005): reads lag writes by the relay poll, the broker hop and the projection. Don't
  "fix" this by projecting inside the request.
- `POST /api/customers/async` queues a `CreateCustomerJob` through `IJobScheduler` (`KYC.Application/Abstractions/Jobs`) into
  the purpose-built PostgreSQL job store (`KYC.BackgroundJobs.Infrastructure`, schema `jobs`, own migrations,
  `ConnectionStrings:JobsConnection`): `SKIP LOCKED` claims, `LISTEN/NOTIFY` wake-ups, leases, retries with backoff;
  `GET /api/jobs/{id}` reads the state. New job kinds: a `[JobKind("area.action.v1")]` payload + `IJobHandler<T>` registered
  with `AddJobHandler<T, THandler>()`. Payloads are plain System.Text.Json; never store type names. Delivery is at least once.
- Documents: `Customer` owns its `CustomerDocument`s (table `CustomerDocument`, metadata only). Files go straight
  between client and MinIO with presigned URLs (`IDocumentStorage`, `KYC.Documents.S3.Infrastructure`, `Documents:S3:*`;
  unset = `503`); `.../complete` checks the stored size/type and raises `kyc.customer-document-uploaded.v1` (ids + kind).
  Object keys are ids only. In tests `KycApiFactory.Documents` (`FakeDocumentStorage`) stands in for storage.
- Search: `KYC.Search.Elasticsearch.Infrastructure` indexes customers (alias `kyc-customers`) from the domain events;
  `GET /api/customers/search`. Analytics: `KYC.Analytics.ClickHouse.Infrastructure` (`/api/analytics/*`, off unless
  `Analytics:Enabled`). Telemetry: `KYC.Observability.Infrastructure` (OpenTelemetry over OTLP; keep OTel packages on
  1.20.x, newer ones pull a .NET 11 `DiagnosticSource`).
### Environments and testing seams

- `Testing` environment (used by `KYC.API.Tests` via `KycApiFactory`) sets `BackgroundJobs:Enabled=false` (no workers);
  the factory swaps databases, the broker and the job store (`InMemoryJobs`, runs jobs inline) for fakes. Add new endpoint tests to `CustomersApiTests`.
- Auth: `KYC.API` verifies Chabi tokens (`KYC.Identity.Infrastructure`, `Auth:*`; policies `kyc:read`, `kyc:review`; table in
  `docs/api.md`). Off in `Development`, `Docker` and `Testing`; the `identity` overlay (opt-in, not in `all`) turns it on, so run
  E2E and k6 on a stack without it. `AuthTests` turns it on in-process with a test RSA key.
- `Database:MigrateOnStartup=true` only in `Docker`; otherwise apply migrations explicitly.
- `KYC.Infrastructure.UnitTests` contains a test that fails if the EF model changes without a new migration.
- Code takes `TimeProvider`; use `FixedTimeProvider` in tests. Tests use xUnit + NSubstitute.
- Secrets come from `.env` / user-secrets / env vars, never `appsettings*.json`. Don't log personal data.
