# devops: local and CI infrastructure

Everything needed to run the digital wallet in Docker, for development and for CI: KYC and its dependencies, the
Wallet, Screening, Payout, Partners and Notification services, the audit trail, business analytics, the message sandbox, the
web client and the API gateway, on shared
groundwork: one PostgreSQL database per service, every Kafka topic created up front, and MinIO object storage.
The stack is split into Compose files that you layer with `-f`; the helper scripts do the layering for you.

```text
devops/
├── .env.example                 every variable; copy to devops/.env (git-ignored)
├── compose/
│   ├── compose.yml              base: network kyc-net, the API, MongoDB, DistCache, Kafka (KRaft) + kafka-init, EventStoreDB
│   ├── compose.postgres.yml     PostgreSQL 19 + PgBouncer (default write store), postgres-init (service databases)
│   ├── compose.mssql.yml        SQL Server 2022 write store (layered on top of compose.postgres.yml)
│   ├── compose.redis.yml        Redis 7 as the cache instead of DistCache (Cache__Provider=Redis)
│   ├── compose.search.yml       Elasticsearch 9.6 single node
│   ├── compose.minio.yml        MinIO object storage + minio-init (bucket kyc-documents, its service user)
│   ├── compose.identity.yml     Chabi identity provider + identity-init (tenant, operator role, wallet-app)
│   ├── compose.wallet.yml       wallet-api (:18081) + wallet-worker
│   ├── compose.screening.yml    screening-api (:18082) + screening-worker + kafka-connect/Debezium (:18084) + debezium-init
│   ├── compose.payout.yml       payout-api (:18083) + payout-worker (retries; the bank is in Partners)
│   ├── compose.partners.yml     partners-worker: fake card gateway + fake bank, reached only through Kafka
│   ├── compose.notification.yml notification-worker + message-sandbox (UI/API :18099, SMTP :11025)
│   ├── compose.accounting.yml   accounting-api (:18087) + accounting-worker (the general ledger)
│   ├── compose.web.yml          the Next.js web client (:13080)
│   ├── compose.realtime.yml     Realtime: live updates over WebSocket (Go; ws://localhost:18086/ws)
│   ├── compose.realtime.observability.yml  traces from Realtime (added with realtime + observability)
│   ├── compose.gateway.yml      the YARP API gateway (:18090): /kyc, /wallet, /screening, /payout, /analytics, /accounting, /realtime
│   ├── compose.gateway.observability.yml  gateway traces, metrics and logs over OTLP (added with gateway + observability)
│   ├── compose.scylla.yml       ScyllaDB (CQL :19042) + scylla-init: Wallet's activity feed store (opt-in, not in all)
│   ├── compose.wallet.scylla.yml  turns Wallet's activity feed on (added with wallet + scylla)
│   ├── compose.observability.scylla.yml  Scylla scrape + alerts (added with scylla + observability)
│   ├── compose.shard.yml        Wallet's second shard: postgres-shard-2 (database wallet_02) + its init, the 32+32 shard map, wallet-reshard (opt-in)
│   ├── compose.shard.ha.yml     ha: postgres-shard-2-standby and wallet_02_ro on both bouncers (added with shard + ha)
│   ├── compose.shard.observability.ha.yml  exporters of the second shard's pair, job postgres-shard-2 (shard + observability + ha)
│   ├── compose.<svc>.identity.yml  wallet, screening, payout, accounting, web, realtime, gateway: auth on / Chabi sign-in (added with identity)
│   ├── compose.identity.notification.yml  Chabi's emails to the message sandbox over SMTP (added with identity + notification)
│   ├── compose.clickhouse.yml   ClickHouse 25.8 server (added automatically with analytics or audit)
│   ├── compose.clickhouse.ha.yml  ha: replica clickhouse-2 + 3 ClickHouse Keepers (added with analytics or audit + ha)
│   ├── compose.analytics.yml    KYC analytics (database "kyc") + the Analytics service: analytics-init, -consumer, -api (Go; :18085)
│   ├── compose.analytics.observability.yml  analytics traces, Grafana ClickHouse plugin (added with analytics + observability)
│   ├── compose.analytics.identity.yml       Analytics API requires analytics:read (added with analytics + identity)
│   ├── compose.audit.yml        audit trail: audit-init, audit-consumer, audit-api (Go; database "audit")
│   ├── compose.observability.yml  OpenTelemetry Collector, Jaeger v2, Prometheus, Loki 3, Grafana
│   ├── compose.audit.observability.yml  traces from the audit services (added with audit + observability)
│   ├── compose.<svc>.observability.yml  wallet, screening, payout, partners, notification, accounting: OTLP export on (added with <svc> + observability)
│   ├── compose.ha.yml           ha overlay: 3 Kafka brokers (RF 3, min ISR 2), MongoDB replica set rs0 (+ mongo-keyfile, mongo-init)
│   ├── compose.<overlay>.ha.yml postgres (hot standby, failover slots, pgbouncer-2, <db>_ro), redis (replica + 3 Sentinels),
│   │                            screening (Connect RF 3, slot.failover), observability (PostgreSQL exporters, ha alerts),
│   │                            minio (4 erasure-coded nodes behind HAProxy, still named minio),
│   │                            scylla (3 nodes, RF 3; wallet.scylla.ha, observability.scylla.ha with it),
│   │                            and every service's connection strings (both bouncers, all brokers); added with ha
│   └── compose.loadtest.yml     k6 (profile "loadtest")
├── debezium/                    screening-cdc.json (Screening's CDC connector) + register.sh (debezium-init, every start)
├── clickhouse/audit-init.sh     creates database "audit" and users audit_writer / audit_reader (every start)
├── clickhouse/analytics-init.sh creates databases "analytics", "analytics_daily" and users analytics_writer / analytics_reader
├── clickhouse/ha/               ha: keeper.xml (Keeper ensemble), replication.xml (Keeper, macros, :9363), profile.xml
├── identity/identity-init.sh    Chabi tenant "wallet", role operator, application wallet-app (every start)
├── drills/shard-primary-down.sh  the drill "one Wallet shard's primary down" (+ shard_traffic.py, its traffic and checks)
├── kafka/
│   ├── topics.txt               every topic of docs/events.md, plus Screening's CDC and Kafka Connect topics
│   └── kafka-init.sh            creates the missing ones (every start)
├── minio/minio-init.sh          bucket kyc-documents and its least-privilege user (every start)
├── minio/haproxy.cfg            ha: the load balancer in front of minio-1..4; minio-heal.sh heals a returning node
├── mongo/rs-init.js             ha: replica set rs0 (initiate / add members) and user kyc (mongo-init, every start)
├── observability/               collector, Prometheus, Loki and Grafana configuration + KYC, Wallet services and Wallet business
│                                dashboards; alerts/ holds the Prometheus alerting rules and their promtool tests;
│                                ha: alerts-ha/ (replication rules + tests), scrape.d.ha/, postgres-exporter/queries.yaml,
│                                ha-overlays/<overlay>/ (search, screening, shard: per-overlay scrape jobs and rules)
├── scylla/                      wallet-activity.cql (the feed's tables), scylla-init.sh (keyspace + tables, every start),
│                                rackdc/ (one rack per node)
├── postgres/
│   ├── init/01-kyc.sh           creates role and database "kyc" on first start
│   ├── shard/init.sh            the shard overlay: role "wallet" (may move virtual shards) and database wallet_02 on postgres-shard-2
│   ├── init/02-services.sh      roles + databases wallet, screening, payout, notification, accounting, partners, identity, and the
│   │                            replication role screening_cdc (first and every start)
│   ├── pgbouncer/               pgbouncer.ini.template + entrypoint.sh (renders config and userlist from env)
│   └── ha/                      ha: pg_hba.conf, replication.sh (postgres-init), standby-entrypoint.sh (pg_basebackup -R),
│                                maintenance.sh (pg-maintenance: per-table autovacuum, REPACK (CONCURRENTLY))
├── drills/wallet-reshard/       drill.sh + load.py: move Wallet's virtual shards 32-63 under load (shard overlay)
└── scripts/up.sh, up.ps1        layer the overlays you name and run a docker compose command
```

## Quick start

From the repository root:

```bash
cp devops/.env.example devops/.env                # then replace every CHANGE_ME value
devops/scripts/up.sh                              # API + base services + PostgreSQL/PgBouncer
```

```powershell
Copy-Item devops/.env.example devops/.env
.\devops\scripts\up.ps1
```

The API is on <http://localhost:8080> once `up` returns (it waits for every healthcheck).
Stop with `devops/scripts/up.sh <same overlays> down`; add `--volumes` to delete the data too.

## Combinations

The scripts take overlay names, then optionally docker compose arguments (after `--`, or simply after the first
word that is not an overlay name). With no compose arguments they run `up --build --detach --wait`.

| Goal | Command |
|---|---|
| Default (PostgreSQL write store) | `up.sh` or `up.sh postgres` |
| Everything | `up.sh all` (= `postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability`; add `identity` for auth: `up.sh all identity`) |
| Wallet services | `up.sh postgres wallet screening payout notification` (`wallet` and `payout` bring `partners`; Wallet API on <http://localhost:18081>, Screening <http://localhost:18082>, Payout <http://localhost:18083>, message sandbox <http://localhost:18099>; `screening` brings Elasticsearch and Kafka Connect on <http://localhost:18084>) |
| Every API and worker as 2 replicas | `up.sh all scale` (see *Scale mode* below; only the gateway, the web client and the dev tools keep host ports; `SCALE_REPLICAS=3` for three) |
| Storyline E2E (the six core cases) | `up.sh postgres wallet screening payout partners notification accounting`, then `STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests` ([README](../tests/Storyline.EndToEndTests/README.md); CI: `storyline-e2e.yml`) |
| General ledger | `up.sh postgres wallet screening payout accounting` (Accounting API on <http://localhost:18087/api/trial-balance> and `/api/reconciliation`) |
| Web client | `up.sh postgres minio wallet notification realtime web` (<http://localhost:13080>; adds `gateway`) |
| API gateway | `up.sh postgres wallet gateway` (<http://localhost:18090/wallet/api/wallets/me>; any overlay set works, a route whose service is not running answers 502) |
| Identity provider (Chabi) | `up.sh postgres identity` (Chabi on <http://localhost:18080>; see [docs/identity.md](../docs/identity.md)) |
| Object storage | `up.sh postgres minio` (console on <http://localhost:19901>) |
| Audit trail | `up.sh postgres audit` (audit API on <http://localhost:8090>) |
| Business analytics | `up.sh postgres wallet screening payout notification analytics` (Analytics API on <http://localhost:18085/api/analytics/overview>; add `observability` for the Grafana dashboard *Wallet business*) |
| SQL Server write store | `up.sh mssql` (adds `postgres` automatically: jobs live there) |
| SQL Server + everything | `up.sh mssql search analytics observability` |
| Infrastructure only, API in your IDE | `up.sh all -- up -d mongo distcache kafka kafka-init eventstore postgres postgres-init pgbouncer elasticsearch minio minio-init clickhouse otel-collector jaeger loki prometheus grafana` |
| k6 smoke against a running stack | `up.sh all loadtest -- --profile loadtest run --rm k6` |
| k6 other scenario | `K6_SCENARIO=load up.sh all loadtest -- --profile loadtest run --rm k6` (`smoke`, `load`, `stress`, `spike`) |
| Wallet activity feed (ScyllaDB) | `up.sh postgres wallet gateway scylla` (<http://localhost:18090/wallet/api/wallets/{id}/activity>; `scylla ha` for three nodes) |
| Wallet on two shards | `up.sh all shard` (`all scale ha shard` for replicas and a standby per shard); see [Wallet shards](#wallet-shards-the-shard-overlay) |
| Replicated infrastructure | `up.sh all ha` (add `redis` for Redis + Sentinel, `scale` for API/worker replicas: `up.sh all redis scale ha`); see [High availability](#high-availability-the-ha-overlay) |
| Show the merged configuration | `up.sh all -- config` |
| Logs / status | `up.sh all -- logs -f api` · `up.sh all -- ps` |
| Stop and delete data | `up.sh all -- down --volumes` |

Without the scripts (what CI does), from the repository root:

```bash
docker compose --env-file devops/.env \
  -f devops/compose/compose.yml \
  -f devops/compose/compose.postgres.yml \
  -f devops/compose/compose.search.yml \
  -f devops/compose/compose.clickhouse.yml \
  -f devops/compose/compose.analytics.yml \
  -f devops/compose/compose.audit.yml \
  up --build --detach --wait
```

**Order matters**: later files override earlier ones. `compose.mssql.yml` must come after `compose.postgres.yml`
so that `Database__Provider=SqlServer` wins. Pass the same `-f` list to every command (`ps`, `logs`, `down`),
otherwise Compose does not know about the services of the missing files.

### Why SQL Server mode still runs PostgreSQL

Background jobs are stored in PostgreSQL whatever the write store is (they rely on `LISTEN/NOTIFY`), so the
SQL Server overlay is layered on the PostgreSQL one instead of shipping a second, slimmer Postgres. PgBouncer starts
too but the API does not use it in that mode. The cost is one idle pooler container; the gain is a single Postgres
definition to maintain.

## What the API receives

Each overlay adds the settings for the services it starts (ASP.NET Core double-underscore form):

| Variable | Set by | Value in the stack |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | base | `Docker` |
| `ConnectionStrings__NoSqlConnection` | base | `mongodb://mongo:27017` |
| `Cache__Provider` | redis `Redis` (unset = `DistCache`) | |
| `ConnectionStrings__CacheConnection` | base; redis overrides it | `distcache:6379,password=${DISTCACHE_PASSWORD},abortConnect=false`; with redis `redis:6379,abortConnect=false` |
| `ConnectionStrings__EventStoreDbConnection` | base | `esdb://eventstore:2113?tls=false` |
| `ConnectionStrings__Kafka` | base | `kafka:9092` |
| `Observability__Enabled` | base `false`, observability `true` | |
| `Database__Provider` | postgres `Postgres`, mssql `SqlServer` | |
| `ConnectionStrings__PostgresConnection` | postgres | `Host=pgbouncer;Port=6432;Database=kyc;Username=kyc;Password=…;No Reset On Close=true;Max Auto Prepare=0` |
| `ConnectionStrings__JobsConnection` | postgres | `Host=postgres;Port=5432;Database=kyc;Username=kyc;Password=…` (direct: `LISTEN/NOTIFY` needs a session) |
| `ConnectionStrings__SqlConnection` | mssql | `Server=mssql;Database=Kyc;User Id=sa;Password=…;TrustServerCertificate=True;` |
| `ConnectionStrings__Elasticsearch` | search | `http://elasticsearch:9200` |
| `ConnectionStrings__ClickHouse` | analytics | `Host=clickhouse;Port=8123;Username=kyc;Password=…;Database=kyc` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | observability | `http://otel-collector:4317` |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | observability | `grpc` |
| `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES` | observability | `kyc-api`, `deployment.environment.name=docker,service.namespace=kyc` |

When an optional overlay is left out its connection string is simply absent, so the API should treat a missing
`Elasticsearch` / `ClickHouse` connection string as "feature not configured" rather than fail at startup.

The cache is the exception: the `redis` overlay swaps the API over to Redis, but the base file's `distcache` service
still starts (unused), because an overlay can't remove a service. The `distcache` health check only proves the server
is up (its CLI exits 0 even when authentication fails); the API's `/health/ready` cache check is the one that logs in.

## Ports

All host ports bind to `127.0.0.1`. Most are deliberately not the product's default port, so the stack can run next
to databases already installed on the machine. Every one can be changed in `devops/.env`.

| Service | Host port | Variable | In-network address |
|---|---|---|---|
| KYC API | 8080 | `KYC_API_PORT` | `api:8080` |
| KYC worker | none | | (no ports: consumes Kafka) |
| Audit API (audit overlay) | 8090 | `AUDIT_API_PORT` | `audit-api:8080` |
| Analytics API (analytics overlay) | 18085 | `ANALYTICS_API_PORT` | `analytics-api:8080` |
| Chabi (identity overlay) | 18080 | `CHABI_PORT` | `chabi:8080` |
| Wallet API (wallet overlay) | 18081 | `WALLET_API_PORT` | `wallet-api:8080` |
| Screening API (screening overlay) | 18082 | `SCREENING_API_PORT` | `screening-api:8080` |
| Payout API (payout overlay) | 18083 | `PAYOUT_API_PORT` | `payout-api:8080` |
| Accounting API (accounting overlay) | 18087 | `ACCOUNTING_API_PORT` | `accounting-api:8080` |
| Kafka Connect REST, Debezium (screening overlay) | 18084 | `SCREENING_CONNECT_PORT` | `kafka-connect:8083` |
| Wallet, Screening, Payout, Partners, Notification, Accounting workers | none | | (no ports: consume Kafka) |
| Message sandbox UI and API / SMTP (notification overlay) | 18099 / 11025 | `MESSAGE_SANDBOX_HTTP_PORT` / `MESSAGE_SANDBOX_SMTP_PORT` | `message-sandbox:8080` / `:1025` |
| Web client (web overlay) | 13080 | `WEB_PORT` | `web:3000` |
| Realtime WebSocket (realtime overlay) | 18086 | `REALTIME_PORT` | `realtime:8080` (`/ws`) |
| API gateway (gateway overlay) | 18090 | `GATEWAY_PORT` | `gateway:8080` |
| Audit consumer | none | | health on `audit-consumer:8081` |
| Analytics consumer | none | | health on `analytics-consumer:8081` |
| PostgreSQL | 15432 | `KYC_POSTGRES_PORT` | `postgres:5432` |
| PgBouncer | 16432 | `KYC_PGBOUNCER_PORT` | `pgbouncer:6432` |
| MinIO S3 API / console (minio overlay) | 19900 / 19901 | `MINIO_API_PORT` / `MINIO_CONSOLE_PORT` | `minio:9000` / `:9001` |
| SQL Server | 11433 | `KYC_MSSQL_PORT` | `mssql:1433` |
| MongoDB | 27117 | `KYC_MONGO_PORT` | `mongo:27017` |
| DistCache (Redis protocol) | 16379 | `KYC_DISTCACHE_PORT` | `distcache:6379` |
| Redis (redis overlay) | 16380 | `KYC_REDIS_PORT` | `redis:6379` |
| Kafka (host listener) | 29092 | `KYC_KAFKA_PORT` | `kafka:9092` |
| Kafka brokers 2 and 3 (ha overlay) | 29093 / 29094 | `KYC_KAFKA_2_PORT` / `KYC_KAFKA_3_PORT` | `kafka-2:9092` / `kafka-3:9092` |
| PostgreSQL hot standby (ha overlay) | 15433 | `KYC_POSTGRES_STANDBY_PORT` | `postgres-standby:5432` |
| ScyllaDB CQL (scylla overlay) | 19042 | `SCYLLA_CQL_PORT` | `scylla:9042` (metrics `scylla:9180`, not published) |
| Wallet's second shard (shard overlay) / its standby (with ha) | 15434 / 15435 | `KYC_POSTGRES_SHARD_2_PORT` / `KYC_POSTGRES_SHARD_2_STANDBY_PORT` | `postgres-shard-2:5432` / `postgres-shard-2-standby:5432` |
| Second PgBouncer (ha overlay) | 16433 | `KYC_PGBOUNCER_2_PORT` | `pgbouncer-2:6432` |
| MongoDB members 2 and 3 (ha overlay) | 27118 / 27119 | `KYC_MONGO_2_PORT` / `KYC_MONGO_3_PORT` | `mongo-2:27017` / `mongo-3:27017` |
| EventStoreDB UI / gRPC | 12113 | `KYC_EVENTSTORE_PORT` | `eventstore:2113` |
| EventStoreDB nodes 2 and 3 (ha overlay) | 12114 / 12115 | `KYC_EVENTSTORE_2_PORT` / `KYC_EVENTSTORE_3_PORT` | `eventstore-2:2113` / `eventstore-3:2113` |
| Elasticsearch | 19200 | `KYC_ELASTICSEARCH_PORT` | `elasticsearch:9200` |
| ClickHouse HTTP / native | 18123 / 19000 | `KYC_CLICKHOUSE_HTTP_PORT` / `KYC_CLICKHOUSE_NATIVE_PORT` | `clickhouse:8123` / `:9000` |
| OTLP gRPC / HTTP | 14317 / 14318 | `KYC_OTLP_GRPC_PORT` / `KYC_OTLP_HTTP_PORT` | `otel-collector:4317` / `:4318` |
| Jaeger UI | 16686 | `KYC_JAEGER_UI_PORT` | `jaeger:16686` |
| Prometheus | 19090 | `KYC_PROMETHEUS_PORT` | `prometheus:9090` |
| Loki | 13100 | `KYC_LOKI_PORT` | `loki:3100` |
| Grafana | 13000 | `KYC_GRAFANA_PORT` | `grafana:3000` |

### Running the API on the host against this stack

Start the infrastructure only (see the table above), then point the API at the host ports, for example with
user-secrets in `microservices/KYC/src/Presentation/KYC.API`:

```bash
dotnet user-secrets set "Database:Provider" "Postgres"
dotnet user-secrets set "ConnectionStrings:PostgresConnection" "Host=localhost;Port=16432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>;No Reset On Close=true;Max Auto Prepare=0"
dotnet user-secrets set "ConnectionStrings:JobsConnection"     "Host=localhost;Port=15432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>"
dotnet user-secrets set "ConnectionStrings:NoSqlConnection"    "mongodb://localhost:27117"
dotnet user-secrets set "ConnectionStrings:CacheConnection"    "localhost:16379,abortConnect=false"
dotnet user-secrets set "ConnectionStrings:EventStoreDbConnection" "esdb://localhost:12113?tls=false"
dotnet user-secrets set "ConnectionStrings:Kafka"              "localhost:29092"
dotnet user-secrets set "ConnectionStrings:Elasticsearch"      "http://localhost:19200"
dotnet user-secrets set "ConnectionStrings:ClickHouse"         "Host=localhost;Port=18123;Username=kyc;Password=<CLICKHOUSE_PASSWORD>;Database=kyc"
# Observability: OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:14317 and Observability__Enabled=true
```

## Components

### One-shot init containers

Each prepares a server on **every** start, is idempotent (creates what is missing, resets passwords and policies to
the values in `devops/.env`, never deletes anything) and exits. Whatever needs its result waits for it with
`condition: service_completed_successfully`. `up --wait` only accepts a finished one-shot container when another started
service waits for it, which is why each has at least one dependant.

| Container | Overlay | Script | Prepares | Waited for by |
|---|---|---|---|---|
| `kafka-init` | base | `kafka/kafka-init.sh` | every topic in `kafka/topics.txt` | `api`, `worker`, `audit-consumer`, `analytics-consumer`, the wallet services' APIs and workers |
| `postgres-init` | postgres | `postgres/init/02-services.sh` | the service roles and databases | `pgbouncer` |
| `minio-init` | minio | `minio/minio-init.sh` | bucket `kyc-documents`, user `kyc-documents` | `api` |
| `audit-init` | audit | `clickhouse/audit-init.sh` | database `audit`, users `audit_writer` / `audit_reader` | `audit-consumer` |
| `analytics-init` | analytics | `clickhouse/analytics-init.sh` | databases `analytics`, `analytics_daily`, users `analytics_writer` / `analytics_reader` | `analytics-migrate` |
| `postgres-shard-2-init` | shard | `postgres/shard/init.sh` (with `ha` also `postgres/ha/replication.sh`) | role `wallet`, database `wallet_02` (and the standby's slot) on `postgres-shard-2` | `pgbouncer`, `wallet-migrate` |
| `scylla-init` | scylla | `scylla/scylla-init.sh` | keyspace `wallet_activity` (RF 1, 3 under `ha`; steps an existing RF one at a time) and its tables | `wallet-api`, `wallet-worker` (with `wallet`) |

The schema is a one-shot too: **`<svc>-migrate`** runs the service's own image in migrate-only mode, applies its
migrations once and exits 0, before any replica of the service starts. The apps run with
`Database__MigrateOnStartup=false` (Go consumers: `*_MIGRATE_ON_START=false`), so however many replicas run (*Scale
mode*), nothing migrates twice or concurrently.

| Container | Overlay | Runs | Applies | Waited for by |
|---|---|---|---|---|
| `kyc-migrate` | base (+ postgres / mssql) | `kyc-api:local --migrate` | the write database (provider's own migrations) and the job store (schema `jobs`) | `api`, `worker` |
| `wallet-migrate`, `screening-migrate`, `payout-migrate`, `accounting-migrate` | the service | `<svc>-api:local --migrate` | the service's EF migrations (Screening's create the publication `screening_cdc`; Accounting's the ledger guards) | the API and the worker (Screening: and `debezium-init`) |
| `notification-migrate`, `partners-migrate` | the service | `<svc>-worker:local --migrate` | the service's EF migrations | the worker |
| `audit-migrate`, `analytics-migrate` | audit / analytics | `<svc>-consumer:local migrate` | the ClickHouse tables (Analytics: and its refreshable views) | the consumer and the API (Analytics: and Grafana) |

A migration that fails leaves its one-shot exited non-zero and the service's API and worker not started: read
`up.sh … -- logs wallet-migrate`, fix, run `up` again (it retries).

### Secrets in devops/.env

All required (Compose stops with *Set … in devops/.env* when one is missing, even for a service you did not ask for,
as long as its overlay is in the list). `.env.example` has a `CHANGE_ME_*` placeholder for each.

| Variable | Overlay | Used for |
|---|---|---|
| `POSTGRES_ADMIN_PASSWORD` | postgres | superuser `postgres` (init scripts, you) |
| `POSTGRES_PASSWORD` | postgres | role `kyc` |
| `WALLET_DB_PASSWORD`, `SCREENING_DB_PASSWORD`, `PAYOUT_DB_PASSWORD`, `NOTIFICATION_DB_PASSWORD`, `ACCOUNTING_DB_PASSWORD`, `PARTNERS_DB_PASSWORD` | postgres | roles `wallet`, `screening`, `payout`, `notification`, `accounting`, `partners` |
| `SCREENING_CDC_PASSWORD` | postgres, screening | replication role `screening_cdc` (Debezium; passed to Kafka Connect as an environment variable, never stored in the connector config) |
| `MSSQL_SA_PASSWORD` | mssql | SQL Server `sa` |
| `DISTCACHE_PASSWORD` | base | DistCache |
| `CLICKHOUSE_PASSWORD` | analytics, audit | ClickHouse administrator `kyc` |
| `AUDIT_CLICKHOUSE_WRITER_PASSWORD`, `AUDIT_CLICKHOUSE_READER_PASSWORD` | audit | ClickHouse `audit_writer`, `audit_reader` |
| `ANALYTICS_CLICKHOUSE_WRITER_PASSWORD`, `ANALYTICS_CLICKHOUSE_READER_PASSWORD` | analytics | ClickHouse `analytics_writer`, `analytics_reader` (also Grafana's *Analytics* datasource) |
| `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD` | minio | MinIO root (console login, `minio-init`); never given to a service |
| `KYC_DOCUMENTS_S3_SECRET` | minio | secret key of MinIO user `kyc-documents` |
| `GRAFANA_ADMIN_PASSWORD` | observability | Grafana `admin` |
| `IDENTITY_DB_PASSWORD` | postgres, identity | role `identity` (Chabi's database) |
| `CHABI_ADMIN_KEY` | identity | Chabi's root management key (`identity-init`, you) |
| `CHABI_MFA_KEY` | identity | encrypts TOTP secrets and `mfa_token`s, keys the recovery-code hashes (32+ characters; changing it while anyone uses MFA locks them out) |

Optional settings (commented out in `.env.example`, defaults shown):

| Variable | Overlay | Default | Used for |
|---|---|---|---|
| `WALLET_API_PORT`, `SCREENING_API_PORT`, `PAYOUT_API_PORT` | wallet, screening, payout | 18081, 18082, 18083 | host ports of the three APIs |
| `ACCOUNTING_API_PORT` | accounting | 18087 | host port of the Accounting API |
| `MESSAGE_SANDBOX_HTTP_PORT`, `MESSAGE_SANDBOX_SMTP_PORT` | notification | 18099, 11025 | host ports of the sandbox's inbox/API and SMTP |
| `MESSAGE_SANDBOX_SMTP_DELAY`, `MESSAGE_SANDBOX_SMTP_FAILURE_RATE` | notification | `0s`, `0` | sandbox chaos: a delay per email and the share refused with a transient `451`, to watch Notification retry and dead-letter |
| `WEB_PORT` | web | 13080 | host port of the web client |
| `REALTIME_PORT` | realtime | 18086 | host port of Realtime's WebSocket (`ws://localhost:18086/ws`) |
| `WEB_REALTIME_URL` | web | `ws://localhost:18090/realtime/ws` | where the browser opens the live-updates socket: the gateway's route to Realtime (`ws://localhost:18086/ws` goes direct; empty: polling only) |
| `WEB_GATEWAY_URL` | web | `http://gateway:8080` | the gateway as the web server reaches it (KYC on `/kyc`, Wallet on `/wallet`) |
| `WEB_KYC_API_URL`, `WEB_WALLET_API_URL` | web | (unset) | bypass the gateway for one service (e.g. `http://api:8080`, `http://wallet-api:8080`) |
| `REALTIME_ALLOWED_ORIGINS` | realtime | `localhost:13080,127.0.0.1:13080,localhost:3000` | browser origins Realtime accepts besides its own host |
| `REALTIME_MAX_CONNECTIONS_PER_USER` | realtime | `10` | WebSocket connections per signed-in user |
| `WEB_AUTH_MODE` | web | `none` (`chabi` with the identity overlay) | `none`: demo customers, no sign-in; `chabi`: sign in through Chabi |
| `IDENTITY_WEB_URL` | identity | `http://localhost:13080` | the web app's public URL: Chabi's reset and verification emails link to its `/reset-password` and `/verify-email` |
| `IDENTITY_APP_ORIGINS`, `IDENTITY_WEBAUTHN_ORIGINS` | identity | `["http://localhost:13080","http://localhost:3000"]` | `wallet-app`'s browser origins and WebAuthn origins (JSON arrays; must list the origin the browser shows for security keys and passkeys) |
| `IDENTITY_WEBAUTHN_RP_ID` | identity | `localhost` | `wallet-app`'s WebAuthn relying party ID (`http://` origins are allowed only with `localhost`) |
| `IDENTITY_TRACK_DEVICES`, `IDENTITY_MFA_REMEMBER_DAYS` | identity | `true`, `14` | known devices for `wallet-app`; days a device chosen at the MFA step skips it (0 to 30) |
| `CHABI_REQUIRE_EMAIL_VERIFICATION` | identity | `false` | refuse sign-in until the address is verified |
| `CHABI_RATE_LIMIT_PER_MINUTE`, `CHABI_RATE_LIMIT_BURST` | identity | `120`, `40` | Chabi's per-IP token bucket on sign-in and account routes (the web app's server is one IP for all its users; the auth E2E needs 600 and 200) |
| `CHABI_SMTP_FROM` | identity + notification | `identity@wallet.example` | sender of Chabi's emails in the message sandbox |
| `PARTNERS_BANK_FAILURE_RATE` | partners | `0.2` | share of fake-bank requests that fail (`Partners__Bank__FailureRate`): declines, 503s and lost answers |
| `PARTNERS_BANK_DECLINE_SHARE` | partners | `0.2` | share of those failures that are permanent declines (`Partners__Bank__DeclineShare`) |
| `PARTNERS_BANK_SEED` | partners | none | fixed seed for a reproducible run (`Partners__Bank__Seed`) |
| `PARTNERS_CARD_DECLINE_RATE` | partners | `0` | share of card charges the fake gateway declines (`Partners__CardGateway__DeclineRate`) |
| `PAYOUT_MAX_ATTEMPTS` | payout | `5` | attempts before a payout fails with `attempts-exhausted` (`Payout__Processor__MaxAttempts`) |
| `SCREENING_CONNECT_PORT` | screening | 18084 | host port of Kafka Connect's REST API (loopback only) |
| `SCREENING_CONNECT_HEAP_OPTS` | screening | `-Xms256m -Xmx512m` | Kafka Connect JVM heap |
| `ANALYTICS_API_PORT` | analytics | 18085 | host port of the Analytics API |
| `GATEWAY_PORT` | gateway | 18090 | host port of the API gateway |
| `GATEWAY_RATE_LIMIT_BURST`, `GATEWAY_RATE_LIMIT_PER_SECOND` | gateway | 100, 50 | the gateway's token bucket per client (`RateLimiting__TokenLimit`, `__TokensPerPeriod`) |
| `GATEWAY_MAX_BODY_BYTES` | gateway | 1048576 | largest request body the gateway forwards (`Limits__MaxRequestBodySize`) |
| `ANALYTICS_REFRESH_INTERVAL` | analytics | `30s` | how often ClickHouse rewrites the recent days of the daily aggregates |
| `ANALYTICS_RECENT_DAYS` | analytics | `7` | days before today the recent refresh rewrites (it reads twice that many days of facts) |
| `ANALYTICS_REBUILD_INTERVAL` | analytics | `24h` | how often (and on every consumer start) the daily aggregates are rebuilt from all facts |
| `SCYLLA_CQL_PORT` | scylla | 19042 | host port of the first node's CQL (loopback only) |
| `SCYLLA_MEMORY`, `SCYLLA_MEM_LIMIT`, `SCYLLA_RESERVE_MEMORY` | scylla | `750M`, `1200m`, `200M` | memory Scylla gives itself per node (`--memory`), the container's limit, and what Seastar leaves outside its own memory (`--reserve-memory`; its default, 1.5 GB, does not fit the limit and Scylla refuses to start) |
| `SCYLLA_IMAGE` | scylla | `scylladb/scylla:2026.1.18` | the ScyllaDB image (2026.1 LTS) |

### PostgreSQL and PgBouncer

- `postgres:19-alpine`, tuned with `-c` flags for a developer machine: `shared_buffers=256MB`, `wal_compression=zstd`,
  `io_method=worker`, `jit=off`, `pg_stat_statements` preloaded (extension created in `kyc`), slow statements (>500 ms)
  logged. Override the image with `KYC_POSTGRES_IMAGE` (18+, because of `io_method`).
- Two roles: `postgres` (superuser, `POSTGRES_ADMIN_PASSWORD`, never given to the API) and `kyc`
  (`POSTGRES_PASSWORD`, owns database `kyc` and its `public` schema). `init/01-kyc.sh` runs only when the data volume
  is empty; after changing a password in `.env`, either `ALTER ROLE` it or recreate the volume.
- `edoburu/pgbouncer:v1.26.1-p1` in **transaction** pooling mode with `max_prepared_statements=200`,
  `ignore_startup_parameters=extra_float_digits`, SCRAM auth, pool sizes from `PGBOUNCER_*` variables.
  `server_login_retry=2` (`PGBOUNCER_SERVER_LOGIN_RETRY`; PgBouncer's default is 15 s), `dns_nxdomain_ttl=2` and
  `dns_max_ttl=5` (`PGBOUNCER_DNS_NXDOMAIN_TTL`, `PGBOUNCER_DNS_MAX_TTL`; 15 s each by default): after a failed login
  PgBouncer refuses every client until the retry, and a stopped container's name fails to resolve until the cache
  expires, so with the defaults a server that is back (a Wallet shard, the primary after a restart) took 16-17 s to
  take writes. The cost of the short values is one login attempt and one DNS lookup per pool every 2-5 s while a
  server is down.
  `pgbouncer/entrypoint.sh` renders `pgbouncer.ini` from the template and writes `userlist.txt` from the environment
  at start-up, inside the container: no password is committed or bind-mounted.
- Session features (`LISTEN/NOTIFY`, advisory locks, `SET`) do not survive transaction pooling, so background jobs use
  `ConnectionStrings__JobsConnection` straight to `postgres:5432`. Anything else that needs a real session
  (for example a migration tool that takes a session-level lock) should use the direct port too.

#### One database per service

Every service has its own database on the one PostgreSQL server; no service reads another's.

| Database | Owner role (login) | Password variable | Through PgBouncer |
|---|---|---|---|
| `kyc` | `kyc` | `POSTGRES_PASSWORD` | `Host=pgbouncer;Port=6432;Database=kyc;Username=kyc` |
| `wallet` | `wallet` | `WALLET_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=wallet;Username=wallet` |
| `screening` | `screening` | `SCREENING_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=screening;Username=screening` |
| `payout` | `payout` | `PAYOUT_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=payout;Username=payout` |
| `notification` | `notification` | `NOTIFICATION_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=notification;Username=notification` |
| `accounting` | `accounting` | `ACCOUNTING_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=accounting;Username=accounting` |
| `partners` | `partners` | `PARTNERS_DB_PASSWORD` | `Host=pgbouncer;Port=6432;Database=partners;Username=partners` |
| `identity` (Chabi) | `identity` | `IDENTITY_DB_PASSWORD` | `postgres://identity:…@pgbouncer:6432/identity` |

- `init/02-services.sh` creates the six service roles and databases (each role owns its database and its `public`
  schema) and revokes `CONNECT` from `PUBLIC` on every service database and on `kyc`: a role can connect only to its
  own database. It runs on the first start of an empty volume (with `01-kyc.sh`) **and** on every start through the
  one-shot `postgres-init`, so an existing volume gets the new databases without being recreated, and a changed
  `<NAME>_DB_PASSWORD` is applied on the next `up` (Compose also restarts `postgres`, whose environment carries the
  passwords for the first-start run). It never drops anything.
- PgBouncer serves all six databases in the same **transaction** mode. Each service database gets its own pool with
  `max_db_connections=PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS` (20; `kyc` keeps 60), so all of them together stay under
  `max_connections=200`. PgBouncer logs in to PostgreSQL as the connecting role, so PostgreSQL's `CONNECT` rights still
  apply through the pooler. Use the same client settings as KYC: `No Reset On Close=true;Max Auto Prepare=0`, and a
  direct `postgres:5432` connection for anything that needs a session (a job store with `LISTEN/NOTIFY`).
- Adding a service: [How to add a service](../docs/wiki/How-to-add-a-service.md).

#### Wallet shards (the shard overlay)

Phases S2 and S3 of the [sharding plan](../docs/design/11-postgres-sharding-plan.md). Opt-in, not in `all`; it
implies `wallet`. On a fresh stack the map puts 0-31 on `wallet` and 32-63 on `wallet_02`; turned on over a stack whose
`wallet` already holds customers of 32-63, those stay on `wallet` (the map follows the rows) until `wallet-reshard`
moves them (below).

- `postgres-shard-2`: a second PostgreSQL 19 server with only database `wallet_02` (role `wallet`, the same
  `WALLET_DB_PASSWORD`; `postgres/shard/init.sh`, run on the first start and by `postgres-shard-2-init` on every start).
- PgBouncer routes it like a local database: `PGBOUNCER_REMOTE_DATABASES="wallet_02=postgres-shard-2:5432/wallet_02"`
  (`alias=host:port/dbname`; the alias's role is its part before `_`, which must be a service database so the userlist
  has it), `max_db_connections=PGBOUNCER_SHARD_MAX_DB_CONNECTIONS` (20). Same transaction mode, same client settings.
- The shard map (`Wallet__Sharding__*` on `wallet-migrate`, `wallet-api`, `wallet-worker`): virtual shards 0-31 on
  `wallet` (and every id from before sharding), 32-63 on `wallet_02` (`ConnectionStrings__WalletShard02Connection`).
  `wallet-migrate` migrates both before any replica starts; the readiness check `db` opens both.
- The worker settles a transfer inside one shard in one transaction (`WALLET_FORCE_TWO_LEG_TRANSFERS` defaults to
  `false` here) and one between shards in two legs over `wallet.transfer-legs`.
- With `ha` (`compose.shard.ha.yml`): `postgres-shard-2-standby` streams from it (slot `standby_1`), both bouncers
  route `wallet_02` and `wallet_02_ro`, and `wallet-api` reads shard two's customers there
  (`ConnectionStrings__WalletShard02ReadConnection`; `WAIT FOR LSN` for `wallet_02:<lsn>` tokens). Promotion is manual.
- With `ha` and `observability` (`compose.shard.observability.ha.yml`): `postgres-shard-2-exporter` and
  `postgres-shard-2-standby-exporter`, Prometheus job `postgres-shard-2` (`observability/ha-overlays/shard/scrape.yml`);
  the PostgreSQL rules of `alerts-ha/ha.rules.yml` and the *HA replication* dashboard cover this pair as the first.
  Without `ha` neither shard has an exporter.
- Drill "one shard's primary down": `devops/drills/shard-primary-down.sh` on a running `all scale ha shard` stack
  stops `postgres-shard-2` for `DOWN_SECONDS` (120) under traffic on both shards, starts it again, then checks
  balances, ledgers and clearing on both databases and runs the storyline (header of the script for the settings;
  measured results: docs/design/11-postgres-sharding-plan.md, section 8).
- See where a customer lives: `SELECT vshard, count(*) FROM wallets GROUP BY 1` on each (`psql -p 15432 -d wallet`,
  `psql -p 15434 -d wallet_02`); `SELECT wallet_vshard('<customer id>')` computes it. `wallet-reshard status` shows
  the map in force, the replicas following it and the rows per shard.
- `WALLET_SHARD_1_VSHARDS` / `WALLET_SHARD_2_VSHARDS` (`0-31` / `32-63`) set the configured map. It only seeds the map
  catalog on the first `wallet-migrate`; after that the catalog (moves) wins, and a different configuration is logged
  as a warning.

#### Moving virtual shards (wallet-reshard)

Phase S3: `wallet-reshard` is a one-shot like `wallet-migrate` (the `wallet-api` image with `--reshard`, profile
`reshard`, so `up` never starts it). Pass the same overlays as the running stack:

```bash
devops/scripts/up.sh all shard -- run --rm wallet-reshard plan --vshards 32-63 --to wallet_02   # checks, counts; changes nothing
devops/scripts/up.sh all shard -- run --rm wallet-reshard move --vshards 32-63 --to wallet_02   # the whole move
devops/scripts/up.sh all shard -- run --rm wallet-reshard status                                # map, last move, replicas, rows per shard
devops/scripts/up.sh all shard -- run --rm wallet-reshard move                                  # resume the active move
devops/scripts/up.sh all shard -- run --rm wallet-reshard rollback                              # undo it (before its flip only)
```

- A move: copy (logical replication from the source's primary, row filter `vshard IN (...)`), freeze (a map version;
  every live `wallet-api` and `wallet-worker` replica must acknowledge it within `--ack-timeout`, 30 s), fence (a
  trigger refuses any change of the moving virtual shards on the source), drain the source outbox, catch up, verify
  (row counts and checksums per virtual shard, ledger, clearing, balances), flip (the map points at the target, still
  frozen, then unfrozen), cleanup (the source's old rows deleted in batches, the tables repacked). While frozen,
  commands on those customers' wallets answer `503` with `Retry-After: 1`; nothing else stops.
- `--until <state>` stops after a step (`copied`, `frozen`, `fenced`, `synced`, `verified`, `switched`, `live`); `move`
  without arguments goes on from where the active move is. A failure before the flip unfreezes and leaves the copy
  running; a crash leaves the virtual shards frozen until `move` or `rollback` runs. One move at a time.
- Needs: `wal_level=logical` on the source (both servers have it), the role `wallet` with `REPLICATION` and
  `pg_create_subscription` (`postgres/init/02-services.sh`, `postgres/shard/init.sh`), and a direct connection to each
  shard's primary for the subscription (`Wallet__Sharding__Shards__N__ReplicationConnectionString` on
  `wallet-reshard`: replication cannot go through PgBouncer). The relay must be running (the drain waits for it).
- The drill (`devops/drills/wallet-reshard/drill.sh`): with the stack started on one shard
  (`WALLET_SHARD_1_VSHARDS=0-63 WALLET_SHARD_2_VSHARDS= devops/scripts/up.sh all scale ha shard`, and raised gateway
  rate limits for the load, `GATEWAY_RATE_LIMIT_*`), it runs `load.py` (customers through KYC, top-ups, transfers,
  withdrawals and reads through the gateway, retrying `503` with the same `Idempotency-Key`) and the storyline, moves
  32-63 to `wallet_02`, and checks every wallet's balance against its accepted operations, the ledgers and where the
  rows are. Its report lands in `devops/drills/wallet-reshard/out/` (ignored by Git).

### Kafka topics

`kafka-init` (base file, same `apache/kafka` image as the broker) creates every topic in `kafka/topics.txt` before
the services start; the contract behind them (keys, events, producers, consumers, headers) is
[`docs/events.md`](../docs/events.md). It runs on every start; a topic that exists is left as it is (it warns if one has
fewer partitions than the file asks for, rather than repartitioning it). The broker keeps its data directory
(`/var/lib/kafka/data`, `KAFKA_LOG_DIRS`) in the named volume `kyc-kafka-data`, so topics, unconsumed messages, dead
letters, consumer group offsets, Kafka Connect's offsets and the compacted `realtime.owners` survive `down` and a
recreated `kafka` container; `down --volumes` deletes them with the other volumes. The KRaft cluster id is pinned in
`compose.yml` (`CLUSTER_ID`) so the formatted storage always matches the broker.

Upgrading a stack that ran before the volume existed: the first start formats a new, empty cluster, so stop the stack
first (`up.sh all down`, without `--volumes`) and then start it. An in-place `up` leaves the containers it doesn't
recreate (Notification, Accounting, Kafka Connect, ...) holding the old cluster's metadata: consumers log
`UnknownTopicOrPart` and Kafka Connect may auto-create `screening-connect.offsets` without `cleanup.policy=compact`
and refuse to start (delete the three `screening-connect.*` topics and restart `kafka-connect`; Debezium re-snapshots).

| Topic | Partitions | Retention | Status |
|---|---|---|---|
| `kyc.customers`, `screening.requests`, `screening.results`, `wallet.events`, `wallet.transfer-legs`, `payout.requests`, `payout.results`, `partners.card-charge-requests`, `partners.card-charge-results`, `partners.bank-payment-requests`, `partners.bank-payment-results` | 3 | 7 days | in use |
| `kyc.customers.dlq`, `kyc.dlq`, `screening.dlq`, `wallet.dlq`, `payout.dlq`, `notification.dlq`, `audit.dlq`, `analytics.dlq`, `accounting.dlq`, `partners.dlq` | 1 | 30 days | in use |
| `realtime.owners` (Realtime's private customer → owner index, compacted; not an event topic) | 3 | forever | in use |

The audit and analytics consumers read every domain topic (`AUDIT_KAFKA_TOPICS` in `compose/compose.audit.yml`,
`ANALYTICS_KAFKA_TOPICS` in `compose/compose.analytics.yml`); the audit trail also records Wallet's own
`wallet.transfer-legs` (envelopes only), Analytics does not (it sees transfers on `wallet.events`).

The services' own fallbacks stay: KYC.Worker's `Messaging:Consumer:CreateMissingTopics` and the audit consumer's
dead-letter topic creation find the topics already there and change nothing, and still work outside compose. The
broker keeps automatic topic creation on, so a typo in a topic name still "works"; check new names against
`topics.txt`.

```bash
# list the topics with their partition counts
docker run --rm --network kyc-net apache/kafka:3.9.0 /opt/kafka/bin/kafka-topics.sh --bootstrap-server kafka:9092 --describe
```

### MinIO (object storage)

- Overlay `minio`: `pgsty/minio` server (S3 API on <http://localhost:19900>, web console on <http://localhost:19901>,
  log in with `MINIO_ROOT_USER` / `MINIO_ROOT_PASSWORD`) and the `pgsty/mc` client for `minio-init`. The official
  `minio/minio` images are no longer published; these are the Pigsty community build of the same server. Data lives in
  volume `kyc-minio-data`; with `ha`, four erasure-coded nodes behind HAProxy instead, under the same name and ports
  ([High availability](#high-availability-the-ha-overlay)).
- `minio-init` creates bucket **`kyc-documents`**: private (no anonymous access), versioned (an overwritten or deleted
  document can be recovered). Multipart uploads left unfinished for a day are removed by the server
  (`MINIO_API_STALE_UPLOADS_EXPIRY=24h`): MinIO rejects the `AbortIncompleteMultipartUpload` bucket lifecycle rule.
- Service user **`kyc-documents`** (secret `KYC_DOCUMENTS_S3_SECRET`) with policy `kyc-documents-rw`: `s3:ListBucket`
  on the bucket and `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` on its objects, nothing else (no other bucket, no
  bucket settings, no admin API). The root credentials are for people and `minio-init` only.
- **How KYC uses it:** customer documents and photos never pass through the API. `POST
  /api/customers/{id}/documents` records the document's metadata (kind, content type, size, status) in KYC's write
  database and returns a short-lived **presigned PUT URL**; the client uploads straight to MinIO, then calls
  `.../documents/{documentId}/complete`, and KYC checks the stored object's size and type (a mismatch is deleted) and
  publishes `kyc.customer-document-uploaded.v1` with ids only. Downloads use a presigned GET URL. Object keys contain ids
  only, `customers/{customerId}/documents/{documentId}`, never names. The API calls `http://minio:9000` (path-style)
  and signs URLs for the host address, `http://localhost:19900` (`Documents:S3:PublicUrl`; the signature covers the
  host). See [`microservices/KYC/docs/api.md`](../microservices/KYC/docs/api.md#documents).

```bash
# the service user's view, from a throwaway client on the stack network
docker run --rm -it --network kyc-net --entrypoint sh pgsty/mc:RELEASE.2026-12-07T07-00-00Z -c \
  'mc alias set kyc http://minio:9000 kyc-documents <KYC_DOCUMENTS_S3_SECRET> && mc ls kyc/kyc-documents'
```

```bash
# psql through PgBouncer, from a throwaway container on the stack network
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d kyc
# PgBouncer admin console
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d pgbouncer -c 'SHOW POOLS;'
```

### Chabi (identity provider)

- Overlay `identity`: [Chabi](https://github.com/rabbicse/chabi) on <http://localhost:18080> (REST; gRPC off). It
  publishes no image yet, so Compose builds it from its repository at the commit `CHABI_GIT_REF` (a few minutes the
  first time); `CHABI_IMAGE` names a prebuilt image instead. Signing keys live in volume `kyc-chabi-data`.
- Data: database **`identity`** (role `identity`, `IDENTITY_DB_PASSWORD`) on the shared PostgreSQL, through PgBouncer
  in transaction mode (`CHABI_DB_PGBOUNCER=true`). Chabi migrates it on start. `CHABI_ADMIN_KEY` is its root key.
- `identity-init` (every start, idempotent) creates tenant `wallet`, the permissions and the `operator` role, and the
  public application `wallet-app`, and prints its `client_id`: the audience the APIs accept. Copy it to
  `WALLET_APP_CLIENT_ID` in `devops/.env` after the first start (`up.sh identity -- logs identity-init`). On every
  run it also PATCHes `wallet-app` (`allowed_origins`, the WebAuthn relying party `webauthn_rp_id` /
  `webauthn_origins`, `track_devices`) and the tenant's `mfa_remember_days`, so a changed `IDENTITY_*` setting reaches
  an existing app.
- Switched on: MFA (TOTP, recovery codes, security keys; `CHABI_MFA_KEY`, required), passwordless passkeys
  (`CHABI_PASSKEYS=true`), known devices, and password-reset and email-verification links to the web app's
  `/reset-password` and `/verify-email` pages (`IDENTITY_WEB_URL`). The table of settings is in
  [docs/identity.md](../docs/identity.md#what-the-stack-switches-on).
- Emails (verification, password reset, MFA and passkey changes, new devices) go to Chabi's log (`CHABI_MAILER=log`),
  or, with the `notification` overlay too, to the message sandbox over SMTP (`compose.identity.notification.yml`,
  added by the scripts): see them at <http://localhost:18099/?to=you@example.com>. Token flow, roles and how to get a
  dev token: [docs/identity.md](../docs/identity.md).

### Wallet services, message sandbox and web client

- Overlays `wallet`, `screening`, `payout`: each runs `<svc>-api` and `<svc>-worker`, built from
  `microservices/<Svc>`, on database `<svc>` through PgBouncer. `<svc>-migrate` applies the migrations first; the API runs
  the outbox relay and the worker consumes behind the inbox (dead letters to `<svc>.dlq`).
  Auth is off unless the `identity` overlay is added, which layers `compose.<svc>.identity.yml` (`Auth__*`, audience
  `WALLET_APP_CLIENT_ID`).
- Overlay `partners` (in `all`; `wallet` and `payout` imply it): `partners-worker`, the fake card gateway and the fake
  bank ([microservices/Partners](../microservices/Partners/README.md)), on database `partners`. No API and no host
  port: Wallet and Payout reach it only through Kafka (`partners.card-charge-requests/results`,
  `partners.bank-payment-requests/results`), consumer group `partners`, dead letters `partners.dlq`. `partners-migrate`
  applies its migrations; it runs its own outbox relay. A `beneficiaryRef` starting `FAIL-` is always declined, `FLAKY-` is
  unavailable twice and then accepted, `OK-` is always accepted; anything else fails at `PARTNERS_BANK_FAILURE_RATE`
  (a lost answer costs Payout its `BankTimeout` before it asks again with the same key). Without the overlay, top-ups
  stay `Pending` and payouts are asked again forever.
- Screening's demo names (fictional sanctions list): register `Ivan Sanctioned`, `Olga Embargo`, `Boris Blacklist`,
  `Mallory Watchlist` or `Victor Frozen-Assets` in KYC to see a customer flagged and rejected.
- Overlay `notification`: `notification-worker` (no API) and `message-sandbox` (`tools/message-sandbox`, Go), a fake
  email and SMS provider that keeps messages in memory. Notification emails `customer-{customerId}@wallet.example`;
  read them at <http://localhost:18099/?to=customer-<id>@wallet.example> or
  `GET http://localhost:18099/api/messages?to=…`.
- Overlay `accounting`: `accounting-api` (:18087; publishes nothing; `accounting-migrate` applies the migrations) and `accounting-worker`
  (group `accounting`, dead letters `accounting.dlq`), the general ledger posted from `wallet.events`,
  `screening.requests`, `payout.requests` and `payout.results`. It only reads events, so add it next to `wallet` and
  `payout`; with `identity` it requires `accounting:read` / `accounting:adjust` (`compose.accounting.identity.yml`). See
  [microservices/Accounting](../microservices/Accounting/README.md).
- Overlay `web`: the Next.js client (`clients/web`) on <http://localhost:13080>, proxying `/backend/kyc` and
  `/backend/wallet` to the gateway (`http://gateway:8080/kyc`, `/wallet`) and `/backend/sandbox` straight to
  `message-sandbox` (a dev tool, not behind the gateway); the browser opens live updates at
  `ws://localhost:18090/realtime/ws`. It depends on the gateway, so the scripts add the `gateway` overlay with `web`.
  With `identity` it switches to Chabi sign-in (`compose.web.identity.yml`; `WEB_AUTH_MODE` overrides it).
- Overlay `realtime` (in `all`): `realtime` (`microservices/Realtime`, Go) on `ws://localhost:18086/ws`. It reads
  `kyc.customers` and `wallet.events` and pushes each user the ids and statuses of their own events; the web and
  mobile wallet screens re-read on a push. Auth is off unless `identity` is added (`compose.realtime.identity.yml`:
  Chabi tokens; `realtime:read` sees everything). Its customer → owner index lives in the compacted topic
  `realtime.owners`, so it needs no database. With `observability`, `compose.realtime.observability.yml` exports traces.
  See [microservices/Realtime](../microservices/Realtime/README.md).
- Overlay `gateway`: the YARP API gateway (`microservices/Gateway`) on <http://localhost:18090>, the single entry point:
  `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting` and `/realtime` (WebSockets) go to `api`,
  `wallet-api`, `screening-api`, `payout-api`, `analytics-api`, `accounting-api` and `realtime` with the prefix stripped
  (`/wallet/api/wallets/me` → `wallet-api:8080/api/wallets/me`). It has no `depends_on`: a route whose service is not
  running answers 502. `/health/ready` lists each service's state from YARP's active health checks. With `identity`,
  `compose.gateway.identity.yml` checks tokens at the edge too; with `observability`, `compose.gateway.observability.yml`
  exports its telemetry. The web and mobile clients reach the services only through it (the sandbox and Chabi stay
  direct); `WEB_KYC_API_URL` / `WEB_WALLET_API_URL` (e.g. `http://api:8080`) bypass it for one service. See
  [microservices/Gateway/README.md](../microservices/Gateway/README.md).
- With `observability`, `compose.<svc>.observability.yml` turns their OTLP export on (`Observability__Enabled=true`,
  `OTEL_SERVICE_NAME` = the container name, `service.namespace` = the service, so Prometheus jobs are `wallet/wallet-api`,
  `payout/payout-worker` and so on). Without it they run with `Observability__Enabled=false`.
- `PAYOUT_STUCK_AFTER` (default `00:15:00`) is how long a payout may stay pending before payout-worker reports it stuck
  (alert `PayoutsStuckPending`, see *Alerts*). Wallet's own saga gauges (pending top-ups and withdrawals) feed
  `TopUpsStuckPending` and `WithdrawalsStuckPending`; see microservices/Wallet/README.md.
- `tests/Storyline.EndToEndTests` drives all six core cases through these overlays from the outside (KYC on :8080,
  the four services and the sandbox on their host ports; in scale mode through the gateway's routes, see its README); `.github/workflows/storyline-e2e.yml` runs it in CI on
  `postgres search wallet screening payout partners notification accounting`, the smallest set that covers the storyline (Screening matches
  names on Elasticsearch).

### Scale mode (several replicas of every service)

`up.sh <overlays> scale` adds `compose/compose.scale.yml` (KYC's `api` and `worker`) and, for each chosen overlay
that has one, `compose/compose.<overlay>.scale.yml`. Every API and worker, the Go consumers and APIs, Realtime and the
web client run `SCALE_REPLICAS` (default 2) replicas (`deploy.replicas`); the one-shots stay single, so the
migrations run once before any replica starts. It replicates the services, not the infrastructure (that is the `ha`
overlay): `up.sh all scale ha` for both.

- **Host ports.** Two replicas cannot bind one host port, so the APIs lose theirs (`ports: !reset []`): reach them
  through the gateway (<http://localhost:18090>/kyc, /wallet, /screening, /payout, /accounting, /analytics,
  /realtime/ws). `audit-api` has no gateway route and is reached inside the network only. Kept: the gateway (18090),
  the infrastructure's ports, Kafka Connect (18084; single, one connector task), the message sandbox (18099, 11025;
  single: its inbox is in memory, two would split it), and the web client, whose port becomes a range, one per replica
  (13080 and `WEB_SCALE_LAST_PORT`, default 13081; Realtime's allowed origins include both).
- **What is safe with replicas** (no code relies on being alone): the outbox relays (each claim is a serializable
  `UPDATE` with a per-row lease, and a row whose older same-key row is leased or backing off is not due, so two
  relays never publish one key at once; a relay slower than its lease, 30 s, can publish a row twice, which the
  consumers' inbox drops), KYC's event publisher (one lease holder), KYC's job workers and Payout's processors
  (`SKIP LOCKED` + leases), Wallet's sweeps (version checks), Screening's name purge (concurrency token), the
  idempotency-key cleanups (plain deletes), the consumers (fixed group ids behind the inbox), Realtime (every replica
  reads every event; no sticky sessions) and Analytics (ClickHouse refreshes its views itself).
- **Limits.** A consumer group gives each partition to one replica: the domain topics have 3 partitions
  (`kafka/topics.txt`), so a fourth worker replica only stands by, and `screening.cdc.sanctions_entries` (1 partition)
  is indexed by one screening-worker. Realtime's `REALTIME_MAX_CONNECTIONS_PER_USER` counts per replica. A worker
  replica stopped mid-message hands its partition to another, which processes the message again: the inbox makes that
  harmless, except Notification's SMTP window (an email accepted but not yet recorded `Sent` is sent again, with the
  same `Message-ID`). Per-replica gauges (stuck sagas, outbox backlog) are exported by each replica; the alerts take
  `max`.
- **Storyline in scale mode:** `STORYLINE_KYC_URL=http://localhost:18090/kyc` and so on for each API, the sandbox on
  :18099 ([README](../tests/Storyline.EndToEndTests/README.md)).

### Change data capture (Screening)

The screening overlay runs **Kafka Connect with Debezium** (`quay.io/debezium/connect:3.7.1.Final`, group
`screening-connect`) to copy Screening's tables `sanctions_entries` and `screening_checks` into Elasticsearch:

- PostgreSQL runs with `wal_level=logical` (`max_replication_slots`, `max_wal_senders` 10; compose.postgres.yml). The
  role `screening_cdc` (`SCREENING_CDC_PASSWORD`) has `REPLICATION`, may connect to database `screening` only and
  select the two tables; `postgres-init` keeps it and its password in step. The publication `screening_cdc` is created
  by Screening's migration; the slot `screening_cdc` by Debezium on its first start. Debezium connects to
  `postgres:5432` directly (replication does not work through PgBouncer).
- `debezium-init` (one-shot, every start) `PUT`s [`debezium/screening-cdc.json`](debezium/screening-cdc.json) to
  `/connectors/screening-cdc/config` once `screening-migrate` has migrated, and waits until connector and task run.
- Topics (all from `kafka-init`, `topics.txt`): `screening.cdc.sanctions_entries` (compacted),
  `screening.cdc.screening_checks` (7 days), `__debezium-heartbeat.screening.cdc`, and Connect's compacted
  `screening-connect.{configs,offsets,status}` (`kafka-init.sh` reads an optional `cleanup.policy` column). They are
  internal to Screening, not events of [docs/events.md](../docs/events.md); Audit and Analytics do not read them.
- Personal data: `screening.cdc.screening_checks` carries the screened name of each new check (7-day topic; the
  record is gone 7 to 14 days after the check, as Kafka deletes whole segments). Screening.API erases the name from
  the table 30 days after the check; that change streams with `screened_name: null` and the indexer replaces the
  Elasticsearch document, so the index loses the name too (Screening README, "The name purge").
- Check it: `curl -s localhost:18084/connectors/screening-cdc/status`; Screening.Worker logs each indexed change with its
  lag ("... ms after the commit").
- The slot holds WAL while the connector is down. Removing the screening overlay for good on a long-lived volume:
  `SELECT pg_drop_replication_slot('screening_cdc');` as `postgres`.

### ScyllaDB (Wallet's activity feed)

- Overlay `scylla` (opt-in, not in `all`: about 1 GB of memory for one node, 3 GB under `ha`, for a feature the
  storyline does not need): `scylla` (`scylladb/scylla:2026.1.18`, one shard, `--memory 750M`, `--overprovisioned`,
  `--developer-mode`; CQL on `127.0.0.1:19042`) and the one-shot `scylla-init`, which creates the keyspace
  `wallet_activity` (`NetworkTopologyStrategy`, `datacenter1: 1`) and the tables of `scylla/wallet-activity.cql`.
- Each node runs with `--reserve-memory 200M` (Seastar's default reserve, 1.5 GB, does not fit the container limit)
  and `--max-networking-io-control-blocks 1000` (about 2000 Linux AIO contexts a node instead of more than 20000; with
  the default three nodes exceed the usual `fs.aio-max-nr` of 65536 and the third refuses to start).
- With `wallet`, `compose.wallet.scylla.yml` sets `WalletActivity__Enabled=true` and the contact points on
  `wallet-api` and `wallet-worker`; the worker then runs the projection in the consumer group `wallet-activity`.
  Without the overlay the feed is off and `GET /api/wallets/{id}/activity` answers `503` "The activity feed is turned
  off."; nothing else in Wallet depends on it.
- The feed is a projection of `wallet.events`, so it can be rebuilt: stop `wallet-worker`, reset the group
  (`kafka-consumer-groups.sh --group wallet-activity --reset-offsets --to-earliest --topic wallet.events --execute`),
  start it again. The rows are upserts by event id; a replay writes no duplicates. It only reaches back as far as the
  topic's retention (7 days).
- With `observability`, Prometheus scrapes Scylla's own metrics (`scylla:9180`, job `scylla`) and loads
  `observability/alerts-scylla/` (`ScyllaNodeDown`, `ScyllaPeerUnreachable`, `ScyllaNodeNotNormal`,
  `WalletActivityStoreUnavailable`; promtool tests in `scylla.rules.test.yml`).
- ScyllaDB 2026.1 is released under the ScyllaDB Source Available License (free to use up to its size limits, which a
  dev stack is far below); swap the image for Apache Cassandra 5 if that matters: the driver and the CQL are the same,
  only shard-awareness is lost.

### Elasticsearch and ClickHouse

- Elasticsearch 9.6.0, single node, security off, 512 MB heap (`ES_JAVA_OPTS`), disk watermarks disabled. Used by KYC
  (customer search) and by Screening (sanctions matching, check search); the helper scripts add `search` whenever
  `screening` is on. With `ha`: three nodes, one replica per index (see High availability).
- **A volume written by Elasticsearch 8.15** (this stack before January 2027): 9.6 refuses to start on it ("cannot upgrade a
  node from version [8.15.0] directly"). Start 8.19 on it once, with the stack down, then start the stack as usual.
  Do not just delete the volume if you need its data: KYC's customer index has no rebuild tool.

  ```bash
  docker run -d --name es-819 -v kyc-elasticsearch-data:/usr/share/elasticsearch/data \
    -e discovery.type=single-node -e xpack.security.enabled=false -e xpack.ml.enabled=false \
    -e cluster.routing.allocation.disk.threshold_enabled=false -e ES_JAVA_OPTS="-Xms512m -Xmx512m" \
    docker.elastic.co/elasticsearch/elasticsearch:8.19.26
  docker exec es-819 curl -s 'localhost:9200/_cluster/health?wait_for_status=green&timeout=60s'   # repeat until green
  docker stop -t 60 es-819 && docker rm es-819
  ```
- ClickHouse 25.8 with user `kyc` / database `kyc` created from the environment; `curl -u kyc:<pwd> 'http://localhost:18123/?query=SELECT%201'`.
  `kyc` is the server's administrator.
- The audit overlay's one-shot `audit-init` runs `devops/clickhouse/audit-init.sh` on every start: it creates database
  `audit`, user `audit_writer` (create table, insert, select) and user `audit_reader` (select), and resets their
  passwords from `AUDIT_CLICKHOUSE_WRITER_PASSWORD` / `AUDIT_CLICKHOUSE_READER_PASSWORD`. Neither can alter or delete
  rows. See `microservices/Audit/README.md`.
- The analytics overlay's one-shot `analytics-init` runs `devops/clickhouse/analytics-init.sh` on every start: databases
  `analytics` (facts, append only for the services) and `analytics_daily` (aggregates kept by refreshable
  materialized views: the recent days every 30 s, everything daily), user `analytics_writer` (consumer) and `analytics_reader` (API, Grafana). `analytics-consumer`
  reads every domain topic (group `analytics`, dead letters `analytics.dlq`); `analytics-api` serves
  <http://localhost:18085/api/analytics/overview>. KYC's own analytics (database `kyc`, KYC API `/api/analytics/*`)
  stays an internal projection of KYC's state. See `microservices/Analytics/README.md`.

### Observability

```text
API --OTLP/gRPC--> otel-collector --+--> Jaeger v2 (traces)
                                    +--> Prometheus exporter :8889 <-- Prometheus scrape (metrics)
                                    +--> Loki /otlp (logs, native OTLP)
Kafka <-- kafka-exporter :9308 <-- Prometheus scrape (topic offsets, consumer-group lag)
Grafana: Prometheus + Jaeger + Loki datasources, dashboards "KYC API overview" and "Wallet services";
         with analytics: ClickHouse datasource "Analytics", dashboard "Wallet business"
Prometheus: alerting rules from observability/alerts/*.rules.yml (no Alertmanager)
```

- Exporting services: `kyc-api`, `kyc-worker` (this file), and with their overlays `wallet-api`, `wallet-worker`,
  `screening-api`, `screening-worker`, `payout-api`, `payout-worker`, `partners-worker`, `notification-worker`
  (`compose.<svc>.observability.yml`), `audit-*` and `analytics-*`. The .NET services trace ASP.NET Core, HttpClient,
  Npgsql commands, Mehedi.EventBus publish/consume (the trace continues across Kafka through the `traceparent` header),
  Elasticsearch (Screening), SMTP (Notification, MailKit) and one `payout attempt` span per bank attempt (payout-worker);
  database calls outside any span (the relay's and processor's polling) are dropped. Metrics: ASP.NET Core,
  HttpClient, runtime, Npgsql, the outbox relay (`outbox_*`), MailKit SMTP and Payout's `payout_pending_*`.

- `kafka-exporter` (`danielqsj/kafka-exporter:v1.12.0`, job `kafka-exporter`, no host port) reads the broker
  (`kafka:9092`) for every topic partition's end offset (`kafka_topic_partition_current_offset`) and each consumer
  group's committed offset and lag per topic (`kafka_consumergroup_current_offset_sum`, `kafka_consumergroup_lag_sum`);
  the messaging alerts use them. It restarts until Kafka is reachable.

- Collector pipelines: `memory_limiter` on every signal, batching in the exporters' sending queue (the `batch` processor
  is deprecated in current collectors). Config: `observability/otel-collector.yaml`.
- Jaeger 2.2x only serves its `api/v3` query API, so Grafana runs with the `jaegerEnableGrpcEndpoint` feature toggle;
  without it the Jaeger datasource reports *404 Not Found*. The Jaeger UI itself is at <http://localhost:16686>.
- Prometheus `job` label = `service.namespace/service.name` (`kyc/kyc-api`); the dashboard's *Service* variable uses it.
- Grafana: <http://localhost:13000>, anonymous read-only access, `admin` / `GRAFANA_ADMIN_PASSWORD` to edit.
- With the analytics overlay, `compose.analytics.observability.yml` makes Grafana install `grafana-clickhouse-datasource`
  (`GF_PLUGINS_PREINSTALL_SYNC`; needs internet on the first start, then kept in `kyc-grafana-data`) and gives it the
  reader's password, so the provisioned datasource *Analytics* and the dashboard **Wallet business**
  (<http://localhost:13000/d/wallet-business>) work. Without analytics the datasource is listed without its plugin and
  that dashboard is empty; Grafana starts normally.
  Traces link to logs (by trace id) and log lines link back to Jaeger.
- The starter dashboard expects these metric names (OpenTelemetry names converted by the Prometheus exporter):
  `http_server_request_duration_seconds_*` (ASP.NET Core), `outbox_messages_pending` (gauge `outbox.messages.pending`),
  `kyc_customers_*_total` (counters `kyc.customers.*`), `dotnet_*` (.NET runtime meter). If the API names an
  instrument differently, edit `observability/grafana/dashboards/kyc-overview.json`.
- **Wallet services** (<http://localhost:13000/d/wallet-services>): Payout's stuck-payout gauges and the firing alerts
  on top; request rate, p95 latency, outbox backlog, database commands, memory and exceptions per service below.

### Alerts

Prometheus loads `observability/alerts/*.rules.yml` (mounted at `/etc/prometheus/alerts`). There is no Alertmanager:
firing alerts show at <http://localhost:19090/alerts>, in Grafana (*Wallet services*, panel *Firing alerts*, and
Alerting → Alert rules, which lists the Prometheus datasource's rules) and as the `ALERTS` series, but are not sent
anywhere. To route them, add an Alertmanager service and an `alerting.alertmanagers` block to `prometheus.yml`.

Prometheus rules rather than Grafana-managed alerts: they live next to the scrape config as plain files, need no
Grafana state, and are unit-tested with `promtool`. Reload after editing:
`curl -X POST http://localhost:19090/-/reload` (the lifecycle API is on).

| Alert | Expression | For | Meaning |
|---|---|---|---|
| `TopUpsStuckPending` | `max(wallet_topups_pending_stuck_count) > 0` | 2m | A top-up has waited for the card gateway's answer longer than Wallet's threshold. Wallet never fails it on a timeout (the gateway may have charged the card); look at partners-worker and the `partners.card-charge-*` topics. See `microservices/Wallet/README.md`. |
| `WithdrawalsStuckPending` | `max(wallet_withdrawals_pending_stuck_count) > 0` | 2m | A withdrawal's hold has been open longer than Wallet's threshold. Never released on a timeout (the bank may still pay); usually Payout is resolving an unknown outcome (see `PayoutsStuckPending`). |
| `CustomersStuckPending` | `max(kyc_customers_pending_stuck_count) > 0` | 5m | A customer has been Pending (no screening result) longer than `KYC_PENDING_STUCK_AFTER` (`Monitoring:PendingCustomers:StuckAfter`, default 15 min), counted by kyc-worker from the MongoDB read model. Nothing verifies or rejects on a timer; look at screening-worker, `screening.results` and kyc-worker's `kyc-screening` group. See `microservices/KYC/docs/observability.md`. |
| `VerifiedCustomersWithoutWallet` | `max(analytics_onboarding_verified_without_wallet_count) > 0` | 5m | A customer was verified longer ago than `ANALYTICS_ONBOARDING_STUCK_AFTER` (15 min) and no `wallet.opened.v1` followed. Computed by analytics-api from the event facts (Wallet cannot see a verification that never reached it); needs the `analytics` overlay. See `microservices/Analytics/README.md`, *Onboarding check*. |
| `PayoutsStuckPending` | `max(payout_pending_stuck_count) > 0` | 2m | A payout has been pending longer than `PAYOUT_STUCK_AFTER` (`Payout:Monitoring:StuckAfter`, default 15 min): usually the bank keeps timing out (outcome unknown, asked again forever) or payout-worker is not processing. Its Wallet hold stays open. See `microservices/Payout/README.md`, *Stuck payouts*. |
| `WalletClearingMismatch` (critical) | `max by (shard) (abs(wallet_clearing_mismatch)) > 0` | 2m | A Wallet shard's clearing account does not equal the transfers settling through it (`wallet-sharding.rules.yml`): money lost or doubled between the two legs of a transfer. Find the transfer before touching the ledger. See `microservices/Wallet/README.md`, *Sharding and two-leg transfers*. |
| `TransfersStuckSettling` | `max by (shard) (wallet_transfers_settling_stuck_count) > 0` | 2m | A transfer debited its sender but the recipient's credit leg has not answered within `WALLET_TRANSFER_SETTLING_STUCK_AFTER` (10 min); never reversed on a timer. Look at wallet-worker's group on `wallet.transfer-legs` and `wallet.dlq`. |
| `MessagesDeadLettered` (critical) | `sum by (topic) (delta(kafka_topic_partition_current_offset{topic=~".+[.]dlq"}[15m])) > 0` | - | A consumer gave up on a message and published it to its dead-letter topic (`wallet.dlq`, `kyc.customers.dlq`, ...); fires at once, clears 15 minutes after the last one. Nothing reads a DLQ: inspect, fix, replay (`docs/manual/11-operations.md`, *Dead letters and replay*). |
| `ConsumerGroupStalled` | lag `> 0` on a topic `unless` the group's committed offset moved in 10m (`kafka_consumergroup_lag_sum`, `kafka_consumergroup_current_offset_sum`) | 5m | A service's group has unread messages and commits nothing: worker down, out of the group, or stuck retrying one message. Groups: `kyc-projections`, `kyc-screening`, `screening`, `screening-indexer`, `wallet`, `payout`, `partners`, `notification`, `accounting`, `audit-trail`, `analytics`. |
| `ConsumerGroupLagHigh` | `max by (consumergroup, topic) (kafka_consumergroup_lag_sum{...}) > 1000` | 10m | The group consumes but stays far behind its producers; check its processing time, or scale it (up to 3 replicas per domain topic). |
| `OutboxRelayStuck` | `max by (job) (outbox_messages_pending) > 0 unless on (job) sum by (job) (increase(outbox_messages_published_total[10m])) > 0` | 5m | Messages wait in a service's outbox (`kyc-api`, `wallet-api`, `screening-api`, `payout-api`, `partners-worker`) and nothing was published for 10 minutes: Kafka unreachable, the relay off, or every row failing. |
| `OutboxBacklogGrowing` | `max by (job) (outbox_messages_pending) > 100 and on (job) max by (job) (delta(outbox_messages_pending[10m])) > 0` | 10m | The relay publishes, but slower than the service stages events. |
| `OutboxMessagesDeadLettered` (critical) | `max by (job) (outbox_messages_dead_lettered_current) > 0` | - | The relay gave up on rows after `Messaging:Outbox:MaxAttempts`; they stay in `outbox_messages` until an operator re-arms them. |

Test the rules:

```bash
cd devops/observability/alerts
docker run --rm -v "$PWD":/alerts -w /alerts --entrypoint promtool prom/prometheus:v3.17.0 test rules \
  analytics.rules.test.yml kyc.rules.test.yml messaging.rules.test.yml payout.rules.test.yml wallet.rules.test.yml \
  wallet-sharding.rules.test.yml
```

The messaging alerts (`messaging.rules.yml`) carry a `service` label taken from the topic (`wallet.dlq` -> `wallet`),
the consumer group (`kyc-screening` -> `kyc`) or the job (`wallet/wallet-api` -> `wallet`); the others set it in the rule.

### High availability (the ha overlay)

`devops/scripts/up.sh all ha` replicates the infrastructure (`compose.ha.yml`, `compose.eventstore.ha.yml`, then
`compose.<overlay>.ha.yml` for every chosen overlay that has one); `up.sh all redis scale ha` also runs Redis with
Sentinel and several replicas of every API and worker. Start it on **fresh volumes** (`down --volumes` first): a single-node Kafka volume has one
KRaft voter and RF 1 topics, and a MongoDB volume without users cannot take a keyfile. Operations, failover and the
runbooks: [manual 11.10](../docs/manual/11-operations.md#1110-high-availability-the-ha-overlay).

```text
Kafka       kafka, kafka-2, kafka-3            KRaft, each broker + controller; every topic RF 3, min.insync.replicas=2
PostgreSQL  postgres ──WAL──▶ postgres-standby  streaming hot standby (slot standby_1, async, hot_standby_feedback)
            pgbouncer, pgbouncer-2             <db> -> primary, <db>_ro -> standby; clients: Host=pgbouncer,pgbouncer-2
            Debezium slot screening_cdc        failover slot, synced to the standby (sync_replication_slots)
MongoDB     mongo, mongo-2, mongo-3            replica set rs0, keyfile + users; KYC writes w=majority
Redis       redis ──▶ redis-2, 3 Sentinels     service kyc-cache (redis overlay only); KYC connects through the Sentinels
EventStore  eventstore, eventstore-2, -3       EventStoreDB 24.10 cluster (gossip, quorum 2 of 3, insecure); KYC: leader
Search      elasticsearch, -2, -3              cluster kyc-search, all master-eligible; 1 replica per index (search overlay)
Connect     kafka-connect, kafka-connect-2     one group screening-connect; the CDC task moves to the survivor (screening)
ClickHouse  clickhouse ◀──▶ clickhouse-2        one shard, two replicas (Replicated databases, ReplicatedReplacingMergeTree);
            clickhouse-keeper-1..3             Keeper quorum 2 of 3 (analytics / audit overlays only)
MinIO       minio (HAProxy) ─▶ minio-1..4      one erasure set, EC:2 (minio overlay only); same name and ports
ScyllaDB    scylla, scylla-2, scylla-3         one rack each, keyspace wallet_activity RF 3, LOCAL_QUORUM (scylla overlay only)
```

- **Kafka**: `kafka-init` waits for all three brokers (`KAFKA_EXPECTED_BROKERS=3`), creates every topic with RF 3 and
  `min.insync.replicas=2` (`KAFKA_REPLICATION_FACTOR`, `KAFKA_MIN_INSYNC_REPLICAS`) and re-applies the min ISR to
  existing topics whose RF allows it; consumer offsets and transaction state are RF 3 too, Kafka Connect's topics
  likewise, unclean leader election is off. Producers: `acks=all` with idempotence (Mehedi.EventBus.Kafka hard-codes
  both; franz-go defaults to both). Every client lists the three brokers.
- **PostgreSQL 19**: the standby clones itself with `pg_basebackup -R` on an empty volume
  (`postgres/ha/standby-entrypoint.sh`); `postgres-init` also creates the `replicator` role, the physical slot
  `standby_1` and the exporter role (`postgres/ha/replication.sh`); both nodes use `postgres/ha/pg_hba.conf`. The
  primary sets `synchronized_standby_slots=standby_1` (logical decoding never runs ahead of the standby),
  `max_slot_wal_keep_size=4GB`, `autovacuum_max_parallel_workers=2`, `max_repack_replication_slots=2`; the standby
  `hot_standby_feedback=on` and `sync_replication_slots=on`. Debezium registers with `slot.failover=true`
  (`CONNECTOR_EXTRA_CONFIG` of `debezium/register.sh`). No automatic failover yet: promote by hand
  (`pg_promote()`); Patroni + etcd + HAProxy is the next step.
- **PgBouncer**: two identical bouncers. Per bouncer `kyc` may open 24 server connections and each service database
  9 (`PGBOUNCER_HA_MAX_DB_CONNECTIONS`, `PGBOUNCER_HA_SERVICE_MAX_DB_CONNECTIONS`): 2 x (24 + 7 x 9) = 174 of the
  primary's 200, leaving room for KYC's job store, Debezium, the exporters and the superuser reserve. Read-only routes
  `<db>_ro` (kyc, wallet, screening, payout, notification, accounting, partners) go to the standby, 9 each
  (`PGBOUNCER_HA_READONLY_MAX_DB_CONNECTIONS`). Services connect with
  `Host=pgbouncer,pgbouncer-2;Port=6432;Load Balance Hosts=true;...`; Wallet's API also gets
  `ConnectionStrings__WalletReadConnection` on `wallet_ro`. KYC's job store stays on `postgres:5432` (LISTEN/NOTIFY).
- **MongoDB**: `mongo-keyfile` writes a random keyfile to a volume once; the image creates `root` on the first
  member's first start; `mongo-init` (`mongo/rs-init.js`) initiates `rs0` (or adds missing members), waits for a
  primary and creates or updates user `kyc` (readWrite on `KYC`). KYC: `w=majority`; the API reads
  `primaryPreferred` (a cache fill from a lagging secondary would cache the old state).
- **Redis** (with `redis`): `redis-2` replicates `redis`; `redis-sentinel-1..3` watch them as `kyc-cache` (quorum 2,
  down after 5 s). KYC's cache string names the Sentinels and `serviceName=kyc-cache`; StackExchange.Redis follows the
  primary through them (no code change). The Sentinels track the nodes by IP address (resolved once at their first
  start): resolving a stopped container's name through Docker's DNS stalls Sentinel into TILT mode and blocks the
  failover. Recreate the Sentinels when `redis` or `redis-2` is recreated.
- **EventStoreDB** (`compose.eventstore.ha.yml`, added with `ha` whatever the overlays, since the event store is in
  the base stack): three nodes, cluster size 3, gossip seeds instead of DNS discovery, each advertising its compose
  name (a restarted container with a new IP rejoins). Insecure like the single node (24.10 supports insecure clusters
  for development; no certificates). An append is acknowledged once two nodes have it. Small per-node memory: stream
  existence filter 8 MB and stream info cache 10 000 entries (`EVENTSTORE_HA_*`), about 240 MiB per node against
  about 490 MiB for the default single node. A node's health check passes only as leader or follower.
  KYC (API, worker, kyc-migrate) gets `esdb://eventstore:2113,eventstore-2:2113,eventstore-3:2113?tls=false&nodePreference=leader&maxDiscoverAttempts=20&discoveryInterval=500&gossipTimeout=3000`:
  gossip discovery, every call on the leader (the client sends `requires-leader`, so a follower never answers a
  read with older data), 10 s of rediscovery while an election runs. `KurrentEventStreamStore` retries a read or
  append that failed on the leader change (twice, after 250 ms and 1 s; `EventStoreRetry`); a repeated append with
  the same event ids at the same expected revision is idempotent in EventStoreDB, so a retried write never doubles,
  and a `WrongExpectedVersion` (optimistic concurrency) is never retried. The publisher's `$all` subscription ends
  with the old leader and resubscribes from its checkpoint (staged in one transaction with the outbox rows; the
  outbox id is the event id), so nothing is lost or staged twice. `eventstore-ha-guard` (one-shot) refuses to start
  the cluster on an existing single-node volume (`kyc-eventstore-data` with data, nodes 2 and 3 empty): the two
  empty nodes would elect each other and `eventstore` would leave the cluster with its customers.
- **Elasticsearch** (with `search`, `compose.search.ha.yml`): three nodes of 256 MB heap (`ES_HA_JAVA_OPTS`), every
  one master-eligible and data, security off; the first keeps the name `elasticsearch`, its host port and volume.
  KYC (api, worker) and Screening (api, worker) get `ConnectionStrings__Elasticsearch` with the three URLs, comma
  separated: the .NET client then uses a static node pool (round robin, a failed node is marked dead and the request
  retried on the next, no sniffing); one URL keeps the single-node client. `Search__NumberOfReplicas=1`: every index
  they create has one replica (and an existing index is set to it at startup); without ha it stays 0, because a
  replica is never allocated next to its primary and a single node would stay yellow. The node healthcheck asks for
  yellow (green would fail every node while one is down; the alerts watch green). The host needs
  `vm.max_map_count >= 262144` (bootstrap checks of a multi-node cluster).
- **Kafka Connect** (with `screening`, `compose.screening.ha.yml`): `kafka-connect-2` joins `kafka-connect` in group
  `screening-connect` (same image and settings, no host port; `debezium-init` waits for both). When the worker that
  runs the `screening-cdc` task stops cleanly, the other one starts it within seconds (measured 4 s); a worker that
  crashes is waited for `scheduled.rebalance.max.delay.ms` = 30 s (5 min by default) first. The task resumes from the
  offsets topic and the slot.
- **ClickHouse** (with `analytics` or `audit`; `compose.clickhouse.ha.yml`, added by the scripts): replicas
  `clickhouse` and `clickhouse-2` of one shard, coordinated by three standalone ClickHouse Keepers (Raft, quorum 2 of
  3; 40-150 MiB each, measured, against about 330 MiB for a third server that would only host an embedded keeper,
  and a keeper stop never takes a replica with it). `analytics-init` / `audit-init` run with
  `CLICKHOUSE_REPLICATED=true` on both replicas: databases `kyc`, `analytics`, `analytics_daily` and `audit` use the
  `Replicated` engine, so their DDL replicates through Keeper, and the users and grants exist on both. The services
  read the database engine and create `ReplicatedReplacingMergeTree` tables (default path
  `/clickhouse/tables/{uuid}/{shard}`); without ha the databases stay `Atomic` and the tables plain
  `ReplacingMergeTree`, exactly as before. The ha profile (`clickhouse/ha/profile.xml`) refuses a non-replicated
  MergeTree in a Replicated database and lets DDL wait only for live replicas (`throw_only_active`), so a migration
  returns at once while a replica is down. The Go services list both replicas
  (`*_CLICKHOUSE_ADDR=clickhouse:9000,clickhouse-2:9000`, round robin, a dead replica is skipped) and send an
  `insert_deduplication_token` per batch (a hash of its event ids), so a retried batch is dropped whole by the
  replicated table; KYC connects to `clickhouse-replicas`, a network alias both replicas carry (ClickHouse.Client
  takes one host; Docker's DNS returns the replicas that run, and KYC retries a failed insert, whose identical block
  replicated deduplication drops). The refreshable views of `analytics_daily` refresh on one replica at a time and
  append to replicated tables, so both replicas answer the same aggregates. Fresh volumes `kyc-clickhouse-ha-1/2-data`
  and `kyc-clickhouse-keeper-1..3-data`: the single-node volume `kyc-clickhouse-data` is left alone (its databases
  are Atomic and do not convert in place; replay history into ha by resetting the `audit-trail` and `analytics`
  consumer groups to the earliest offset). Grafana's ClickHouse datasource still reads `clickhouse` only.
- **MinIO** (with `minio`, `compose.minio.ha.yml`): four nodes, one drive each (`kyc-minio-1-data` .. `4`), started
  as `minio server http://minio-{1...4}:9000/data`. One erasure set of 4 drives with MinIO's default parity EC:2:
  2 data + 2 parity shards per object, read quorum 2, write quorum 3, so one node can be down for uploads and two for
  downloads; storage costs 2x the object size. The service `minio` becomes HAProxy (`minio/haproxy.cfg`: least
  connections, `/minio/health/live` every 2 s, out after 2 failures) and keeps the host ports 19900/19901, so KYC
  (`http://minio:9000`), its presigned URLs (`http://localhost:19900`, the signed host is the same on every node) and
  `minio-init` (bucket `kyc-documents`, versioned, least-privilege user) do not change. Objects written while a node
  was down lack its shard until read; `minio-heal` (`minio/minio-heal.sh`) runs `mc admin heal -r` on the bucket as
  soon as every drive is online again. Metrics are public on kyc-net (`MINIO_PROMETHEUS_AUTH_TYPE=public`); the
  single-node volume `kyc-minio-data` stays untouched and is used again without `ha`
  ([manual 11.10.7](../docs/manual/11-operations.md#11107-minio-object-storage)).
- **ScyllaDB** (with `scylla`): `compose.scylla.ha.yml` adds `scylla-2` and `scylla-3` (seed `scylla`, one rack
  each through `GossipingPropertyFileSnitch` and `scylla/rackdc/`, so an RF 3 keyspace is rack-valid); they join one
  after the other. `scylla-init` runs with `SCYLLA_RF=3` and raises an existing RF 1 keyspace one step at a time.
  Wallet lists the three nodes (`compose.wallet.scylla.ha.yml`) and reads and writes at `LOCAL_QUORUM`: with one node
  down two replicas still answer, and every read sees every acknowledged write. A node that comes back catches up
  through hinted handoff and read repair; run `nodetool repair` after a long outage (manual 11.10).
- **Observability** (with `observability`): `postgres-exporter` and `postgres-standby-exporter`
  (prometheus-community postgres_exporter, role `postgres_exporter`) with the queries in
  `observability/postgres-exporter/queries.yaml`: replication lag, slots (failover / synced / retained WAL), and
  PostgreSQL 19's `pg_stat_recovery` and `pg_stat_lock`; with `shard`, the same two for Wallet's second shard (job
  `postgres-shard-2`, `compose.shard.observability.ha.yml`). Rules in `observability/alerts-ha/ha.rules.yml` (tests:
  `ha.rules.test.yml`; `PostgresDown` when an exporter answers but its node does not, `pg_up` 0) and the Grafana
  dashboard *HA replication*. Both folders load only with `ha`. EventStoreDB's
  own `/metrics` (job `eventstore`, `scrape.d.ha/eventstore.yml`, `honor_timestamps: false` so a stopped node's
  series go stale at once) feed `alerts-ha/eventstore.rules.yml` (tests: `eventstore.rules.test.yml`):
  `EventStoreNodeDown`, `EventStoreNoLeader`, `EventStoreMultipleLeaders`, `EventStoreNodeNotInCluster`,
  `EventStoreFollowerBehind`. Per overlay,
  `compose.<overlay>.observability.ha.yml` (added by the scripts when that overlay, `observability` and `ha` are all
  on) mounts the files of `observability/ha-overlays/<overlay>` (rules, scrape jobs) into Prometheus'
  `/etc/prometheus/ha-overlays/` as `<overlay>.rules.yml` / `<overlay>.scrape.yml`:
  `elasticsearch-exporter` probes each Elasticsearch node (job `elasticsearch`; alerts `ElasticsearchClusterRed`,
  `ElasticsearchClusterNotGreen`, `ElasticsearchNodesMissing`, `ElasticsearchNodeUnreachable`), and
  `kafka-connect-exporter` (json_exporter) reads `/connectors/screening-cdc/status` on both workers (job
  `kafka-connect`; `KafkaConnectWorkerDown`, `KafkaConnectNoWorker`, `KafkaConnectConnectorNotRunning`,
  `KafkaConnectTaskNotRunning`, `KafkaConnectConnectorWithoutTask`). ClickHouse:
  jobs `clickhouse` and `clickhouse-keeper` (`scrape.d.ha/clickhouse.yml`, each server's own endpoint on :9363) and
  `alerts-ha/clickhouse.rules.yml` (tests: `clickhouse.rules.test.yml`): replica read only, Keeper session lost,
  replication queue or delay high, replica down, keeper down, no keeper leader.
  With `minio`, the job `minio` (`scrape.d.ha/minio.yml`, DNS-discovered, so it has no target without the overlay) and
  `alerts-ha/minio.rules.yml` (node or drive offline, write or read quorum lost; tests `minio.rules.test.yml`).
- **Maintenance**: `up.sh all ha -- --profile maintenance run --rm pg-maintenance` tunes autovacuum on every
  `outbox_messages` / `inbox_messages` (`autovacuum_parallel_workers`) and `REPACK (CONCURRENTLY)`s the bloated ones.
- **Not replicated yet**: DistCache, Chabi's database URL (still `pgbouncer` only).
- New secrets in `.env`: `POSTGRES_REPLICATION_PASSWORD`, `POSTGRES_EXPORTER_PASSWORD`, `MONGO_ROOT_PASSWORD`,
  `KYC_MONGO_PASSWORD` (the last two URL-safe).

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `Missing devops/.env` from the script, or Compose says *Set … in devops/.env* | Copy `devops/.env.example` to `devops/.env` and fill it in. Run Compose with `--env-file devops/.env`. |
| `service "x" depends on undefined service` or a service is missing from `ps` | Pass the same overlay list (`-f` files) to every command. |
| `Bind for 127.0.0.1:NNNN failed: port is already allocated` | Change that port's `KYC_*_PORT` in `devops/.env`. |
| `up --wait` fails with `container …-init exited (1)` | Read its log (`up.sh … -- logs kafka-init`); usually a wrong admin password in `devops/.env` for an existing volume. |
| A service role cannot log in through PgBouncer | `postgres-init` did not run (it is started with the postgres overlay), or PgBouncer was not recreated after the password changed: run `up` again. |
| PgBouncer unhealthy, log says `password authentication failed` | The volume was initialised with a different `POSTGRES_PASSWORD`. `ALTER ROLE kyc PASSWORD '…'` as `postgres`, or `down --volumes`. |
| `prepared statement "…" does not exist` through PgBouncer | The client is not using `Max Auto Prepare=0` / `No Reset On Close=true`, or `max_prepared_statements` is 0. |
| `/bin/sh^M: bad interpreter` or `set: illegal option -` in postgres/pgbouncer logs | The `.sh` files were checked out with CRLF. `devops/.gitattributes` forces LF; re-checkout (`git rm --cached -r devops && git reset --hard`) or convert them. |
| Elasticsearch exits with `max virtual memory areas vm.max_map_count [65530] is too low` | Linux host: `sudo sysctl -w vm.max_map_count=262144`. Docker Desktop already sets it. |
| ClickHouse warns about `nofile` limits | Harmless for development; the overlay already raises the limit. |
| SQL Server container exits immediately | `MSSQL_SA_PASSWORD` fails the complexity policy (8+ characters with upper, lower, digit and symbol). |
| Grafana's Jaeger datasource says *404 Not Found* | `GF_FEATURE_TOGGLES_ENABLE=jaegerEnableGrpcEndpoint` is missing (see Observability above). |
| Grafana panels say *No data* | The API is not running with the observability overlay, or no traffic yet. Check <http://localhost:19090/targets>. |
| Kafka connection errors from the host | Use `localhost:29092` from the host and `kafka:9092` from containers. |
| Windows: `up.ps1 cannot be loaded because running scripts is disabled` | `powershell -ExecutionPolicy Bypass -File devops\scripts\up.ps1 …` |
