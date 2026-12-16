# Payout service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place; no business logic, persistence or messaging yet. Fill it in case by case from the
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

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Payout.API / Payout.Worker → Payout.Infrastructure → Payout.Application → Payout.Domain`.

```text
Payout/
├── Payout.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Payout.Domain/                         # no package dependencies; SeedWork only
│   ├── Application/Payout.Application/             # Mehedi.Mediator, logging + validation pipeline
│   ├── Infrastructures/Payout.Infrastructure/      # AddPayoutInfrastructureServices, OpenTelemetry
│   └── Presentation/
│       ├── Payout.API/                             # OpenAPI, RFC 9457 errors, /health/*
│       └── Payout.Worker/                          # Kafka consumers (later); /health/* only
└── tests/
    ├── Payout.Domain.UnitTests/                    # SeedWork + DomainDependencyTests
    ├── Payout.API.Tests/                           # WebApplicationFactory: health, OpenAPI, errors
    └── Payout.Worker.Tests/                        # WebApplicationFactory: worker health
```

What is deliberately not here yet (see the TODOs in `Payout.Infrastructure/DependencyInjection.cs` and `Payout.Worker/Program.cs`):
EF Core + Npgsql and migrations, the outbox and inbox (`Mehedi.EventBus.*` 3.x, not on nuget.org yet), the Kafka
consumers, and readiness checks for the database and broker.

## Build and test

Run from `microservices/Payout`:

```bash
dotnet build Payout.slnx
dotnet test  Payout.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Payout.API      # http://localhost:5485/openapi/v1.json
dotnet run --project src/Presentation/Payout.Worker   # http://localhost:5486/health/live
docker build -t payout-api --target api .
docker build -t payout-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/payout-ci.yml`](../../.github/workflows/payout-ci.yml).
