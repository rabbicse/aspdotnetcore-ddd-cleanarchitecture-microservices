# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository shape

A showcase of DDD, Clean Architecture, CQRS, event sourcing and event-driven microservices in ASP.NET Core / .NET 10.
Each service under `microservices/` is self-contained (its own solution, `global.json`, `Directory.Build.props`,
`Directory.Packages.props`, Dockerfile and docs). Local/CI infrastructure (Compose files, env template, Postgres/PgBouncer,
observability configs, helper scripts) lives in the root `devops/` folder; see `devops/README.md`. **KYC** is the complete reference service; the
commands below run from `microservices/KYC`. Identity is not a service in this repo: [Chabi](https://github.com/rabbicse/chabi) (Go) is the
identity provider, run by the compose overlay `identity`; the APIs only verify its RS512 JWTs (`docs/identity.md`).

Each service and client has its own `CLAUDE.md` with its design and rules. Read it before changing that service, or
when a change crosses into it:

| Folder | What it is |
|---|---|
| `microservices/KYC` | Reference service: event-sourced `Customer`, documents, jobs, search |
| `microservices/Wallet` | Wallets, double-entry ledger, transfer and withdrawal sagas (:18081) |
| `microservices/Screening` | Sanctions and transfer screening, Elasticsearch fed by Debezium (:18082) |
| `microservices/Payout` | Bank payouts with retries (:18083) |
| `microservices/Partners` | Fake card gateway and fake bank, reached only through Kafka (worker only) |
| `microservices/Notification` | Emails over SMTP (worker only) |
| `microservices/Accounting` | General ledger (:18087) |
| `microservices/Gateway` | YARP API gateway; all client traffic goes through it (:18090) |
| `microservices/Audit` | Go: audit trail of event envelopes in ClickHouse |
| `microservices/Analytics` | Go: business analytics in ClickHouse (:18085) |
| `microservices/Realtime` | Go: WebSocket push of ids and statuses (:18086) |
| `clients/web`, `clients/mobile` | Next.js and Flutter clients (design system: `DESIGN.md`, product: `PRODUCT.md`) |

`tools/message-sandbox` (Go) is a fake SMTP + SMS provider with an inbox page and `GET /api/messages?to=`.
`tests/Storyline.EndToEndTests` (own `global.json`/props) is the cross-service E2E of the six wallet cases: it skips unless a `STORYLINE_*_URL` var is set (`STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests`; CI `storyline-e2e.yml` on overlays `postgres search wallet screening payout partners notification accounting`).

The event contract (topics, keys, payloads, headers, DLQs, versioning) is `docs/events.md`; `kafka-init` creates the
topics up front from `devops/kafka/topics.txt`. Each service has its own PostgreSQL database and role (`wallet`,
`screening`, `payout`, `notification`, `accounting`, `partners`, and `identity` for Chabi; `devops/postgres/init/02-services.sh`), reached through PgBouncer in transaction
mode. `docs/wiki/How-to-add-a-service.md` is the checklist for a new service. `docs/wallet/README.md` is the wallet design (core cases, sagas, topics, event names) and `docs/wallet/diagrams/` holds the
Archify diagrams (`<name>.json` source → `.html` + `.svg`; Archify is installed as a project skill in `.claude/skills`).
`docs/system-design/` holds the whole-system diagrams the README shows (architecture, event backbone, sagas, idempotency
layers, onboarding, Clean Architecture), indexed by its `README.md`; regenerate the `.html`/`.svg` when a `.json` changes.

## Shared conventions

Wallet, Screening, Payout, Partners, Notification and Accounting share KYC's slim layout (`<S>.slnx`, Domain / Application / Infrastructure / API / Worker, tests, `<s>-ci.yml`;
Notification and Partners have no API); build and test with `dotnet test <S>.slnx` from `microservices/<S>`. Their APIs verify Chabi
tokens (`Infrastructure/Authentication`, `Auth:*`, off in `Development`, `Docker` and `Testing`). Unlike KYC, they build
on the shared kernels: the Domain's only dependency is `Mehedi.Core.SharedKernel` (a thin local SeedWork keeps
`AggregateRoot` and `DomainException`), and the Application uses `Mehedi.Application.SharedKernel`'s `LoggingBehavior`
(`ValidationBehavior` stays local). Messaging is wired like KYC's, on Mehedi.EventBus.Abstractions/Kafka 3.2.0 and
Mehedi.EventBus.Outbox 1.0.0: a `<S>DbContext` on the service's PostgreSQL database with the outbox and inbox tables
(Notification: inbox only), EF migrations (`dotnet ef ... --output-dir Persistence/Migrations`), a unit of work that
stages mapped domain events through `IOutbox`, the relay in the API, and the Worker consuming its topics behind the
inbox (dead letters to `<s>.dlq`). `Testing` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`)
and the test factories use SQLite.

The DDD rules all .NET services follow (KYC is the model: the aggregate decides, transitions are idempotent by state,
self-validating value objects, write ports in the Domain, a `Version` concurrency token on every aggregate, consumers
that turn bad input into a terminal domain outcome instead of a dead letter) are the project skill
`.claude/skills/kyc-ddd-patterns/SKILL.md`; read it before adding or changing an aggregate, command or consumer.

Cross-service rules:

- Personal data in events. Integration events carry ids, statuses and times only, with one deliberate exception:
  `kyc.customer-created.v1` and `kyc.customer-updated.v1` also carry the customer's name (`firstName`, `lastName`) so
  Screening can screen it. No other event may carry the name, and no event carries any other personal data (birth date,
  address, rejection reason). `kyc.customer-verified.v1` alone also carries the nullable `ownerId` (the Chabi `sub`
  that registered the customer, a pseudonymous id) so Wallet can tie the wallet to its user; no other event carries
  the owner id. A consumer that stores the name (Screening) owns its retention; the Audit service reads
  only the envelope (key and `event-*` headers), never the payload.
- Every service follows `docs/idempotency.md` (`Idempotency-Key` on creating POSTs, inbox on consumers).
- Migrations never run in an app replica: compose's one-shot `<svc>-migrate` runs the service's image with `--migrate`
  (Go consumers: `migrate`) once, and the apps run with `Database__MigrateOnStartup=false` (`*_MIGRATE_ON_START=false`).
  The `scale` overlay (`compose.scale.yml` + `compose.<overlay>.scale.yml`) then runs every API and worker as
  `SCALE_REPLICAS` (2) replicas without host ports (through the gateway); see `devops/README.md` *Scale mode*.
- Postgres is reached through PgBouncer in transaction mode: no session state, no `LISTEN` through it, and never
  `EnableRetryOnFailure` in KYC's write side.

## Commands (from `microservices/KYC`)

Use `KYC.slnx` (the XML solution format).

```bash
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests, no Docker
dotnet test  tests/KYC.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet test  tests/KYC.Domain.UnitTests --filter "FullyQualifiedName~CustomerTests"   # single class/test

# full stack (compose lives in <repo>/devops/compose; scripts layer the overlays; up.ps1 on Windows)
cp ../../devops/.env.example ../../devops/.env && ../../devops/scripts/up.sh all   # API on :8080
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests   # E2E skips itself if the var is unset
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6    # k6 smoke (K6_SCENARIO=load|stress|spike)
../../devops/scripts/up.sh all down --volumes                                # stop, delete data

# Every model change needs a migration for BOTH write providers (a unit test per provider checks the snapshot):
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.Postgres.Infrastructure \
  --startup-project src/Presentation/KYC.API
Database__Provider=SqlServer dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.Write.MsSql.Infrastructure \
  --startup-project src/Presentation/KYC.API
dotnet ef migrations add <Name> \
  --project src/Infrastructures/KYC.BackgroundJobs.Infrastructure --output-dir Persistence/Migrations   # job store (PostgreSQL)
```

- Package versions live only in `Directory.Packages.props` (central package management); `PackageReference`s carry no `Version`.
- The mediator is [Mehedi.Mediator](https://github.com/rabbicse/mehedi.mediator) (MediatR-style API, no license key); never add
  MediatR or Hangfire back. `AddMediator` is safe to call once per assembly (infrastructure projects register their own
  notification handlers); behaviors are added in order with `AddOpenBehavior` and must constrain `TRequest : IRequest<TResponse>`.
  Domain-event envelopes are plain records: Mehedi.Mediator needs no `INotification` marker.
- Tag Docker-dependent test classes `[Trait("Category", "Integration")]` (or `"E2E"`) so the fast filter excludes them.
- CI (`.github/workflows/kyc-ci.yml`) builds in Release, runs fast + integration tests, then E2E and k6 smoke against the
  `devops/compose` stack (postgres + search + analytics overlays).
- Compose overlays: `postgres` (default write store, PgBouncer), `mssql` (layered on postgres; jobs stay in Postgres), `redis` (cache), `search`,
  `analytics` (KYC's ClickHouse analytics plus the Go Analytics service, API :18085), `audit` (Go audit trail; it and
  `analytics` share `compose.clickhouse.yml`, added by the scripts), `observability` (with it the scripts add
  `compose.<svc>.observability.yml` for wallet/screening/payout/partners/notification/accounting/audit/analytics),
  `minio` (S3 object storage for documents and photos: private bucket `kyc-documents`, a least-privilege user; with `ha` four erasure-coded nodes behind HAProxy, still `minio:9000`),
  `identity` (Chabi, built from source; database `identity`; `identity-init` creates tenant, `operator` role, app `wallet-app` and PATCHes its WebAuthn/`track_devices` settings and the tenant's `mfa_remember_days` every run; MFA (`CHABI_MFA_KEY`, required), passkeys, reset/verification links to the web app; with `notification` Chabi mails the sandbox: `compose.identity.notification.yml`), `gateway` (YARP, :18090),
  `wallet` (wallet-api `127.0.0.1:18081` + wallet-worker), `screening` (:18082; implies `search`, adds Kafka Connect/Debezium REST :18084 + `debezium-init`), `payout` (:18083), `partners` (partners-worker, no port; `wallet` and `payout` imply it), `notification`
  (Notification.Worker + message sandbox: UI/API :18099, SMTP :11025), `accounting` (:18087 + accounting-worker), `web` (Next.js on :13080, implies `gateway`; Grafana keeps :13000),
  `realtime` (WebSocket push, :18086), `scylla` (opt-in, not in `all`: ScyllaDB CQL `127.0.0.1:19042` + `scylla-init`,
  Wallet's activity feed read model, `WalletActivity__*`; with `ha` three nodes, RF 3, `LOCAL_QUORUM`), `shard` (opt-in,
  not in `all`, implies `wallet`: Wallet's second physical shard `postgres-shard-2` with database
  `wallet_02` (`127.0.0.1:15434`, virtual shards 32-63; `wallet` keeps 0-31) + `postgres-shard-2-init`, PgBouncer route
  `wallet_02` (`PGBOUNCER_REMOTE_DATABASES`), the shard map on `wallet-*` (it seeds the map catalog; over existing data
  the rows stay where they are until the one-shot `wallet-reshard`, profile `reshard`, moves virtual shards:
  `-- run --rm wallet-reshard move --vshards 32-63 --to wallet_02`; drill `devops/drills/wallet-reshard`); with `ha`
  `postgres-shard-2-standby` and `wallet_02_ro`), `loadtest`. `all` = postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability;
  `identity` stays opt-in, and with it `compose.<svc>.identity.yml` turns auth on for wallet/screening/payout/accounting/realtime/gateway and
  switches web to Chabi sign-in. One-shot init containers (`postgres-init`, `kafka-init`, `minio-init`, `audit-init`, `identity-init`, `debezium-init`, `scylla-init`, `postgres-shard-2-init`) run on every start and are
  idempotent. Pass the same overlay list to every compose command; host ports are non-default.

Other .NET services, from `microservices/<S>` (startup project is `<S>.Worker` for Notification and Partners; Gateway has no database):

```bash
dotnet test <S>.slnx --filter "Category!=Integration&Category!=E2E"   # no Docker; without the filter, Testcontainers runs too
dotnet ef migrations add <Name> --project src/Infrastructures/<S>.Infrastructure \
  --startup-project src/Presentation/<S>.API --output-dir Persistence/Migrations
```

Go services (Audit, Analytics, Realtime), from their folder: `go test ./...`, `go test -tags integration ./internal/...` (Docker);
keep `gofmt -l .` empty and `go vet -tags integration,e2e ./...` clean, as Audit's CI requires.
