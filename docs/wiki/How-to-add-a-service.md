# How to add a service

The checklist for a new service (Wallet, Screening, Payout, Partners, Notification, or anything after them). The design of the
planned services is in [`docs/wallet/README.md`](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md);
the event contract is [`docs/events.md`](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/events.md).
Below, `<service>` is the lower-case name (`wallet`) and `<Service>` the folder name (`Wallet`).

## 1. Layout: copy KYC, slimmer

Create `microservices/<Service>/` as a self-contained unit, like `microservices/KYC`:

- Its own `<Service>.slnx`, `global.json`, `Directory.Build.props`, `Directory.Packages.props` (central package
  management), `Dockerfile` (targets for the API and, if it consumes events, the worker) and `docs/`.
- `src/Core/<Service>.Domain` (only `Mehedi.Core.SharedKernel`, plus a thin SeedWork for what it lacks),
  `src/Application/<Service>.Application` (`Mehedi.Application.SharedKernel` for `LoggingBehavior`),
  one infrastructure project per technology with a `DependencyInjection.cs`, `src/Presentation/<Service>.API` and
  `<Service>.Worker`, and `tests/` with a dependency test that keeps the Domain clean.
- Keep only what a core case needs. Mongo, Elasticsearch, ClickHouse and EventStoreDB are KYC's read-side showcase;
  a new service usually needs PostgreSQL (write model, outbox, inbox), Kafka and nothing else.
- Mehedi.Mediator and Mehedi.EventBus (outbox, inbox, Kafka) as in KYC. Background work uses the PostgreSQL job store
  pattern from KYC, never Hangfire.

## 2. Database and PgBouncer entry

One PostgreSQL database per service, on the shared server; role name = database name.

1. Add `<service>` to `SERVICE_DATABASES` in `devops/postgres/init/02-services.sh`.
2. In `devops/compose/compose.postgres.yml`: add `<SERVICE>_DB_PASSWORD` to the `postgres` and `postgres-init`
   environments, add `<service>` to `PGBOUNCER_SERVICE_DATABASES` and `PGBOUNCER_<SERVICE>_PASSWORD` to `pgbouncer`.
   Use `${<SERVICE>_DB_PASSWORD:?Set <SERVICE>_DB_PASSWORD in devops/.env}`.
3. Add `<SERVICE>_DB_PASSWORD=CHANGE_ME_pg_<service>` to `devops/.env.example` (CI copies it), and to your own `.env`.
4. Connect through PgBouncer in transaction mode, like KYC:
   `Host=pgbouncer;Port=6432;Database=<service>;Username=<service>;Password=…;No Reset On Close=true;Max Auto Prepare=0`.
   Anything that needs a session (`LISTEN/NOTIFY` in a job store, session-level locks) goes straight to `postgres:5432`.
   Never use `EnableRetryOnFailure`.

`postgres-init` runs the script on every start, so `up` creates the new database on an existing volume too. Check the
pool sizes in `devops/README.md` if you add many databases (`max_connections=200`).

## 3. Topics and events

1. Write the events into [`docs/events.md`](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/events.md)
   first: topic, key, every event name (`<service>.<event>.v1`) and payload field, producer and consumers, and the
   service's dead-letter topic `<service>.dlq`. Only ids, statuses, reason codes, amounts and times; no personal data.
2. Add any new topic, with partitions and retention, to `devops/kafka/topics.txt`; `kafka-init` creates it on the next
   start. Set the consumer's `Messaging:Consumer:DeadLetterTopic` to `<service>.dlq`.
3. Add the service's domain topics to `AUDIT_KAFKA_TOPICS` in `devops/compose/compose.audit.yml`, so the audit trail
   records them.
4. Publish through the transactional outbox, consume through the idempotent inbox, and set `event-name`, `event-id`,
   `occurred-on` and `traceparent` (Mehedi.EventBus does it).

## 4. Compose overlay

Add `devops/compose/compose.<service>.yml` with the API and worker:

- Network `kyc-net`, a host port bound to `127.0.0.1` from a `<SERVICE>_API_PORT` variable with a non-default
  default, a TCP health check like KYC's.
- `depends_on`: `pgbouncer` (healthy), `postgres-init` and `kafka-init` (`service_completed_successfully`), `kafka`.
- A one-shot `<service>-migrate` with the API's image and `command: ["--migrate"]` (the Program applies the
  migrations and returns when `DatabaseMigrationExtensions.IsMigrateOnly` sees the switch; copy Wallet's), with
  `healthcheck: disable: true` and `restart: "no"`. API and worker depend on it (`service_completed_successfully`) and
  set `Database__MigrateOnStartup: "false"`, so replicas never migrate.
- A `devops/compose/compose.<service>.scale.yml` with `deploy.replicas: ${SCALE_REPLICAS:-2}` for the API and the
  worker and `ports: !reset []` for the API (scale mode: clients go through the gateway), and the service in the
  scale loop of both scripts' overlay lists.
- Add the overlay name to **both** `devops/scripts/up.sh` and `devops/scripts/up.ps1` (same order in both), and to
  `all` if it should start with everything. Check with `devops/scripts/up.sh <overlays> -- config --quiet`.
- Document the overlay, port and variables in `devops/README.md`.
- An API verifies Chabi tokens: copy `Infrastructure/Authentication` from Wallet (`builder.AddAuth()`, `Auth:Enabled`
  off in `Testing`) and set `Auth__Authority=http://chabi:8080`, `Auth__Issuer=${CHABI_ISSUER:-http://localhost:18080}`,
  `Auth__Audiences__0=${WALLET_APP_CLIENT_ID}` and `Auth__RequireHttpsMetadata=false` in the overlay. See
  [`docs/identity.md`](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/identity.md).

## 5. CI workflow

Add `.github/workflows/<service>-ci.yml`, modelled on `kyc-ci.yml`:

- Path filters, so it runs only when it matters: `microservices/<Service>/**`, `devops/**` (the stack it runs in),
  `docs/events.md` and the workflow file itself.
- Build in Release, fast tests (`Category!=Integration&Category!=E2E`), integration tests (Testcontainers), then E2E
  against the compose stack with the overlays it needs.
- The `gh` token lacks the `workflow` scope, so push workflow files over SSH.

## 6. Diagrams and docs

- Update the Archify diagrams in `docs/wallet/diagrams/` (`<name>.json` is the source; regenerate the `.html` and
  `.svg`): at least `system-architecture` and `events-dataflow`, and the service's own sequence or lifecycle diagrams.
- Mark the service as built in the services table of `docs/wallet/README.md`, and update `docs/development-todo.md`
  and `CLAUDE.md` (commands for the new service).
