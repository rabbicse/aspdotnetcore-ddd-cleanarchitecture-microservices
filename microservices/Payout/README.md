# Payout service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place, and so is the plumbing for persistence and messaging (EF Core on PostgreSQL, the transactional outbox, the
> idempotent inbox and the Kafka consumer); no business logic yet. Fill it in case by case from the
> [wallet design](../../docs/wallet/README.md) and the [to-do list](../../docs/development-todo.md).

Pays withdrawals out to a bank: the unreliable partner. Stores a `Payout` keyed by the withdrawal id (a duplicate request is ignored), calls a fake bank that times out or fails about 1 call in 5, retries transient failures with exponential backoff (up to 3 attempts) and reports the outcome so Wallet can capture the hold or release it (compensation).

Pattern it teaches: Calling an unreliable partner: timeout, retry with backoff, idempotent partner call, failure reported back for compensation.

Owns: `Payout`.

## Core cases it will own

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 6 Withdrawal: consume `wallet.payout-requested.v1`, call the fake bank, publish `payout.succeeded.v1` or `payout.failed.v1`

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `payout.results` | withdrawalId | `payout.succeeded.v1`, `payout.failed.v1` |

Consumes:

| Topic | Events |
|---|---|
| `payout.requests` | `wallet.payout-requested.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`payout`); no HTTP calls to
other services.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Payout.API**: Read-only and optional: no service calls it. Planned for demos and E2E assertions only, such as `GET /api/payouts/{withdrawalId}`. Drop the API if that turns out unneeded.
  Every endpoint but `/health/*` requires a Chabi access token (`Auth:*`, off in `Development` and `Testing`); `GET /api/me` echoes the caller. See [docs/identity.md](../../docs/identity.md).
- **Payout.Worker**: runs the Kafka consumers. It is a web host only so it can answer `/health/live` and `/health/ready`.

## Persistence and messaging

Wired with the published Mehedi packages, like KYC: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
`Mehedi.EventBus.Outbox` 1.0.0.

- **Write store**: `PayoutDbContext` on PostgreSQL (`ConnectionStrings:PayoutConnection`, database `payout` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Tables so far: `outbox_messages` and `inbox_messages`
  (migration `InitialCreate`). `Database:MigrateOnStartup=true` makes Payout.API apply the migrations at startup.
- **Publishing**: `UnitOfWork` maps the changed aggregates' domain events through `IIntegrationEventMapper`
  (`PayoutIntegrationEventMapper`, which maps nothing yet) and stages them with `IOutbox` in the same `SaveChanges`.
  The outbox relay runs in Payout.API (`Messaging:Outbox:RelayEnabled`, off in Payout.Worker, whose handlers stage into the
  same table) and publishes to Kafka (`ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The published
  events are declared in `Payout.Application/IntegrationEvents`.
- **Consuming**: Payout.Worker runs consumer group `payout` on `payout.requests`, behind the inbox (outermost filter, same
  database); failures are retried, then dead-lettered to `payout.dlq` (`Messaging:Consumer`). The handler,
  `PlaceholderConsumer`, only logs (TODO): until the use cases exist, a worker on a live broker marks those events
  handled without acting on them.
- **Testing**: `appsettings.Testing.json` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`);
  the test factories swap PostgreSQL for SQLite in memory.

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Payout.API / Payout.Worker → Payout.Infrastructure → Payout.Application → Payout.Domain`.

```text
Payout/
├── Payout.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Payout.Domain/                         # Mehedi.Core.SharedKernel only (+ local AggregateRoot, DomainException)
│   ├── Application/Payout.Application/             # Mehedi.Mediator; logging (Application.SharedKernel) + validation pipeline
│   │                                               # IntegrationEvents: published events, consumed copies, mapper
│   ├── Infrastructures/Payout.Infrastructure/      # AddPayoutInfrastructureServices / AddPayoutConsumers: EF Core,
│   │                                               # outbox, inbox, Kafka, migrations; OpenTelemetry
│   └── Presentation/
│       ├── Payout.API/                             # OpenAPI, RFC 9457 errors, /health/*
│       └── Payout.Worker/                          # Kafka consumers behind the inbox; /health/* only
└── tests/
    ├── Payout.Domain.UnitTests/                    # SeedWork + DomainDependencyTests
    ├── Payout.Infrastructure.UnitTests/            # migrations up to date, outbox staging (SQLite), consumer settings
    ├── Payout.API.Tests/                           # WebApplicationFactory: health, OpenAPI, errors, outbox wiring
    └── Payout.Worker.Tests/                        # WebApplicationFactory: worker health, handlers, inbox
```

What is deliberately not here yet (see the `TODO(payout)` comments): the aggregates and their tables, the domain-event mapping, the real handler, the fake bank client and the retrying job store.

## Build and test

Run from `microservices/Payout`:

```bash
dotnet build Payout.slnx
dotnet test  Payout.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Payout.API      # http://localhost:5485/openapi/v1.json
dotnet run --project src/Presentation/Payout.Worker   # http://localhost:5486/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Payout.Infrastructure \
  --startup-project src/Presentation/Payout.API --output-dir Persistence/Migrations
docker build -t payout-api --target api .
docker build -t payout-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/payout-ci.yml`](../../.github/workflows/payout-ci.yml).
