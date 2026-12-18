# KYC Service

Customer registration and verification: the **reference service**, where every pattern in this repository is shown in
full. C# on .NET 10.

- **Code and docs:** [microservices/KYC](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/KYC) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/README.md) ·
  [architecture](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/architecture.md) ·
  [API](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/api.md) ·
  [configuration](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/configuration.md) ·
  [testing](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/testing.md) ·
  [ADRs](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/KYC/docs/adr)
- **Hosts:** `KYC.API` (port 8080 in compose; runs the outbox relay) and `KYC.Worker` (projections and screening results)
- **Patterns:** DDD aggregate, Clean Architecture, CQRS, transactional outbox and inbox, cache-aside, a PostgreSQL job
  queue, presigned uploads

## What it does

- The `Customer` aggregate runs the lifecycle: `Register` → Pending → `Verify` / `Reject`; `UpdateDetails` resets to
  Pending; `Delete` is a soft delete. Every state change raises a domain event. See [[Domain Model]].
- Value objects `PersonName`, `DateOfBirth` and `Address` validate themselves; a broken rule is a `DomainException`
  and a `409`.
- Onboarding is choreography: Screening screens the name and KYC.Worker verifies or rejects on its result.
- Documents and photos go straight between client and MinIO with presigned URLs; KYC keeps metadata only.
- `POST /api/customers/async` queues a job in a purpose-built PostgreSQL job store (`SKIP LOCKED`, `LISTEN/NOTIFY`,
  leases, retries); `GET /api/jobs/{id}` reads it.
- Ownership: a customer is tied to the registering token's `sub`; one customer per user, `GET /api/customers/me`;
  operators need `kyc:read` or `kyc:review`.

## Write path (today)

- A handler builds the aggregate; the unit of work maps its domain events to integration events and stages them with
  `IOutbox`.
- EF Core saves the customer and the `outbox_messages` rows in **one transaction** (PostgreSQL behind PgBouncer by
  default, or SQL Server; `Database:Provider`).
- After the commit, the domain events are appended to **EventStoreDB** (stream `customer-{id}`), best effort. The
  relational tables are the source of truth; nothing reads the stream back yet.
- The relay in KYC.API publishes to `kyc.customers`, keyed by customer id.
- Moving `Customer` to full event sourcing on EventStoreDB is **in progress**: see [[Roadmap]].

## Read path

- KYC.Worker consumes `kyc.customers` (group `kyc-projections`) behind the inbox, reloads the customer's current state
  and updates MongoDB, Elasticsearch and ClickHouse, then invalidates the cache.
- Queries never touch the write database: cache (DistCache by default, or Redis) → MongoDB on a miss.
- Search: `GET /api/customers/search` (Elasticsearch). KYC's own analytics `/api/analytics/*` (ClickHouse database
  `kyc`) is an internal projection, separate from the [[Analytics Service]].
- Reads are eventually consistent (ADR 0005). See [[CQRS and Read Models]].

## Events

- **Produces** on `kyc.customers`: `kyc.customer-created/updated/verified/rejected/deleted.v1` and
  `kyc.customer-document-uploaded.v1`.
- **Consumes** `screening.results` (group `kyc-screening`): cleared → `Verify`, flagged → `Reject`; stale results are
  ignored. Dead letters: `kyc.customers.dlq`, `kyc.dlq`.
- Only `created` and `updated` carry the name; only `verified` carries `ownerId`. See [[Events and Messaging]].

## Build and test

```bash
cd microservices/KYC
dotnet test KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast, no Docker
dotnet test tests/KYC.Infrastructure.IntegrationTests                 # Testcontainers
```
