# Notification service

> **Status: skeleton.** The layout, composition roots, health endpoints, OpenTelemetry, CI and Docker images are in
> place, and so is the plumbing for consuming (EF Core on PostgreSQL, the idempotent inbox and the Kafka consumer); no
> business logic yet. Fill it in case by case from the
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

Every message arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`notification`); no HTTP calls to
other services.

## Hosts

**One host, one image (`--target worker`). There is no Notification.API, by decision:** Notification is a consumer
only. No client and no service calls it (Kafka is the only link between services, and clients call only KYC and
Wallet), and the emails it sends are visible in Mailpit. An API would be an endpoint nobody uses. Add one later if a
"my notifications" view is wanted.

- **Notification.Worker**: runs the Kafka consumers. It is a web host only so it can answer `/health/live` and `/health/ready`.

## Persistence and messaging

Wired with the published Mehedi packages, like KYC: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
`Mehedi.EventBus.Outbox` 1.0.0 (for its inbox; Notification publishes nothing, so it has no outbox and no relay).

- **Database**: `NotificationDbContext` on PostgreSQL (`ConnectionStrings:NotificationConnection`, database
  `notification` through PgBouncer in transaction mode; no `EnableRetryOnFailure`). Table so far: `inbox_messages`
  (migration `InitialCreate`). `Database:MigrateOnStartup=true` makes Notification.Worker apply the migrations at startup.
- **Consuming**: Notification.Worker runs consumer group `notification` on `wallet.events` and `kyc.customers`, behind
  the inbox (outermost filter, same database); failures are retried, then dead-lettered to `notification.dlq`
  (`Messaging:Consumer`, Kafka at `ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The consumed
  events are declared in `Notification.Application/IntegrationEvents/Consumed`. The handler, `PlaceholderConsumer`,
  only logs (TODO): until the use cases exist, a worker on a live broker marks those events handled without sending
  anything.
- **Testing**: `appsettings.Testing.json` turns the consumer off (`Messaging:Consumer:Enabled=false`); the test
  factory swaps PostgreSQL for SQLite in memory.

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
│   │                                               # IntegrationEvents/Consumed: consumed copies, placeholder handler
│   ├── Infrastructures/Notification.Infrastructure/
│   │                                               # AddNotificationInfrastructureServices / AddNotificationConsumers:
│   │                                               # EF Core, inbox, Kafka, migrations; OpenTelemetry
│   └── Presentation/
│       └── Notification.Worker/                    # Kafka consumers behind the inbox; /health/* only
└── tests/
    ├── Notification.Domain.UnitTests/              # SeedWork + DomainDependencyTests
    ├── Notification.Infrastructure.UnitTests/      # migrations up to date, inbox mapped, consumer settings
    └── Notification.Worker.Tests/                  # WebApplicationFactory: worker health, handlers, inbox
```

What is deliberately not here yet (see the `TODO(notification)` comments): the notifications log, the real handlers,
the templates and the SMTP sender.

## Build and test

Run from `microservices/Notification`:

```bash
dotnet build Notification.slnx
dotnet test  Notification.slnx --filter "Category!=Integration&Category!=E2E"
dotnet run --project src/Presentation/Notification.Worker   # http://localhost:5286/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Notification.Infrastructure \
  --startup-project src/Presentation/Notification.Worker --output-dir Persistence/Migrations
docker build -t notification-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/notification-ci.yml`](../../.github/workflows/notification-ci.yml).
