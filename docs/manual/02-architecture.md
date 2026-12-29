# 2. Architecture

## 2.1 System view

![System architecture: clients, Chabi, the API gateway, Realtime, every service and data store, Kafka, CDC and observability](../system-design/system-architecture.svg)

The rules every service follows:

- **Kafka is the only link between services.** No service calls another over HTTP, so every flow keeps working while
  one service is down; it catches up from its topic. The external partners (the card gateway and the bank, faked by
  the Partners service) are reached the same way: request and result topics, never HTTP. Clients call the APIs over
  HTTP through the gateway (YARP), which routes by path prefix (`/kyc`, `/wallet`, `/realtime/ws`, ...).
- **Each service owns its data**: one PostgreSQL database per service (`kyc`, `wallet`, `screening`, `payout`,
  `notification`, `accounting`, `partners`, and `identity` for Chabi) on one shared server, all reached through PgBouncer in
  transaction mode. A role can connect only to its own database; no service reads another's.
- **Every event leaves through a transactional outbox and arrives through an idempotent inbox.**
- **No personal data in events**, with one deliberate exception: `kyc.customer-created.v1` and `-updated.v1` carry
  the customer's name because Screening must screen it. `kyc.customer-verified.v1` carries the pseudonymous `ownerId`
  so Wallet can tie the wallet to its user.
- **One shared Elasticsearch cluster**: KYC.Worker projects customers into `kyc-customers`; Screening.Worker's CDC
  indexer keeps `screening-sanctions` and `screening-checks` in step with Screening's tables.
- **Two analytical services in Go on ClickHouse**: Audit (event envelopes) and Analytics (business facts and daily
  aggregates).

## 2.2 Clean Architecture inside a service

![Clean Architecture inside KYC: hosts, infrastructure adapters, application, domain with no dependencies](../system-design/clean-architecture.svg)

Dependencies point inward: `API / Worker → Infrastructure → Application → Domain`. KYC is the reference; the other
.NET services share a slimmer copy of the same layout.

| Layer | Responsibility | Must not |
|---|---|---|
| Domain | Aggregates, value objects, domain events, and the ports the aggregate needs (`ICustomerRepository`, `IUnitOfWork`) | Reference EF Core, Kafka, HTTP or any infrastructure; KYC's Domain has **no package references at all** (a `DomainDependencyTests` test enforces it) |
| Application | Use cases as Mehedi.Mediator commands and queries, FluentValidation validators, pipeline behaviors, ports (`IEventProducer`, `ICacheService`, `IReadDbContext`, `ICurrentCaller`, `IJobScheduler`) | Know which database or broker is behind a port |
| Infrastructure | Implements the ports; one project per technology, each with a `DependencyInjection.cs` exposing `Add*InfrastructureServices` | Contain business rules |
| API / Worker | HTTP mapping, problem details, health, composition root (`Program.cs`); the Worker hosts the Kafka consumers | Contain business rules |

KYC's projects:

```text
src/Core/KYC.Domain                         Customer aggregate, value objects, domain events (no dependencies)
src/Application/KYC.Application             commands, queries, handlers, validators, pipeline behaviors
src/Infrastructures/
  KYC.Write.Infrastructure                  provider-agnostic EF Core write model, unit of work, outbox and inbox tables
  KYC.Write.Postgres.Infrastructure         PostgreSQL provider + migrations (default)
  KYC.Write.MsSql.Infrastructure            SQL Server provider + migrations
  KYC.Read.Mongo.Infrastructure             MongoDB read model and its projection
  KYC.EventDriven.Infrastructure            event bus on Kafka and the outbox settings
  KYC.Cache.Infrastructure (+ .DistCache, .Redis)   cache-aside over the Redis protocol
  KYC.EventStore.EventStoreDB.Infrastructure        the customers' streams on EventStoreDB (KurrentDB.Client)
  KYC.BackgroundJobs.Infrastructure         purpose-built PostgreSQL job store
  KYC.Search.Elasticsearch.Infrastructure   customer search index
  KYC.Analytics.ClickHouse.Infrastructure   KYC's internal analytics
  KYC.Documents.S3.Infrastructure           presigned URLs to MinIO
  KYC.Identity.Infrastructure               Chabi token verification, ICurrentCaller
  KYC.Observability.Infrastructure          OpenTelemetry over OTLP
src/Presentation/KYC.API, KYC.Worker, KYC.Hosting (shared composition: write DB and cache selection)
```

The wallet services (Wallet, Screening, Payout, Notification, Accounting) use the slim layout
`<S>.slnx`, `src/Core/<S>.Domain`, `src/Application/<S>.Application`, `src/Infrastructures/<S>.Infrastructure`,
`src/Presentation/<S>.API` and `<S>.Worker` (Notification has no API), with tests beside them. Unlike KYC they build on
the shared kernels: the Domain's only dependency is `Mehedi.Core.SharedKernel` (a thin local SeedWork keeps
`AggregateRoot` and `DomainException`), and the Application uses `LoggingBehavior` from
`Mehedi.Application.SharedKernel` (the `ValidationBehavior` stays local).

### 2.2.1 The Mehedi.* building blocks

The cross-cutting code lives in separate open-source NuGet packages, not in this repository:

| Package | Provides |
|---|---|
| `Mehedi.Core.SharedKernel` | DDD building blocks and query-side repository ports |
| `Mehedi.Application.SharedKernel` | Application primitives such as `Result<T>` and `LoggingBehavior` |
| `Mehedi.Mediator` | In-process mediator with pipeline behaviors (MediatR-style API, no licence key); replaced MediatR |
| `Mehedi.EventBus.Abstractions`, `Mehedi.EventBus.Kafka` | Broker-agnostic event bus and its Kafka implementation (headers, consumer groups, retries, dead letters) |
| `Mehedi.EventBus.Outbox` | Transactional outbox, relay and inbox on EF Core |
| `Mehedi.Write.RDBMS.Infrastructure.Abstractions` | Write-side EF Core base classes for the wallet services |

Two rules hold across the repository: **never add MediatR or Hangfire back**, and package versions live only in each
service's `Directory.Packages.props` (central package management; `PackageReference`s carry no `Version`).

## 2.3 Domain-Driven Design

Each service owns one consistency boundary or a few, and the aggregate is the sole authority on validity.

| Service | Aggregates and value objects | Key invariants |
|---|---|---|
| KYC | `Customer` (with `CustomerDocument`s), `PersonName`, `DateOfBirth`, `Address` | Lifecycle `Pending → Verified / Rejected`; `UpdateDetails` resets to `Pending`; `Delete` is a soft delete; one live customer per owner |
| Screening | `ScreeningCheck`, `SanctionsEntry`, `ScreenedName`, `SanctionsMatchRule`, `TransferScreeningPolicy`, `Money` | One check per customer details version; a transfer is screened once |
| Wallet | `Wallet` (with `Hold`s), `Transfer`, `Withdrawal`, `LedgerEntry`, `Money` | Available balance never below zero; each posting sums to zero; a hold closes once |
| Payout | `Payout` | One payout per withdrawal; one final state |
| Notification | `CustomerNotification` (the Notification aggregate) | One message per business key |
| Accounting | `JournalEntry` (with `JournalLine`s), chart of accounts, `PayoutOutcome`, `WalletBalanceReport` | Debits = credits; append only; one entry per `(kind, source id)` |

The KYC `Customer` lifecycle:

![Customer lifecycle driven by screening](../wallet/diagrams/customer-lifecycle.svg)

- **Value objects validate themselves.** `PersonName` (both parts required, at most 100 characters), `DateOfBirth` (a
  `DateOnly` between 1900-01-01 and today) and `Address` (all parts optional) cannot be constructed invalid.
- **Transitions are idempotent by state.** `Verify` on a verified customer, `Reject` with the reason already recorded,
  `Delete` on a deleted customer and `UpdateDetails` with the details on file change nothing and raise no event. A
  *different* decision is still refused with a `DomainException`, which the use cases report as `409 Conflict`.
- **Every state change raises one domain event.** Domain events are not mediator notifications: the unit of work wraps
  each one in `DomainEventNotification<T>` and publishes it in-process **after the commit**.
- **Code takes a `TimeProvider`**, so "now" is deterministic in tests (`FixedTimeProvider`).

### 2.3.1 Errors

- Expected failures (not found, conflict, validation) are returned as `Result<T>` and mapped to HTTP in
  `API/Http/ResultExtensions.cs`.
- FluentValidation failures become RFC 9457 `400` problem details through `GlobalExceptionHandler`.
- Broken business rules throw `DomainException` and become `409`.
- Exceptions are for programmer and infrastructure errors only.

## 2.4 CQRS

![KYC write path end to end](../diagrams/write-path.svg)

The mediator pipeline is the same for every command and query:

```text
LoggingBehavior → ValidationBehavior → handler
```

Behaviors are added in order with `AddOpenBehavior` and constrain `TRequest : IRequest<TResponse>`.

**Write path (KYC).**

1. The handler builds the aggregate, or loads it by replaying its stream `customer-{id}`, and calls a method on it.
2. The unit of work appends the new domain events to the stream in EventStoreDB with the aggregate's version as the
   expected revision (a concurrent change of the same customer is a `409`), then dispatches them in-process (only
   `CustomerMetricsHandler` listens).
3. The event publisher (hosted in the API) follows the store with a catch-up subscription. For each event it maps it
   through `IIntegrationEventMapper` (topic, key, event) and stages it with Mehedi.EventBus.Outbox's `IOutbox`, **in
   one transaction** with its checkpoint (PostgreSQL or SQL Server).
4. The outbox relay (hosted in the API) publishes to Kafka topic `kyc.customers`, keyed by customer id, with leases,
   ordering and backoff.

**Read path (KYC).** Queries never touch the write database. They use cache-aside: look in the cache (DistCache by
default, or Redis), on a miss read MongoDB, store the result with the configured expiry. Customers and list pages are
cached under a *generation* taken before MongoDB is read; KYC.Worker removes it after it has projected a change, so a
read that was in flight cannot put the old state back.

**Projections (KYC.Worker).** Consumer group `kyc-projections` reads `kyc.customers` behind the inbox filter.
`CustomerProjectionHandler` rebuilds the customer's **current state** from its stream
(`ICustomerSnapshotReader`) and runs every `ICustomerProjection` (MongoDB, Elasticsearch, ClickHouse), then invalidates
the cache. Because projections write the current snapshot, a late, repeated or reordered event converges on the same
read model. Projections must be idempotent and must throw on failure (retry, then `kyc.customers.dlq`).

![CQRS with outbox and workers in KYC](../diagrams/system-design.svg)

## 2.5 Event sourcing in KYC

KYC's `Customer` is **fully event sourced** (KYC ADR 0006): its stream `customer-{id}` in EventStoreDB is the only
record of the customer. The aggregate's state is the fold of its events (`Customer.Rehydrate`), and its `Version` is
the revision of its last event.

- **Optimistic concurrency.** Every append carries the expected revision; when another request appended first, nothing
  is stored and the caller gets a `409` to reload and retry.
- **One customer per user** without a unique index: a reservation stream per owner, `customerowner-{ownerId}`, takes a
  `CustomerOwnerReserved` event before the customer is appended (expected revision again), and a delete releases it.
- **Idempotency records** travel in the metadata of the change's first event, so the answer and the change are
  stored atomically; the `idempotency_keys` table is an index over them, repaired from the stream when a write to it
  was lost. A keyed registration derives the customer id from the key, so two requests with the same key collide on
  one stream.
- **Publishing without dual writes.** A catch-up subscription to `$all` (prefix filter `customer-`) in the API stages
  each event's integration event into the outbox in one relational transaction with its checkpoint; one replica
  publishes at a time (a lease on the checkpoint row). The Kafka contract is unchanged.
- **No shared transaction in the worker.** A screening result is appended to the stream before the inbox mark
  commits; a redelivery after a crash in between is absorbed by the transitions' idempotency by state.
- **Migration.** The former tables `Customer` / `CustomerDocument` are renamed to `legacy_*`, and a one-off,
  idempotent import (`EventSourcing:ImportLegacyCustomers`) gives every legacy customer a stream that rebuilds to its row.

The event store holds the full domain events; integration events on Kafka are deliberately thinner.

## 2.6 Transactional outbox and idempotent inbox

![Event-driven backbone: outbox, relay, topics, inbox, dead letters, Audit, Analytics and Realtime, CDC kept apart](../system-design/event-backbone.svg)

The classic bug in event-driven systems is the *dual write*: save to the database, then publish to Kafka. If the
process dies between the two, the database says something happened and nobody else ever hears about it. The fix:

- **Outbox.** The handler saves the aggregate and an `outbox_messages` row in the same transaction (in KYC, whose
  write model is the event store, the publisher stages the row from the stored event together with its checkpoint).
  The relay
  (`Messaging:Outbox:RelayEnabled`, on in each API, off in workers and in `Testing`) claims pending rows with a lease,
  publishes them in order per key, marks them published or schedules a retry with exponential backoff. Published rows
  are deleted after `PublishedRetention` (7 days). The outbox row's primary key is the event id, so a second,
  contradicting event can never be staged.
- **Inbox.** Each consumer runs behind the inbox filter, which records the `event-id` (with the consumer name) in
  `inbox_messages` **in the same transaction** as the handler's change and skips an id it has seen. Inbox rows are
  deleted after `InboxRetention` (30 days).
- **Retries and dead letters.** A failing message is retried with backoff (`Messaging:Consumer:MaxAttempts`), then
  published to the service's dead-letter topic `<service>.dlq` with `dlq-*` headers, and the partition moves on.
- **Trace context.** The outbox stores the W3C context of the request; the relay's producer span is its child; the
  consumer continues from the `traceparent` header. One trace follows a request through every service.

**Outbox versus CDC.** Integration events between services always leave through the outbox as a versioned contract.
Change data capture (Debezium) is used *inside* one service only: Screening streams its own tables to internal topics
(`screening.cdc.*`) to keep its Elasticsearch read model in step. No other service consumes CDC topics.

## 2.7 Sagas

**Orchestration for money, choreography for onboarding.** Onboarding is a chain where each step only reacts, so
choreography stays readable. Moving money needs one owner who knows the state and the compensation, so Wallet
orchestrates transfers and withdrawals. The saga state is an aggregate (`Transfer`, `Withdrawal`) in Wallet's database.

![P2P transfer saga: hold, screening request, capture or compensate, emails, journal entries](../system-design/transfer-saga.svg)

- **Holds instead of debits up front.** A hold is easy to compensate (release it) and keeps the balance honest while
  the saga waits for Screening or the bank.
- **Timeouts only where giving up is safe.** A transfer still in screening after `Sagas:TransferTimeout` (10 min) is
  rejected with `screening-timeout` and its hold released: Screening moves no money. A top-up or withdrawal is never
  ended on a timer, because the card gateway or the bank may still move the money; a long wait raises an alert
  (`TopUpsStuckPending`, `WithdrawalsStuckPending`) instead.
- **The top-up is a request/result exchange too.** `POST .../top-ups` answers `202 Pending`; Wallet.Worker credits the
  wallet when Partners' card gateway approves (`partners.card-charge-approved.v1`) or marks it declined.
- **One transaction for both wallets of a transfer.** This touches two `Wallet` aggregates in one transaction, which
  DDD normally avoids; it is allowed here because both live in one service and database. The ledger proves money is
  never created or lost.
- **Optimistic concurrency.** An integer `version` column on `wallets`, checked and incremented on every update, stops
  two transfers from spending the same money.

![Withdrawal saga: SKIP LOCKED leases, the bank (Partners) asked over Kafka with a fixed key, unknown outcomes asked again, capture or release, journal entries](../system-design/withdrawal-saga.svg)

Transfer and withdrawal lifecycles:

![Transfer lifecycle](../wallet/diagrams/transfer-lifecycle.svg)

![Withdrawal lifecycle](../wallet/diagrams/withdrawal-lifecycle.svg)

## 2.8 Idempotency at every layer

![Idempotency at three layers: requests, messages, partner calls](../system-design/idempotency-layers.svg)

Every request and every message can arrive more than once. Three rules make a retry always safe
(`docs/idempotency.md`):

**1. Requests: `Idempotency-Key`.** Every `POST` that creates something or starts work accepts an `Idempotency-Key`
header (1 to 200 characters), scoped to the caller and the operation.

| Situation | Answer |
|---|---|
| New key | The request runs; key, request hash and response are stored in the same transaction as the change |
| Same key, same body | The stored status and body again, with header `Idempotency-Replayed: true`; nothing changes |
| Same key, different body | `422` problem |
| Same key, first request still running | `409` (with `Retry-After` where the service knows the lease) |
| Key older than 24 h | Expired: a new operation; a cleanup service deletes it |

Ownership and authorization are checked **before** a replay, so another user's key never returns someone else's
response. `PUT`, `DELETE` and state transitions are safe to repeat by design.

**2. Messages: inbox plus business state.** The inbox drops a repeated `event-id`, but it is not enough on its own:
its rows are pruned, and a producer can publish the same fact under a new id. So every handler is also idempotent on
business state: it finds the thing by its business key (backed by a unique index); a message for something already in
the target state is a no-op, never an exception; a late or contradicting message for something finished is logged and
ignored; out-of-order messages are recognised by time or version. Events a service may publish again get **stable
ids** (Screening's `screeningId`, Payout's ids derived from the payout id).

**3. Partner calls: a fixed key; "unknown" is not "failed".** A request to something outside the service's
transaction uses a fixed key. The card gateway and the bank are asked over Kafka (Partners): the request is committed
in the outbox with the attempt, in one transaction. SMTP is called directly, with `Sending` committed *before* the
call. No answer in time (or a crash mid-call) is an unknown outcome: the request is repeated with the same key until
the partner answers definitively. It is never treated as a
failure, because compensating after a payment that did happen would pay twice.

| Service | Requests | Messages | Partner calls |
|---|---|---|---|
| KYC | Optional key on every creating `POST`; `/async` keeps key + payload hash on the job; transitions idempotent by state | Projections write the current snapshot; stale screening results ignored; `CreateCustomerJob` registers under `job:{jobId}` | none (documents go to MinIO by presigned URL) |
| Wallet | Required key on top-up, transfer, withdrawal, per wallet and operation | One wallet per customer; finished sagas ignore later results; ledger `(posting_id, wallet_id)` unique | Top-up: the `Pending` top-up, its key and the card charge request (keyed by top-up id) in one transaction; a finished top-up ignores a later answer |
| Screening | Required key on `POST /api/sanctions`; CDC indexer uses the LSN as external version | One check per details version; a transfer screened once, result re-sent under the same event id | none |
| Payout | Read-only API | One payout per withdrawal | Bank asked over Kafka with the payout id as key; the attempt and its request in one transaction; no answer by `BankTimeout` = unknown, asked again |
| Notification | No API | Deduplicated by business key (template + id) | `Sending` committed before SMTP; stable `Message-ID` |
| Accounting | Reversal idempotent by state | One entry per `(kind, source id)` with a stable id | none |
| Partners | No API | Inbox; one row per key (`fake_card.charges`, `fake_bank.payments`); a repeated key re-sends the stored answer under the same event id | is the partner: honours the callers' keys |
| Audit, Analytics | Read-only | `ReplacingMergeTree` keyed by event id, read with `FINAL`; Analytics counts business ids | none |

Known limits: a payout whose bank never answers definitively stays `Pending` and keeps Wallet's hold open (watched by
the `PayoutsStuckPending` alert, chapter 8); Notification's crash window is at least once; expired keys can be reused.

## 2.9 Consistency

The write and read models are **eventually consistent by construction** (KYC ADR 0005):

- Integration events are reliable (outbox): a broker outage delays them, never loses them.
- Every read model is updated by a worker from those events. A read can lag a write by the relay's poll interval
  (0.5 s), the broker hop and the projection, plus Elasticsearch's refresh interval (about 1 s) for search.
- A customer stays `Pending` until KYC.Worker has applied Screening's result; a wallet appears a moment after the
  verification; a transfer or withdrawal answers `202` and finishes later.
- Clients poll (or listen to Realtime pushes) until the state they wait for appears; a `404` right after a write
  means "not there yet". Do not "fix" this by projecting inside the request.

## 2.10 Background work without a second broker

| Mechanism | Where | How |
|---|---|---|
| KYC job store | `KYC.BackgroundJobs.Infrastructure`, schema `jobs` | `POST /api/customers/async` queues a `CreateCustomerJob`; `SKIP LOCKED` claims, `LISTEN/NOTIFY` wake-ups (direct connection, not PgBouncer), leases, retries with backoff; `GET /api/jobs/{id}` |
| Payout processor | Payout.Worker | The `payouts` table is the work queue: `FOR UPDATE SKIP LOCKED` claims with leases, polling (no `LISTEN`), so it works through PgBouncer |
| Cleanup services | each API | `IdempotencyKeyCleanup` (KYC), `IdempotencyKeyCleanupService` (Wallet, Screening), `ScreenedNamePurgeService` (Screening) as plain `BackgroundService`s |

![KYC async jobs](../diagrams/async-jobs.svg)

## 2.11 Data stores

| Store | Used by | Role |
|---|---|---|
| PostgreSQL 19 + PgBouncer (transaction mode) | every .NET service, Chabi | Write models, outbox, inbox, idempotency keys, job store |
| SQL Server 2022 (optional) | KYC | Alternative write store (`Database:Provider=SqlServer`); jobs stay in PostgreSQL |
| MongoDB 7 | KYC | Denormalised read model |
| DistCache or Redis 7 | KYC | Cache-aside in front of MongoDB (both speak the Redis protocol) |
| EventStoreDB | KYC | The customers' write model: one event stream per customer (the source of truth) |
| Elasticsearch 8.15 | KYC, Screening | Customer search; sanctions matching and check search |
| ClickHouse 25.8 | KYC (`kyc`), Audit (`audit`), Analytics (`analytics`, `analytics_daily`) | Analytics and the audit trail |
| MinIO | KYC | Documents and photos in the private bucket `kyc-documents` |
| Kafka 3.9 (KRaft) | all | Integration events, dead letters, Screening's CDC topics, Realtime's owner index |
