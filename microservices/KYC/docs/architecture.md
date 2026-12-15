# Architecture

## Layers

Dependencies point inward. The Domain knows nothing about databases, HTTP or Kafka.

```mermaid
flowchart TB
    api["<b>KYC.API</b><br/>controllers · error handling · health · Program.cs"]
    infra["<b>Infrastructures</b><br/>Write (Postgres · MsSql) · Read.Mongo · Cache (DistCache · Redis) · EventStore · BackgroundJobs · Observability · Search.Elasticsearch · Analytics.ClickHouse"]
    app["<b>KYC.Application</b><br/>commands · queries · validators · behaviors"]
    dom["<b>KYC.Domain</b><br/>Customer · Address · domain events"]
    api --> infra
    api --> app
    infra --> app
    app --> dom
    infra --> dom
```

| Layer | Responsibility | Must not |
|---|---|---|
| Domain | The `Customer` aggregate (KYC lifecycle: Pending → Verified/Rejected, soft delete), the `PersonName`, `DateOfBirth` and `Address` value objects, domain events, and the ports the aggregate needs (`ICustomerRepository`, `IUnitOfWork`). Has **no package references** (no MediatR, EF Core or shared-kernel NuGet); a test enforces that | Reference any package, EF, Mongo, HTTP, MediatR |
| Application | Use cases as Mehedi.Mediator commands/queries; FluentValidation; pipeline behaviors; ports (`IEventProducer`, `ICacheService`, `IReadDbContext`); `DomainEventNotification<TEvent>`, which delivers domain events to MediatR handlers | Know which database or broker is behind a port |
| Infrastructure | Implements the ports; one project per technology | Contain business rules |
| API | HTTP mapping, problem-details, health, composition root | Contain business rules |

## Domain model

`Customer` is the only aggregate. It is created with `Customer.Register(...)` and moves through a small lifecycle; the
aggregate refuses every other transition with a `DomainException`, which the use cases report as `409 Conflict`.

```mermaid
stateDiagram-v2
    [*] --> Pending: Register
    Pending --> Verified: Verify
    Pending --> Rejected: Reject(reason)
    Verified --> Pending: UpdateDetails
    Rejected --> Pending: UpdateDetails
    Pending --> Pending: UpdateDetails
    Pending --> Deleted: Delete
    Verified --> Deleted: Delete
    Rejected --> Deleted: Delete
```

- **Value objects validate themselves.** `PersonName` (both parts required, at most 100 characters), `DateOfBirth`
  (a calendar `DateOnly`, between 1900-01-01 and today) and `Address` (all optional). An invalid one cannot be constructed,
  so the aggregate only guards the rules that involve its own state.
- **Every state change raises one event** (`CustomerCreated/Updated/Verified/Rejected/Deleted`). Created, updated and deleted
  events carry the customer's full state, so the read model can be rebuilt from them; verified and rejected carry only the change.
- **Domain code takes a `TimeProvider`**, so "today" and event times are deterministic in tests.
- **`DomainException` versus argument exceptions.** A rule broken by *input* (a blank name, a future birth date, verifying
  an already verified customer) is a `DomainException`. Argument exceptions are only for programming errors such as a null clock.
- The aggregate never touches infrastructure: the repository (`ICustomerRepository`) and `IUnitOfWork` are ports it owns.
  EF Core maps the value objects as complex properties/owned types onto the original `Customer` columns, and a global
  query filter hides soft-deleted customers.

## Request pipeline

Every command and query passes through the mediator's pipeline behaviors (Mehedi.Mediator) in this order:

`LoggingBehavior → ValidationBehavior → handler`

`ValidationBehavior` runs all FluentValidation validators for the request and throws
`ValidationException`; `GlobalExceptionHandler` turns that into an RFC 9457 `400` response listing the failing fields.

## Write flow (create a customer)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as CustomersController
    participant H as CreateCustomerCommandHandler
    participant D as Customer (aggregate)
    participant S as Write DB (PostgreSQL or SQL Server)
    participant P as Domain event handlers
    participant M as MongoDB
    participant E as EventStoreDB
    participant R as Outbox relay
    participant K as Kafka

    C->>A: POST /api/customers
    A->>H: Send(CreateCustomerCommand) after validation
    H->>D: new Customer(...), Create()
    D-->>D: raises CustomerCreatedDomainEvent
    H->>S: AddAsync + outbox message + SaveChangesAsync (one transaction)
    S->>P: dispatch domain events
    P->>M: upsert read model, invalidate cache
    P->>E: append event to stream customer-{id}
    H-->>A: Result.Success(id)
    A-->>C: 201 Created + Location
    R->>S: claim pending outbox messages (lease)
    R->>K: publish kyc.customer-created.v1 to topic kyc.customers
    R->>S: mark published (or schedule a retry with backoff)
```

Key points:

- The aggregate is the only place that decides whether a customer is valid.
- The integration event is written to the `OutboxMessages` table **in the same transaction** as the customer, so a
  rolled-back write is never announced and a committed one is never lost.
- The outbox relay (`KYC.EventDriven.Infrastructure`) delivers messages to Kafka in order, with leases and
  exponential backoff. A broker outage delays events; it never fails the request. See [consistency](#consistency).

## Read flow

`GET /api/customers/{id}` and `GET /api/customers` use cache-aside:

1. Look in the cache: DistCache by default, or Redis (`customer:{id}` / the list key).
2. On a miss, read MongoDB, store the result with the configured expirations, return it.
3. Domain-event handlers invalidate the relevant cache keys when the read model changes.

The query side never touches the write database.

## Search (Elasticsearch)

`GET /api/customers/search` is served by a second read model, an Elasticsearch index maintained by
`KYC.Search.Elasticsearch.Infrastructure`. The application only knows the `ICustomerSearch` port; `SearchCustomersQuery`
(validated: `q` 1..100 chars, `page` >= 1, `pageSize` 1..100, optional `status`) calls it and is not cached.

- **Index:** reads and writes go through the alias `kyc-customers` (`Search:IndexAlias`), which points at the versioned
  index `kyc-customers-v1`. The index is created with its mapping at startup by a background service (an unreachable
  Elasticsearch never blocks startup) or, failing that, before the first write; creation is idempotent and tolerates a
  concurrent replica creating it first. A mapping change is rolled out by bumping `Search:IndexVersion`, rebuilding the
  new index and moving the alias (there is no automated reindex yet).
- **Mapping** (`dynamic: strict`, so nothing unmapped is ever indexed): `id`, `status`, `city`, `country` are
  `keyword`; `firstName`, `lastName`, `fullName` are `text` with an `.autocomplete` subfield (edge n-grams 2..20,
  lowercased, ASCII-folded; searched with the standard analyzer) and a `.keyword` subfield; `updatedOn` is a `date`.
- **Personal data minimisation:** the date of birth, street, state, zip code and rejection reason are **not** indexed:
  nobody searches by them, and every copy of personal data is one more place to secure, erase and audit. Hits carry only
  id, full name, status, score and highlights; the full record comes from `GET /api/customers/{id}`.
- **Query:** a `bool` with two `should` clauses (at least one must match): a `multi_match` on the names with
  `fuzziness: AUTO` (typos; `prefix_length: 1`) and a `multi_match` on the `.autocomplete` subfields with
  `operator: and` (prefixes, "lov" finds "Lovelace"). `status` is an unscored `term` filter. `fullName` is boosted.
  Paging is `from`/`size`, capped at 10,000 hits deep (`index.max_result_window`).
- **Sync:** `CustomerSearchProjection` handles the same five `DomainEventNotification<...>` customer events as the
  MongoDB projection, in-process after the SQL commit: created/updated upsert the whole document (document id = customer
  id, so replays are idempotent), verified/rejected update only `status`, deleted removes the document (a missing
  document is not an error).
- **Failure handling:** if Elasticsearch is unreachable when a search runs, the API answers `503`; a projection failure is
  logged (`Failed to project ... into the search index`) and swallowed. Searching before anything was indexed returns an
  empty page.
- **Client:** the official `Elastic.Clients.Elasticsearch` 8.x client (8.19), compatible with Elasticsearch 8.15 servers.
  Credentials, if the cluster has security on, go in the connection string's user-info and come from secrets.

## Data stores

| Store | Role | Why |
|---|---|---|
| PostgreSQL (default) or SQL Server (EF Core) | Source of truth for writes, outbox | Transactions, constraints |
| MongoDB | Denormalized read model | Fast reads shaped like the API response |
| Elasticsearch | Full-text search index (names, status, city, country only) | Typo-tolerant, prefix and ranked search |
| DistCache (default) or Redis, picked by `Cache:Provider`; both via the StackExchange.Redis client | Cache in front of MongoDB | Offload hot reads |
| EventStoreDB | Append-only audit trail of domain events | History and replay |
| Kafka | Integration events to other services | Decoupling |
| PostgreSQL | Background job store (schema `jobs`) | Background jobs (`POST /api/customers/async`); see [below](#background-jobs) |
| ClickHouse (optional) | Analytics fact table of customer events, no personal data | Fast aggregates over the whole history ([analytics](#analytics)) |

## Write store: one model, two providers

The write side is split so that the database is a deployment choice (`Database:Provider`, see
[configuration](configuration.md#write-database)):

| Project | Contains |
|---|---|
| `KYC.Write.Infrastructure` | Everything provider-agnostic: `ApplicationDbContext`, the entity configurations, `CustomerRepository`, `UnitOfWork`, the outbox (`EfOutbox`, `EfOutboxStore`, which uses only `ExecuteUpdate`) and `AddWriteStore(...)` |
| `KYC.Write.Postgres.Infrastructure` | `UseNpgsql` (`AddPostgresWriteInfrastructureServices`) and the PostgreSQL migrations. **Default** |
| `KYC.Write.MsSql.Infrastructure` | `UseSqlServer` (`AddSqlServerWriteInfrastructureServices`) and the SQL Server migrations |

`KYC.API` composes them: `AddWriteInfrastructureServices(config)` (in `Composition/WriteStoreRegistration.cs`) reads
`Database:Provider` and calls the provider's registration. Each provider sets its own assembly as the EF migrations
assembly, so the two migration histories are independent; `Database.MigrateAsync()` at startup applies whichever one
belongs to the configured provider. The mapping sticks to types both providers support (`date` for `DateOfBirth`,
default string, `Guid` and `DateTime` mappings), and a unit test per provider fails when the model and that provider's
migration snapshot drift apart, so every model change needs a migration in **both** projects.

Neither provider enables `EnableRetryOnFailure()`: the unit of work dispatches domain events inside the execution
strategy's block, and a retry would run it again with the events already cleared. On PostgreSQL the API is meant to
reach the database through PgBouncer in transaction pooling mode; the write side keeps no session state, and each unit
of work is one explicit transaction.

## Background jobs

`POST /api/customers/async` validates the request, stores a job and returns `202` with `Location: /api/jobs/{id}`.
A worker in the API process then runs it through the same mediator pipeline as `POST /api/customers`. The job system is
purpose-built (`KYC.BackgroundJobs.Infrastructure`) and replaced Hangfire.

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as CustomersController
    participant Q as jobs.jobs (PostgreSQL)
    participant W as JobWorker
    participant H as CreateCustomerJobHandler

    C->>A: POST /api/customers/async (Idempotency-Key?)
    A->>A: validate (400 if invalid, nothing queued)
    A->>Q: INSERT … ON CONFLICT (kind, idempotency_key) DO NOTHING
    A->>Q: NOTIFY kyc_jobs
    A-->>C: 202 + Location /api/jobs/{id}
    Q-->>W: notification wakes an idle worker
    W->>Q: UPDATE … SET status='Running', lease … FOR UPDATE SKIP LOCKED RETURNING *
    W->>H: HandleAsync(payload) in a new DI scope
    H->>H: ISender.Send(CreateCustomerCommand)
    W->>Q: Succeeded + result {customerId} | Queued + backoff | Failed
    C->>A: GET /api/jobs/{id}
```

**Ports (Application).** `IJobScheduler.EnqueueAsync(payload, idempotencyKey?)`, `IJobStatusReader.GetAsync(id)` and
`IJobHandler<TPayload>` live in `KYC.Application/Abstractions/Jobs`. A payload type declares its stored name with
`[JobKind("customers.create.v1")]` and is registered with `services.AddJobHandler<TPayload, THandler>()`. The create
handler (`UseCases/Customers/Jobs`) maps the use case's `Result`: success stores `{ "customerId": … }`; validation
errors, broken business rules, not-found and conflicts fail the job **permanently** (retrying the same input cannot help);
a failed save is **retried**. An exception escaping a handler is retried too.

**Payloads are data, not types.** The row stores the kind name and plain System.Text.Json; the worker deserializes into
the type registered for that kind and nothing else. No .NET type names are stored, so a tampered row cannot make the
worker instantiate an arbitrary type (the risk with Hangfire's `TypeNameHandling.All` serializer, finding #4).

**The job row** (`jobs.jobs`): Guid v7 id, kind, payload (`jsonb`), status (`Queued → Running → Succeeded | Failed`,
plus `Cancelled`), attempts / max attempts, `next_attempt_at`, lease (`locked_by`, `locked_until`), optional idempotency
key (unique per kind), created/started/finished timestamps, a caller-safe error message, a small `jsonb` result and
the W3C `traceparent` of the request that queued it. All timestamps come from the database clock, so workers on
different machines agree on "now".

**How workers behave.**

| Concern | Design |
|---|---|
| Claiming | One statement: `UPDATE … WHERE id = ANY(ARRAY(SELECT … WHERE status='Queued' AND next_attempt_at <= now() ORDER BY next_attempt_at LIMIT n FOR UPDATE SKIP LOCKED)) RETURNING *`. Competing workers and instances never wait on, or double-claim, a row. A worker claims only as many jobs as it has free slots. |
| Concurrency | `BackgroundJobs:Concurrency` slots per process (a semaphore); each job runs in its own DI scope. |
| Wake-up | `NOTIFY kyc_jobs` on enqueue wakes idle workers at once through a dedicated `LISTEN` connection. A poll every `PollInterval` (5 s) is only the fallback (retries whose backoff elapsed, a lost connection). No tight polling. |
| Leases | A claim takes a lease (`LeaseDuration`, renewed every third of it while the job runs). A maintenance loop re-queues `Running` jobs whose lease expired (their worker died); the lost attempt counts, so a job that crashes its worker still runs out of attempts. Every update after a claim is fenced by worker id **and** attempt number, so a worker that lost its lease cannot overwrite the new owner's outcome. |
| Retries | Exponential backoff with equal jitter (`InitialBackoff × 2^(attempt−1)`, capped at `MaxBackoff`, half fixed and half random), until `MaxAttempts`; then `Failed`. |
| Errors | The stored error is written for API callers: the handler's message for expected failures, only the exception type for unexpected ones (messages can carry personal data; the full exception goes to the log). |
| Shutdown | Claiming stops at once; running jobs may finish until the host's shutdown timeout, then they are cancelled and handed back as `Queued` without counting the attempt. |
| Retention | Finished jobs are deleted after `RetentionPeriod` (7 days). A succeeded job's payload (personal data) is cleared to `{}` immediately. |
| Tracing | Each attempt is an `Activity` (source `KYC.BackgroundJobs`) whose parent is the stored `traceparent`. |

Delivery is **at least once**: a worker that dies after the use case committed but before the job was marked
succeeded leaves the job to be retried, so handlers must tolerate a repeat. Use an `Idempotency-Key` on the request to
prevent duplicates from client retries.

`ConnectionStrings:JobsConnection` must reach PostgreSQL directly (not PgBouncer in transaction mode): `LISTEN` needs
a session. With `BackgroundJobs:Enabled=false` a process only queues and reads jobs; the in-process API tests use this
and swap the store for an in-memory scheduler. Settings: [configuration](configuration.md).

## Consistency

The write and read models are **eventually consistent by construction**, and the code is honest about it:

- The read model is updated by a domain-event handler right after the SQL save. If that update fails, the error is logged
  (`Failed to project ...`) and the customer is in SQL but not (yet) in MongoDB.
- The search index follows the same model: a failed index write is logged (`... into the search index`) and the customer
  is missing or stale in search until it changes again or the index is rebuilt. A search can therefore lag a write by
  the projection plus Elasticsearch's refresh interval (about one second).
- Integration events to Kafka are **reliable**: they go through the transactional outbox, so a broker outage only
  delays them (at-least-once delivery; consumers dedupe on the `event-id` header).
- The MongoDB and Elasticsearch projections still run in-process after the save, so those two failure cases are not
  repaired automatically.

The next step is to drive the projections from the outbox (or the Kafka topic) as well, so every side effect is retried;
see [review findings](review-findings.md#open) and [ADR 0003](adr/0003-integration-event-publishing.md).

## Analytics

`KYC.Analytics.ClickHouse.Infrastructure` keeps a fact table of customer events in ClickHouse and answers the
`/api/analytics/*` queries (funnel, time to decision, daily counts, breakdowns by country and age band) through the
application port `IKycAnalytics`. It is off unless `Analytics:Enabled` is true; then the endpoints answer `503`.

```mermaid
flowchart LR
    uow["Unit of work<br/>(after SQL commit)"] -->|"DomainEventNotification&lt;T&gt;"| proj["CustomerAnalyticsProjection<br/>event → row, no I/O"]
    proj -->|TryWrite| buf[["bounded Channel<br/>(Analytics:BufferCapacity)"]]
    buf --> writer["AnalyticsEventWriter<br/>BackgroundService"]
    writer -->|"bulk insert every BatchSize rows<br/>or FlushInterval"| ch[("ClickHouse<br/>kyc_customer_events")]
    q["AnalyticsController → mediator queries"] --> port["IKycAnalytics<br/>(ClickHouseKycAnalytics)"] -->|"SELECT … FINAL"| ch
```

**Table.** `kyc_customer_events(event_id UUID, customer_id UUID, event_type, status, country, age_band LowCardinality(String),
occurred_on DateTime64(3,'UTC'))`, `ENGINE = ReplacingMergeTree`, `PARTITION BY toYYYYMM(occurred_on)`,
`ORDER BY (customer_id, occurred_on, event_id)`. The database and table are created with `IF NOT EXISTS` on first use
(a failure is retried at the next use, so the API starts without ClickHouse). A redelivered event has the same sorting key,
so merges keep one copy, and every query reads `FINAL` so duplicates are invisible even before a merge.

**No personal data.** Analytics must not hold personal data, so a row has no name, no date of birth, no street, city or
zip code and no rejection reason. The date of birth is reduced to an age band (`0-17`, `18-24`, `25-34`, … `65+`) computed
on the day of the event, and the address to its country. Customer ids are the only identifiers, as in every other store.

**Rows.** `Created`, `Updated` and `Deleted` events carry the customer's state, so their rows have a country and age band.
`Verified` and `Rejected` events carry only the decision, so their rows leave those columns empty: the queries take a
customer's country and age band from its `Created` row, which is also the definition used by the breakdowns
("at registration"). Nothing has to be looked up when writing.

**Queries.** Funnel, verification time and breakdowns describe a cohort, the customers whose `Created` event lies in the
window, each classified by its first decision (`argMinIf`/`minIf` over the customer's rows). Verification time is the gap
from `Created` to that first decision: `avg`, `quantileExact(0.5)` and `quantileExact(0.95)`. Daily counts are plain
`count()` per `toDate(occurred_on)` and event type.

**Consistency.** The feed is in-process and best effort, like the Mongo projection: the handler only enqueues (it never
blocks or fails a request), the writer retries a failed insert `MaxInsertAttempts` times and then drops the batch with an
error log, and a full buffer or a crash loses the rows still in memory. Analytics can therefore under-count, never
over-count. The remedy, when it matters, is a replayable feed: a consumer of the outbox / the Kafka topic (or a backfill
from EventStoreDB) that inserts the same rows; the table's de-duplication by event id already makes redelivery safe.

## Cross-cutting

- **Time:** code takes a `TimeProvider`, so tests control "now".
- **Errors:** `Result<T>` for expected outcomes (not found, save failed); exceptions for programmer/infrastructure errors.
- **Health:** `/health/live` (process up), `/health/ready` (write database, the cache server and the job store's PostgreSQL reachable; the write check is still named `sql`, the cache check `distcache` or `redis`).
- **Observability:** OpenTelemetry traces, metrics and logs over OTLP (`KYC.Observability.Infrastructure`); a request,
  its outbox message and the Kafka publish share one trace through the W3C context stored with the message. Structured
  logging with no personal data in log messages. See [observability](observability.md).
