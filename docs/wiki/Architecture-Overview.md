# Architecture Overview

- **Clean Architecture** inside every service, **events on Kafka** between them.
- Services share no code and no database; Kafka is the only link, also to the (fake) card gateway and bank in
  Partners. Clients call the APIs over HTTP through the gateway.
- .NET 10 for the business services and the gateway; Go for Audit, Analytics, Realtime and the message sandbox.

Diagrams: [system design](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/system-design/README.md).

## The system

```mermaid
flowchart LR
    clients["Web (Next.js) · Mobile (Flutter)"]
    chabi["Chabi<br/>identity"]
    gw["API Gateway<br/>YARP"]
    rt["Realtime<br/>WebSocket (Go)"]
    kyc[KYC]
    wallet[Wallet]
    scr[Screening]
    pay[Payout]
    par[Partners]
    notif[Notification]
    acc[Accounting]
    audit["Audit (Go)"]
    ana["Analytics (Go)"]
    kafka{{Kafka}}
    clients --> gw
    clients -.-> chabi
    gw --> kyc & wallet & scr & pay & acc & ana & rt
    kyc & wallet & scr & pay & par <--> kafka
    kafka --> notif & acc & audit & ana & rt
```

| Service | Role | Stores | Page |
|---|---|---|---|
| KYC | Customer registration and verification; the reference service | PostgreSQL or SQL Server, EventStoreDB, MongoDB, DistCache/Redis, Elasticsearch, ClickHouse, MinIO | [[KYC Service]] |
| Screening | AML: customer names and transfers | PostgreSQL, Elasticsearch (fed by Debezium) | [[Screening Service]] |
| Wallet | Balances, top-ups, transfer and withdrawal sagas, ledger | PostgreSQL | [[Wallet Service]] |
| Payout | Pays withdrawals to a fake, unreliable bank, asked over Kafka | PostgreSQL | [[Payout Service]] |
| Partners | The fake card gateway and bank (worker only, reached through Kafka) | PostgreSQL | [[Partners Service]] |
| Notification | Emails customers (worker only) | PostgreSQL | [[Notification Service]] |
| Accounting | General ledger built from the events | PostgreSQL | [[Accounting Service]] |
| Gateway | One entry point, edge concerns | none | [[API Gateway]] |
| Audit | Envelope-only trail of every event (Go) | ClickHouse | [[Audit Service]] |
| Analytics | Cross-service business analytics (Go) | ClickHouse | [[Analytics Service]] |
| Realtime | WebSocket push of a user's own events (Go) | none (a compacted topic) | [[Realtime Service]] |

- **Identity** is [Chabi](https://github.com/rabbicse/chabi), outside this repo; the APIs only verify its RS512 JWTs
  ([identity.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/identity.md)).
  Auth is off in Development, Docker and Testing; the `identity` overlay turns it on.
- **Every service owns its data:** one PostgreSQL database and role per service, reached through PgBouncer in
  transaction mode.

## Clean Architecture: dependencies point inward

```mermaid
flowchart TB
    api["API / Worker<br/>controllers · consumers · problem details · health · composition root"]
    infra["Infrastructure<br/>one project per technology"]
    app["Application<br/>use cases · validation · ports"]
    dom["Domain<br/>aggregates · value objects · domain events"]
    api --> infra
    api --> app
    infra --> app
    app --> dom
    infra --> dom
```

| Layer | Owns | Must never |
|---|---|---|
| Domain | Business rules, the aggregate lifecycle, domain events, its own ports | Reference a package (KYC: none at all; the wallet services: `Mehedi.Core.SharedKernel` only). A test fails the build otherwise. |
| Application | Use cases as commands and queries, validation, pipeline behaviors, ports | Know which database or broker sits behind a port |
| Infrastructure | Implementations of the ports | Contain business rules |
| API / Worker | HTTP mapping, RFC 9457 errors, Kafka consumers, health checks, wiring | Contain business rules |

- Each infrastructure project exposes one `Add*InfrastructureServices` extension, so `Program.cs` lists the
  technologies a service uses.
- The C# services share one slim layout: `<S>.slnx`, Domain / Application / Infrastructure / API / Worker, tests,
  `<s>-ci.yml`. Checklist: [[How to add a service]].
- The Go services use their own `go.mod` and `internal/` layout, and join through the event contract alone.

## Inside a request

- Pipeline: `LoggingBehavior → ValidationBehavior → handler` ([Mehedi.Mediator](https://github.com/rabbicse/mehedi.mediator)).
- Invalid input never reaches the domain: a `400` listing the failing fields.
- A broken business rule is a `DomainException` and a `409`.
- Expected outcomes such as *not found* travel as `Result<T>`; exceptions are for programmer and infrastructure errors.
- Creating POSTs take an optional `Idempotency-Key`
  ([idempotency.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/idempotency.md)).

## Between services

- Integration events through a transactional outbox, consumed behind an inbox, dead letters per service. See
  [[Events and Messaging]].
- **Onboarding** is choreography: KYC → Screening → KYC → Wallet → Notification.
- **Transfers and withdrawals** are sagas orchestrated by Wallet: hold, ask Screening or Payout, then capture or
  release (compensation).

## KYC's data stores

| Store | Role |
|---|---|
| PostgreSQL (via PgBouncer) or SQL Server | Source of truth for writes, the outbox and the inbox |
| EventStoreDB | Domain events appended after the commit (`customer-{id}`); not yet the source of truth (see [[Roadmap]]) |
| MongoDB | Denormalized read model shaped like the API response |
| DistCache (default) or Redis | Cache-aside in front of MongoDB; both speak the Redis protocol |
| PostgreSQL (schema `jobs`) | Background job queue (`SKIP LOCKED`, `LISTEN/NOTIFY`) |
| Elasticsearch | Typo-tolerant customer search |
| ClickHouse | KYC's own analytics: verification funnel, time to verify |
| MinIO | Documents and photos, private bucket, presigned URLs |

Deep dive: [KYC architecture](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/architecture.md) ·
[decision records](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/KYC/docs/adr) ·
[wallet design](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md)
