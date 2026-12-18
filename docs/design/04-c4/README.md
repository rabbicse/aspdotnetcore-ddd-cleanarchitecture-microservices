# 04. C4 model: the Digital Wallet System

The system drawn at C4 levels 1 to 3 (context, containers, components) plus a deployment view. Every
diagram is an [Archify](https://github.com/tt-a1i/archify) source (`<name>.json`) with an interactive page
(`<name>.html`: open it locally for focus, notes and source links) and a static SVG for GitHub. Each component in the
JSON cites the files it was drawn from, pinned to a commit (`meta.repository.revision`).

| Level | Diagram | Shows |
|---|---|---|
| 1 | [System context](c4-context.svg) ([interactive](c4-context.html)) | The system, its two kinds of user and the systems around it |
| 2 | [Containers](c4-container.svg) ([interactive](c4-container.html)) | Clients, gateway, every API, Worker and Go service, Kafka and the data stores |
| 3 | [KYC components](c4-component-kyc.svg) ([interactive](c4-component-kyc.html)) | Inside KYC.API and KYC.Worker |
| 3 | [Wallet components](c4-component-wallet.svg) ([interactive](c4-component-wallet.html)) | Inside Wallet.API and Wallet.Worker |
| - | [Deployment](c4-deployment.svg) ([interactive](c4-deployment.html)) | The compose project on one Linux Docker host, and CI |

Colours follow the legend under each diagram, not a C4 convention. Arrows point from the caller to the callee (or from
the writer to the store); the label says what flows and, where it matters, over which protocol.

## 1. System context

![C4 level 1: system context](c4-context.svg)

**What it shows.** The Digital Wallet System as one box: everything in this repository, the web and mobile clients
included. Customers onboard and move money; operators (Chabi role `operator`) review KYC and read reports. Around it:
Chabi, the identity provider; the card gateway and the bank; the message sandbox that receives emails; GitHub Actions,
which builds and tests the code.

**How to read it.** Customer and operator reach the system over HTTPS JSON (customers also over a WebSocket for live
updates). The system signs users in with Chabi's REST API and verifies its RS512 tokens against the JWKS. Dashed
arrows are not network calls to a real partner: see below.

**Deliberately left out or qualified.**

- The card gateway and the bank are **simulated inside the system**, by the Partners service (`Partners.Worker`,
  database `partners`), which Wallet and Payout reach only through Kafka request and result topics. They are drawn
  where a real partner would sit, and labelled as simulated.
- Chabi is a separate repository (`rabbicse/chabi`), built and run only by the opt-in compose overlay `identity`.
  Without it, auth is off in the APIs.
- The message sandbox (`tools/message-sandbox`) is a real container that accepts SMTP and an SMS endpoint and
  delivers nothing; Notification sends email only.
- Observability (OpenTelemetry, Jaeger, Prometheus, Loki, Grafana) runs inside the system boundary and is not drawn.

## 2. Containers

![C4 level 2: containers](c4-container.svg)

**What it shows.** Every deployable unit and where data lives. Each .NET service is an API container and a Worker
container (Notification is a Worker only) with its own PostgreSQL database. Partners is a Worker only (the fake card
gateway and fake bank). Audit, Analytics and Realtime are Go services; Audit and Analytics each run a consumer and an
API, drawn as one box. Kafka in the middle is the only link
between services.

**How to read it.**

- Left of Kafka: KYC (with its stores: EventStoreDB, MongoDB, DistCache or Redis, MinIO, its `kyc` database),
  Screening (with Debezium on Kafka Connect), Elasticsearch, ClickHouse, Audit and Analytics. Right of Kafka: Wallet,
  Payout, Partners, Accounting and Notification. Each framed group is one service.
- `relay` arrows go from an API to Kafka: the API runs its service's outbox relay, also for rows its Worker staged.
  `consume` arrows go from Kafka to a Worker, which reads behind an inbox and dead-letters to `<service>.dlq`.
- Each "DB" box is that service's database on the one shared PostgreSQL server, reached through PgBouncer in
  transaction mode. Two exceptions connect to `postgres:5432` directly: KYC's job store (it needs `LISTEN/NOTIFY`) and
  Debezium (logical replication of `sanctions_entries` and `screening_checks`).
- **The edge:** the web app (through its Next.js server proxy `/backend/*`) and the mobile app reach KYC, Wallet and
  Realtime only through the YARP gateway (`/kyc`, `/wallet`, `/realtime/ws`; it also routes `/screening`, `/payout`,
  `/analytics`, `/accounting`); the message sandbox and Chabi stay direct.
- **The partners:** Wallet.API's relay stages card charge requests and Payout.API's relay bank payment requests on
  the `partners.*-requests` topics; Partners.Worker consumes them and relays its own answers to the
  `partners.*-results` topics, which Wallet.Worker and Payout.Worker consume. Nothing calls a partner over HTTP.

**Deliberately left out.**

- Token verification arrows from every API, Realtime and the gateway to Chabi (each verifies locally against the
  cached JWKS), and Chabi's own `identity` database.
- PgBouncer and the PostgreSQL server as separate boxes (see the deployment view), and the observability stack.
- Secondary client paths: the browser and the mobile app PUT documents straight to MinIO at presigned URLs, and read
  a customer's inbox from the message sandbox (`GET /api/messages?to=`).
- Some KYC reads, to keep the drawing legible: KYC.API also reads MongoDB on a cache miss, searches Elasticsearch and
  queries ClickHouse, and KYC.Worker invalidates the cache. The KYC component diagram has all of them.
- The read APIs operators call directly (Screening, Payout, Accounting, Analytics, Audit).

## 3a. Components: KYC

![C4 level 3: KYC.API and KYC.Worker](c4-component-kyc.svg)

**What it shows.** The classes (or small groups of classes) inside KYC.API and KYC.Worker and the stores they touch.
The customer is event sourced: its stream `customer-{id}` in EventStoreDB is the source of truth.

**How to read it.**

- Write path, top row: Controllers → Mehedi.Mediator pipeline (`LoggingBehavior` → `ValidationBehavior` → handler) →
  command handlers → `Customer` aggregate, then "Repository + unit of work" (`EventSourcedCustomerRepository`,
  `EventSourcedUnitOfWork`) appends through `KurrentEventStreamStore` (`IEventStreamStore`) to EventStoreDB at the
  expected revision. `EventSourcedIdempotencyStore` keeps `Idempotency-Key`s; `S3DocumentStorage` issues presigned
  MinIO URLs; `POST /api/customers/async` goes through `PostgresJobScheduler`, and `JobWorker` sends
  `CreateCustomerCommand` back through the pipeline.
- Publishing: `CustomerEventPublisher` follows the store's `$all` (prefix `customer-`) and writes outbox rows and its
  checkpoint in one transaction; the outbox relay (Mehedi.EventBus.Outbox) sends them to `kyc.customers`.
- Read path, left: query handlers → `DistributedCacheService` (cache-aside over DistCache or Redis) →
  `CustomerQueryRepository` (MongoDB) on a miss; `ElasticsearchCustomerSearch`; `ClickHouseKycAnalytics`.
- KYC.Worker (framed): the consumers (groups `kyc-projections` and `kyc-screening`, behind the inbox) call
  `CustomerProjectionHandler`, which rebuilds the customer from its stream and runs the three `ICustomerProjection`s
  (Mongo, Search, Analytics) and invalidates the cache; and `ScreeningResultHandler`, which appends Verify or Reject.

**Deliberately left out.** Auth (`KYC.Identity.Infrastructure`, `ICurrentCaller`), OpenTelemetry, health checks,
`IdempotencyKeyCleanup` as its own box, `CustomerMetricsHandler`, the legacy import, the SQL Server write-store
variant, and the worker's own use of the repository and stream store classes (drawn as direct arrows to EventStoreDB).
Everything above the data stores runs in KYC.API; only the framed group runs in KYC.Worker.

## 3b. Components: Wallet

![C4 level 3: Wallet.API and Wallet.Worker](c4-component-wallet.svg)

**What it shows.** Wallet.API's request path, the two sagas split across the API (start) and the Worker (end), and
the shared persistence classes.

**How to read it.**

- Top: the clients come in through the gateway's `/wallet` route. Controllers → pipeline → command handlers
  (`TopUpWalletCommandHandler`, `RequestTransferCommandHandler`, `RequestWithdrawalCommandHandler`). A top-up stores a
  `Pending` `TopUp`, its key and `wallet.card-charge-requested.v1` in one transaction and answers `202`. A transfer or
  withdrawal places a hold and stages a request to `screening.requests` or `payout.requests`.
- `UnitOfWork` saves everything in one transaction and stages integration events through `IOutbox`;
  `EfIdempotencyStore` keeps keys per operation and wallet, and `IdempotencyKeyCleanupService` deletes them after
  24 h. "Repositories + EfLedger" covers the four repositories and the double-entry ledger.
- The outbox relay runs in Wallet.API only (`RelayEnabled` is false in the Worker) and publishes to `wallet.events`,
  `partners.card-charge-requests`, `screening.requests` and `payout.requests`.
- Wallet.Worker (framed): one consumer group behind the inbox reads `kyc.customers` (customer verified →
  `OpenWalletCommandHandler`), `partners.card-charge-results` (`CardChargeResultHandlers`: approved → credit,
  declined → `Declined`), `screening.results` (`TransferScreeningResultHandlers`: cleared → capture, flagged →
  release) and `payout.results` (`PayoutResultHandlers`: succeeded → capture, failed → release). Releases are the
  compensation steps. `TransferTimeoutService` rejects transfers still in screening after `Sagas:TransferTimeout`
  (`screening-timeout`, hold released); `PendingSagaMonitor` counts waiting top-ups and withdrawals for the
  `TopUpsStuckPending` and `WithdrawalsStuckPending` alerts.

**Deliberately left out.** Auth (Chabi JWT, `HttpCurrentCaller`), OpenTelemetry, health checks and migrations. The
worker handlers reach wallet DB through the same repositories, ledger and unit of work classes; they are drawn as
direct arrows. Partners, Screening and Payout, which answer the top-up and the sagas, are on the container diagram.

## 4. Deployment

![Deployment: one Linux Docker host](c4-deployment.svg)

**What it shows.** One Linux Docker host running the compose project `kyc` (network `kyc-net`). Each box is one
compose overlay with its containers and host ports; the small tag says when it runs (`always`, `default`, in `all`,
or `opt-in`).

**How to read it.**

- `devops/scripts/up.sh <overlays>` layers the files in `devops/compose` and runs
  `docker compose --env-file devops/.env ... up --build --detach --wait`. `all` = postgres search minio wallet
  screening payout partners notification accounting web realtime gateway analytics audit observability (`wallet` and
  `payout` also pull in `partners`). Kafka keeps its data in the volume `kyc-kafka-data`. `identity`, `redis`,
  `mssql` and `loadtest` are opt-in; with `identity` the per-service `compose.<svc>.identity.yml` files turn auth on.
- Service images are built on the host (`*:local`); base images come from public registries; Chabi is built from
  its Git repository at a pinned commit. Nothing is pushed to a registry.
- Host ports bind to `127.0.0.1` and are non-default (for example KYC API 8080, Wallet 18081, gateway 18090, Grafana
  13000).
- GitHub Actions runs one workflow per service, client and tool on GitHub-hosted runners. `kyc-ci.yml` and
  `storyline-e2e.yml` start their own compose stack on the runner for E2E and k6 tests. No workflow deploys to the
  host.

**Deliberately left out.** The host's address, credentials and `devops/.env` values. How the host is reached from
outside is not defined in the repository (no reverse proxy or TLS), so it is not drawn.

## Regenerating

Archify is installed as a project skill in `.claude/skills/archify`. From the repository root, after editing
`<name>.json`:

```bash
node .claude/skills/archify/bin/archify.mjs finalize architecture \
  docs/design/04-c4/<name>.json docs/design/04-c4/<name>.html --repo-root . --quality showcase
node .claude/skills/archify/bin/export-svg.mjs docs/design/04-c4/<name>.html docs/design/04-c4/<name>.svg auto
```

`finalize` validates the JSON, renders the page and checks it in a real browser; `--repo-root` verifies each cited
source against the commit in `meta.repository.revision`, so move that revision forward when the cited code changes.
`export-svg` needs Chrome or Chromium and refuses to overwrite: delete the old SVG first. Do not commit the
`*.delivery.json` receipts or the `.archify/` folder.
