# Screening service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place, and so is the plumbing for persistence and messaging (EF Core on PostgreSQL, the transactional outbox, the
> idempotent inbox and the Kafka consumer); no business logic yet. Fill it in case by case from the
> [wallet design](../../docs/wallet/README.md) and the [to-do list](../../docs/development-todo.md).

The AML check. Screens new and changed customers against a seeded fake sanctions list (choreography participant in onboarding) and screens transfers on Wallet's request (request/reply over Kafka): an amount above the single-transfer limit (50,000) or a recipient flagged at onboarding is flagged. A flag carries a reason code (`sanctions-match`), never the matched personal data.

Pattern it teaches: Choreography participant; request/reply over Kafka; a tiny rules engine over a fake sanctions list.

Owns: `ScreeningCheck`.

## Core cases it will own

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 1-2 Onboarding: consume `kyc.customer-created.v1` and `-updated.v1`, publish `screening.customer-cleared.v1` or `screening.customer-flagged.v1`
- 4-5 Transfer screening: consume `wallet.transfer-screening-requested.v1`, publish `screening.transfer-cleared.v1` or `screening.transfer-flagged.v1`

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `screening.results` | customerId or transferId | `screening.customer-cleared.v1`, `-customer-flagged.v1`, `-transfer-cleared.v1`, `-transfer-flagged.v1` |

Consumes:

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-created.v1`, `kyc.customer-updated.v1` (these two carry the name, on purpose) |
| `screening.requests` | `wallet.transfer-screening-requested.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`screening`); no HTTP calls to
other services.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Screening.API**: Read-only and optional: no service calls it (Kafka is the only link). Planned for demos and E2E assertions only, such as `GET /api/screening-checks/{id}`. Drop the API if that turns out unneeded.
  Every endpoint but `/health/*` requires a Chabi access token (`Auth:*`, off in `Development` and `Testing`); `GET /api/me` echoes the caller. See [docs/identity.md](../../docs/identity.md).
- **Screening.Worker**: runs the Kafka consumers. It is a web host only so it can answer `/health/live` and `/health/ready`.

## Persistence and messaging

Wired with the published Mehedi packages, like KYC: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
`Mehedi.EventBus.Outbox` 1.0.0.

- **Write store**: `ScreeningDbContext` on PostgreSQL (`ConnectionStrings:ScreeningConnection`, database `screening` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Tables so far: `outbox_messages` and `inbox_messages`
  (migration `InitialCreate`). `Database:MigrateOnStartup=true` makes Screening.API apply the migrations at startup.
- **Publishing**: `UnitOfWork` maps the changed aggregates' domain events through `IIntegrationEventMapper`
  (`ScreeningIntegrationEventMapper`, which maps nothing yet) and stages them with `IOutbox` in the same `SaveChanges`.
  The outbox relay runs in Screening.API (`Messaging:Outbox:RelayEnabled`, off in Screening.Worker, whose handlers stage into the
  same table) and publishes to Kafka (`ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The published
  events are declared in `Screening.Application/IntegrationEvents`.
- **Consuming**: Screening.Worker runs consumer group `screening` on the two topics above, behind the inbox (outermost filter, same
  database); failures are retried, then dead-lettered to `screening.dlq` (`Messaging:Consumer`). The handler,
  `PlaceholderConsumer`, only logs (TODO): until the use cases exist, a worker on a live broker marks those events
  handled without acting on them. The two KYC events carry the customer's name; the placeholder logs only the event name and id.
- **Testing**: `appsettings.Testing.json` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`);
  the test factories swap PostgreSQL for SQLite in memory.

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Screening.API / Screening.Worker → Screening.Infrastructure → Screening.Application → Screening.Domain`.

```text
Screening/
├── Screening.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Screening.Domain/                      # Mehedi.Core.SharedKernel only (+ local AggregateRoot, DomainException)
│   ├── Application/Screening.Application/          # Mehedi.Mediator; logging (Application.SharedKernel) + validation pipeline
│   │                                               # IntegrationEvents: published events, consumed copies, mapper
│   ├── Infrastructures/Screening.Infrastructure/   # AddScreeningInfrastructureServices / AddScreeningConsumers: EF Core,
│   │                                               # outbox, inbox, Kafka, migrations; OpenTelemetry
│   └── Presentation/
│       ├── Screening.API/                          # OpenAPI, RFC 9457 errors, /health/*
│       └── Screening.Worker/                       # Kafka consumers behind the inbox; /health/* only
└── tests/
    ├── Screening.Domain.UnitTests/                 # SeedWork + DomainDependencyTests
    ├── Screening.Infrastructure.UnitTests/         # migrations up to date, outbox staging (SQLite), consumer settings
    ├── Screening.API.Tests/                        # WebApplicationFactory: health, OpenAPI, errors, outbox wiring
    └── Screening.Worker.Tests/                     # WebApplicationFactory: worker health, handlers, inbox
```

What is deliberately not here yet (see the `TODO(screening)` comments): the aggregates and their tables, the domain-event mapping, the real handlers, the seeded sanctions list and the name matcher.

## Build and test

Run from `microservices/Screening`:

```bash
dotnet build Screening.slnx
dotnet test  Screening.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Screening.API      # http://localhost:5385/openapi/v1.json
dotnet run --project src/Presentation/Screening.Worker   # http://localhost:5386/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Screening.Infrastructure \
  --startup-project src/Presentation/Screening.API --output-dir Persistence/Migrations
docker build -t screening-api --target api .
docker build -t screening-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/screening-ci.yml`](../../.github/workflows/screening-ci.yml).
