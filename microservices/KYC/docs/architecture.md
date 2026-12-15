# Architecture

## Layers

Dependencies point inward. The Domain knows nothing about databases, HTTP or Kafka.

```mermaid
flowchart TB
    api["<b>KYC.API</b><br/>controllers · error handling · health · Program.cs"]
    infra["<b>Infrastructures</b><br/>Write.MsSql · Read.Mongo · RedisCache · EventStore · Search.Elasticsearch"]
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
| SQL Server (EF Core) | Source of truth for writes | Transactions, constraints |
| MongoDB | Denormalized read model | Fast reads shaped like the API response |
| Elasticsearch | Full-text search index (names, status, city, country only) | Typo-tolerant, prefix and ranked search |
| Redis | Cache in front of MongoDB | Offload hot reads |
| EventStoreDB | Append-only audit trail of domain events | History and replay |
| Kafka | Integration events to other services | Decoupling |
| PostgreSQL | Hangfire job storage | Background jobs (`POST /api/customers/async`) |

## Consistency

The write and read models are **eventually consistent by construction**, and the code is honest about it:

- The read model is updated by a domain-event handler right after the SQL save. If that update fails, the error is logged
  (`Failed to project ...`) and the customer is in SQL but not (yet) in MongoDB.
- The search index follows the same model: a failed index write is logged (`... into the search index`) and the customer
  is missing or stale in search until it changes again or the index is rebuilt. A search can therefore lag a write by
  the projection plus Elasticsearch's refresh interval (about one second).
- Likewise a failed Kafka publish is logged, not retried.
- There is **no outbox** yet, so neither case is repaired automatically.

For production use, add a transactional outbox (write the event to SQL in the same transaction and have a background
relay deliver it to MongoDB/Kafka with retries). That is the single most valuable next architectural step; see
[review findings](review-findings.md#open) and [ADR 0003](adr/0003-integration-event-publishing.md).

## Cross-cutting

- **Time:** code takes a `TimeProvider`, so tests control "now".
- **Errors:** `Result<T>` for expected outcomes (not found, save failed); exceptions for programmer/infrastructure errors.
- **Health:** `/health/live` (process up), `/health/ready` (SQL Server and Redis reachable).
- **Observability:** structured logging with no personal data in log messages.
