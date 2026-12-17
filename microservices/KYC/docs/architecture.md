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
    Verified --> Verified: Verify (no-op)
    Rejected --> Rejected: Reject(same reason) (no-op)
    Pending --> Deleted: Delete
    Verified --> Deleted: Delete
    Rejected --> Deleted: Delete
```

- **Value objects validate themselves.** `PersonName` (both parts required, at most 100 characters), `DateOfBirth`
  (a calendar `DateOnly`, between 1900-01-01 and today) and `Address` (all optional). An invalid one cannot be constructed,
  so the aggregate only guards the rules that involve its own state.
- **Transitions are idempotent by state.** Asking for the state the customer is already in changes nothing and raises
  no event: `Verify` on a verified customer, `Reject` with the reason already recorded, `Delete` on a deleted customer,
  `UpdateDetails` with the details on file, `CompleteDocumentUpload` of an uploaded document. A *different* decision is
  still refused (`Reject` with another reason, `Verify` on a rejected customer), so a retry is safe and a contradiction
  is not hidden. See [idempotency](#idempotency).
- **Every state change raises one event** (`CustomerCreated/Updated/Verified/Rejected/Deleted`). Created, updated and deleted
  events carry the customer's full state, so the read model can be rebuilt from them; verified and rejected carry only the change.
- **Domain code takes a `TimeProvider`**, so "today" and event times are deterministic in tests.
- **`DomainException` versus argument exceptions.** A rule broken by *input* (a blank name, a future birth date, verifying
  a rejected customer) is a `DomainException`. Argument exceptions are only for programming errors such as a null clock.
- **Owner.** `Register` takes an optional owner id: the access token's `sub` of the user who registered the customer
  (null with auth off). It never changes. The only event that carries it is the verification
  (`CustomerVerifiedDomainEvent` and `kyc.customer-verified.v1`), for Wallet. See [ownership](#ownership).
- **When the details were submitted.** `DetailsChangedAt` is set at registration and by every `UpdateDetails` that
  changes something; `WasChangedAfter(instant)` tells whether a check made at that instant (a screening result) was about
  details the customer has since replaced. Null only for customers stored before the column existed.
- The aggregate never touches infrastructure: the repository (`ICustomerRepository`) and `IUnitOfWork` are ports it owns.
  EF Core maps the value objects as complex properties/owned types onto the original `Customer` columns, and a global
  query filter hides soft-deleted customers (`GetByIdIncludingDeletedAsync` sees them, for a repeated delete).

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
    participant E as EventStoreDB
    participant R as Outbox relay (API)
    participant K as Kafka
    participant W as KYC.Worker
    participant M as MongoDB, search, analytics, cache

    C->>A: POST /api/customers
    A->>H: Send(CreateCustomerCommand) after validation
    H->>D: Customer.Register(...)
    D-->>D: raises CustomerCreatedDomainEvent
    H->>S: AddAsync + outbox_messages row + SaveChangesAsync (one transaction)
    H->>E: append event to stream customer-{id} (after the commit)
    H-->>A: Result.Success(id)
    A-->>C: 201 Created + Location
    R->>S: claim pending outbox messages (lease)
    R->>K: publish kyc.customer-created.v1 to topic kyc.customers
    R->>S: mark published (or schedule a retry with backoff)
    K->>W: deliver (consumer group kyc-projections)
    W->>S: inbox check, load the customer's current state
    W->>M: upsert the projections, invalidate the cache
    W->>S: record the event in inbox_messages (commit)
```

Key points:

- The aggregate is the only place that decides whether a customer is valid.
- The integration event is written to the `outbox_messages` table **in the same transaction** as the customer, so a
  rolled-back write is never announced and a committed one is never lost. The outbox is the
  [Mehedi.EventBus.Outbox](https://github.com/rabbicse/mehedi.eventbus.outbox) package; the unit of work stages events
  with its `IOutbox`.
- The relay (a hosted service of that package, running in the API) delivers messages to Kafka through
  Mehedi.EventBus.Kafka, in order per customer, with leases and exponential backoff. A broker outage delays events; it
  never fails the request.
- The read side is updated by **KYC.Worker** from those events, not by the request. See [the worker](#read-side-worker)
  and [consistency](#consistency).

## Read flow

`GET /api/customers/{id}` and `GET /api/customers` use cache-aside:

1. Look in the cache: DistCache by default, or Redis (`GetCustomerByIdQuery_{id}` / a list page).
2. On a miss, read MongoDB, store the result with the configured expirations, return it.
3. KYC.Worker invalidates the relevant cache keys after it has projected a change.

The list is paged (skip/take, `pageSize` at most 100, ordered by `_id`; see [API](api.md#list)). Pages are cached under
`GetAllCustomerQuery_{generation}_{page}_{pageSize}`, where the generation is itself cached under `GetAllCustomerQuery`.
The worker removes only that one key, so after any change the next list request starts a new generation and the old
pages are never read again; they simply expire. MongoDB needs no index beyond the built-in `_id` (lookups and the page
order), and collections are created by the first write.

The query side never touches the write database.

## Read-side worker

`KYC.Worker` (`src/Presentation/KYC.Worker`) is a second host, built from the same image as the API (Docker target
`worker`). It runs two consumer groups (Mehedi.EventBus.Kafka runs one hosted consumer per `AddKafkaConsumer` call;
handlers are shared and chosen by event name): `kyc-projections` keeps every read model in step with the write model by
consuming KYC's own integration events, and `kyc-screening` applies Screening's results
([below](#screening-results)). The projection path:

```mermaid
flowchart LR
    k[("Kafka<br/>kyc.customers")] --> c["Kafka consumer<br/>group kyc-projections"]
    c --> inbox{"Inbox filter<br/>event seen?"}
    inbox -->|yes| skip["skip, commit offset"]
    inbox -->|no| h["CustomerProjectionHandler<br/>(Application)"]
    h -->|"ICustomerSnapshotReader"| sql[("Write DB")]
    h --> p1["MongoCustomerProjection"] --> mongo[("MongoDB")]
    h --> p2["SearchCustomerProjection"] --> es[("Elasticsearch")]
    h --> p3["AnalyticsCustomerProjection"] --> ch[("ClickHouse")]
    h --> cache[("Cache: remove keys")]
    h --> mark["inbox_messages row<br/>same transaction"]
```

- **Events carry at most the name** (only `kyc.customer-created.v1` and `-updated.v1`, for Screening; see
  [ADR 0005](adr/0005-projections-from-the-outbox.md)), so a projection cannot be built from the event alone. The
  handler loads the customer's **current state** from the write database (`ICustomerSnapshotReader`, soft-deleted customers included) and
  every `ICustomerProjection` writes that state. A late, repeated or reordered event therefore converges on the same
  result: the projections are idempotent upserts and deletes keyed by customer id.
- **Inbox.** `Mehedi.EventBus.Outbox`'s inbox filter runs around the handler. It skips an event the consumer group has
  already handled, and records a handled one in `inbox_messages` (key: event id + consumer) in the same transaction as
  the handler's database work. The API's relay deletes inbox rows after `Messaging:Outbox:InboxRetention` (30 days).
- **Failures are retried, not swallowed.** A projection that throws fails the message: the consumer retries it with
  backoff (`Messaging:Consumer:MaxAttempts`, 5) and then moves it to `kyc.customers.dlq` with the error in its headers.
  The offset is committed only after the handler (or the dead-letter write) succeeds.
- **Search is optional in the worker:** without `ConnectionStrings:Elasticsearch` it does not maintain the index, rather
  than dead-lettering every message. Analytics is fed only when `Analytics:Enabled` is true.
- **Scaling:** run more worker replicas; Kafka spreads the partitions (3 by default) across the group. All of one
  customer's events share a partition, so they are handled in order.

### Screening results

Onboarding cases 1 and 2 ([wallet design](../../../docs/wallet/README.md)): Screening screens the name carried by
`kyc.customer-created.v1` / `-updated.v1` and answers on `screening.results`, keyed by customer id
([event contract](../../../docs/events.md)). The worker's second consumer group, `kyc-screening`, reads that topic:

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka screening.results
    participant I as Inbox filter (transaction)
    participant H as ScreeningResultHandler
    participant D as Customer
    participant U as Unit of work
    participant S as Write DB

    K->>I: screening.customer-cleared.v1 / -flagged.v1 (group kyc-screening)
    I->>S: seen this event id for kyc-screening? (yes: skip)
    I->>S: BEGIN
    I->>H: handle
    H->>S: load the customer (deleted ones are not found)
    H->>H: unknown, stale, already decided? acknowledge, change nothing
    H->>D: Verify() / Reject("Failed sanctions screening")
    H->>U: SaveChangesAsync: joins the open transaction
    U->>S: customer + outbox_messages (kyc.customer-verified.v1 / -rejected.v1)
    I->>S: inbox_messages row, COMMIT
    U-->>U: after the commit: domain events (metrics, EventStoreDB when configured)
```

- **Through the aggregate and the unit of work**, like a manual decision: `Verify`, or `Reject` with a reason derived
  from the reason code (`sanctions-match` → "Failed sanctions screening"; another code → "Failed screening (code)").
  The integration events go out through the outbox; the API's relay publishes them (the worker's relay stays off).
- **One transaction.** The inbox filter opens a transaction around the handler. The unit of work sees it
  (`Database.CurrentTransaction`) and joins it instead of starting its own, so the customer, the outbox messages and the
  inbox mark commit together or not at all. Its in-process dispatch is deferred to that commit
  (`ApplicationDbContext.AfterCommit`, run by an EF Core transaction interceptor; a rollback drops it).
- **No-ops, acknowledged without a change (logged):** the customer is unknown or deleted; the customer is not pending any
  more (already in that state, decided by an earlier result or by an operator); the result is **stale**; the aggregate
  refuses with a `DomainException` (a rule, so a retry could never succeed). So a duplicate result, redelivered under
  another event id (the inbox catches only the same id), never reaches the dead-letter topic: a second "cleared" for a
  verified customer is acknowledged and changes nothing.
- **Stale results.** The contract's result carries no reference to the KYC event or details it screened, only its
  time. A result whose `occurred-on` (the header, authoritative per the contract; the payload's `occurredOnUtc` if the
  header is missing) is **before** the customer's `DetailsChangedAt` was about details that have since been replaced:
  it is ignored, and Screening's re-screening of `kyc.customer-updated.v1` decides. Two limits remain (see
  [review findings](review-findings.md#open)): the two services' clocks are compared, and a Screening that lags behind
  KYC may screen the old name *after* the update, which this check cannot recognise.
- **Failures** (the database is down) propagate: retried with backoff, then dead-lettered to **`kyc.dlq`** (the
  contract's dead-letter topic for what KYC consumes). The projection consumer keeps `kyc.customers.dlq`.
- **Settings** (`Messaging:ScreeningConsumer`): it takes the retry and topic-creation settings of
  `Messaging:Consumer`, with its own group (`kyc-screening`), topic (`screening.results`) and dead-letter topic;
  `Enabled=false` turns it off. See [configuration](configuration.md).
- The manual `verify` / `reject` endpoints stay, for operators and demos.
- The worker appends the resulting domain events to EventStoreDB when `ConnectionStrings:EventStoreDbConnection` is
  set; without it they are only dispatched in-process.

## Ownership

With auth on, every customer record belongs to the user who registered it: `Customer.OwnerId` is that request's token
`sub` (`POST /api/customers`), or the `sub` recorded on the job for `POST /api/customers/async`. The application decides
access through `ICurrentCaller` (`KYC.Application/Abstractions/Identity`):

| Caller | `UserId` | Full access | Where |
|---|---|---|---|
| A customer: token without `kyc:read` / `kyc:review` | `sub` | no | `HttpCurrentCaller` (`KYC.Identity.Infrastructure`) |
| An operator: token with `kyc:read` or `kyc:review` | `sub` | yes | same |
| Anyone with auth off | null | yes | same |
| KYC.Worker, background jobs, tests | null | yes | `SystemCaller` (the default) |

- The use cases check `caller.CanAccess(ownerId)`: read and update a customer, start and complete a document upload,
  sign a document download URL. A customer that is not the caller's is `403` (checked before the document, so another
  user learns nothing about which documents exist). An unowned customer (registered with auth off) is for operators only.
- **Reads** compare with the read model: `CustomerQueryModel.OwnerId` is projected from the write model (and cached with
  it). `GET /api/customers/me` looks the caller's customer up by owner in MongoDB (sparse index `ownerId_1`, created on
  first use); like every read it is eventually consistent.
- **One customer per user:** registering while the user already owns a customer that is not deleted is a `409`. A
  query (`ExistsForOwnerAsync`) gives the usual answer before the insert; the database guarantees it: the unique
  filtered index `UX_Customer_OwnerId_Live` on `OwnerId` covers the customers that have an owner and are not deleted
  (PostgreSQL partial index `WHERE "OwnerId" IS NOT NULL AND NOT "IsDeleted"`, SQL Server filtered index
  `WHERE [OwnerId] IS NOT NULL AND [IsDeleted] = 0`). Two registrations of one user that both pass the query (different
  `Idempotency-Key`s, no key, or the sync and `/async` paths at once) cannot both commit: the unit of work recognises
  the loser's violation through the provider's `IUniqueViolationDetector` (PostgreSQL SQLSTATE `23505` with the
  constraint name, SQL Server error `2601`/`2627` naming the index), rolls it back and throws
  `OwnerAlreadyHasCustomerException`; `POST /api/customers` answers the same `409`, and a `CreateCustomerJob` fails for
  good (status `Failed`, no retries). A deleted customer keeps its owner but leaves the index, so the user may register
  again. The migration (`OneCustomerPerOwner`) stops with an error and changes nothing if an owner already has two live
  customers; soft delete all but one of each, then migrate again.
- **Jobs** store their owner (`jobs.jobs.owner`, `''` for none) and `GET /api/jobs/{id}` lets the owner and operators
  read them. Idempotency keys are unique per kind **and owner**, so one user's key never returns or blocks another's job.
- **Only in verification.** The owner id is in `kyc.customer-verified.v1` (and its domain event in EventStoreDB) so the
  Wallet service can tie the wallet to the same user; it is in no other event, domain or integration.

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
- **Sync:** `SearchCustomerProjection` runs in [KYC.Worker](#read-side-worker): for every customer event it upserts the
  whole document from the customer's current state (document id = customer id, so replays are idempotent), or deletes it
  once the customer is deleted (a missing document is not an error).
- **Failure handling:** if Elasticsearch is unreachable when a search runs, the API answers `503`. A failed index write
  fails the message, which the worker retries and finally dead-letters. Searching before anything was indexed returns an
  empty page.
- **Client:** the official `Elastic.Clients.Elasticsearch` 8.x client (8.19), compatible with Elasticsearch 8.15 servers.
  Credentials, if the cluster has security on, go in the connection string's user-info and come from secrets.

## Data stores

| Store | Role | Why |
|---|---|---|
| PostgreSQL (default) or SQL Server (EF Core) | Source of truth for writes, the outbox and the worker's inbox | Transactions, constraints |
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
| `KYC.Write.Infrastructure` | Everything provider-agnostic: `ApplicationDbContext` (with the `outbox_messages` and `inbox_messages` tables of Mehedi.EventBus.Outbox), the entity configurations, `CustomerRepository`, `CustomerSnapshotReader`, `UnitOfWork` and `AddWriteStore(...)`, which also registers the outbox and its relay |
| `KYC.Write.Postgres.Infrastructure` | `UseNpgsql` (`AddPostgresWriteInfrastructureServices`) and the PostgreSQL migrations. **Default** |
| `KYC.Write.MsSql.Infrastructure` | `UseSqlServer` (`AddSqlServerWriteInfrastructureServices`) and the SQL Server migrations |

Both hosts compose them through `KYC.Hosting`: `AddWriteInfrastructureServices(config)` (`WriteStoreRegistration.cs`)
reads `Database:Provider` and calls the provider's registration (the cache server is picked the same way in
`CacheRegistration.cs`). Each provider sets its own assembly as the EF migrations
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
    A->>Q: INSERT … ON CONFLICT (kind, owner, idempotency_key) DO NOTHING
    A->>Q: NOTIFY kyc_jobs
    A-->>C: 202 + Location /api/jobs/{id}
    Q-->>W: notification wakes an idle worker
    W->>Q: UPDATE … SET status='Running', lease … FOR UPDATE SKIP LOCKED RETURNING *
    W->>H: HandleAsync(payload) in a new DI scope
    H->>H: ISender.Send(CreateCustomerCommand)
    W->>Q: Succeeded + result {customerId} | Queued + backoff | Failed
    C->>A: GET /api/jobs/{id}
```

**Ports (Application).** `IJobScheduler.EnqueueAsync(payload, idempotencyKey?, owner?)`, `IJobStatusReader.GetAsync(id)` and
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
key (unique per kind and owner), the owner (the `sub` of the user who queued it, `''` for none; only that user and
operators may read the job), created/started/finished timestamps, a caller-safe error message, a small `jsonb` result and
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
succeeded leaves the job to be retried, so handlers must tolerate a repeat. `CreateCustomerJobHandler` does: it registers
the customer under the idempotency key `job:{jobId}` (scoped by the owner, stored in `idempotency_keys` in the same
transaction as the customer), so a repeat finds the first run's answer and succeeds with the same customer id rather
than registering a second customer or failing on "already have one". An `Idempotency-Key` on the request prevents
duplicate jobs from client retries: the job row is the record (unique per kind, owner and key, with a `request_hash` of
the payload, so the same key with another body is refused); the maintenance loop clears keys older than
`IdempotencyKeyLifetime` (24 h).

`ConnectionStrings:JobsConnection` must reach PostgreSQL directly (not PgBouncer in transaction mode): `LISTEN` needs
a session. With `BackgroundJobs:Enabled=false` a process only queues and reads jobs; the in-process API tests use this
and swap the store for an in-memory scheduler. Settings: [configuration](configuration.md).

## Idempotency

Every request and every message can arrive more than once; none of them may then do its work twice.

| Path | How a repeat is made harmless |
|---|---|
| `POST /api/customers`, document `POST`s | Optional `Idempotency-Key` ([API](api.md#idempotency)). The use case looks the scoped key up first (after the ownership check), stages the answer with `IIdempotencyStore`, and the unit of work saves it with the change in one transaction. The table's primary key is the SHA-256 of `{operation}:{owner}:{key}`, so a second request with the key, at the same moment, fails at its insert: the unit of work rolls back and throws `IdempotencyKeyInUseException` (API `409`). Same key, other request hash: `422`. |
| `POST /api/customers/async` | The key is stored with the job (`ON CONFLICT (kind, owner, idempotency_key) DO NOTHING`), with a hash of the payload; a repeat returns the same job id. |
| `CreateCustomerJob` (at least once) | Registers under the key `job:{jobId}`; a re-run replays the stored customer id. |
| `PUT`, `verify`, `reject`, `DELETE`, `complete` | Idempotent by state in the aggregate (see [domain model](#domain-model)): a repeat raises no event, so nothing is published twice. |
| Outbox relay | May publish a message twice (it died between the send and the mark). The event id is stored in the outbox row, so the copy carries the same `event-id`. |
| `kyc.customers` → projections | The inbox skips a repeated event id. Beyond that, projections write the customer's **current** state (upsert or delete by id), so a late, repeated or reordered event, whatever its id, converges on the same read model. ClickHouse dedupes rows by event id (`ReplacingMergeTree`). |
| `screening.results` → `ScreeningResultHandler` | The inbox skips a repeated event id; a result for a customer that is no longer pending (a duplicate under another id, or a later contradiction) or a stale one is acknowledged without a change. |

`idempotency_keys` lives in the write database (both providers, own migration). Records hold hashes, the status code
and an ids-only body, never personal data. `IdempotencyKeyCleanup`, a hosted service in the API
(`AddIdempotencyKeyCleanup`), deletes records older than `Idempotency:KeyLifetime` (24 h) every
`Idempotency:CleanupInterval` (1 h), one `DELETE` per run; several API instances may run it at once. A key is therefore
answered for at least its lifetime. Only successful answers are stored, so a failed request can be retried with the
same key.

## Consistency

The write and read models are **eventually consistent by construction**, and the code is honest about it:

- Integration events to Kafka are **reliable**: they go through the transactional outbox, so a broker outage only
  delays them (at-least-once delivery; consumers dedupe on the `event-id` header, KYC.Worker with its inbox).
- Every read model (MongoDB, Elasticsearch, ClickHouse, the cache) is updated by KYC.Worker from those events. A failed
  projection is **retried** and, after the last attempt, parked in `kyc.customers.dlq`; nothing is silently skipped.
- Screening's decision reaches the customer the same way: a customer is `Pending` until the worker has applied the
  result (and the read side shows it after the next projection). Poll `GET /api/customers/me` or the customer.
- A read can therefore lag a write by the relay's poll interval (0.5 s), the broker hop and the projection, plus
  Elasticsearch's refresh interval (about one second) for search. Clients that need their own write back immediately
  use the `201` response, not a read.
- The event store append (EventStoreDB) still runs in the API right after the commit and is best effort.

See [ADR 0005](adr/0005-projections-from-the-outbox.md).

## Analytics

`KYC.Analytics.ClickHouse.Infrastructure` keeps a fact table of customer events in ClickHouse and answers the
`/api/analytics/*` queries (funnel, time to decision, daily counts, breakdowns by country and age band) through the
application port `IKycAnalytics`. It is off unless `Analytics:Enabled` is true; then the endpoints answer `503`.

This is KYC's internal read model, fed from KYC's own state, so it may use attributes that never leave KYC (country,
age band). Cross-service business analytics (wallets, transfers, payouts, screening, and the KYC funnel as the events
show it) are a separate Go service, [`microservices/Analytics`](../../Analytics/README.md), built only from the
integration events; it uses its own ClickHouse databases (`analytics`, `analytics_daily`) and never reads `kyc`.

```mermaid
flowchart LR
    uow["KYC.Worker<br/>(kyc.customers)"] -->|"CustomerProjectionContext"| proj["AnalyticsCustomerProjection<br/>event + state → row, no I/O"]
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

**Rows.** The status is the one the event announced; the country and age band come from the customer's state when the
worker projects the event (empty if the customer no longer exists). The queries take a customer's country and age band
from its `Created` row, which is also the definition used by the breakdowns ("at registration").

**Queries.** Funnel, verification time and breakdowns describe a cohort, the customers whose `Created` event lies in the
window, each classified by its first decision (`argMinIf`/`minIf` over the customer's rows). Verification time is the gap
from `Created` to that first decision: `avg`, `quantileExact(0.5)` and `quantileExact(0.95)`. Daily counts are plain
`count()` per `toDate(occurred_on)` and event type.

**Consistency.** The feed is driven by Kafka through KYC.Worker, but its last step is still an in-memory buffer: the
projection only enqueues, the writer retries a failed insert `MaxInsertAttempts` times and then drops the batch with an
error log, and a full buffer or a crash loses the rows still in memory (the message is already acknowledged). Analytics
can therefore under-count, never over-count. Replaying the topic from an earlier offset rebuilds it; the table's
de-duplication by event id makes that safe.

## Cross-cutting

- **Time:** code takes a `TimeProvider`, so tests control "now".
- **Errors:** `Result<T>` for expected outcomes (not found, save failed); exceptions for programmer/infrastructure errors.
- **Health:** `/health/live` (process up), `/health/ready` (write database, the cache server and the job store's PostgreSQL reachable; the write check is still named `sql`, the cache check `distcache` or `redis`).
- **Observability:** OpenTelemetry traces, metrics and logs over OTLP (`KYC.Observability.Infrastructure`); a request,
  its outbox message, the Kafka publish and the worker's processing share one trace through the W3C context stored with
  the message (activity source `Mehedi.EventBus`; the relay's meter is `Mehedi.EventBus.Outbox`). Structured
  logging with no personal data in log messages. See [observability](observability.md).
