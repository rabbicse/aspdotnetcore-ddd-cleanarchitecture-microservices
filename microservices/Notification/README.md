# Notification service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place; no business logic, persistence or messaging yet. Fill it in case by case from the
> [wallet design](../../docs/wallet/README.md) and the [to-do list](../../docs/development-todo.md).

Tells customers what happened to their onboarding and their money. A consumer only: it turns the events customers care about into emails (sent to Mailpit in compose) addressed to a fake address derived from the `customerId`. It never receives personal data.

Pattern it teaches: Consumer only: fan-out, idempotent inbox, retries with backoff, dead-letter topic.

Owns: `Notification` (one per event sent, keyed by the source event id).

## Core cases it will own

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 1 "Welcome" on `wallet.opened.v1` (not on `kyc.customer-verified.v1`, so a customer gets one email)
- 2 "Rejected" on `kyc.customer-rejected.v1`
- 3-6 Topped-up, transfer completed/rejected, withdrawal completed/failed, from `wallet.events`

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `notification.dlq` | messageId | the original message plus the last error, after the last send attempt |

Consumes:

| Topic | Events |
|---|---|
| `wallet.events` | all `wallet.*` events above |
| `kyc.customers` | `kyc.customer-rejected.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`notification`); no HTTP calls to
other services.

## Hosts

**One host, one image (`--target worker`). There is no Notification.API, by decision:** Notification is a consumer
only. No client and no service calls it (Kafka is the only link between services, and clients call only KYC and
Wallet), and the emails it sends are visible in Mailpit. An API would be an endpoint nobody uses. Add one later if a
"my notifications" view is wanted.

- **Notification.Worker**: runs the Kafka consumers. It is a web host only so it can answer `/health/live` and `/health/ready`.

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Notification.API / Notification.Worker → Notification.Infrastructure → Notification.Application → Notification.Domain`.

```text
Notification/
├── Notification.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Notification.Domain/                   # Mehedi.Core.SharedKernel only (+ local AggregateRoot, DomainException)
│   ├── Application/Notification.Application/       # Mehedi.Mediator; logging (Application.SharedKernel) + validation pipeline
│   ├── Infrastructures/Notification.Infrastructure/# AddNotificationInfrastructureServices, OpenTelemetry
│   └── Presentation/
│       └── Notification.Worker/                    # Kafka consumers (later); /health/* only
└── tests/
    ├── Notification.Domain.UnitTests/              # SeedWork + DomainDependencyTests
    └── Notification.Worker.Tests/                  # WebApplicationFactory: worker health
```

What is deliberately not here yet (see the TODOs in `Notification.Infrastructure/DependencyInjection.cs` and `Notification.Worker/Program.cs`):
EF Core + Npgsql and migrations, the outbox and inbox (`Mehedi.EventBus.*` 3.x, not on nuget.org yet), the Kafka
consumers, and readiness checks for the database and broker.

## Build and test

Run from `microservices/Notification`:

```bash
dotnet build Notification.slnx
dotnet test  Notification.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Notification.Worker   # http://localhost:5286/health/live
docker build -t notification-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/notification-ci.yml`](../../.github/workflows/notification-ci.yml).
