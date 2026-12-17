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
  <a href="#-system-design">System design</a> ·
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
  the aggregate; a relay delivers it to Apache Kafka in order, with retries. Workers consume them through an idempotent
  inbox, with retries and a dead-letter topic. Every domain event is also appended to EventStoreDB.
- **Search, analytics and async jobs.** Typo-tolerant full-text search on Elasticsearch, a verification funnel on
  ClickHouse, and a purpose-built PostgreSQL job queue (`SKIP LOCKED`, `LISTEN/NOTIFY`, idempotency keys).
- **An audit trail in Go.** A Go service records every event on Kafka in append-only ClickHouse, keeping the envelope
  and never the payload.
- **Business analytics in Go.** Another Go service turns every integration event into ClickHouse facts (never the
  name) and rolls them up per day with refreshable materialized views: volumes, transfer outcomes, the KYC funnel and
  payout success, on a JSON API and a Grafana dashboard.
- **Object storage for documents.** MinIO (S3 API) holds identity documents and photos behind presigned URLs.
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
devops/scripts/up.sh all               # Windows: .\devops\scripts\up.ps1 all   · web client on http://localhost:13080
```

`up.sh` returns once every container is healthy. `all` runs KYC, Wallet, Screening, Payout, Notification, the audit
trail, analytics, the message sandbox, the web client and observability; add `identity` (`up.sh all identity`) to turn on Chabi
sign-in. Want less? `up.sh` alone starts KYC and its core (PostgreSQL, MongoDB, DistCache, Kafka, EventStoreDB); add
`wallet`, `screening`, `payout`, `notification`, `web`, `search`, `analytics`, `audit`, `minio`, `observability`,
`mssql` or `redis` as you need them (see [devops/README.md](devops/README.md)).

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
| Web client | http://localhost:13080 |
| KYC API · OpenAPI document | http://localhost:8080 · http://localhost:8080/openapi/v1.json |
| Wallet · Screening · Payout APIs | http://localhost:18081 · http://localhost:18082 · http://localhost:18083 |
| Message sandbox (the customers' emails) | http://localhost:18099 |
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

The [storyline E2E test](tests/Storyline.EndToEndTests/README.md) runs all six wallet cases against the running stack,
from the repository root: `STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests`.

## 🧭 System design

The whole system in one picture: what is built today and what the wallet adds. Each service owns its data, and
**Kafka is the only link between services**; no service calls another over HTTP. Topics, keys and payloads are fixed in
the [event contract](docs/events.md).
The diagrams are [Archify](docs/diagrams) sources (`*.json`); open the matching `*.html` locally for the
interactive version with notes.

<p align="center">
  <a href="docs/diagrams/system-design.svg"><img src="docs/diagrams/system-design.svg" alt="System design: clients call KYC and Wallet over REST; each service writes state and outbox in one transaction; the outbox relay publishes to Kafka; KYC.Worker, Screening, Payout, Notification and Audit consume" width="100%"></a>
</p>

### The building blocks

Every service is built from the same small set of patterns. KYC implements all of them; the new services reuse the
ones their cases need.

| Concern | How it is done | Why |
|---|---|---|
| **Layers** | Clean Architecture: `API → Infrastructure → Application → Domain`; the Domain has no package dependencies (a test enforces it) | Business rules stay testable and independent of frameworks |
| **Domain** | One aggregate per consistency boundary guards its invariants and raises a domain event for every change | Validity is decided in one place |
| **Commands and queries (CQRS)** | [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator) pipeline `Logging → Validation → handler`. Commands write through EF Core; queries never touch the write database | Each side is shaped and scaled for its own job |
| **Write store** | PostgreSQL behind PgBouncer (transaction pooling), one database per service; SQL Server as a drop-in alternative for KYC | Transactions and constraints; many short connections stay cheap |
| **Outbox** | Integration events are written to `outbox_messages` **in the same transaction** as the aggregate. A relay with leases and backoff publishes them to Kafka, in order per aggregate | A committed change is never lost; a rolled-back one is never announced |
| **Kafka** | One topic per producing area (`kyc.customers`, `wallet.events`, …), keyed by aggregate id. Versioned event names (`kyc.customer-verified.v1`) and the headers `event-name`, `event-id`, `occurred-on`, `traceparent` | Per-aggregate ordering; consumers scale by partition; one trace across services |
| **Workers as consumers** | Each service has a `Worker` host next to its API (same image, another target). Workers consume topics, update read models and run saga steps. Scale them by adding replicas, up to the partition count | Requests stay fast; background work scales on its own |
| **Inbox** | A consumer records each handled `event-id` in `inbox_messages` in the same transaction as its own change, and skips one it has seen | At-least-once delivery becomes exactly-once in effect |
| **Retries and dead letters** | A failing message is retried with backoff, then moved to a dead-letter topic (`kyc.customers.dlq`, `notification.dlq`, …) with the error in `dlq-*` headers; the offset is committed only after success or dead-lettering | Nothing is silently skipped, and one bad message never blocks a partition |
| **Read models** | Workers project events into MongoDB (API-shaped documents), Elasticsearch (search) and ClickHouse (analytics). They load the aggregate's current state, so replays and reordering converge | Fast reads without joins; projections can be rebuilt from history |
| **Caching** | Cache-aside on DistCache (a Redis-protocol cache written in Go) or Redis; workers invalidate keys after projecting | Hot reads skip the database |
| **Async jobs** | A PostgreSQL job queue: `FOR UPDATE SKIP LOCKED` claims, `LISTEN/NOTIFY` wake-ups, leases, retries with backoff, idempotency keys. `202 Accepted` plus a status endpoint | Long work leaves the request path without adding a new broker |
| **Idempotent APIs** | Money-moving endpoints take an `Idempotency-Key`; replaying it returns the first result | Clients can retry safely after a timeout |
| **Sagas** | Choreography for onboarding (each service reacts to the previous event); orchestration in Wallet for transfers and withdrawals, with holds and compensation | Money has one owner who knows the state and how to undo it |
| **Documents and photos** | MinIO (S3 API) in a private bucket per service. The API hands out short-lived presigned URLs, so files go straight between the client and storage; only metadata and object keys live in the database | Large files stay out of the database and the API |
| **Event history and audit** | KYC appends every domain event to EventStoreDB. The Audit service (Go) records every event's envelope (never the payload) in append-only ClickHouse | Replay inside a service; a tamper-resistant trail across services |
| **Observability** | OpenTelemetry traces, metrics and logs to Jaeger, Prometheus, Loki and Grafana; the trace context rides along in Kafka headers and job rows | One trace follows a request through the outbox, Kafka, workers and jobs |

### A write, end to end

<p align="center">
  <a href="docs/diagrams/write-path.svg"><img src="docs/diagrams/write-path.svg" alt="A write end to end: command, one transaction with the outbox, relay to Kafka, worker inbox check, projection" width="100%"></a>
</p>

Reads are cache-aside: cache → on a miss the read model → fill the cache. A read can lag a write by the relay's poll
interval plus the projection (well under a second locally), which is why commands return the new id instead of
expecting the client to read it back.

### Async jobs

Long work leaves the request path through a PostgreSQL job queue, not a second broker:

<p align="center">
  <a href="docs/diagrams/async-jobs.svg"><img src="docs/diagrams/async-jobs.svg" alt="Async jobs: enqueue with NOTIFY, worker claims with SKIP LOCKED under a lease, retries with backoff, client polls the job state" width="100%"></a>
</p>

### Documents and photos (MinIO)

Identity documents, selfies and proof of address are files, not rows. They go to MinIO through presigned URLs:

<p align="center">
  <a href="docs/diagrams/document-upload.svg"><img src="docs/diagrams/document-upload.svg" alt="Document upload: the API records a pending document and returns a presigned PUT URL; the client uploads to MinIO directly, then confirms; the API checks the object and records it with an outbox event" width="100%"></a>
</p>

The bucket is private, each service gets its own access key limited to its bucket, incomplete uploads expire after a
day, and versioning keeps an overwritten file recoverable. The compose overlay `minio` runs the storage.

### Delivery guarantees

| Step | Guarantee | On failure |
|---|---|---|
| Command → write DB | ACID, one transaction with the outbox | The request fails; nothing is announced |
| Outbox → Kafka | At least once, ordered per aggregate | Retried with backoff; a broker outage only delays events |
| Kafka → worker | At least once; the inbox makes the effect exactly once | Retried, then dead-lettered; the partition moves on |
| Job queue | At least once; idempotency key per kind | Retried with backoff; permanent errors fail the job at once |
| Cross-service flow | Eventually consistent; saga state lives in the orchestrator's database | Compensation (release the hold), never a distributed transaction |

### Inside a service

```text
devops/                            Compose files (base + overlays), env template, Postgres/PgBouncer, MinIO, observability, scripts
microservices/KYC/src
├── Core/KYC.Domain                Aggregate, value objects, domain events. No dependencies.
├── Application/KYC.Application    Commands, queries, handlers, validators, pipeline behaviors, job and projection handlers
├── Infrastructures/               One project per technology: Write (+Postgres, +MsSql), Read.Mongo, Cache (DistCache, Redis),
│                                  EventStore.EventStoreDB, EventDriven (outbox → Kafka), BackgroundJobs,
│                                  Search.Elasticsearch, Analytics.ClickHouse, Observability
└── Presentation/                  KYC.API (controllers, problem details, health, composition root) and KYC.Worker (consumers)
```

The full story, including the consistency trade-offs, is in KYC's
[architecture guide](microservices/KYC/docs/architecture.md) and [decision records](microservices/KYC/docs/adr); the
cross-service flows are in the [wallet design](docs/wallet/README.md).

## 🧩 Services

| Service | Status | What it does |
|---|---|---|
| [**KYC**](microservices/KYC) | ✅ Complete, tested, in CI | Customer registration and verification: the reference implementation of every pattern in this repo |
| [**Audit**](microservices/Audit) | ✅ Complete, tested, in CI | Written in Go: an append-only trail of every event on Kafka, stored in ClickHouse, with a read API |
| [**Analytics**](microservices/Analytics) | ✅ Complete, tested, in CI | Written in Go: business analytics across every service from the integration events (not CDC), facts and daily aggregates in ClickHouse, a read API and the Grafana dashboard *Wallet business* |
| [**Screening**](microservices/Screening) (AML) | ✅ Core cases, tested, in CI | Screens customers and transfers against a fictional sanctions list; KYC verifies or rejects from the result |
| [**Wallet**](microservices/Wallet) | ✅ Core cases, tested, in CI | Wallets for verified customers: top-up, P2P transfer and withdrawal as orchestrated sagas over a double-entry ledger. Each customer reaches only their own wallet (token `sub`) |
| [**Payout**](microservices/Payout) | ✅ Core cases, tested, in CI | Pays withdrawals out through a fake bank that fails 1 call in 5: retries, backoff, compensation |
| [**Notification**](microservices/Notification) | ✅ Core cases, tested, in CI | Emails customers about their money (to the message sandbox in compose); idempotent inbox, retries, dead-letter topic |
| [**Identity**](docs/identity.md) ([Chabi](https://github.com/rabbicse/chabi)) | 🔌 Compose overlay `identity` | The identity provider, a Go identity server: users, sessions, roles; issues RS512 JWTs that the APIs verify locally |
| [**Message sandbox**](tools/message-sandbox) | 🧪 Dev tool, in CI | Written in Go: a fake email (SMTP) and SMS provider with an inbox page and a JSON API, so you can read what Notification sent |

### Web client

[`clients/web`](clients/web) is a Next.js app (App Router, TypeScript, Tailwind) that walks the six core cases end to
end: register with KYC and upload documents, wait for screening, watch the wallet open, top up, send money, withdraw,
and read the emails in the message sandbox. It calls the services through its own server-side proxy
(`/backend/{kyc,wallet,sandbox}`), so the browser needs no CORS. `AUTH_MODE=none` (default) uses demo customers;
`AUTH_MODE=chabi` signs in through Chabi. Compose overlay `web`, on <http://localhost:13080>. Lint, typecheck, tests and
build run in `web-ci.yml`.

### Mobile client

[`clients/mobile`](clients/mobile) is a Flutter app (Android and iOS; Riverpod, `package:http`) with the customer's
side of the same flows: sign-up, KYC with camera uploads, wallet, top-up, transfer, withdrawal and the inbox. Base URLs
and `AUTH_MODE` / `CLIENT_ID` are `--dart-define`s; `flutter analyze`, `flutter test` (no backend needed) and an Android
debug build run in `mobile-ci.yml`. The iOS build has not been tried yet (it needs a Mac).

## ⚙️ Tech stack

- **Platform:** .NET 10, ASP.NET Core 10, C#, central package management, `.slnx` solutions
- **Application:** Mehedi.Mediator pipeline, FluentValidation, `Result<T>`, RFC 9457 problem details, `TimeProvider`
- **Persistence:** EF Core 10 on PostgreSQL + PgBouncer or SQL Server (write), MongoDB (read), DistCache or Redis (cache), EventStoreDB (event store), MinIO (documents and photos)
- **Search and analytics:** Elasticsearch, ClickHouse
- **Messaging and jobs:** Apache Kafka with a transactional outbox and an idempotent inbox, worker hosts as consumers, a PostgreSQL job queue
- **Go:** the Audit and Analytics services (franz-go, clickhouse-go, OpenTelemetry) and the message sandbox
- **Clients:** Next.js (React, TypeScript, Tailwind) and Flutter (Riverpod)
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
- [![Mehedi.Mediator](https://img.shields.io/nuget/v/Mehedi.Mediator?label=Mehedi.Mediator&color=512BD4)](https://www.nuget.org/packages/Mehedi.Mediator)
  A small, fast in-process mediator with pipeline behaviors; it replaced MediatR.
- [![Mehedi.EventBus.Abstractions](https://img.shields.io/nuget/v/Mehedi.EventBus.Abstractions?label=Mehedi.EventBus.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions)
  [![Mehedi.EventBus.Kafka](https://img.shields.io/nuget/v/Mehedi.EventBus.Kafka?label=Mehedi.EventBus.Kafka&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Kafka)
  Broker-agnostic event bus and its Kafka implementation. [Source](https://github.com/rabbicse/mehedi.eventbus.kafka)
- [![Mehedi.EventBus.Outbox](https://img.shields.io/nuget/v/Mehedi.EventBus.Outbox?label=Mehedi.EventBus.Outbox&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Outbox)
  Transactional outbox, relay and inbox on EF Core. [Source](https://github.com/rabbicse/mehedi.eventbus.outbox)
- [![Mehedi.Write.RDBMS.Infrastructure.Abstractions](https://img.shields.io/nuget/v/Mehedi.Write.RDBMS.Infrastructure.Abstractions?label=Mehedi.Write.RDBMS.Infrastructure.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.Write.RDBMS.Infrastructure.Abstractions)
  Write-side EF Core base classes, for the wallet services. [Source](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions)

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
| [Event contract](docs/events.md) | Every topic, key, event, payload field, header and dead-letter topic |
| [Identity](docs/identity.md) | Chabi as identity provider: token flow, roles and permissions, dev tokens, the `identity` overlay |
| [Adding a service](docs/wiki/How-to-add-a-service.md) | The checklist: layout, database, topics, compose, CI, diagrams |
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
- [x] Drive the read-model and search projections from the outbox (KYC.Worker with an inbox)
- [x] Migrate from MediatR to Mehedi.Mediator
- [x] Audit trail service in Go on ClickHouse
- [x] Analytics service in Go on ClickHouse (events, refreshable materialized views, Grafana)
- [x] [Digital wallet](docs/wallet/README.md): [event contract](docs/events.md) and a KYC inbox
- [x] Skeletons for Wallet, Notification, Screening and Payout; a database per service, topics created up front, MinIO
- [x] Wallet service: wallets for verified customers, top-up
- [x] Notification service: inbox, retries, dead-letter topic
- [x] Screening (AML) service and the P2P transfer saga
- [x] Payout service and the withdrawal saga with compensation
- [x] KYC documents and photos on MinIO (presigned upload and download)
- [x] Identity via [Chabi](docs/identity.md): compose overlay, JWT validation in Wallet, Screening and Payout
- [x] JWT validation in KYC, with each customer limited to their own record
- [x] Web client (Next.js) and mobile client (Flutter)
- [x] A [storyline E2E test](tests/Storyline.EndToEndTests/README.md) of all six core cases
- [ ] An API gateway (YARP)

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
