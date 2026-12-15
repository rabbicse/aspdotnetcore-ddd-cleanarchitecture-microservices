# Architecture

## Layers

Dependencies point inward. The Domain knows nothing about databases, HTTP or Kafka.

```mermaid
flowchart TB
    api["<b>KYC.API</b><br/>controllers · error handling · health · Program.cs"]
    infra["<b>Infrastructures</b><br/>Write.MsSql · Read.Mongo · RedisCache · EventStore · Analytics.ClickHouse"]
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
| Application | Use cases as MediatR commands/queries; FluentValidation; pipeline behaviors; ports (`IEventProducer`, `ICacheService`, `IReadDbContext`); `DomainEventNotification<TEvent>`, which delivers domain events to MediatR handlers | Know which database or broker is behind a port |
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

Every command and query passes through MediatR behaviors in this order:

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
    participant S as SQL Server
    participant P as Domain event handlers
    participant M as MongoDB
    participant E as EventStoreDB
    participant K as Kafka

    C->>A: POST /api/customers
    A->>H: Send(CreateCustomerCommand) after validation
    H->>D: new Customer(...), Create()
    D-->>D: raises CustomerCreatedDomainEvent
    H->>S: AddAsync + SaveChangesAsync (one transaction)
    S->>P: dispatch domain events
    P->>M: upsert read model, invalidate cache
    P->>E: append event to stream customer-{id}
    H->>K: publish CustomerCreatedEvent (integration event)
    H-->>A: Result.Success(id)
    A-->>C: 201 Created + Location
```

Key points:

- The aggregate is the only place that decides whether a customer is valid.
- The integration event is published **after** the SQL commit, so a rolled-back write is never announced.
- A broker outage is logged and does **not** fail the request (the customer exists). See [consistency](#consistency).

## Read flow

`GET /api/customers/{id}` and `GET /api/customers` use cache-aside:

1. Look in Redis (`customer:{id}` / the list key).
2. On a miss, read MongoDB, store the result with the configured expirations, return it.
3. Domain-event handlers invalidate the relevant cache keys when the read model changes.

The query side never touches SQL Server.

## Data stores

| Store | Role | Why |
|---|---|---|
| SQL Server (EF Core) | Source of truth for writes | Transactions, constraints |
| MongoDB | Denormalized read model | Fast reads shaped like the API response |
| Redis | Cache in front of MongoDB | Offload hot reads |
| EventStoreDB | Append-only audit trail of domain events | History and replay |
| Kafka | Integration events to other services | Decoupling |
| PostgreSQL | Hangfire job storage | Background jobs (`POST /api/customers/async`) |
| ClickHouse (optional) | Analytics fact table of customer events, no personal data | Fast aggregates over the whole history ([analytics](#analytics)) |

## Consistency

The write and read models are **eventually consistent by construction**, and the code is honest about it:

- The read model is updated by a domain-event handler right after the SQL save. If that update fails, the error is logged
  (`Failed to project ...`) and the customer is in SQL but not (yet) in MongoDB.
- Likewise a failed Kafka publish is logged, not retried.
- There is **no outbox** yet, so neither case is repaired automatically.

For production use, add a transactional outbox (write the event to SQL in the same transaction and have a background
relay deliver it to MongoDB/Kafka with retries). That is the single most valuable next architectural step; see
[review findings](review-findings.md#open) and [ADR 0003](adr/0003-integration-event-publishing.md).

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
    q["AnalyticsController → MediatR queries"] --> port["IKycAnalytics<br/>(ClickHouseKycAnalytics)"] -->|"SELECT … FINAL"| ch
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
- **Health:** `/health/live` (process up), `/health/ready` (SQL Server and Redis reachable).
- **Observability:** structured logging with no personal data in log messages.
