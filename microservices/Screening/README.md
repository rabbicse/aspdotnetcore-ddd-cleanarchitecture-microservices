# Screening service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place; no business logic, persistence or messaging yet. Fill it in case by case from the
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

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Screening.API / Screening.Worker → Screening.Infrastructure → Screening.Application → Screening.Domain`.

```text
Screening/
├── Screening.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Screening.Domain/                      # no package dependencies; SeedWork only
│   ├── Application/Screening.Application/          # Mehedi.Mediator, logging + validation pipeline
│   ├── Infrastructures/Screening.Infrastructure/   # AddScreeningInfrastructureServices, OpenTelemetry
│   └── Presentation/
│       ├── Screening.API/                          # OpenAPI, RFC 9457 errors, /health/*
│       └── Screening.Worker/                       # Kafka consumers (later); /health/* only
└── tests/
    ├── Screening.Domain.UnitTests/                 # SeedWork + DomainDependencyTests
    ├── Screening.API.Tests/                        # WebApplicationFactory: health, OpenAPI, errors
    └── Screening.Worker.Tests/                     # WebApplicationFactory: worker health
```

What is deliberately not here yet (see the TODOs in `Screening.Infrastructure/DependencyInjection.cs` and `Screening.Worker/Program.cs`):
EF Core + Npgsql and migrations, the outbox and inbox (`Mehedi.EventBus.*` 3.x, not on nuget.org yet), the Kafka
consumers, and readiness checks for the database and broker.

## Build and test

Run from `microservices/Screening`:

```bash
dotnet build Screening.slnx
dotnet test  Screening.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Screening.API      # http://localhost:5385/openapi/v1.json
dotnet run --project src/Presentation/Screening.Worker   # http://localhost:5386/health/live
docker build -t screening-api --target api .
docker build -t screening-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/screening-ci.yml`](../../.github/workflows/screening-ci.yml).
