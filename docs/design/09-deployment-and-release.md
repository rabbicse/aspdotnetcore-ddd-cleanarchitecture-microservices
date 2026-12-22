# 9. Deployment and release design

How the Digital Wallet System is built, tested, versioned, migrated and brought up. The Compose stack in
[`devops/`](../../devops/README.md) is the only deployment definition in the repository; there is no deployment
pipeline and no image registry. Day-to-day commands, init containers and troubleshooting are in
[manual chapter 10](../manual/10-ci-cd.md) and [chapter 11](../manual/11-operations.md); this document adds the
release-level design around them.

## 9.1 Environments

| Environment | Where | How it is selected | Behaviour |
|---|---|---|---|
| `Development` | A developer machine, a service run from the IDE or `dotnet run` against the infrastructure containers | `ASPNETCORE_ENVIRONMENT=Development` (launch profiles) | Auth off; KYC migrates its write database and job store on start (`Database:MigrateOnStartup=true` in KYC's `appsettings.Development.json` only) |
| `Docker` | The Compose stack, on a developer machine, in CI, or on a single Linux host running Docker | Set by every compose file (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT: Docker`) | Auth off unless the `identity` overlay is added; each service's migrations run once in its `<svc>-migrate` one-shot before the service starts (the apps have `Database__MigrateOnStartup=false`); KYC runs the legacy import (`EventSourcing:ImportLegacyCustomers=true`) |
| `Testing` | In-process API tests (`WebApplicationFactory`) | The test factories | Relay and consumers off (`Messaging:Consumer:Enabled=false`), KYC's background jobs off; SQLite or in-memory fakes; observability off |
| Base (`appsettings.json`, any other name such as `Production`) | Not deployed by this repository | No environment-specific file | Auth on (`Auth:Enabled=true`), no migrations on start, no legacy import: migrations and secrets must come from the deployment platform |

Two deployment targets are in use:

- **Local**: the full stack on a developer machine (`up.sh` / `up.ps1`), host ports bound to `127.0.0.1`.
- **Single Linux Docker host**: the same Compose files and scripts on one Linux server, built from source on that
  host. Nothing differs from local except that the host is shared; the stack's own header comment states it is meant
  for development and CI (several dependencies run without authentication on the internal network `kyc-net`), so the
  host must not expose those ports beyond loopback.

## 9.2 Compose layout

- **Base and overlays.** `devops/compose/compose.yml` (project name `kyc`, network `kyc-net`) holds the KYC API and
  worker, MongoDB, DistCache, Kafka (KRaft) with `kafka-init`, and EventStoreDB. Each `compose.<overlay>.yml` adds one
  capability; `compose.<svc>.observability.yml` and `compose.<svc>.identity.yml` are layered automatically when both
  the service and `observability` / `identity` are named. Later files override earlier ones, so the order is fixed by
  the scripts (for example `mssql` after `postgres`, `identity` after the services).
- **Scripts.** `devops/scripts/up.sh` (bash) and `devops/scripts/up.ps1` (PowerShell) take overlay names, then
  Compose arguments after `--`; without arguments they run `up --build --detach --wait`. They refuse to run without
  the env file (`devops/.env`, or `KYC_ENV_FILE`). Implied overlays: none named means `postgres`; `mssql` adds
  `postgres` (the job store stays in PostgreSQL); `screening` adds `search`; `wallet` or `payout` adds `partners`; `analytics` or `audit` adds
  `compose.clickhouse.yml`.
- **`all`** = `postgres search minio wallet screening payout partners notification accounting web realtime gateway
  analytics audit observability`. **`identity` is opt-in** (`up.sh all identity`): it adds Chabi and switches auth on for
  wallet, screening, payout, accounting, web, realtime, gateway and analytics. E2E and k6 run without it.
- **One-shot init containers** (`kafka-init`, `postgres-init`, `minio-init`, `audit-init`, `analytics-init`,
  `identity-init`, `debezium-init`) run on every start, are idempotent and never delete anything; dependants wait for
  `service_completed_successfully`. Details: [manual 11.1.1](../manual/11-operations.md#1111-one-shot-init-containers).
  **Migration one-shots** (`<svc>-migrate`: the service's own image with `--migrate`, Go consumers `migrate`) apply
  each service's schema the same way, once, before its API and worker start (9.6).
- **Scale mode** (`up.sh <overlays> scale`): `compose.scale.yml` and `compose.<overlay>.scale.yml` set
  `deploy.replicas` (`SCALE_REPLICAS`, default 2) on every API and worker and reset the APIs' host ports
  (`ports: !reset []`), so clients go through the gateway; the web client gets a port range, one per replica, and
  Kafka Connect and the message sandbox stay single. Limits: [manual 11.9](../manual/11-operations.md#119-scaling).
- **Host ports** bind to `127.0.0.1` and are deliberately non-default (KYC API 8080, Wallet 18081, Screening 18082,
  Payout 18083, Kafka Connect 18084, Analytics 18085, Realtime 18086, Accounting 18087, Audit 8090, Gateway 18090, web
  13080, PostgreSQL 15432, PgBouncer 16432, Grafana 13000, ...). Each is a variable in `devops/.env`; the full table
  is in [`devops/README.md`](../../devops/README.md#ports).
- **PgBouncer** (`edoburu/pgbouncer:v1.26.1-p1`, transaction pooling, SCRAM) fronts PostgreSQL 19 for every service.
  Session features go straight to `postgres:5432`: KYC's job store (`ConnectionStrings:JobsConnection`,
  `LISTEN/NOTIFY`) and Debezium's replication connection.
- **`ha` and `scale`.** `up.sh all ha` adds `compose.ha.yml` and each chosen overlay's `compose.<overlay>.ha.yml`:
  three Kafka brokers (RF 3, `min.insync.replicas=2`), a PostgreSQL 19 hot standby with failover slots, two PgBouncers
  with `<db>_ro` routes, a MongoDB replica set and, with `redis`, a Redis replica with three Sentinels; the service files
  only rewrite connection strings (both bouncers, all brokers). `scale` does the same for API and worker replicas. Both
  need fresh volumes when switched on (KRaft voters and replication factors do not change in place). Details:
  [`devops/README.md`](../../devops/README.md#high-availability-the-ha-overlay).
- **Named resources.** Volumes are named `kyc-*-data` and the network `kyc-net`, independent of the checkout
  directory. A new checkout of the repository therefore drives the same project and the same data; this is what makes
  the staged-copy deployment below work. The Kafka broker keeps its data directory in `kyc-kafka-data` (fixed: it
  used to have no volume, so `down` dropped every topic and every message not yet consumed); only `down --volumes`
  deletes it.

## 9.3 Build

| Unit | Build input | Dockerfile targets | Base images |
|---|---|---|---|
| KYC | `microservices/KYC/Dockerfile` | `final` (API), `worker` | `mcr.microsoft.com/dotnet/sdk:10.0` / `aspnet:10.0`, non-root (`$APP_UID`) |
| Wallet, Screening, Payout, Accounting | `microservices/<S>/Dockerfile` | `api`, `worker` | same |
| Notification, Partners | `microservices/<S>/Dockerfile` | `worker` | same |
| Gateway | `microservices/Gateway/Dockerfile` | `gateway` | same |
| Audit, Analytics | `microservices/<S>/Dockerfile` | `consumer`, `api` | `golang:1.27` build, `gcr.io/distroless/static-debian12:nonroot` runtime |
| Realtime | `microservices/Realtime/Dockerfile` | single stage runtime | same as Audit |
| Message sandbox | `tools/message-sandbox/Dockerfile` | `sandbox` | same as Audit |
| Web | `clients/web/Dockerfile` | `deps`, `build`, `runtime` | `${NODE_IMAGE}`, user `node` |

- **.NET**: every service has its own `global.json` (SDK `10.0.100`, `rollForward: latestFeature`, no prereleases),
  `Directory.Build.props` (`net10.0`) and `Directory.Packages.props` (central package management:
  `PackageReference`s carry no version). The .NET images declare a `HEALTHCHECK` on `/health/live` (KYC's is in
  Compose instead).
- **Go**: each Go unit is its own module (`go.mod`, `go 1.26.0`) built with `CGO`-free static binaries; the
  distroless images run the binary's own `healthcheck` subcommand.
- **Image names** are local: Compose tags `<service>:local` (`kyc-api:local`, `wallet-api:local`, ...), CI tags
  `<service>:ci`. Nothing is pushed anywhere; a host builds its images from the checked-out source with
  `up --build`. Third-party images are pinned by tag in the compose files (for example `eventstore/eventstore:24.10.17`,
  `apache/kafka:3.9.0`, `clickhouse/clickhouse-server:25.8`, `quay.io/debezium/connect:3.7.1.Final`); Chabi is built
  from its repository at `CHABI_GIT_REF` unless `CHABI_IMAGE` names a prebuilt image.

## 9.4 CI pipelines

Fourteen GitHub Actions workflows, each with `permissions: contents: read`, a per-ref concurrency group that cancels
superseded runs, and `workflow_dispatch`. Push triggers are `master` and `feature/**` (KYC also `modernize/**`;
storyline `master` only); pull-request triggers use the same path filters (storyline has none).

| Workflow | Paths (besides itself) | Jobs | Builds and tests | Artifacts |
|---|---|---|---|---|
| `kyc-ci.yml` | `microservices/KYC/**`, `devops/**`, `microservices/Audit/**` | `build-and-test`; `end-to-end` (needs the first) | Release build of `KYC.slnx`, fast tests with coverage, Testcontainers integration tests; then the stack `postgres search analytics audit loadtest`, KYC E2E, Audit Go E2E (`-tags e2e`), k6 smoke | `test-results`; `e2e-results` (TRX and `compose.log`) |
| `wallet-ci.yml` | `microservices/Wallet/**` | `build-and-test` | Build, fast and integration tests, `api` and `worker` images | `wallet-test-results` |
| `screening-ci.yml` | `microservices/Screening/**`, `devops/compose/compose.screening.yml`, `devops/debezium/**` | `build-and-test` | Same, integration tests with PostgreSQL and Elasticsearch | `screening-test-results` |
| `payout-ci.yml` | `microservices/Payout/**` | `build-and-test` | Same | `payout-test-results` |
| `partners-ci.yml` | `microservices/Partners/**`, `devops/**`, `docs/events.md` | `build-and-test` | Same, integration tests with PostgreSQL, `worker` image only | `partners-test-results` |
| `notification-ci.yml` | `microservices/Notification/**` | `build-and-test` | Same, `worker` image only | `notification-test-results` |
| `accounting-ci.yml` | `microservices/Accounting/**`, `docs/events.md` | `build-and-test` | Same | `accounting-test-results` |
| `gateway-ci.yml` | `microservices/Gateway/**`, `devops/compose/compose.gateway*.yml` | `build-and-test` | Build, in-process tests, image, smoke run of the image | `gateway-test-results` |
| `audit-ci.yml` | `microservices/Audit/**`, `devops/clickhouse/**` | `build-and-test` | `gofmt`, `go vet`, unit tests with `-race`, integration tests, `consumer` and `api` images | none |
| `analytics-ci.yml` | `microservices/Analytics/**`, `devops/clickhouse/**` | `build-and-test` | Same as Audit | none |
| `realtime-ci.yml` | `microservices/Realtime/**` | `build-and-test` | Same, one image | none |
| `message-sandbox-ci.yml` | `tools/message-sandbox/**` | `build-and-test` | Same, one image | none |
| `web-ci.yml` | `clients/web/**`, `devops/compose/compose.web.yml` | `build-and-test` | `npm ci`, lint, typecheck, tests, production build, image | none |
| `mobile-ci.yml` | `clients/mobile/**` | `build-and-test`; `ios` (only on `workflow_dispatch`, `macos-latest`) | Format check, analyze, tests, debug APK; unsigned iOS debug build | `wallet-mobile-debug-apk` (kept 7 days) |
| `storyline-e2e.yml` | `microservices/**`, `tools/message-sandbox/**`, `devops/**`, `tests/Storyline.EndToEndTests/**` | `storyline` | Stack `postgres search wallet screening payout partners notification accounting` (`--wait-timeout 900`), the six wallet cases | `storyline-e2e-results` (TRX, `compose-ps.log`, `compose.log`) |

Stack jobs copy `devops/.env.example` to `devops/.env` (the `CHANGE_ME` placeholders are valid values for CI),
validate with `up.sh <overlays> -- config --quiet`, start with `up --build --detach --wait`, and always tear down with
`down --volumes`. `.github/scripts/report-failures.py` turns failed tests and restore/build logs into annotations.
`.github/dependabot.yml` covers only KYC's NuGet packages and Docker base images, and the GitHub Actions of every
workflow. Workflow files are pushed over SSH (the repository's `gh` token lacks the `workflow` scope).

**CD**: there is none. A green run proves the images build and the stack starts; deploying is the manual procedure
in 9.7.

## 9.5 Versioning and release

- **Services are not versioned today.** No project sets `Version`, no Go binary embeds one, the repository has no
  tags, and images are tagged `:local`. A deployed release is identified by its **git commit** on `master`.
- **Event contract** versions are in the event names (`kyc.customer-created.v1`); a breaking change is a new name, per
  [`docs/events.md`](../events.md). Elasticsearch indexes version by alias (`kyc-customers` → `kyc-customers-v1`,
  `Search:IndexVersion`; Screening `screening-sanctions-v1`, `screening-checks-v1`).
- **Shared packages.** `Mehedi.Core.SharedKernel` 2.0.0, `Mehedi.Application.SharedKernel` 2.0.0,
  `Mehedi.EventBus.Abstractions` and `.Kafka` 3.2.0, `Mehedi.EventBus.Outbox` 1.0.0 and `Mehedi.Mediator` 1.0.0 are
  NuGet packages released **by tag from their own repositories**. A service adopts a new version by bumping its
  `Directory.Packages.props`; KYC and the four wallet services should move together, because they share the outbox and
  inbox tables' shape and the message headers.
- **Recommended when a real release process is needed**: tag `master` (`vYYYY.MM.DD` or semver), build images with
  that tag instead of `:local`, and record the tag in the deployment log. This is a proposal, not current practice.

## 9.6 Database migration strategy

| Store | Mechanism | When it runs |
|---|---|---|
| KYC write database | EF Core migrations, **one set per provider**: `KYC.Write.Postgres.Infrastructure` and `KYC.Write.MsSql.Infrastructure` (a model change needs both; a unit test per provider checks the snapshot) | Compose: once, in `kyc-migrate` (`kyc-api:local --migrate`), before `api` and `worker`; by hand: on start when `Database:MigrateOnStartup=true` (`Development`) |
| KYC job store (schema `jobs`, PostgreSQL only) | EF migrations in `KYC.BackgroundJobs.Infrastructure/Persistence/Migrations` | Right after the write database, in the same run |
| Wallet, Screening, Payout, Accounting | EF migrations in `<S>.Infrastructure/Persistence/Migrations` | Compose: once, in `<svc>-migrate` (the API image with `--migrate`); the API and the worker start after it |
| Notification, Partners | Same | `<svc>-migrate` (the worker image with `--migrate`) before the worker |
| Accounting ledger guards | Append-only triggers and the deferred debits = credits constraint trigger are SQL inside the `InitialCreate` migration (`LedgerGuards`, PostgreSQL only) | With the migration; a change to a guard is a new migration |
| Screening CDC | The publication `screening_cdc` is created by an EF migration; the replication slot by Debezium | In `screening-migrate`; `debezium-init` registers the connector after it |
| ClickHouse (`audit`, `analytics`) | Databases and users by `devops/clickhouse/audit-init.sh` / `analytics-init.sh`; tables by the Go consumers (Audit creates `audit_events_v2` and copies version 1 once; Analytics recreates its refreshable views every run) | Every start, once, in `audit-migrate` / `analytics-migrate` (`<svc>-consumer migrate`); the consumers run with `*_MIGRATE_ON_START=false` |
| PostgreSQL roles and databases | `devops/postgres/init/01-kyc.sh` (empty volume only), `02-services.sh` (every start via `postgres-init`) | Every start |
| Elasticsearch indexes | Created at startup by the services (KYC's index initializer, Screening's `SearchIndexInitializer`) | Every start; a mapping change is a new index version plus a manual reindex |

Why one-shots: with several replicas (scale mode) every replica migrating on start would race (EF Core takes a
migration lock, but a replica could still start serving against a half-migrated schema, and a failing migration
would crash-loop every replica). The one-shot runs once, and nothing of the service starts unless it exits 0.
Outside compose, `MigrateOnStartup` is `false`: apply migrations as an explicit step (the image with `--migrate`,
`dotnet ef database update` or a migration bundle), preferably against the direct PostgreSQL port rather than
PgBouncer. KYC's `OneCustomerPerOwner` migration refuses to run while an owner has two live customers.

### Event-sourcing cut-over (ADR 0006)

KYC's customer moved from relational tables to EventStoreDB streams
([ADR 0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md)). The cut-over is two steps that run
automatically on the first start of the new version:

1. **Migration `EventSourcedCustomers`** (both providers) renames `Customer` → `legacy_customers` and
   `CustomerDocument` → `legacy_customer_documents`, and creates `event_subscription_checkpoints`. Its `Down` reverses
   the renames: the tables are kept as the way back.
2. **`LegacyCustomerImport`** runs before the API serves and before the worker consumes
   (`InitializeCustomerEventStoreAsync`, gated by `EventSourcing:ImportLegacyCustomers`, `true` only in `Docker`). For
   each legacy row it compares the state the stream rehydrates to with the row and appends one internal
   `CustomerImported` event when they differ, then reserves each live customer's owner. It is idempotent and the
   imported events are never published. The same start creates the publisher's checkpoint at the current end of the
   store, so nothing already in the store is republished.

Consequences for release: rolling back past the cut-over means running the previous version against
`legacy_*` tables that no longer receive changes, so every customer change made after the cut-over would be lost; the
safe rollback is the database dump taken before it (9.8). A later migration will drop the `legacy_*` tables once every
deployment has imported (open in `docs/development-todo.md`).

## 9.7 Deployment procedure (as practised)

On a single Linux Docker host, from source:

1. **Stage a clean copy** of the commit to deploy in a new directory next to the running one (a fresh clone or
   `git archive` of the commit; no local edits). Keep the running copy untouched.
2. **Keep the env file.** Copy the running copy's `devops/.env` into the new one. Never regenerate it: some passwords
   (`POSTGRES_PASSWORD`, `POSTGRES_ADMIN_PASSWORD`, Grafana, SQL Server) are applied only when a volume is first
   initialised. Diff `devops/.env.example` between the two commits and add any new variable.
3. **Back up** before anything changes (9.8 and [operations 10.6](10-operations-and-maintenance.md#106-backup-and-restore)):
   at least a `pg_dump` of every PostgreSQL database, and a copy of the EventStoreDB volume when KYC changes.
4. **Validate**: `devops/scripts/up.sh all -- config --quiet` from the new copy.
5. **Bring the stack up** from the new copy: `devops/scripts/up.sh all -- up --build --detach --wait`. Because the
   project name, volumes and network are fixed, Compose rebuilds the images and recreates only the containers whose
   image or configuration changed; migrations, init containers and the KYC import run on the way. Do not run `down`
   first: it removes the Kafka container and with it every topic and unconsumed message.
6. **Verify health**: `up.sh all -- ps` shows every service healthy and every init and `*-migrate` container exited 0; `curl` the
   `/health/ready` endpoints (table in [10.1](10-operations-and-maintenance.md#101-service-catalogue)); Grafana shows
   traffic and no firing alert.
7. **Run the tests against the deployed stack** (on a stack without `identity`):
   `KYC_E2E_BASE_URL=http://localhost:8080 dotnet test microservices/KYC/tests/KYC.EndToEndTests`;
   `STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests` (with the other
   `STORYLINE_*_URL` variables as in `storyline-e2e.yml`); `up.sh all loadtest -- --profile loadtest run --rm k6`
   (smoke; its thresholds fail the run). These tests write test customers into the deployed databases.

### Rollback

- Keep the **previous copy** and the **dumps** until the new version is verified (step 6 and 7 green, and a period of
  normal operation).
- Code-only change (no migration): run `devops/scripts/up.sh all -- up --build --detach --wait` from the previous copy.
- With a migration: the old code may not run on the new schema. Either apply the migration's `Down`
  (`dotnet ef database update <PreviousMigration>`) and then start the previous copy, or stop the services, restore the
  dumps (and the EventStoreDB volume copy) and start the previous copy. Restoring discards everything written since
  the backup, including events already published to Kafka, so downstream services may hold effects the restored
  database does not know about; prefer `Down` when it is lossless.
- Accounting is append-only by design: a wrong posting is corrected with a reversal
  (`POST /api/journal-entries/{id}/reversal`), not by restoring.

## 9.8 Configuration and secrets

- All Compose configuration comes from `devops/.env`, created from `devops/.env.example` (git-ignored). Every required
  secret has a `CHANGE_ME_*` placeholder; Compose stops with *Set … in devops/.env* when one is missing. Replace all
  of them on any shared host; the placeholders are valid only for CI.
- Values must avoid `$` (Compose interpolation); `IDENTITY_DB_PASSWORD` must be URL-safe.
- Secrets never go into `appsettings*.json`: services get them from environment variables (Compose), user-secrets
  (local IDE runs) or, outside this repository, a secret store. PgBouncer writes its `userlist.txt` inside the
  container at start; Debezium reads `SCREENING_CDC_PASSWORD` from its environment, never from the connector config.
- Rotation: [manual 11.8](../manual/11-operations.md#118-password-rotation). Earlier git history contains development
  passwords in `appsettings.*.json`: treat them as compromised.
- Non-secret settings: each service's `appsettings.json` (defaults) and `appsettings.Docker.json`; Compose overrides
  with `Section__Key` variables. KYC's are documented in `microservices/KYC/docs/configuration.md`.

## 9.9 Release checklist

- [ ] Every affected service's CI workflow is green on the commit; `storyline-e2e.yml` is green on `master`.
- [ ] A model change has migrations: both KYC write providers, the job store if touched, and the snapshot tests pass.
- [ ] An event change follows `docs/events.md` (new version name for a breaking change; topics added to
      `devops/kafka/topics.txt`).
- [ ] `devops/.env.example` diff reviewed; new variables added to the host's `devops/.env`.
- [ ] Mehedi.* package bumps applied consistently across the services that share the outbox/inbox.
- [ ] Backups taken: `pg_dump` per database, EventStoreDB volume (KYC changes), ClickHouse `audit` if the Audit schema
      changes.
- [ ] Clean copy staged; previous copy kept.
- [ ] `up.sh all -- config --quiet` passes; `up.sh all -- up --build --detach --wait` returns 0.
- [ ] `up.sh all -- ps`: everything healthy, init containers exited 0.
- [ ] KYC E2E, Storyline E2E and k6 smoke pass against the deployed stack.
- [ ] Grafana: no firing alert, outbox backlog drains, no new messages on `*.dlq` topics.
- [ ] Previous copy and dumps kept until the release is accepted; then removed.
