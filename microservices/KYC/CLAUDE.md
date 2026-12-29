# CLAUDE.md: KYC

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

KYC's own docs are thorough; consult them rather than guessing: `docs/architecture.md`, `docs/testing.md`,
`docs/configuration.md`, `docs/api.md`, `docs/review-findings.md` (known open issues), and `docs/adr/`.

In this file `docs/...` named by KYC's own docs (`architecture`, `testing`, `configuration`, `api`, `review-findings`, `adr`)
means `microservices/KYC/docs/...`.

## Architecture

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
  required by both hosts; it retries reads and appends that failed on a leader change, `EventStoreRetry`, so it
  follows the `ha` overlay's three-node cluster), the event serializer, repository, unit of work, owner reservations, idempotency store and
  index, snapshot reader, the publisher and the legacy import. The relational write database (provider-agnostic
  `ApplicationDbContext`) keeps only `idempotency_keys`, `event_subscription_checkpoints` and the
  `outbox_messages`/`inbox_messages` tables of Mehedi.EventBus.Outbox (plus the renamed `legacy_customers` /
  `legacy_customer_documents`), with one thin project per database with `Use*` and its own migrations:
  `KYC.Write.Postgres.Infrastructure` (default) and `KYC.Write.MsSql.Infrastructure`. `Database:Provider` (`Postgres` |
  `SqlServer`) picks one in `KYC.Hosting/WriteStoreRegistration.cs` (`AddWriteInfrastructureServices`). Never add
  `EnableRetryOnFailure` (the publisher, index and inbox run their own transactions); Postgres is reached through
  PgBouncer in transaction mode, so keep the write side free of session state.

## Write and read paths (CQRS)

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
- Read: queries never touch the write database. Cache-aside: cache → on miss MongoDB → populate the cache. A cached
  query keys its value by a generation that it takes before reading MongoDB and that the projection removes (see "Read
  flow" in `docs/architecture.md`); never cache under a key the worker removes directly, and keep expiry absolute. The cache server is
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
  Object keys are ids only. In tests `KycApiFactory.Documents` (`FakeDocumentStorage`) stands in for storage. Under `ha`
  MinIO is a 4-node erasure-coded cluster behind HAProxy named `minio`: same `ServiceUrl`/`PublicUrl`, no code change.
- Search: `KYC.Search.Elasticsearch.Infrastructure` indexes customers (alias `kyc-customers`) from the domain events;
  `GET /api/customers/search`. `ConnectionStrings:Elasticsearch` takes one URL or several, comma separated (a node pool
  that fails over; the ha overlay lists three nodes); `Search:NumberOfReplicas` (default 0, 1 under ha) is applied at
  creation and to an existing index at startup. Analytics: `KYC.Analytics.ClickHouse.Infrastructure` (`/api/analytics/*`, off unless
  `Analytics:Enabled`; in a `Replicated` database, the ha overlay's, `ClickHouseSchema` creates the table as
  `ReplicatedReplacingMergeTree`). Telemetry: `KYC.Observability.Infrastructure` (OpenTelemetry over OTLP; keep OTel packages on
  1.20.x, newer ones pull a .NET 11 `DiagnosticSource`).

## Environments and testing seams

- `Testing` environment (used by `KYC.API.Tests` via `KycApiFactory`) sets `BackgroundJobs:Enabled=false` (no workers);
  the factory swaps databases, the broker and the job store (`InMemoryJobs`, runs jobs inline) for fakes. Add new endpoint tests to `CustomersApiTests`.
- Auth: `KYC.API` verifies Chabi tokens (`KYC.Identity.Infrastructure`, `Auth:*`; policies `kyc:read`, `kyc:review`; table in
  `docs/api.md`). Off in `Development`, `Docker` and `Testing`; the `identity` overlay (opt-in, not in `all`) turns it on, so run
  E2E and k6 on a stack without it. `AuthTests` turns it on in-process with a test RSA key.
- Migrations: compose applies them once in the one-shot `kyc-migrate` (`kyc-api:local --migrate`: write database, then
  job store; `DatabaseMigrations` in KYC.API) before `api` and `worker`, which run with `Database__MigrateOnStartup=false`
  so replicas (`scale` overlay) never migrate. `Database:MigrateOnStartup=true` only in `Development`; otherwise apply
  migrations explicitly.
- `KYC.Infrastructure.UnitTests` contains a test that fails if the EF model changes without a new migration.
- Code takes `TimeProvider`; use `FixedTimeProvider` in tests. Tests use xUnit + NSubstitute.
- Secrets come from `.env` / user-secrets / env vars, never `appsettings*.json`. Don't log personal data.
