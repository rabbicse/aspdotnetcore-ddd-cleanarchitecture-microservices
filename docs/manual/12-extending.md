# 12. Extending the system

## 12.1 Adding a service: the checklist

`docs/wiki/How-to-add-a-service.md` is the authoritative checklist. Below, `<service>` is the lower-case name
(`wallet`) and `<Service>` the folder name (`Wallet`).

### Step 1: layout (copy KYC, slimmer)

- Create `microservices/<Service>/` as a self-contained unit: its own `<Service>.slnx`, `global.json`,
  `Directory.Build.props`, `Directory.Packages.props` (central package management), `Dockerfile` (targets `api` and,
  if it consumes events, `worker`), `README.md` and `docs/`.
- Projects: `src/Core/<Service>.Domain` (only `Mehedi.Core.SharedKernel`, plus a thin SeedWork),
  `src/Application/<Service>.Application` (`Mehedi.Application.SharedKernel` for `LoggingBehavior`), one
  infrastructure project per technology with a `DependencyInjection.cs`, `src/Presentation/<Service>.API` and
  `<Service>.Worker`, and `tests/` with a dependency test that keeps the Domain clean.
- Keep only what a core case needs. MongoDB, Elasticsearch, ClickHouse and EventStoreDB are KYC's read-side
  showcase; a new service usually needs PostgreSQL (write model, outbox, inbox), Kafka and nothing else.
- Mehedi.Mediator and Mehedi.EventBus (outbox, inbox, Kafka) as in KYC. Background work uses the PostgreSQL work-queue
  pattern (`SKIP LOCKED` with leases), **never Hangfire**; never add MediatR.

### Step 2: database and PgBouncer entry

1. Add `<service>` to `SERVICE_DATABASES` in `devops/postgres/init/02-services.sh`.
2. In `devops/compose/compose.postgres.yml`: add `<SERVICE>_DB_PASSWORD` to the `postgres` and `postgres-init`
   environments, add `<service>` to `PGBOUNCER_SERVICE_DATABASES` and `PGBOUNCER_<SERVICE>_PASSWORD` to `pgbouncer`,
   using `${<SERVICE>_DB_PASSWORD:?Set <SERVICE>_DB_PASSWORD in devops/.env}`.
3. Add `<SERVICE>_DB_PASSWORD=CHANGE_ME_pg_<service>` to `devops/.env.example` (CI copies it) and to your `.env`.
4. Connect through PgBouncer in transaction mode:
   `Host=pgbouncer;Port=6432;Database=<service>;Username=<service>;Password=…;No Reset On Close=true;Max Auto Prepare=0`.
   Anything that needs a session goes straight to `postgres:5432`. Never use `EnableRetryOnFailure`.

### Step 3: topics and events

1. Write the events into `docs/events.md` **first**: topic, key, every event name (`<service>.<event>.v1`) and
   payload field, producer and consumers, and the dead-letter topic `<service>.dlq`. Ids, statuses, reason codes,
   amounts and times only; no personal data.
2. Add any new topic, with partitions and retention, to `devops/kafka/topics.txt`; set the consumer's
   `Messaging:Consumer:DeadLetterTopic` to `<service>.dlq`.
3. Add the service's domain topics to `AUDIT_KAFKA_TOPICS` (`compose.audit.yml`) and `ANALYTICS_KAFKA_TOPICS`
   (`compose.analytics.yml`).
4. Publish through the transactional outbox, consume through the idempotent inbox; Mehedi.EventBus sets
   `event-name`, `event-id`, `occurred-on` and `traceparent`.

### Step 4: Compose overlay

- Add `devops/compose/compose.<service>.yml` with the API and worker: network `kyc-net`, a host port bound to
  `127.0.0.1` from a `<SERVICE>_API_PORT` variable with a non-default default, a health check like KYC's;
  `depends_on`: `pgbouncer` (healthy), `postgres-init` and `kafka-init` (`service_completed_successfully`), `kafka`.
- Add the overlay name to **both** `devops/scripts/up.sh` and `devops/scripts/up.ps1` (same order), and to `all` if it
  should start with everything; check with `up.sh <overlays> -- config --quiet`.
- For auth, copy `Infrastructure/Authentication` from Wallet (`builder.AddAuth()`, off in `Testing`) and add a
  `compose.<service>.identity.yml` setting `Auth__Enabled=true`, `Auth__Authority=http://chabi:8080`,
  `Auth__Issuer=${CHABI_ISSUER:-http://localhost:18080}`, `Auth__Audiences__0=${WALLET_APP_CLIENT_ID}` and
  `Auth__RequireHttpsMetadata=false`; add new permissions to `devops/identity/identity-init.sh`.
- For telemetry, add `compose.<service>.observability.yml` and register it in both scripts.
- For the gateway, add a route and a cluster with the same name to `ReverseProxy` in the gateway's configuration
  (`Match.Path` `/{name}/{**catch-all}`, transform `PathRemovePrefix: /{name}`, a `HealthCheck` block).
- Document the overlay, port and variables in `devops/README.md`.

### Step 5: CI workflow

Add `.github/workflows/<service>-ci.yml`, modelled on `kyc-ci.yml`: path filters (`microservices/<Service>/**`,
`devops/**` if it runs in the stack, `docs/events.md`, the workflow itself); build in Release; fast tests; integration
tests; images. Push workflow files over SSH.

### Step 6: diagrams and docs

Update the Archify diagrams (`docs/wallet/diagrams/`, `docs/system-design/`: `<name>.json` is the source; regenerate
the `.html` and `.svg`), at least the system architecture and events data flow; mark the service in
`docs/wallet/README.md`; update `docs/development-todo.md`, `CLAUDE.md` and this manual.

## 12.2 Adding an event

1. Decide whether it is additive (an optional field on an existing event: keep the name) or breaking (a new
   `…v2` published side by side with `…v1`).
2. Document it in `docs/events.md` (when, payload, key, consumers). A field with personal data is a design change.
3. Producer: add the integration event class (deriving from `Mehedi.EventBus.IntegrationEvent`, with
   `[EventName("<area>.<event>.v1")]`), map the domain event to it in the service's `IIntegrationEventMapper`, and let
   the unit of work stage it through `IOutbox`. Key it by the aggregate id.
4. Consumers: add a handler dispatched on the event name; make it idempotent on business state (find by business key,
   no-op when already applied, log and ignore contradictions); throw on infrastructure failure so the consumer retries.
5. A new topic: add it to `devops/kafka/topics.txt`, `AUDIT_KAFKA_TOPICS` and `ANALYTICS_KAFKA_TOPICS`.
6. Analytics: add a decoder in `microservices/Analytics/internal/application/contract.go` if the event should be
   counted (until then it is skipped). Accounting: add a posting rule if it moves money.
7. Tests: mapper and handler unit tests, a duplicate and an out-of-order delivery, and the storyline E2E if a core case
   changes.

## 12.3 Changing the model: migrations

Every model change needs a migration, and a unit test fails the build when one is missing. In KYC, **every write-model
change needs a migration for both providers** (a test per provider compares the model with that provider's snapshot):

```bash
cd microservices/KYC
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.Postgres.Infrastructure \
  --startup-project src/Presentation/KYC.API
Database__Provider=SqlServer dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.MsSql.Infrastructure \
  --startup-project src/Presentation/KYC.API
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.BackgroundJobs.Infrastructure --output-dir Persistence/Migrations   # job store (PostgreSQL)
```

Stick to types both providers support (`date`, default string, `Guid`, `DateTime` mappings). The wallet services have
one provider each:

```bash
dotnet ef migrations add <Name> --project src/Infrastructures/<S>.Infrastructure \
  --startup-project src/Presentation/<S>.API --output-dir Persistence/Migrations
# Notification's startup project is src/Presentation/Notification.Worker
```

## 12.4 Other common extensions

| Change | Where |
|---|---|
| A new KYC job kind | A `[JobKind("area.action.v1")]` payload + `IJobHandler<T>`, registered with `AddJobHandler<T, THandler>()`; plain System.Text.Json payloads, never type names; handlers must tolerate a repeat |
| A new KYC read model | An `ICustomerProjection` run by `CustomerProjectionHandler` in KYC.Worker: idempotent upsert of the current snapshot, throw on failure |
| A new endpoint (KYC) | Controller → mediator command or query → validator; add a case to `CustomersApiTests` |
| A new permission | `devops/identity/identity-init.sh` (operator role), a policy in the service, the tables in chapter 7 |
| A new alert | A rule in `devops/observability/alerts/*.rules.yml` with a promtool test; reload Prometheus |
| A new dashboard | `devops/observability/grafana/dashboards/*.json` (provisioned) |
| Sanctions list entries | `POST /api/sanctions` (`screening:admin`, `Idempotency-Key` required) |

## 12.5 House rules

- The Domain stays free of infrastructure; KYC's Domain has no package dependencies at all.
- `Result<T>` for expected failures, `DomainException` for broken rules (`409`), exceptions for programmer and
  infrastructure errors.
- Code takes `TimeProvider`; tests use `FixedTimeProvider`.
- No personal data in logs or events (except the documented name exception).
- Every creating `POST` takes an `Idempotency-Key`; every consumer is idempotent on business state.
- Package versions only in `Directory.Packages.props`; keep OpenTelemetry on 1.20.x.
- Secrets from `.env`, user-secrets or environment variables, never `appsettings*.json`.
- Tag Docker-dependent tests `Category=Integration` or `E2E`.
- Do not "fix" eventual consistency by projecting inside the request.
