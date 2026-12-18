# KYC: low-level design

Source: `microservices/KYC`. Detailed references: [architecture](../../../microservices/KYC/docs/architecture.md),
[API](../../../microservices/KYC/docs/api.md), [configuration](../../../microservices/KYC/docs/configuration.md),
[testing](../../../microservices/KYC/docs/testing.md), [observability](../../../microservices/KYC/docs/observability.md),
[review findings](../../../microservices/KYC/docs/review-findings.md) and the ADRs, above all
[ADR 0006](../../../microservices/KYC/docs/adr/0006-event-sourced-customer.md) (the customer is event sourced).
Shared conventions: [README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

KYC registers customers and runs their verification lifecycle (Pending → Verified or Rejected, soft delete). It is the
reference service of the repository and the start of the wallet storyline: its `kyc.customer-verified.v1` opens a
wallet.

Owns:

- the `Customer` aggregate and its documents (metadata only), event sourced: the EventStoreDB stream `customer-{id}`
  is the only record of a customer;
- one live customer per user (the reservation stream `customerowner-{ownerId}`);
- its read models (MongoDB, Elasticsearch, ClickHouse `kyc`, the cache), the background job store (schema `jobs`) and
  the document objects in MinIO (bucket `kyc-documents`);
- topic `kyc.customers` and the dead-letter topics `kyc.customers.dlq` and `kyc.dlq`.

Never:

- screens names itself (Screening decides; KYC applies the result) or calls another service over HTTP;
- publishes personal data other than the name in `kyc.customer-created.v1` / `-updated.v1` (for Screening), or the
  owner id outside `kyc.customer-verified.v1`;
- reads the event store for lists or searches (MongoDB and Elasticsearch serve them), or updates a read model inside
  a request (consistency is eventual, ADR 0005);
- stores files in its databases (clients upload straight to MinIO with presigned URLs);
- issues tokens (Chabi does; the API only verifies them).

## 2. Project structure

```text
src/
├── Core/KYC.Domain                         Customer, CustomerDocument, PersonName, DateOfBirth, Address, events, SeedWork
├── Application/KYC.Application             UseCases/{Customers,Analytics,Screening}, Behaviors, Abstractions (ports)
├── Infrastructures/
│   ├── KYC.Write.Infrastructure            EventSourcing/ (repository, unit of work, serializer, publisher, idempotency,
│   │                                       owner reservations, snapshot reader, legacy import), ApplicationDbContext
│   ├── KYC.EventStore.EventStoreDB.Infrastructure   KurrentEventStreamStore (KurrentDB.Client)
│   ├── KYC.Write.Postgres.Infrastructure   UseNpgsql + PostgreSQL migrations (default)
│   ├── KYC.Write.MsSql.Infrastructure      UseSqlServer + SQL Server migrations
│   ├── KYC.Read.Mongo.Infrastructure       read model and MongoCustomerProjection
│   ├── KYC.Cache.Infrastructure            IDistributedCache over StackExchange.Redis
│   ├── KYC.Cache.DistCache.Infrastructure / KYC.Cache.Redis.Infrastructure   thin provider projects
│   ├── KYC.Search.Elasticsearch.Infrastructure      index, search, SearchCustomerProjection
│   ├── KYC.Analytics.ClickHouse.Infrastructure      feed, writer, IKycAnalytics
│   ├── KYC.BackgroundJobs.Infrastructure   PostgreSQL job store (schema jobs), JobWorker
│   ├── KYC.Documents.S3.Infrastructure     S3DocumentStorage (presigned URLs)
│   ├── KYC.EventDriven.Infrastructure      Mehedi.EventBus Kafka wiring
│   ├── KYC.Identity.Infrastructure         Chabi token validation, HttpCurrentCaller
│   └── KYC.Observability.Infrastructure    OpenTelemetry, KycMetrics
└── Presentation/
    ├── KYC.API                             controllers, Http/ (errors, results, idempotency header), Program.cs
    ├── KYC.Worker                          Kafka consumers (kyc-projections, kyc-screening)
    └── KYC.Hosting                         WriteStoreRegistration (Database:Provider), CacheRegistration (Cache:Provider)
```

```mermaid
flowchart TB
    api["KYC.API"] --> hosting["KYC.Hosting"]
    worker["KYC.Worker"] --> hosting
    api --> infra["Infrastructures"]
    worker --> infra
    hosting --> infra
    infra --> app["KYC.Application"]
    app --> dom["KYC.Domain (no package references)"]
    infra --> dom
```

`KYC.Domain` has no package references (a `DomainDependencyTests` test enforces it). Application-side shared types
(`Result<T>`, query ports, event bus abstractions) come from the `Mehedi.*` NuGet packages, not from this repository.

## 3. Domain model

```mermaid
classDiagram
    class Customer {
        <<aggregate root, event sourced>>
        Guid Id
        long Version
        PersonName Name
        DateOfBirth DateOfBirth
        Address Address
        KYCStatus Status
        string? RejectionReason
        bool IsDeleted
        string? OwnerId
        DateTime? DetailsChangedAt
        Register(...)$ Customer
        Rehydrate(history)$ Customer
        UpdateDetails(name, dob, address, clock)
        Verify(clock)
        Reject(reason, clock)
        Delete(clock)
        RequestDocumentUpload(kind, contentType, size, clock) CustomerDocument
        CompleteDocumentUpload(documentId, storedSize, storedContentType, clock)
        WasChangedAfter(instant) bool
        IsOwnedBy(userId) bool
    }
    class CustomerDocument {
        <<entity>>
        Guid Id
        DocumentKind Kind
        string ContentType
        long Size
        DocumentStatus Status
        DateTime RequestedAt
        DateTime? UploadedAt
    }
    class PersonName { <<value object>> }
    class DateOfBirth { <<value object>> }
    class Address { <<value object>> }
    Customer "1" *-- "0..20" CustomerDocument
    Customer *-- PersonName
    Customer *-- DateOfBirth
    Customer *-- Address
```

- **Value objects validate themselves**: `PersonName` (both parts required, at most 100 characters), `DateOfBirth`
  (`DateOnly` between 1900-01-01 and today), `Address` (all parts optional).
- **Invariants in the aggregate** (`DomainException` otherwise): owner id 1 to 200 characters; rejection reason
  required, at most 500 characters; a deleted customer accepts no change; `Verify`/`Reject` only from `Pending`;
  documents: kind in `DocumentKind` (`IdentityDocument`, `Selfie`, `ProofOfAddress`), content type `image/jpeg`,
  `image/png` or `application/pdf`, 1 byte to 10 MiB, at most 20 per customer; completing checks the stored size and
  type.
- **Idempotent by state**: `Verify` on a verified customer, `Reject` with the recorded reason, `Delete` on a deleted
  customer, `UpdateDetails` with the same details and `CompleteDocumentUpload` of an uploaded document change nothing
  and raise no event. A different decision (`Reject` with another reason, `Verify` on a rejected customer) is still a
  `DomainException`.
- **Event sourced** (ADR 0006): every behavior builds an event and applies it (`Apply` → `Mutate`);
  `Customer.Rehydrate(history)` folds a stream that starts with `CustomerCreatedDomainEvent` or
  `CustomerImportedDomainEvent`. `Version` is the revision of the last stored event (-1 for a new customer).
- **`DetailsChangedAt`** is set at registration and by every `UpdateDetails` that changes something;
  `WasChangedAfter(instant)` tells whether a screening result is stale.
- **Ports**: `ICustomerRepository` (`AddAsync`, `GetByIdAsync` without deleted customers, `GetByIdIncludingDeletedAsync`,
  `ExistsForOwnerAsync`) and `IUnitOfWork.SaveChangesAsync`, which throws `ConcurrencyConflictException` on a lost
  race. `OwnerAlreadyHasCustomerException` is the domain's error for a second live customer of one owner.

Domain events (stream `customer-{id}`; stored under their type names in a PascalCase JSON shape):

| Domain event | Raised by | Integration event |
|---|---|---|
| `CustomerCreatedDomainEvent` (full state, owner id) | `Register` | `kyc.customer-created.v1` |
| `CustomerUpdatedDomainEvent` (full state) | `UpdateDetails` | `kyc.customer-updated.v1` |
| `CustomerVerifiedDomainEvent` (owner id) | `Verify` | `kyc.customer-verified.v1` (with `ownerId`) |
| `CustomerRejectedDomainEvent` | `Reject` | `kyc.customer-rejected.v1` (no reason) |
| `CustomerDeletedDomainEvent` | `Delete` | `kyc.customer-deleted.v1` |
| `CustomerDocumentUploadRequestedDomainEvent` | `RequestDocumentUpload` | none (internal) |
| `CustomerDocumentUploadedDomainEvent` | `CompleteDocumentUpload` | `kyc.customer-document-uploaded.v1` (ids and kind) |
| `CustomerImportedDomainEvent` (full row) | `LegacyCustomerImport` | none (internal) |

```mermaid
stateDiagram-v2
    [*] --> Pending: Register
    Pending --> Verified: Verify
    Pending --> Rejected: Reject(reason)
    Verified --> Pending: UpdateDetails (changed)
    Rejected --> Pending: UpdateDetails (changed)
    Pending --> Pending: UpdateDetails
    Verified --> Verified: Verify (no-op)
    Rejected --> Rejected: Reject(same reason) (no-op)
    Pending --> Deleted: Delete
    Verified --> Deleted: Delete
    Rejected --> Deleted: Delete
    Deleted --> Deleted: Delete (no-op)
```

`Deleted` is the `IsDeleted` flag (soft delete), not a `KYCStatus` value; the status keeps its last value.

## 4. Application layer

Pipeline: `LoggingBehavior → ValidationBehavior → handler`, both local in `KYC.Application/Behaviors`.

Commands (`UseCases/Customers`):

| Request | Handler | Validation | Result and errors |
|---|---|---|---|
| `CreateCustomerCommand` | `CreateCustomerCommandHandler` | `CreateCustomerCommandValidator` (`CustomerDetailsValidator`: names, date of birth, address) | `Result<IdempotentResponse<CreatedCustomerResponse>>`: success `{ id }`; `Conflict` when the owner already has a customer (check, then `OwnerAlreadyHasCustomerException`), the key is in flight (`IdempotencyKeyInUseException`) or a concurrency conflict; `Error` when the save fails |
| `UpdateCustomerCommand` | `UpdateCustomerCommandHandler` | `UpdateCustomerCommandValidator` (shares `CustomerDetailsValidator`) | `Result<Unit>`: `NotFound`, `Forbidden` (not the owner), `Conflict` (rule or concurrency) |
| `VerifyCustomerCommand` | `VerifyCustomerCommandHandler` | `VerifyCustomerCommandValidator` (id) | as above |
| `RejectCustomerCommand` | `RejectCustomerCommandHandler` | `RejectCustomerCommandValidator` (id, reason) | as above |
| `DeleteCustomerCommand` | `DeleteCustomerCommandHandler` | `DeleteCustomerCommandValidator` (id) | as above (loads deleted customers too, so a repeat is a no-op) |
| `RequestDocumentUploadCommand` | `RequestDocumentUploadCommandHandler` | `RequestDocumentUploadCommandValidator` | `Result<IdempotentResponse<DocumentUploadResponse>>`: presigned upload URL; `Unavailable` without S3 |
| `CompleteDocumentUploadCommand` | `CompleteDocumentUploadCommandHandler` | `CompleteDocumentUploadCommandValidator` | `Result<IdempotentResponse<Unit>>`: checks the stored object, raises the uploaded event |

`UpdateCustomer`, `Verify`, `Reject` and `Delete` share `CustomerChange.ApplyAsync`: load, ownership check, change
(`DomainException` → `Conflict`), `SaveChangesAsync` (`ConcurrencyConflictException` → `Conflict`).

Queries (never touch the write database):

| Request | Handler | Source |
|---|---|---|
| `GetCustomerByIdQuery` | `GetCustomerByIdQueryHandler` | cache-aside: cache, then MongoDB; `Forbidden` for another user's customer |
| `GetMyCustomerQuery` | `GetMyCustomerQueryHandler` | MongoDB by owner (`NotFound` until projected) |
| `GetAllCustomerQuery` | `GetAllCustomerQueryHandler` (validator: page 1..100,000, pageSize 1..100) | cache-aside over MongoDB pages |
| `SearchCustomersQuery` | `SearchCustomersQueryHandler` (validator: `q` 1..100 chars) | Elasticsearch (`ICustomerSearch`), not cached |
| `GetDocumentDownloadUrlQuery` | `GetDocumentDownloadUrlQueryHandler` | presigned download URL |
| Analytics queries (`UseCases/Analytics/Queries`) | `AnalyticsQueryHandlers` with validators | ClickHouse through `IKycAnalytics` |

Message handlers and jobs:

- `CustomerProjectionHandler` (`UseCases/Customers/Projections`): rebuilds the customer's current state with
  `ICustomerSnapshotReader` and runs every `ICustomerProjection` (Mongo, Elasticsearch, ClickHouse), then invalidates the
  cache.
- `ScreeningResultHandler` (`UseCases/Screening`): applies `screening.customer-cleared.v1` / `-flagged.v1` through the
  aggregate (section 8).
- `CreateCustomerJobHandler` (`[JobKind("customers.create.v1")]` payload `CreateCustomerJob`): sends
  `CreateCustomerCommand` under the idempotency key `job:{jobId}`; validation, rule, not-found and conflict results fail
  the job permanently, a failed save is retried.
- `CustomerMetricsHandler`: the only in-process listener of `DomainEventNotification<T>`; increments the customer
  counters after the commit.

Ownership is decided through `ICurrentCaller` (`CanAccess(ownerId)`): customers reach only their own records,
operators (`kyc:read` or `kyc:review`) reach all, background callers use `SystemCaller`.

## 5. API

Full contract: [microservices/KYC/docs/api.md](../../../microservices/KYC/docs/api.md). Summary:

| Method | Route | Permission | Success | Idempotency |
|---|---|---|---|---|
| `POST` | `/api/customers` | any signed-in user | `201` + `Location`, `{ id }` | optional `Idempotency-Key` |
| `POST` | `/api/customers/async` | any signed-in user | `202` + `Location: /api/jobs/{id}`, `{ jobId }` | optional key, stored on the job |
| `GET` | `/api/jobs/{id}` (old `/api/customers/jobs/{id}`: `308`) | job owner or operator | `200` job state | - |
| `GET` | `/api/customers/me` | any signed-in user | `200` own customer | - |
| `GET` | `/api/customers/{id}` | owner or operator | `200` | - |
| `PUT` | `/api/customers/{id}` | owner or operator | `204` | by state |
| `POST` | `/api/customers/{id}/verify` | `kyc:review` | `204` | by state |
| `POST` | `/api/customers/{id}/reject` | `kyc:review` | `204` | by state (same reason) |
| `DELETE` | `/api/customers/{id}` | `kyc:review` | `204` (soft delete) | by state |
| `POST` | `/api/customers/{id}/documents` | owner or operator | `201` presigned upload | optional key |
| `POST` | `/api/customers/{id}/documents/{documentId}/complete` | owner or operator | `204` | optional key, and by state |
| `GET` | `/api/customers/{id}/documents/{documentId}/download-url` | owner or operator | `200` presigned download | - |
| `GET` | `/api/customers?page=&pageSize=` | `kyc:read` | `200` page | - |
| `GET` | `/api/customers/search?q=&status=&page=&pageSize=` | `kyc:read` | `200` hits | - |
| `GET` | `/api/analytics/{funnel,verification-time,daily,by-country,by-age-band}` | `kyc:read` | `200` | - |
| `GET` | `/health/live`, `/health/ready` | anonymous | `200` / `503` | - |

Errors: `400` validation, `401`/`403`, `404`, `409` (rule, concurrency, owner already has a customer, key in flight),
`422` (key reused with another body), `503` (search, documents or analytics unavailable). Controllers map results with
`ResultExtensions.ToActionResult` / `ToIdempotentActionResult` (`Idempotency-Replayed: true` on a replay).

## 6. Messaging

Published (topic `kyc.customers`, key = customer id, 3 partitions), mapped by `CustomerIntegrationEventMapper`; the
integration event keeps the domain event's id (`event-id`) and time (`occurred-on`):

| Event | Payload |
|---|---|
| `kyc.customer-created.v1` | `customerId`, `firstName`, `lastName`, `status` |
| `kyc.customer-updated.v1` | `customerId`, `firstName`, `lastName`, `status` |
| `kyc.customer-verified.v1` | `customerId`, `ownerId` (nullable) |
| `kyc.customer-rejected.v1` | `customerId` |
| `kyc.customer-document-uploaded.v1` | `customerId`, `documentId`, `kind` |
| `kyc.customer-deleted.v1` | `customerId` |

Consumed by KYC.Worker (Mehedi.EventBus.Kafka, one hosted consumer per `AddKafkaConsumer`; registration in
`KYC.Worker/ConsumerRegistration.cs`):

| Group | Topic | Events | Handler | Dead letters |
|---|---|---|---|---|
| `kyc-projections` (`Messaging:Consumer`) | `kyc.customers` | every KYC event | `CustomerProjectionHandler` | `kyc.customers.dlq` |
| `kyc-screening` (`Messaging:ScreeningConsumer`) | `screening.results` | `screening.customer-cleared.v1`, `screening.customer-flagged.v1` | `ScreeningResultHandler` | `kyc.dlq` |

Both run behind the inbox (`inbox_messages` in the write database, key: event id + consumer). Ordering: one
customer's events share a partition, so they are handled in order.

## 7. Persistence

| Store | Contents | Keys, constraints, concurrency |
|---|---|---|
| EventStoreDB (KurrentDB.Client 1.6.1, server 24.10) | `customer-{id}`: the customer's events; metadata carries `traceparent` and the idempotency records of the change. `customerowner-{ownerId}`: `CustomerOwnerReserved` / `CustomerOwnerReleased` | Append with expected revision (`NoStream` for a new customer, else `Version`); `WrongExpectedVersion` → `ConcurrencyConflictException` |
| Write DB, `ApplicationDbContext` (PostgreSQL by default, or SQL Server) | `idempotency_keys` (PK `key` = SHA-256 of `{operation}:{owner}:{key}`, `operation`, `request_hash`, `response_status`, `response_body`, `created_on`; index `ix_idempotency_keys_created_on`); `event_subscription_checkpoints` (PK `name`, `commit_position`, `prepare_position`, `lease_owner`, `lease_until`, `updated_on`); `outbox_messages`, `inbox_messages` (Mehedi.EventBus.Outbox); `legacy_customers`, `legacy_customer_documents` (pre-ADR 0006 rows, kept for the import) | Own transactions only; no `EnableRetryOnFailure`; PgBouncer transaction mode |
| PostgreSQL `jobs` schema (`JobsDbContext`, own migrations) | `jobs.jobs`: Guid v7 id, kind, `jsonb` payload, status, attempts, `next_attempt_at`, lease (`locked_by`, `locked_until`), idempotency key and `request_hash`, owner, result, error, `traceparent` | Unique `(kind, owner, idempotency_key)`; claims with `FOR UPDATE SKIP LOCKED`; updates fenced by worker id and attempt |
| MongoDB | `CustomerQueryModel` documents | `_id` = customer id; sparse index `ownerId_1` (for `/me`) |
| Elasticsearch | alias `kyc-customers` → `kyc-customers-v1`, `dynamic: strict`, names, status, city, country only | document id = customer id |
| ClickHouse (optional) | `kyc_customer_events` | `ReplacingMergeTree`, `ORDER BY (customer_id, occurred_on, event_id)`, read with `FINAL` |
| DistCache or Redis | `GetCustomerByIdQuery_{id}`, list pages per generation | absolute 2 h, sliding 60 s |
| MinIO | private bucket `kyc-documents`, object keys made of ids only | presigned URLs |

Migrations (in each provider project's `Migrations` folder, one independent history per provider): `InitialCreate`, `OutboxTraceContext`, `EventBusOutboxAndInbox`, `AddCustomerDocuments`,
`CustomerOwnerAndDetailsChangedAt`, `IdempotencyKeys`, `OneCustomerPerOwner`, `EventSourcedCustomers` (renames
`Customer` / `CustomerDocument` to `legacy_*`, adds `event_subscription_checkpoints`). A unit test per provider fails
when the EF model and that provider's snapshot drift apart, so every model change needs a migration in both.

## 8. Key sequences

### Register a customer, then publish and project

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as CustomersController
    participant H as CreateCustomerCommandHandler
    participant U as EventSourcedUnitOfWork
    participant E as EventStoreDB
    participant S as Write DB
    participant P as CustomerEventPublisher (API)
    participant R as Outbox relay (API)
    participant K as Kafka kyc.customers
    participant W as KYC.Worker (kyc-projections)
    participant M as MongoDB, Elasticsearch, ClickHouse, cache

    C->>A: POST /api/customers (Idempotency-Key?)
    A->>H: Send(CreateCustomerCommand) after validation
    H->>S: look up the scoped key (replay if found)
    H->>H: ExistsForOwnerAsync? 409 if the user already has one
    H->>H: Customer.Register(...) raises CustomerCreatedDomainEvent
    H->>U: SaveChangesAsync
    U->>E: append CustomerOwnerReserved to customerowner-{ownerId} (expected revision)
    U->>E: append CustomerCreated to customer-{id} (NoStream; idempotency record in metadata)
    U->>S: insert the idempotency_keys index row
    H-->>A: Success(id)
    A-->>C: 201 Created + Location
    E-->>P: catch-up subscription to $all (prefix customer-)
    P->>S: BEGIN; outbox row (id = stored event id); move checkpoint (lease-fenced); COMMIT
    R->>S: claim pending rows (lease)
    R->>K: publish kyc.customer-created.v1 (key = customerId)
    R->>S: mark published (or retry with backoff)
    K->>W: deliver
    W->>S: inbox: seen for kyc-projections? (yes: skip)
    W->>E: rebuild the customer from its stream (ICustomerSnapshotReader)
    W->>M: upsert projections, remove cache keys
    W->>S: inbox_messages row, commit offset
```

### Apply a screening result (no shared transaction)

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka screening.results
    participant I as Inbox filter (write DB transaction)
    participant H as ScreeningResultHandler
    participant E as EventStoreDB
    K->>I: screening.customer-cleared.v1 / -flagged.v1 (group kyc-screening)
    I->>I: event id seen? skip
    I->>H: handle
    H->>E: rebuild the customer (deleted: not found)
    H->>H: unknown, not pending, stale (occurred-on before DetailsChangedAt)? acknowledge, no change
    H->>E: Verify() or Reject("Failed sanctions screening"), append with expected revision
    I->>I: inbox row, COMMIT
    Note over E,I: a crash after the append redelivers; the customer is no longer pending, so it is a no-op
```

### Register in the background

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as CustomersController
    participant Q as jobs.jobs
    participant W as JobWorker
    participant H as CreateCustomerJobHandler
    C->>A: POST /api/customers/async (Idempotency-Key?)
    A->>A: validate (400, nothing queued)
    A->>Q: INSERT ... ON CONFLICT (kind, owner, idempotency_key) DO NOTHING; NOTIFY kyc_jobs
    A-->>C: 202 + Location /api/jobs/{id}
    Q-->>W: LISTEN wake-up (or poll)
    W->>Q: claim with FOR UPDATE SKIP LOCKED, take a lease
    W->>H: run in a new DI scope
    H->>H: Send(CreateCustomerCommand) under key job:{jobId}
    W->>Q: Succeeded {customerId} | Queued with backoff | Failed
```

## 9. Background processing

| Hosted service | Host | What | Schedule, coordination |
|---|---|---|---|
| `CustomerEventPublisher` | API (`EventSourcing:Publisher:Enabled`) | Catch-up subscription to `$all` (prefix `customer-`) → outbox + checkpoint in one transaction | One replica at a time: lease on the checkpoint row (`LeaseDuration` 30 s); resubscribes after `RetryDelay` (5 s); a new checkpoint starts at the end of `$all` |
| Outbox relay (Mehedi.EventBus.Outbox) | API (`Messaging:Outbox:RelayEnabled`; off in the worker) | Publishes `outbox_messages` to Kafka; deletes published rows after 7 days and inbox rows after 30 days | Poll 0.5 s, batch 50, lease 30 s, backoff 2 s to 2 min, 10 attempts |
| `IdempotencyKeyCleanup` | API | Deletes `idempotency_keys` older than `Idempotency:KeyLifetime` (24 h) | Every `CleanupInterval` (1 h), one `DELETE`; safe on several replicas |
| `JobWorker` | API (`BackgroundJobs:Enabled`) | Runs queued jobs; maintenance loop re-queues expired leases, purges finished jobs (7 days) and old job keys (24 h) | `LISTEN kyc_jobs` plus a 5 s poll; `Concurrency` 4 slots; lease 1 min renewed every third |
| `SearchIndexInitializer` | API and worker | Creates the Elasticsearch index and alias if missing | At startup; never blocks startup |
| `AnalyticsEventWriter` | worker (`Analytics:Enabled`) | Bulk inserts buffered rows into ClickHouse | Every `BatchSize` rows or `FlushInterval` (2 s) |
| Kafka consumers | worker | `kyc-projections`, `kyc-screening` | 3 partitions spread over replicas |
| `LegacyCustomerImport` | both hosts at startup (`EventSourcing:ImportLegacyCustomers`, on in `Docker`) | Copies legacy rows into streams; idempotent | Once per start, before serving |

## 10. Configuration

Full list: [configuration.md](../../../microservices/KYC/docs/configuration.md). Main keys:

| Area | Keys |
|---|---|
| Stores | `Database:Provider` (`Postgres` / `SqlServer`), `ConnectionStrings:{PostgresConnection,SqlConnection,EventStoreDbConnection,NoSqlConnection,CacheConnection,JobsConnection,Elasticsearch,ClickHouse,Kafka}`, `Cache:Provider` (`DistCache` / `Redis`), `Database:MigrateOnStartup` |
| Event sourcing | `EventSourcing:Publisher:{Enabled,SubscriptionName,LeaseDuration,RetryDelay}`, `EventSourcing:OwnerReservationGrace` (30 s), `EventSourcing:ImportLegacyCustomers` |
| Messaging | `Messaging:Kafka:*`, `Messaging:Outbox:*`, `Messaging:Consumer:*` (group `kyc-projections`, 5 attempts), `Messaging:ScreeningConsumer:*` (group `kyc-screening`, dead letters `kyc.dlq`) |
| Idempotency | `Idempotency:{KeyLifetime,CleanupInterval,CleanupEnabled}`, `BackgroundJobs:IdempotencyKeyLifetime` |
| Jobs | `BackgroundJobs:{Enabled,Concurrency,PollInterval,LeaseDuration,MaxAttempts,InitialBackoff,MaxBackoff,MaintenanceInterval,RetentionPeriod}` |
| Read side | `CacheOptions:*`, `Search:{IndexAlias,IndexVersion,RequestTimeout}`, `Analytics:{Enabled,BatchSize,FlushInterval,BufferCapacity,MaxInsertAttempts}` |
| Documents | `Documents:S3:{ServiceUrl,PublicUrl,Bucket,AccessKey,SecretKey,Region,UploadUrlLifetime,DownloadUrlLifetime}` (unset `ServiceUrl`: `503`) |
| Auth, telemetry | `Auth:*`, `Observability:*` |

`ConnectionStrings:JobsConnection` must reach PostgreSQL directly (a `LISTEN` session), not PgBouncer in transaction
mode. Secrets come from `.env`, user-secrets or environment variables.

## 11. Error handling and resilience

- **Concurrency**: an append with a stale revision fails with `ConcurrencyConflictException`: `409` on HTTP, a retry
  (reload) in the consumer. Nothing is stored.
- **One live customer per owner**: the reservation stream decides; the loser of a race gets
  `OwnerAlreadyHasCustomerException` (`409`, or a permanent `Failed` job). A reservation whose customer stream never
  appeared (crash between the two appends) is taken over after `OwnerReservationGrace`.
- **Idempotency keys**: the authoritative record is in the first event's metadata (atomic with the change); a keyed
  registration derives the customer id from the key, so a concurrent repeat collides on `NoStream` and the unit of
  work throws `IdempotencyKeyInUseException` (`409`). If the process stopped after the append but before the index
  row, the next lookup reads the stream's metadata and repairs the index.
- **Publishing**: staging and checkpoint commit together, so a committed event is published at least once and never
  lost; the outbox row id is the stored event id, so a re-staged event is skipped and a re-published one has the same
  `event-id`. A broker outage only delays events.
- **Projections** throw on failure: retried with backoff (`Messaging:Consumer:MaxAttempts` 5), then
  `kyc.customers.dlq`. They write the current state, so late or repeated events converge.
- **Screening results**: append first, then the inbox mark; a redelivery after a crash is absorbed by idempotency by
  state. Unknown, deleted, decided or stale results are acknowledged without change; a `DomainException` is
  acknowledged too (a retry could never succeed); infrastructure failures go to `kyc.dlq` after the retries.
- **Jobs**: at least once; retries with exponential backoff and equal jitter up to `MaxAttempts`; a dead worker's lease
  expires and the job is re-queued (the attempt counts); stored errors are caller-safe.
- **Analytics** can under-count (in-memory buffer, dropped batch after `MaxInsertAttempts`), never over-count.
- **Unavailable dependencies**: Elasticsearch down → search `503`; S3 not configured → document endpoints `503`;
  analytics off → `503`.

## 12. Observability

Details: [observability.md](../../../microservices/KYC/docs/observability.md).

- **Metrics**: `kyc.customers.registered`, `kyc.customers.verified`, `kyc.customers.rejected` (`KycMetrics`, counted
  by `CustomerMetricsHandler` after the commit); the relay's `outbox.messages.{published,failed,dead_lettered}`,
  `outbox.publish.duration`, `outbox.messages.pending`, `outbox.messages.dead_lettered.current`,
  `outbox.oldest_pending.age` (meter `Mehedi.EventBus.Outbox`); ASP.NET Core, HttpClient and runtime instruments.
- **Traces**: one trace from the request through the stored `traceparent` (event metadata), the outbox staging, the
  Kafka publish and the worker's processing (activity source `Mehedi.EventBus`); job attempts under `KYC.BackgroundJobs`.
  `OrphanClientSpanSampler` drops parentless DB/cache/HTTP spans.
- **Logs**: OTLP and console, with trace and span ids; identifiers only, never names, birth dates, addresses or
  rejection reasons.
- **Health**: `/health/live` (no checks); `/health/ready` checks the write database (check named `sql`), the job
  store (`jobs`, API only), and, shared by both hosts through `KYC.Hosting`'s `AddKycReadinessChecks`, the event store
  (`eventstore`), MongoDB (`mongodb`), Kafka (`kafka`, a metadata request) and the cache server (`distcache` or
  `redis`), each with a 5 s timeout. KYC.Worker is a web host only to serve these two endpoints (8080 in the image;
  the compose probe uses `/health/live`).
- **Alerts**: none defined for KYC in `devops/observability/alerts`. The observability doc recommends alerting on
  `outbox.oldest_pending.age` above a minute, `outbox.messages.dead_lettered.current` above zero, a rising
  `outbox.messages.failed` rate and any message on `kyc.customers.dlq` or `kyc.dlq`. A stopped publisher shows as a
  stale `event_subscription_checkpoints.updated_on`.

## 13. Testing

Details: [testing.md](../../../microservices/KYC/docs/testing.md).

| Project | Docker | Covers |
|---|---|---|
| `KYC.Domain.UnitTests` | no | invariants, value objects, transitions idempotent by state, rehydration and `Version` (`CustomerRehydrationTests`), dependency rule |
| `KYC.Application.UnitTests` | no | validators, handlers (save failure, broker outage), cache-aside, pipeline, screening results (idempotency, stale), ownership, idempotency keys, job re-runs |
| `KYC.Infrastructure.UnitTests` | no | projections, event bus wiring, analytics mapping and batching, DI validity, EF model vs both providers' migrations, the event-sourced write side on the in-memory event store and SQLite (`Write/`) |
| `KYC.API.Tests` | no | `KycApiFactory` on the real event-sourced repository over `InMemoryEventStreamStore`: status codes, problem details, OpenAPI, `AuthTests`, `OwnershipTests`, `IdempotencyApiTests`; new endpoint cases go in `CustomersApiTests` |
| `KYC.Infrastructure.IntegrationTests` | yes | `KurrentEventStreamStore` on EventStoreDB, `WriteSideTests` per provider (PostgreSQL and SQL Server), `ScreeningResultsTests`, job store, Mongo, DistCache and Redis, Elasticsearch, ClickHouse |
| `KYC.EndToEndTests` | stack | create and read through the running containers (`KYC_E2E_BASE_URL`) |
| `tests/load/k6` | stack | smoke, load, stress, spike with thresholds |

## 14. Known limitations and open issues

From [review-findings.md](../../../microservices/KYC/docs/review-findings.md#open) and the development to-do:

- **Stale screening results are recognised by time only** (finding 10): two services' clocks are compared, and a
  Screening that lags behind may screen the old name after an update. Suggested fix: a `sourceEventId` (or details
  version) on the customer results.
- **The consumed event id comes from the payload** (finding 12): Mehedi.EventBus 3.2 takes `ConsumeContext.EventId`
  from the body's `eventId`, not the `event-id` header.
- **The search document's `updatedOn`** is the triggering event's time (finding 13), so an older redelivered event
  can move it back.
- **Owner reservation residual risk** (ADR 0006): a registration paused longer than `OwnerReservationGrace` between its
  two appends can find its reservation taken over; EventStoreDB 24.10 has no multi-stream append.
- **No shared transaction** between EventStoreDB and the inbox: correctness relies on idempotency by state.
- The legacy tables `legacy_customers` / `legacy_customer_documents` are still to be dropped by a later migration (both
  providers), once every deployment has imported them.
- Elasticsearch mapping changes need a manual rebuild and alias move (no automated reindex).
- Analytics (ClickHouse) can under-count after a crash or a full buffer.
- The system-design diagrams under `docs/system-design` still show the pre-event-sourcing write path.
