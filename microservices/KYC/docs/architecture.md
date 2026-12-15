# Architecture

## Layers

Dependencies point inward. The Domain knows nothing about databases, HTTP or Kafka.

```mermaid
flowchart TB
    api["<b>KYC.API</b><br/>controllers · error handling · health · Program.cs"]
    infra["<b>Infrastructures</b><br/>Write (Postgres · MsSql) · Read.Mongo · RedisCache · EventStore"]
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
    participant S as Write DB (PostgreSQL or SQL Server)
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

The query side never touches the write database.

## Data stores

| Store | Role | Why |
|---|---|---|
| PostgreSQL (default) or SQL Server (EF Core) | Source of truth for writes, outbox | Transactions, constraints |
| MongoDB | Denormalized read model | Fast reads shaped like the API response |
| Redis | Cache in front of MongoDB | Offload hot reads |
| EventStoreDB | Append-only audit trail of domain events | History and replay |
| Kafka | Integration events to other services | Decoupling |
| PostgreSQL (separate database) | Hangfire job storage | Background jobs (`POST /api/customers/async`) |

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

## Consistency

The write and read models are **eventually consistent by construction**, and the code is honest about it:

- The read model is updated by a domain-event handler right after the SQL save. If that update fails, the error is logged
  (`Failed to project ...`) and the customer is in SQL but not (yet) in MongoDB.
- Likewise a failed Kafka publish is logged, not retried.
- There is **no outbox** yet, so neither case is repaired automatically.

For production use, add a transactional outbox (write the event to SQL in the same transaction and have a background
relay deliver it to MongoDB/Kafka with retries). That is the single most valuable next architectural step; see
[review findings](review-findings.md#open) and [ADR 0003](adr/0003-integration-event-publishing.md).

## Cross-cutting

- **Time:** code takes a `TimeProvider`, so tests control "now".
- **Errors:** `Result<T>` for expected outcomes (not found, save failed); exceptions for programmer/infrastructure errors.
- **Health:** `/health/live` (process up), `/health/ready` (write database and Redis reachable; the check is still named `sql`).
- **Observability:** structured logging with no personal data in log messages.
