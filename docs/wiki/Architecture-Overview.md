# Architecture Overview

Every service follows the same shape: **Clean Architecture** inside, **events** between services.

## Clean Architecture: dependencies point inward

```mermaid
flowchart TB
    api["API<br/>controllers · problem details · health · composition root"]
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
| Domain | Business rules, the aggregate lifecycle, domain events, its own ports | Reference any package. A test fails the build if it does. |
| Application | Use cases as commands and queries, validation, pipeline behaviors, ports to the outside | Know which database or broker sits behind a port |
| Infrastructure | Implementations of the ports: PostgreSQL or SQL Server, MongoDB, DistCache, EventStoreDB, Kafka, Elasticsearch, ClickHouse | Contain business rules |
| API | HTTP mapping, RFC 9457 errors, health checks, wiring | Contain business rules |

Each infrastructure project exposes a single `Add*InfrastructureServices` extension, so `Program.cs` reads as a
list of the technologies the service uses, and swapping one is a local change.

## Inside a request

Commands and queries go through a pipeline: `LoggingBehavior → ValidationBehavior → handler`. Invalid input never
reaches the domain; it becomes a `400` listing the failing fields. A broken business rule (verifying a customer twice)
is a `DomainException` from the aggregate and becomes a `409`. Expected outcomes such as *not found* travel as
`Result<T>`; exceptions are reserved for programmer and infrastructure errors.

## Between services

Services never share a database. They communicate through **integration events** on Apache Kafka, which carry only
what other services need. See [[Events and Messaging]].

## Data stores and why

| Store | Role |
|---|---|
| PostgreSQL (via PgBouncer) or SQL Server | Source of truth for writes and the outbox; transactions and constraints |
| MongoDB | Denormalized read model shaped like the API response |
| DistCache (default) or Redis | Cache-aside layer in front of MongoDB; both speak the Redis protocol |
| EventStoreDB | Append-only history of every domain event |
| Kafka | Integration events to other services |
| PostgreSQL | Background job queue (`SKIP LOCKED`, `LISTEN/NOTIFY`) |
| Elasticsearch | Typo-tolerant full-text customer search |
| ClickHouse | Analytics: verification funnel, time to verify, daily and demographic breakdowns |

Deep dive: [architecture guide](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/architecture.md) · [decision records](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr)
