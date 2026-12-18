# KYC Service

A customer-registration ("Know Your Customer") microservice built with **.NET 10**, **ASP.NET Core**, and
the patterns that make large systems maintainable:

- **Domain-Driven Design** — an aggregate (`Customer`) that enforces its own rules, plus value objects and domain events
- **Clean Architecture** — dependencies point inward: `API → Infrastructure → Application → Domain`
- **CQRS** — writes append to the customer's event stream, reads come from MongoDB, joined by integration events
- **Event-driven architecture** — domain events inside the service, integration events (Kafka) to other services
- **Event sourcing** — each customer is a stream in EventStoreDB, the source of truth; appends use the expected revision ([ADR 0006](docs/adr/0006-event-sourced-customer.md))
- **Distributed caching** ([DistCache](https://github.com/rabbicse/distcache) by default, or Redis; `Cache:Provider`) and **background jobs** (a purpose-built PostgreSQL queue: `SKIP LOCKED` claims, `LISTEN/NOTIFY`, leases, retries)

```mermaid
flowchart LR
    client([Client]) -->|POST /api/customers| api[KYC.API]
    client -->|GET /api/customers| api
    api -->|Mehedi.Mediator| app[Application<br/>handlers · validation]
    app --> domain[Domain<br/>Customer aggregate]
    app -->|append, expected revision| es[(EventStoreDB<br/>customer-id streams)]
    es -.->|subscription: outbox row + checkpoint| sql[(PostgreSQL / SQL Server)]
    sql -.->|outbox relay| kafka{{Kafka<br/>kyc.customers}}
    kafka -->|inbox| worker[KYC.Worker]
    worker -->|project current state| mongo[(MongoDB<br/>read model)]
    worker -.-> search[(Elasticsearch)]
    worker -.->|invalidate| cache
    screening{{Kafka<br/>screening.results}} -->|inbox| worker
    worker -->|rebuild; verify / reject appended| es
    app -->|cache-aside reads| cache[(DistCache)]
    cache -.-> mongo
    api -->|background jobs| jobs[(PostgreSQL<br/>job store)]
```

## Quick start

You need [Docker](https://docs.docker.com/get-docker/) with Compose v2. Nothing else — the SDK runs inside the build container.

```bash
# from the repository root
cp devops/.env.example devops/.env    # then replace every CHANGE_ME value
devops/scripts/up.sh all              # API on http://localhost:8080   (Windows: .\devops\scripts\up.ps1 all)
```

The Compose files live in [`devops/`](../../devops): a base file plus overlays for the write store
(PostgreSQL + PgBouncer by default, or SQL Server), Elasticsearch, ClickHouse, observability and k6.
[`devops/README.md`](../../devops/README.md) has every combination, the port table and troubleshooting.

Register a customer and read it back:

```bash
curl -i -X POST http://localhost:8080/api/customers \
  -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1990-05-17",
       "customerAddress":{"street":"12 St James Square","city":"London","country":"United Kingdom","zipCode":"SW1Y 4JH"}}'
# HTTP/1.1 201 Created
# Location: http://localhost:8080/api/Customers/3f2c9d0e-...
# {"id":"3f2c9d0e-..."}

curl http://localhost:8080/api/customers/3f2c9d0e-...
curl "http://localhost:8080/api/customers?page=1&pageSize=20"   # paged: pageSize 1..100, default 20
```

More examples (validation errors, background jobs, health checks) are in [`docs/api.md`](docs/api.md) and in the
runnable [`KYC.API.http`](src/Presentation/KYC.API/KYC.API.http) file.

## Documentation

| Document | What's in it |
|---|---|
| [Getting started](docs/getting-started.md) | Run with Docker, run from the IDE, user-secrets, EF migrations, troubleshooting |
| [Architecture](docs/architecture.md) | Layers, the write and read flows, events, consistency trade-offs, data stores |
| [API reference](docs/api.md) | Every endpoint with request/response examples and the error format |
| [Configuration](docs/configuration.md) | Every setting, environment-variable mapping, secrets handling |
| [Observability](docs/observability.md) | Traces, metrics (including the stuck-onboarding gauges `kyc.customers.pending.*` behind the alert `CustomersStuckPending`), logs |
| [Testing](docs/testing.md) | The test pyramid, how to run each kind, how to write new tests, load testing |
| [Code review findings](docs/review-findings.md) | What the review found, what was fixed, what is still open |
| [Upgrading to .NET 10](docs/upgrading-to-net10.md) | What changed, breaking changes, migration checklist |
| [Architecture decisions](docs/adr) | Short records of the key decisions and why |

## Repository layout

```text
KYC/
├── src/
│   ├── Core/KYC.Domain/                         Customer aggregate, Address value object, domain events (no dependencies)
│   ├── Application/KYC.Application/             Commands, queries, handlers, validators, pipeline behaviors
│   ├── Infrastructures/
│   │   ├── KYC.Write.Infrastructure/            Event-sourced write side (repository, unit of work, publisher, legacy import); DbContext with the idempotency, checkpoint, outbox and inbox tables
│   │   ├── KYC.Write.Postgres.Infrastructure/   PostgreSQL provider + migrations (default)
│   │   ├── KYC.Write.MsSql.Infrastructure/      SQL Server provider + migrations
│   │   ├── KYC.Read.Mongo.Infrastructure/       MongoDB read model and its projection (run by KYC.Worker)
│   │   ├── KYC.EventDriven.Infrastructure/      Event bus on Kafka (Mehedi.EventBus 3.0) and the outbox settings
│   │   ├── KYC.Cache.Infrastructure/           ICacheService (cache-aside), shared by both cache providers
│   │   ├── KYC.Cache.DistCache.Infrastructure/ DistCache provider (default)
│   │   ├── KYC.Cache.Redis.Infrastructure/     Redis provider (Cache:Provider=Redis)
│   │   └── KYC.EventStore.EventStoreDB.Infrastructure/   The customers' streams on EventStoreDB (KurrentDB.Client)
│   └── Presentation/
│       ├── KYC.API/                             Controllers, error handling, health checks, Program.cs; runs the event publisher and the outbox relay
│       ├── KYC.Worker/                          Consumes kyc.customers (updates every read model) and screening.results (verifies / rejects) through the inbox
│       └── KYC.Hosting/                         Composition shared by both hosts (write database, cache server)
├── tests/
│   ├── KYC.Domain.UnitTests/                    Aggregate and value-object rules
│   ├── KYC.Application.UnitTests/               Handlers, validators, pipeline behavior (mocked ports)
│   ├── KYC.Infrastructure.UnitTests/            Projections, event bus wiring, DI validation, EF model vs migrations
│   ├── KYC.Infrastructure.IntegrationTests/     Real PostgreSQL, SQL Server, MongoDB, DistCache, Redis, Elasticsearch, ClickHouse in Docker (Testcontainers)
│   ├── KYC.API.Tests/                           The real HTTP pipeline, in memory, no Docker
│   ├── KYC.EndToEndTests/                       Black-box tests against the running compose stack
│   └── load/k6/customers.js                     k6 load test (smoke / load / stress / spike)
├── docs/                                        You are here
├── Dockerfile                                   Images for the API and (target worker) KYC.Worker (compose files: ../../devops/compose)
└── Directory.Build.props · Directory.Packages.props · global.json · KYC.slnx
```

## Common commands

```bash
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests
dotnet test  tests/KYC.Infrastructure.IntegrationTests                  # needs Docker
../../devops/scripts/up.sh all && KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # load test (smoke)
```

## Security note

Earlier revisions of this repository committed development passwords in `appsettings.*.json`. They are removed
from the current files but remain in git history — **treat them as compromised and rotate them** wherever they
were ever used. Secrets now come from `devops/.env` (git-ignored), user-secrets, or environment variables; see
[`docs/configuration.md`](docs/configuration.md).
