# Wallet service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place, and so is the plumbing for persistence and messaging (EF Core on PostgreSQL, the transactional outbox, the
> idempotent inbox and the Kafka consumer); no business logic yet. Fill it in case by case from the
> [wallet design](../../docs/wallet/README.md) and the [to-do list](../../docs/development-todo.md).

Owns the money. Opens a wallet for every verified customer, credits top-ups and orchestrates the two sagas that move money out of a wallet: peer-to-peer transfers (screened by Screening) and withdrawals (paid out by Payout). Holds instead of up-front debits, a double-entry ledger, idempotency keys and optimistic concurrency on `wallets.version`.

Pattern it teaches: Invariants (no negative balance), holds, double-entry ledger, idempotency keys, optimistic concurrency, **orchestrated saga**.

Owns: `Wallet` (with `Hold`s, `Money` in BDT minor units), `Transfer` and `Withdrawal` (saga state), `LedgerEntry` (append only).

## Core cases it will own

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 1 Onboarding, cleared: consume `kyc.customer-verified.v1`, keep a local verified-customer row, open a wallet with a zero balance, publish `wallet.opened.v1`
- 3 Top-up: `POST /api/wallets/{id}/top-ups` with `Idempotency-Key`; fake card gateway; one local transaction
- 4-5 P2P transfer saga: `POST /api/transfers` places a hold and answers `202`; screened; posted or the hold is released (compensation); `GET /api/transfers/{id}`
- 6 Withdrawal saga: `POST /api/withdrawals` places a hold; payout; capture, or release on failure; `GET /api/withdrawals/{id}`

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `wallet.events` | walletId | `wallet.opened.v1`, `-topped-up.v1`, `-transfer-completed.v1`, `-transfer-rejected.v1`, `-withdrawal-completed.v1`, `-withdrawal-failed.v1` |
| `screening.requests` | transferId | `wallet.transfer-screening-requested.v1` |
| `payout.requests` | withdrawalId | `wallet.payout-requested.v1` |

Consumes:

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-verified.v1` |
| `screening.results` | `screening.transfer-cleared.v1`, `screening.transfer-flagged.v1` |
| `payout.results` | `payout.succeeded.v1`, `payout.failed.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`wallet`); no HTTP calls to
other services.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Wallet.API**: Clients call Wallet directly (until the gateway exists): wallets, top-ups, transfers, withdrawals.
  Every endpoint but `/health/*` requires a Chabi access token (`Auth:*`, off in `Development` and `Testing`); `GET /api/me` echoes the caller. See [docs/identity.md](../../docs/identity.md).
- **Wallet.Worker**: runs the Kafka consumers. It is a web host only so it can answer `/health/live` and `/health/ready`.

## Persistence and messaging

Wired with the published Mehedi packages, like KYC: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
`Mehedi.EventBus.Outbox` 1.0.0.

- **Write store**: `WalletDbContext` on PostgreSQL (`ConnectionStrings:WalletConnection`, database `wallet` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Tables so far: `outbox_messages` and `inbox_messages`
  (migration `InitialCreate`). `Database:MigrateOnStartup=true` makes Wallet.API apply the migrations at startup.
- **Publishing**: `UnitOfWork` maps the changed aggregates' domain events through `IIntegrationEventMapper`
  (`WalletIntegrationEventMapper`, which maps nothing yet) and stages them with `IOutbox` in the same `SaveChanges`.
  The outbox relay runs in Wallet.API (`Messaging:Outbox:RelayEnabled`, off in Wallet.Worker) and publishes to Kafka
  (`ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The published events are declared in
  `Wallet.Application/IntegrationEvents`.
- **Consuming**: Wallet.Worker runs consumer group `wallet` on the three topics above, behind the inbox (outermost
  filter, same database); failures are retried, then dead-lettered to `wallet.dlq` (`Messaging:Consumer`). The handler,
  `PlaceholderConsumer`, only logs (TODO): until the use cases exist, a worker on a live broker marks those events
  handled without acting on them.
- **Testing**: `appsettings.Testing.json` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`);
  the test factories swap PostgreSQL for SQLite in memory.

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Wallet.API / Wallet.Worker → Wallet.Infrastructure → Wallet.Application → Wallet.Domain`.

```text
Wallet/
├── Wallet.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Wallet.Domain/                         # Mehedi.Core.SharedKernel only (+ local AggregateRoot, DomainException)
│   ├── Application/Wallet.Application/             # Mehedi.Mediator; logging (Application.SharedKernel) + validation pipeline
│   │                                               # IntegrationEvents: published events, consumed copies, mapper
│   ├── Infrastructures/Wallet.Infrastructure/      # AddWalletInfrastructureServices / AddWalletConsumers: EF Core,
│   │                                               # outbox, inbox, Kafka, migrations; OpenTelemetry
│   └── Presentation/
│       ├── Wallet.API/                             # OpenAPI, RFC 9457 errors, /health/*
│       └── Wallet.Worker/                          # Kafka consumers behind the inbox; /health/* only
└── tests/
    ├── Wallet.Domain.UnitTests/                    # SeedWork + DomainDependencyTests
    ├── Wallet.Infrastructure.UnitTests/            # migrations up to date, outbox staging (SQLite), consumer settings
    ├── Wallet.API.Tests/                           # WebApplicationFactory: health, OpenAPI, errors, outbox wiring
    └── Wallet.Worker.Tests/                        # WebApplicationFactory: worker health, handlers, inbox
```

What is deliberately not here yet (see the `TODO(wallet)` comments): the aggregates and their tables, the domain-event
mapping, the real handlers, the idempotency-key table, the ledger and the fake card gateway.

## Build and test

Run from `microservices/Wallet`:

```bash
dotnet build Wallet.slnx
dotnet test  Wallet.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Wallet.API      # http://localhost:5185/openapi/v1.json
dotnet run --project src/Presentation/Wallet.Worker   # http://localhost:5186/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Wallet.Infrastructure \
  --startup-project src/Presentation/Wallet.API --output-dir Persistence/Migrations
docker build -t wallet-api --target api .
docker build -t wallet-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/wallet-ci.yml`](../../.github/workflows/wallet-ci.yml).
