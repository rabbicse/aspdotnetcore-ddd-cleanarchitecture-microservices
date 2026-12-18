# Low-level design

One document per service: how it is built inside, at the level of classes, tables, topics and settings. The
high-level picture (services, topics, sagas) is in [docs/wallet/README.md](../../wallet/README.md) and
[docs/system-design](../../system-design/README.md); the event contract is [docs/events.md](../../events.md); the
idempotency rules are [docs/idempotency.md](../../idempotency.md). Every LLD summarises and links the service's own
README and docs rather than copying them; where the two differ, the code and the service docs win.

## Index

| Service | Language | Role | LLD |
|---|---|---|---|
| KYC | .NET 10 | Customer onboarding, event sourced on EventStoreDB; read models, search, analytics, jobs, documents | [kyc.md](kyc.md) |
| Wallet | .NET 10 | Wallets, asynchronous top-ups, double-entry ledger; orchestrates the transfer and withdrawal sagas | [wallet.md](wallet.md) |
| Screening | .NET 10 | Sanctions screening of customers and transfers; sanctions list, Elasticsearch matching, CDC | [screening.md](screening.md) |
| Payout | .NET 10 | Pays withdrawals out through an unreliable (fake) bank asked over Kafka: leases, retries, answer deadline, unknown outcomes | [payout.md](payout.md) |
| Partners | .NET 10 | The fake card gateway and fake bank, reached only through Kafka request and result topics (worker only) | [partners.md](partners.md) |
| Notification | .NET 10 | Emails customers on wallet and KYC events (worker only) | [notification.md](notification.md) |
| Accounting | .NET 10 | General ledger: balanced journal entries from the money events | [accounting.md](accounting.md) |
| Gateway | .NET 10 (YARP) | API gateway: routing, edge auth, rate limits, correlation | [gateway.md](gateway.md) |
| Audit | Go | Audit trail of every integration event's envelope in ClickHouse | [audit.md](audit.md) |
| Analytics | Go | Business analytics from the domain events in ClickHouse | [analytics.md](analytics.md) |
| Realtime | Go | WebSocket push of a user's own KYC and wallet status changes | [realtime.md](realtime.md) |

## Template

Every LLD uses these headings, in this order. A section that does not apply says so in one line (for example
Notification has no API).

1. **Purpose and boundaries**: what the service owns, what it never does.
2. **Project structure**: the actual projects or packages and the direction of their dependencies.
3. **Domain model**: aggregates, entities, value objects, invariants, domain events, state machine (Mermaid
   `stateDiagram-v2` or `classDiagram` where it helps).
4. **Application layer**: each command and query with its handler, validator and result or errors; pipeline
   behaviors.
5. **API**: endpoints table (method, route, permission, request, responses, idempotency), summarising the service's
   API doc.
6. **Messaging**: topics published and consumed, event names, consumer groups, inbox, dead letters, ordering key,
   mapping.
7. **Persistence**: tables or streams, key columns, indexes, constraints, migrations, concurrency control.
8. **Key sequences**: Mermaid `sequenceDiagram`s of the two or three most important flows.
9. **Background processing**: hosted services, jobs, leases, schedules.
10. **Configuration**: the main settings keys, with a link to the full list.
11. **Error handling and resilience**: retries, backoff, compensation, idempotency by state, what happens on a crash
    between steps.
12. **Observability**: metrics, traces, logs, alerts.
13. **Testing**: test projects and what each level covers.
14. **Known limitations and open issues**.

## Shared conventions (.NET services)

KYC, Wallet, Screening, Payout, Partners, Notification and Accounting follow the same conventions; each LLD only notes where a
service departs from them. The Go services (Audit, Analytics, Realtime) and the Gateway have their own layouts,
described in their LLDs.

### Layering

Dependencies point inward: `<S>.API` / `<S>.Worker` → `<S>.Infrastructure` → `<S>.Application` → `<S>.Domain`.

- **Domain**: aggregates, value objects, domain events and the repository ports. KYC's Domain has no package
  references at all (its own `SeedWork`); the other services depend only on `Mehedi.Core.SharedKernel` plus a thin
  local `SeedWork` (`AggregateRoot`, `DomainException`). A `DomainDependencyTests` class in each Domain test project
  fails the build if the Domain gains a dependency.
- **Application**: use cases as Mehedi.Mediator commands and queries under `UseCases/<Feature>/{Commands,Queries,DTOs,...}`,
  FluentValidation validators, ports (repositories, unit of work, clients), integration event classes and the
  `IIntegrationEventMapper` that turns domain events into them.
- **Infrastructure**: EF Core (or EventStoreDB for KYC's customer), Kafka through Mehedi.EventBus, OpenTelemetry,
  authentication. Each project exposes an `Add*` extension that the hosts compose.
- **Hosts**: an API (HTTP, OpenAPI, RFC 9457 errors, `/health/live` and `/health/ready`, the outbox relay) and a Worker
  (Kafka consumers and background processors; a web host only to answer `/health/*`). Two images from one Dockerfile
  (`--target api`, `--target worker`).

### Mediator pipeline

[Mehedi.Mediator](https://github.com/rabbicse/mehedi.mediator) (MediatR-style API, never MediatR). Behaviors are added
with `AddOpenBehavior` in this order:

`LoggingBehavior → ValidationBehavior → handler`

`LoggingBehavior` is local in KYC (`KYC.Application/Behaviors`) and comes from `Mehedi.Application.SharedKernel` in the
other services; `ValidationBehavior` is local everywhere. It runs every FluentValidation validator of the request and
throws `ValidationException`, which the API's `GlobalExceptionHandler` turns into a `400`.

### Result and HTTP mapping

Expected outcomes are returned as `Result<T>` (`Mehedi.Application.SharedKernel.Responses`); exceptions are for
programming and infrastructure errors. Each API's `Http/ResultExtensions.cs` (Screening: `Http/HttpResults.cs`) maps
the status:

| `ResultStatus` | HTTP |
|---|---|
| `Ok` | `200`, or what the endpoint chooses (`201` + `Location`, `202`, `204`) |
| `Invalid` | `400` |
| `Unauthorized` | `401` |
| `Forbidden` | `403` |
| `NotFound` | `404` |
| `Conflict` | `409` (broken business rule, concurrency conflict, idempotency key in flight) |
| `Unavailable` | `503` (a dependency such as Elasticsearch or S3 is down or not configured) |
| anything else | `500` |

Use cases catch `DomainException` and return `Conflict`. Message-driven commands that never reach HTTP may return a
plain record instead (Screening's `ScreeningOutcome`, Payout's `RequestPayoutResult`).

### Errors: RFC 9457 problem details

Every error body is `application/problem+json`. `GlobalExceptionHandler` (an `IExceptionHandler` in each API) maps:
`ValidationException` → `400` with an `errors` map; `ConcurrencyConflictException` → `409` (KYC, Wallet);
a `DomainException` that escaped a use case → `422` (safety net); anything else → `500` with a `traceId` and no
details (the exception goes to the log only). A cancelled request is answered `499` in KYC.

### Outbox and inbox

Messaging uses the Mehedi.EventBus packages: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
[`Mehedi.EventBus.Outbox`](https://github.com/rabbicse/mehedi.eventbus.outbox) 1.0.0.

- **Outbox.** The unit of work maps the aggregates' domain events through `IIntegrationEventMapper` to an outgoing
  event (topic, key, payload) and stages it with `IOutbox` in the same `SaveChanges` as the data
  (`outbox_messages`). The outbox row's primary key is the event id, which becomes the `event-id` header. The relay (a
  hosted service of the package, run in the API: `Messaging:Outbox:RelayEnabled`) claims rows with a lease, publishes
  them to Kafka in order per key with exponential backoff, and marks them published. KYC is the exception: its write
  model is an event store, so a catch-up subscription stages the events (see [kyc.md](kyc.md)).
- **Inbox.** The Worker's consumers (`AddKafkaConsumer`, settings `Messaging:Consumer`) run behind the package's inbox
  filter (`AddInbox<TDbContext>`), which skips an event id the consumer group has already handled and records a handled
  one in `inbox_messages` in the same transaction as the handler's change (KYC's screening consumer is the one
  documented exception). A handler that throws is retried with backoff, then dead-lettered to `<service>.dlq` with
  `dlq-*` headers ([events.md](../../events.md#dead-letters)). The offset is committed after the handler or the
  dead-letter write.
- **Headers** on every message: `event-name`, `event-id`, `occurred-on`, `traceparent` / `tracestate`. Consumers
  dispatch on `event-name`.

### Idempotency

All services follow [docs/idempotency.md](../../idempotency.md):

1. **Requests.** Every creating `POST` takes an `Idempotency-Key` (1 to 200 characters, scoped to the caller or wallet
   and the operation). Same key and body: the stored answer with `Idempotency-Replayed: true`; another body: `422`;
   first request still running: `409`; keys expire after 24 h (`Idempotency:KeyLifetime`) and a hosted cleanup
   deletes them. Ownership is checked before a replay.
2. **Messages.** Inbox by event id, plus idempotency on business state backed by a unique index: a message for
   something already in the target state is a no-op, a contradicting one for something finished is logged and
   ignored.
3. **Partner calls.** A fixed key; the card gateway and the bank are asked over Kafka (the request committed in the
   outbox with its attempt), SMTP directly (the attempt committed before the call); an unknown outcome is asked again
   with the same key, never treated as failed.

### Concurrency

Optimistic: a version column as EF concurrency token (Wallet `wallets.version`, Screening `sanctions_entries.version`,
Payout `lease_token`) or the stream's expected revision (KYC). A lost race surfaces as `ConcurrencyConflictException`:
`409` on HTTP, a retry in a consumer. No service enables `EnableRetryOnFailure`: the relay, the inbox and the unit of
work open their own transactions. PostgreSQL is reached through PgBouncer in transaction mode, so the write side keeps
no session state; what needs a session (`LISTEN` in KYC's job store, Debezium's replication) connects directly.

### Time

Code takes a `TimeProvider`; tests use `FixedTimeProvider`. Event times (`occurred-on`) are the domain event's time,
not the publish time.

### Authentication

APIs verify [Chabi](../../identity.md) RS512 access tokens (`Auth:*`: `Enabled`, `Authority`, `Issuer`, `Audiences`,
`Algorithms`, `ClockSkew`, `RequireHttpsMetadata`). Auth is off in `Development`, `Docker` and `Testing`; the compose
overlay `identity` turns it on. Operator permissions come from the token's `permissions` claim (`kyc:read`,
`wallet:operate`, `screening:admin`, ...); customer ownership is decided in the application through `ICurrentCaller`.

### Tests

| Level | Project | Needs Docker |
|---|---|---|
| Domain unit | `<S>.Domain.UnitTests`: invariants, transitions, value objects, dependency rule | no |
| Application unit | `<S>.Application.UnitTests`: handlers with NSubstitute and `FixedTimeProvider`, validators, mappers | no |
| Infrastructure unit | `<S>.Infrastructure.UnitTests`: EF model matches the migrations, unit of work and outbox staging on SQLite | no |
| API | `<S>.API.Tests`: `WebApplicationFactory` in the `Testing` environment (relay and consumers off, SQLite), HTTP contract, auth, idempotency | no |
| Worker | `<S>.Worker.Tests`: consumers through the dispatcher and inbox | no |
| Integration | `<S>.Infrastructure.IntegrationTests`: Testcontainers (PostgreSQL, and per service Elasticsearch, EventStoreDB, ...), `[Trait("Category", "Integration")]` | yes |
| End to end | `KYC.EndToEndTests`, `tests/Storyline.EndToEndTests` (the six wallet cases); skip unless their base URL variable is set | stack |

Fast run: `dotnet test <S>.slnx --filter "Category!=Integration&Category!=E2E"`. Each service has its own CI workflow
(`.github/workflows/<s>-ci.yml`).
