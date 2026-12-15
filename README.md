<p align="center">
  <img src="assets/banner.svg" alt="DDD · Clean Architecture · Microservices on .NET 10" width="100%">
</p>

<p align="center">
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml/badge.svg?branch=master" alt="KYC CI"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white" alt="C# 14">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices?color=blue" alt="License"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/stargazers"><img src="https://img.shields.io/github/stars/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices?style=flat&logo=github" alt="GitHub stars"></a>
  <img src="https://img.shields.io/badge/PRs-welcome-brightgreen" alt="PRs welcome">
</p>

<p align="center">
  <b>A production-style reference for building microservices the way large systems are actually built:<br>
  Domain-Driven Design, Clean Architecture, CQRS, Event Sourcing and Event-Driven integration, on ASP.NET Core 10.</b>
</p>

<p align="center">
  <a href="#-quick-start">Quick start</a> ·
  <a href="#-architecture">Architecture</a> ·
  <a href="#-services">Services</a> ·
  <a href="#-documentation">Documentation</a> ·
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/wiki">Wiki</a> ·
  <a href="#-roadmap">Roadmap</a>
</p>

---

## Why this project?

Most DDD samples stop at a to-do list with a repository pattern. This one goes further: a real business workflow
(customer **Know Your Customer** verification) implemented end to end, with the infrastructure, tests and
operational concerns a production team would expect.

The services around it build a small **digital wallet**, a business that must by law verify its customers (KYC), screen
people and payments (AML) and tell customers what happened to their money (notifications): sign up, get screened, top
up, send money to another customer and withdraw to a bank. See the [wallet storyline](docs/wallet/README.md).

- **A rich domain model.** The `Customer` aggregate owns the KYC lifecycle (Pending → Verified / Rejected), guards
  its own invariants with self-validating value objects, and raises a domain event for every state change.
  The domain project has **zero package dependencies**, and a test fails the build if that ever changes.
- **CQRS with separate stores.** Writes go through EF Core to PostgreSQL (behind PgBouncer) or SQL Server, chosen by
  one setting. Reads are served from a MongoDB read model behind a cache-aside layer on [DistCache](https://github.com/rabbicse/distcache), a Redis-protocol cache written in Go (Redis stays available with one setting).
- **Reliable integration events.** A transactional outbox stores every integration event in the same transaction as
  the aggregate; a relay delivers it to Apache Kafka in order, with retries. Every domain event is also appended to
  EventStoreDB.
- **Search, analytics and async jobs.** Typo-tolerant full-text search on Elasticsearch, a verification funnel on
  ClickHouse, and a purpose-built PostgreSQL job queue (`SKIP LOCKED`, `LISTEN/NOTIFY`, idempotency keys).
- **Observable by default.** OpenTelemetry traces, metrics and logs flow to Jaeger, Prometheus, Loki and Grafana, and a
  trace follows an event from the HTTP request through the outbox to Kafka.
- **Clean Architecture you can verify.** Dependencies point inward
  (`API → Infrastructure → Application → Domain`), one infrastructure project per technology, each wired by a
  single `Add*InfrastructureServices` extension.
- **A complete test pyramid.** Unit tests, in-memory API tests, Testcontainers integration tests against real
  databases, black-box end-to-end tests and k6 load tests, all running in CI.
- **Runs with one command.** `devops/scripts/up.sh all` starts the API and every dependency, layered from small
  Compose files you can mix and match.

## 🚀 Quick start

All you need is [Docker](https://docs.docker.com/get-docker/) with Compose v2. The .NET SDK runs inside the build container.

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env     # replace every CHANGE_ME value
devops/scripts/up.sh all               # Windows: .\devops\scripts\up.ps1 all   · API on http://localhost:8080
```

`up.sh` returns once every container is healthy. Want less? `up.sh` alone starts the core (PostgreSQL, MongoDB, DistCache,
Kafka, EventStoreDB); add `search`, `analytics`, `observability`, `mssql` or `redis` as you need them
(see [devops/README.md](devops/README.md)).

Register a customer, then walk it through the KYC lifecycle:

```bash
curl -i -X POST http://localhost:8080/api/customers \
  -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1990-05-17",
       "customerAddress":{"street":"12 St James Square","city":"London","country":"United Kingdom","zipCode":"SW1Y 4JH"}}'
# HTTP/1.1 201 Created   {"id":"3f2c9d0e-..."}

curl -X POST http://localhost:8080/api/customers/3f2c9d0e-.../verify     # 204, status is now Verified
curl http://localhost:8080/api/customers/3f2c9d0e-...                    # served from MongoDB via the DistCache cache
curl "http://localhost:8080/api/customers/search?q=lovelase"             # typo-tolerant search finds Ada
curl http://localhost:8080/api/analytics/funnel                          # registrations → verified, from ClickHouse
```

| Once it is up | Where |
|---|---|
| REST API · OpenAPI document | http://localhost:8080 · http://localhost:8080/openapi/v1.json |
| Health (liveness / readiness) | http://localhost:8080/health/live · http://localhost:8080/health/ready |
| Grafana · Jaeger · Prometheus | http://localhost:13000 · http://localhost:16686 · http://localhost:19090 |
| EventStoreDB UI | http://localhost:12113 |

Host ports are deliberately non-default so the stack runs next to locally installed databases. Prefer to debug from
your IDE? [Getting started](microservices/KYC/docs/getting-started.md) shows how to run the API locally with only the
dependencies in Docker.

## 🛠 Developer workflow

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Run from `microservices/KYC`:

```bash
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests, no Docker
dotnet test  tests/KYC.Infrastructure.IntegrationTests                  # real databases via Testcontainers
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests   # against the running stack
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6    # k6 smoke (K6_SCENARIO=load|stress|spike)
```

## 🧭 Architecture

```mermaid
flowchart LR
    client([Client]) -->|REST| api[KYC.API]
    api -->|commands / queries| app[Application<br/>use cases · validation]
    app --> domain[Domain<br/>Customer aggregate]

    subgraph write [Write side]
        pg[(PostgreSQL / SQL Server<br/>+ outbox)]
    end
    subgraph read [Read side]
        cache[(DistCache cache)]
        mongo[(MongoDB read model)]
        es[(Elasticsearch)]
    end

    app -->|EF Core| pg
    pg -. domain events .-> mongo
    pg -. domain events .-> es
    pg -. domain events .-> esdb[(EventStoreDB)]
    app -->|cache-aside| cache
    cache -.->|miss| mongo
    pg -->|outbox relay| kafka{{Apache Kafka}}
    kafka --> other([Other services])
    api -->|analytics| ch[(ClickHouse)]
    api -->|async jobs| jobs[(PostgreSQL job queue)]
```

```text
devops/                            Compose files (base + overlays), env template, Postgres/PgBouncer, observability, scripts
microservices/KYC/src
├── Core/KYC.Domain                Aggregate, value objects, domain events. No dependencies.
├── Application/KYC.Application    Commands, queries, handlers, validators, pipeline behaviors
├── Infrastructures/               One project per technology: Write (+Postgres, +MsSql), Read.Mongo, Cache (DistCache, Redis),
│                                  EventStore.EventStoreDB, EventDriven (outbox → Kafka), BackgroundJobs,
│                                  Search.Elasticsearch, Analytics.ClickHouse, Observability
└── Presentation/KYC.API           Controllers, RFC 9457 problem details, health checks, composition root
```

Read the full story, including the consistency trade-offs, in the
[architecture guide](microservices/KYC/docs/architecture.md) and the [decision records](microservices/KYC/docs/adr).

## 🧩 Services

| Service | Status | What it does |
|---|---|---|
| [**KYC**](microservices/KYC) | ✅ Complete, tested, in CI | Customer registration and verification: the reference implementation of every pattern in this repo |
| **Screening** (AML) | 🗺 Planned | Screens customers and transfers against a fake sanctions list; KYC verifies or rejects from the result |
| **Wallet** | 🗺 Planned | Wallets for verified customers: top-up, P2P transfer and withdrawal as orchestrated sagas over a double-entry ledger |
| **Payout** | 🗺 Planned | Pays withdrawals out through a fake bank that fails 1 call in 5: retries, backoff, compensation |
| **Notification** | 🗺 Planned | Emails customers about their money; idempotent inbox, retries, dead-letter topic |
| [**Identity**](microservices/Identity) | 🗺 Planned | Authentication and authorization backed by [Chabi](https://github.com/rabbicse/chabi), a lightweight identity server written in Go |

## ⚙️ Tech stack

- **Platform:** .NET 10, ASP.NET Core 10, C#, central package management, `.slnx` solutions
- **Application:** MediatR pipeline, FluentValidation, `Result<T>`, RFC 9457 problem details, `TimeProvider`
- **Persistence:** EF Core 10 on PostgreSQL + PgBouncer or SQL Server (write), MongoDB (read), DistCache or Redis (cache), EventStoreDB (event store)
- **Search and analytics:** Elasticsearch, ClickHouse
- **Messaging and jobs:** Apache Kafka with a transactional outbox, a PostgreSQL job queue
- **Observability:** OpenTelemetry, Jaeger, Prometheus, Loki, Grafana
- **Quality:** xUnit, NSubstitute, Testcontainers, k6, GitHub Actions, Dependabot
- **Delivery:** Docker multi-stage builds, layered Docker Compose files, health checks

## 📦 Built on Mehedi.* packages

The cross-cutting building blocks are maintained as separate open-source NuGet packages, so other projects can reuse them.
These are the ones this repository depends on:

- [![Mehedi.Core.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Core.SharedKernel?label=Mehedi.Core.SharedKernel&color=512BD4)](https://www.nuget.org/packages/Mehedi.Core.SharedKernel)
  DDD building blocks and query-side repository ports. [Source](https://github.com/rabbicse/mehedi.core.sharedkernel)
- [![Mehedi.Application.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Application.SharedKernel?label=Mehedi.Application.SharedKernel&color=512BD4)](https://www.nuget.org/packages/Mehedi.Application.SharedKernel)
  Application-layer primitives such as `Result<T>`. [Source](https://github.com/rabbicse/mehedi.application.sharedkernel)
- [![Mehedi.EventBus.Abstractions](https://img.shields.io/nuget/v/Mehedi.EventBus.Abstractions?label=Mehedi.EventBus.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions)
  [![Mehedi.EventBus.Kafka](https://img.shields.io/nuget/v/Mehedi.EventBus.Kafka?label=Mehedi.EventBus.Kafka&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Kafka)
  Broker-agnostic event bus and its Kafka implementation, for the wallet services. [Source](https://github.com/rabbicse/mehedi.eventbus.kafka)
- [![Mehedi.Write.RDBMS.Infrastructure.Abstractions](https://img.shields.io/nuget/v/Mehedi.Write.RDBMS.Infrastructure.Abstractions?label=Mehedi.Write.RDBMS.Infrastructure.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.Write.RDBMS.Infrastructure.Abstractions)
  Write-side EF Core base classes, for the wallet services. [Source](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions)

**Coming next:** [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator), a small, fast in-process
mediator, will replace MediatR across the services.

## 📚 Documentation

| | |
|---|---|
| [Getting started](microservices/KYC/docs/getting-started.md) | Docker or IDE setup, user-secrets, EF migrations, troubleshooting |
| [DevOps](devops/README.md) | Compose overlays, ports, environment variables, running the API on the host |
| [Architecture](microservices/KYC/docs/architecture.md) | Layers, domain model, write and read flows, outbox, jobs, search, analytics, consistency |
| [API reference](microservices/KYC/docs/api.md) | Every endpoint with request and response examples |
| [Configuration](microservices/KYC/docs/configuration.md) | Every setting, environment variables, secrets handling |
| [Observability](microservices/KYC/docs/observability.md) | Traces, metrics, logs and the Grafana dashboards |
| [Testing](microservices/KYC/docs/testing.md) | The test pyramid and how to run and write each kind of test |
| [Decision records](microservices/KYC/docs/adr) | Why the key design decisions were made |
| [Review findings](microservices/KYC/docs/review-findings.md) | Known issues: what was fixed and what is still open |
| [Digital wallet](docs/wallet/README.md) | The showcase storyline: services, core cases, sagas, events and diagrams |
| [Project wiki](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/wiki) | Concept guides, design walkthroughs, FAQ and roadmap |

## 🗺 Roadmap

- [x] KYC service: rich domain model, CQRS, event store, Kafka integration events
- [x] Full test pyramid and CI: unit, API, integration, end-to-end and load tests
- [x] .NET 10 with central package management
- [x] Transactional outbox for reliable, ordered integration events
- [x] PostgreSQL write side behind PgBouncer, alongside SQL Server
- [x] PostgreSQL-backed background job queue replacing Hangfire
- [x] Elasticsearch full-text customer search
- [x] ClickHouse analytics for the verification funnel
- [x] OpenTelemetry traces, metrics and logs with a Grafana stack
- [x] A root `devops/` folder with composable Docker Compose files
- [ ] Drive the read-model and search projections from the outbox
- [ ] Migrate from MediatR to Mehedi.Mediator
- [ ] [Digital wallet](docs/wallet/README.md): event contract and a KYC inbox
- [ ] Wallet service: wallets for verified customers, top-up
- [ ] Notification service: inbox, retries, dead-letter topic
- [ ] Screening (AML) service and the P2P transfer saga
- [ ] Payout service and the withdrawal saga with compensation
- [ ] A storyline E2E test of all six core cases
- [ ] Identity via Chabi and an API gateway (YARP)

## 🤝 Contributing

Issues and pull requests are welcome. Please open an issue first for larger changes, keep the domain free of
infrastructure concerns, and add tests at the right level of the pyramid (see [Testing](microservices/KYC/docs/testing.md)).
If this project helped you, consider giving it a ⭐.

## 📖 Further reading

- [CQRS](https://martinfowler.com/bliki/CQRS.html) by Martin Fowler
- [eShop](https://github.com/dotnet/eShop), the .NET reference application
- [Clean Architecture Solution Template](https://github.com/jasontaylordev/CleanArchitecture) by Jason Taylor
- [ASP.NET Core CQRS, Event Sourcing and Clean Architecture](https://github.com/jeangatto/ASP.NET-Core-Clean-Architecture-CQRS-Event-Sourcing) by Jean Gatto
- [CodeOpinion](https://www.youtube.com/@CodeOpinion) and [Milan Jovanović](https://www.youtube.com/@MilanJovanovicTech) on YouTube

## 📄 License

Released under the [GNU GPL v3.0](LICENSE). Created and maintained by [Md Mehedi Hasan](https://github.com/rabbicse).
