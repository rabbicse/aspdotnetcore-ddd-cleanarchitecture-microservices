# 13. Appendices

## A. Glossary

| Term | Meaning in this system |
|---|---|
| Aggregate | A cluster of domain objects changed as one unit with one root (`Customer`, `Wallet`, `Payout`); its methods enforce the business rules and raise domain events |
| Domain event | A fact raised by an aggregate inside its service (`CustomerVerified`); stays in-process |
| Integration event | The versioned public form of a domain event on Kafka (`kyc.customer-verified.v1`); ids, statuses, amounts and times only |
| Envelope | An integration event's key and `event-*` headers (`event-name`, `event-id`, `occurred-on`), without the payload; all the Audit service reads |
| Outbox | Table `outbox_messages`: events written in the same transaction as the change, published to Kafka afterwards by a relay |
| Inbox | Table `inbox_messages`: the ids of consumed events, written in the handler's transaction, so a redelivered event is skipped |
| Dead-letter topic (DLQ) | `<service>.dlq`: where a consumer parks a message after its retries; nothing reads it automatically |
| Saga | A business process across services. Transfers and withdrawals are orchestrated by Wallet; onboarding is choreographed |
| Hold | Money reserved on a wallet while a transfer or withdrawal waits for Screening or Payout; captured or released |
| Compensation | Undoing an earlier saga step (releasing a hold) when a later step fails |
| Idempotency key | `Idempotency-Key` header: the same request with the same key returns the first answer (`Idempotency-Replayed: true`) |
| Projection | A read model built from events (KYC's MongoDB documents, Elasticsearch index, ClickHouse tables) |
| CQRS | Commands change the write model (PostgreSQL / SQL Server); queries read projections, never the write database |
| Eventual consistency | Reads lag writes by the relay poll, the broker hop and the projection (ADR 0005) |
| Event store | EventStoreDB stream `customer-{id}`: KYC's domain events, the source of truth for the customer (event sourcing) |
| PgBouncer | Connection pooler in front of PostgreSQL, in transaction mode |
| CDC | Change data capture: Debezium streams Screening's `sanctions_entries` and `screening_checks` changes into internal topics `screening.cdc.*` |
| Chabi | The identity provider (Go, separate repository) that issues the RS512 JWTs the APIs verify |
| `sub` / `ownerId` | The token subject; KYC stores it as the customer's owner and sends it as `ownerId` on `kyc.customer-verified.v1` |
| Operator | A user with the `operator` role in Chabi: the `*:read`, `*:review`, `*:operate`, `*:admin` permissions |
| Overlay | A Compose file (`compose.<name>.yml`) layered on the base stack by `devops/scripts/up.sh` |
| Init container | A one-shot, idempotent container that prepares a server on every start (`postgres-init`, `kafka-init`, ...) |
| Storyline | The cross-service end-to-end test of the wallet's six core cases (`tests/Storyline.EndToEndTests`) |
| Message sandbox | `tools/message-sandbox`: a fake SMTP and SMS provider with an inbox page |
| Fake bank / fake card gateway | The simulated partners, in the Partners service, reached only through Kafka; their behaviour is driven by prefixes (`FAIL-`, `FLAKY-`, `OK-`) or a failure or decline rate |
| SeedWork | Small base types (`AggregateRoot`, `Entity`, `ValueObject`, `DomainException`) kept inside a service's Domain |
| Shared kernel | `Mehedi.Core.SharedKernel`, `Mehedi.Application.SharedKernel`: NuGet packages with types shared by services |

## B. Configuration reference

### B.1 `devops/.env`

Copied from `devops/.env.example` (never committed); the helper scripts pass it to Compose with `--env-file`. Every
secret below is **required** and the template holds a `CHANGE_ME_…` placeholder.

| Variable | Used by |
|---|---|
| `POSTGRES_ADMIN_PASSWORD` | PostgreSQL superuser `postgres` (init scripts and you) |
| `POSTGRES_PASSWORD` | Role `kyc`, owner of database `kyc` (KYC API and worker, PgBouncer) |
| `WALLET_DB_PASSWORD`, `SCREENING_DB_PASSWORD`, `PAYOUT_DB_PASSWORD`, `NOTIFICATION_DB_PASSWORD`, `ACCOUNTING_DB_PASSWORD` | The service roles of the same names; applied by `postgres-init` on every start |
| `SCREENING_CDC_PASSWORD` | Replication role `screening_cdc` (Debezium) |
| `IDENTITY_DB_PASSWORD` | Role `identity` (Chabi); URL-safe characters only |
| `MSSQL_SA_PASSWORD` | SQL Server `sa` (mssql overlay); must meet the complexity policy |
| `CLICKHOUSE_PASSWORD` | ClickHouse user `kyc`, the server's administrator |
| `AUDIT_CLICKHOUSE_WRITER_PASSWORD`, `AUDIT_CLICKHOUSE_READER_PASSWORD` | `audit_writer` (consumer), `audit_reader` (API) |
| `ANALYTICS_CLICKHOUSE_WRITER_PASSWORD`, `ANALYTICS_CLICKHOUSE_READER_PASSWORD` | `analytics_writer` (consumer), `analytics_reader` (API, Grafana) |
| `DISTCACHE_PASSWORD` | DistCache user `default` (KYC's cache) |
| `GRAFANA_ADMIN_PASSWORD` | Grafana `admin` |
| `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD` | MinIO root (console, `minio-init`); never given to a service |
| `KYC_DOCUMENTS_S3_SECRET` | Secret key of MinIO user `kyc-documents` |
| `CHABI_ADMIN_KEY` | Chabi's root management key (32+ characters; `openssl rand -hex 32`) |

Optional variables (commented out in the template, defaults shown):

| Variable | Default | Meaning |
|---|---|---|
| `WALLET_APP_CLIENT_ID` | (none) | `client_id` of Chabi's `wallet-app`: the audience the APIs accept; required by the identity overlay |
| `CHABI_ISSUER` | `http://localhost:18080` | The `iss` of every token |
| `CHABI_GIT_REF`, `CHABI_IMAGE` | a pinned commit, `chabi:local` | Where Chabi is built from |
| `WEB_AUTH_MODE` | `none` (`chabi` with identity) | Web client sign-in |
| `REALTIME_ALLOWED_ORIGINS` | `localhost:13080,127.0.0.1:13080,localhost:3000` | Origins the WebSocket accepts |
| `WEB_REALTIME_URL` | `ws://localhost:18090/realtime/ws` | WebSocket URL the browser uses (the gateway's route to Realtime) |
| `WEB_GATEWAY_URL` | `http://gateway:8080` | The gateway as the web server reaches it |
| `WEB_KYC_API_URL`, `WEB_WALLET_API_URL` | unset | Bypass the gateway for one service |
| `REALTIME_MAX_CONNECTIONS_PER_USER` | `10` | Connections per signed-in user |
| `PARTNERS_BANK_FAILURE_RATE` | `0.2` | Share of failed fake-bank requests (Partners) |
| `PAYOUT_MAX_ATTEMPTS` | `5` | Attempts before a payout fails |
| `PAYOUT_STUCK_AFTER` | `00:15:00` | Pending age reported as stuck |
| `GATEWAY_RATE_LIMIT_BURST`, `GATEWAY_RATE_LIMIT_PER_SECOND` | `100`, `50` | Token bucket per client |
| `GATEWAY_MAX_BODY_BYTES` | `1048576` | Largest request body |
| `ANALYTICS_REFRESH_INTERVAL`, `ANALYTICS_RECENT_DAYS`, `ANALYTICS_REBUILD_INTERVAL` | `30s`, `7`, `24h` | Daily aggregates refresh |
| `MESSAGE_SANDBOX_SMTP_DELAY`, `MESSAGE_SANDBOX_SMTP_FAILURE_RATE` | `0s`, `0` | SMTP chaos to watch Notification retry |
| `KYC_POSTGRES_IMAGE` | `postgres:19-alpine` | PostgreSQL image |
| `KYC_MSSQL_IMAGE`, `MSSQL_MEMORY_LIMIT_MB` | `mcr.microsoft.com/mssql/server:2022-latest`, `2048` | SQL Server |
| `PGBOUNCER_MAX_CLIENT_CONN`, `PGBOUNCER_DEFAULT_POOL_SIZE`, `PGBOUNCER_MIN_POOL_SIZE`, `PGBOUNCER_RESERVE_POOL_SIZE` | `500`, `20`, `2`, `5` | PgBouncer pools |
| `PGBOUNCER_MAX_DB_CONNECTIONS`, `PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS` | `60`, `20` | Server connections for `kyc` / each service database |
| `MINIO_IMAGE`, `MINIO_MC_IMAGE` | pinned releases | MinIO images |
| `ES_JAVA_OPTS` | `-Xms512m -Xmx512m` | Elasticsearch heap |
| `K6_SCENARIO` | `smoke` | k6 scenario: `smoke`, `load`, `stress`, `spike` |
| Host ports | see Appendix C | All bind to `127.0.0.1` |

### B.2 KYC application settings

The full table is `microservices/KYC/docs/configuration.md`. The most used keys:

| Key | Default | Meaning |
|---|---|---|
| `Database:Provider` | `Postgres` | Write database: `Postgres` or `SqlServer` |
| `Cache:Provider` | `DistCache` | Cache server: `DistCache` or `Redis` |
| `ConnectionStrings:PostgresConnection` / `SqlConnection` | | Write model (through PgBouncer for PostgreSQL) |
| `ConnectionStrings:JobsConnection` | | Job store, **directly** to PostgreSQL (`LISTEN`) |
| `ConnectionStrings:NoSqlConnection`, `CacheConnection`, `EventStoreDbConnection`, `Kafka`, `Elasticsearch`, `ClickHouse` | | The other stores |
| `Database:MigrateOnStartup` | `false` (`true` in `Development`, `Docker`) | Apply migrations at startup |
| `BackgroundJobs:Enabled`, `Concurrency`, `LeaseDuration`, `MaxAttempts` | `true`, `4`, `00:01:00`, `5` | Job workers |
| `Idempotency:KeyLifetime`, `CleanupInterval` | `1.00:00:00`, `01:00:00` | Stored `Idempotency-Key` answers |
| `Analytics:Enabled` | `false` | KYC's own ClickHouse projection and `/api/analytics/*` |
| `Documents:S3:ServiceUrl`, `PublicUrl`, `Bucket`, `AccessKey`, `SecretKey` | unset (storage off, `503`) | Customer documents on MinIO |
| `Observability:Enabled`, `Observability:Otlp:Endpoint` | `true`, `http://localhost:4317` | OpenTelemetry export |
| `Auth:Enabled`, `Authority`, `Issuer`, `Audiences`, `Algorithms` | `true` (off in `Development`, `Docker`, `Testing`), `RS512` | Chabi token validation |
| `Messaging:Outbox:RelayEnabled`, `BatchSize`, `PollInterval`, `MaxAttempts` | `true` in the API, `50`, `00:00:00.500`, `10` | Outbox relay |
| `Messaging:Consumer:GroupId`, `MaxAttempts`, `DeadLetterTopic` | `kyc-projections`, `5`, `{topic}.dlq` | Projection consumer |
| `Messaging:ScreeningConsumer:Enabled`, `GroupId`, `DeadLetterTopic` | `true`, `kyc-screening`, `kyc.dlq` | Screening results consumer |

### B.3 The other services

The wallet services follow the same shape: `ConnectionStrings:<Service>Connection` (through PgBouncer),
`Messaging:Kafka:BootstrapServers`, `Messaging:Outbox:*`, `Messaging:Consumer:*` (with
`Messaging:Consumer:Enabled=false` in `Testing`), `Database:MigrateOnStartup`, `Idempotency:*` and `Auth:*`. Their
specific settings (Wallet's `Sagas:*` timeouts and monitoring, `Payout:*` processing, Partners' `Partners:CardGateway:*` and `Partners:Bank:*`, Screening's `Search:*` and name purge,
Notification's SMTP settings) are listed in each service's `README.md`. The Go services
(Audit, Analytics, Realtime) and the gateway are configured with environment variables listed in their READMEs.

## C. Port map

All host ports bind to `127.0.0.1` and can be changed in `devops/.env`.

| Service | Host port | Variable | In-network address |
|---|---|---|---|
| KYC API | 8080 | `KYC_API_PORT` | `api:8080` |
| Audit API (audit) | 8090 | `AUDIT_API_PORT` | `audit-api:8080` |
| Analytics API (analytics) | 18085 | `ANALYTICS_API_PORT` | `analytics-api:8080` |
| Chabi (identity) | 18080 | `CHABI_PORT` | `chabi:8080` |
| Wallet API (wallet) | 18081 | `WALLET_API_PORT` | `wallet-api:8080` |
| Screening API (screening) | 18082 | `SCREENING_API_PORT` | `screening-api:8080` |
| Payout API (payout) | 18083 | `PAYOUT_API_PORT` | `payout-api:8080` |
| Kafka Connect REST, Debezium (screening) | 18084 | `SCREENING_CONNECT_PORT` | `kafka-connect:8083` |
| Realtime WebSocket (realtime) | 18086 | `REALTIME_PORT` | `realtime:8080` (`/ws`) |
| Accounting API (accounting) | 18087 | `ACCOUNTING_API_PORT` | `accounting-api:8080` |
| API gateway (gateway) | 18090 | `GATEWAY_PORT` | `gateway:8080` |
| Message sandbox UI and API / SMTP (notification) | 18099 / 11025 | `MESSAGE_SANDBOX_HTTP_PORT` / `MESSAGE_SANDBOX_SMTP_PORT` | `message-sandbox:8080` / `:1025` |
| Web client (web) | 13080 | `WEB_PORT` | `web:3000` |
| Workers (KYC, Wallet, Screening, Payout, Partners, Notification, Accounting) | none | | consume Kafka |
| Audit / Analytics consumers | none | | health on `:8081` |
| PostgreSQL | 15432 | `KYC_POSTGRES_PORT` | `postgres:5432` |
| PgBouncer | 16432 | `KYC_PGBOUNCER_PORT` | `pgbouncer:6432` |
| SQL Server (mssql) | 11433 | `KYC_MSSQL_PORT` | `mssql:1433` |
| MongoDB | 27117 | `KYC_MONGO_PORT` | `mongo:27017` |
| DistCache | 16379 | `KYC_DISTCACHE_PORT` | `distcache:6379` |
| Redis (redis) | 16380 | `KYC_REDIS_PORT` | `redis:6379` |
| Kafka (host listener) | 29092 | `KYC_KAFKA_PORT` | `kafka:9092` |
| EventStoreDB UI / gRPC | 12113 | `KYC_EVENTSTORE_PORT` | `eventstore:2113` |
| Elasticsearch | 19200 | `KYC_ELASTICSEARCH_PORT` | `elasticsearch:9200` |
| ClickHouse HTTP / native | 18123 / 19000 | `KYC_CLICKHOUSE_HTTP_PORT` / `KYC_CLICKHOUSE_NATIVE_PORT` | `clickhouse:8123` / `:9000` |
| MinIO S3 API / console (minio) | 19900 / 19901 | `MINIO_API_PORT` / `MINIO_CONSOLE_PORT` | `minio:9000` / `:9001` |
| OTLP gRPC / HTTP (observability) | 14317 / 14318 | `KYC_OTLP_GRPC_PORT` / `KYC_OTLP_HTTP_PORT` | `otel-collector:4317` / `:4318` |
| Jaeger UI | 16686 | `KYC_JAEGER_UI_PORT` | `jaeger:16686` |
| Prometheus | 19090 | `KYC_PROMETHEUS_PORT` | `prometheus:9090` |
| Loki | 13100 | `KYC_LOKI_PORT` | `loki:3100` |
| Grafana | 13000 | `KYC_GRAFANA_PORT` | `grafana:3000` |

## D. Source documents

This manual is a guided path through documents that stay authoritative for their area:

| Area | Document |
|---|---|
| Repository overview | `README.md`, `CLAUDE.md` |
| Local and CI infrastructure | `devops/README.md` |
| Event contract | `docs/events.md` |
| Idempotency | `docs/idempotency.md` |
| Identity | `docs/identity.md` |
| Wallet design and diagrams | `docs/wallet/README.md`, `docs/wallet/diagrams/` |
| System diagrams | `docs/system-design/README.md` |
| Adding a service | `docs/wiki/How-to-add-a-service.md` |
| Work list | `docs/development-todo.md` |
| KYC | `microservices/KYC/README.md`, `docs/architecture.md`, `docs/api.md`, `docs/configuration.md`, `docs/testing.md`, `docs/observability.md`, `docs/review-findings.md`, `docs/adr/` |
| Other services | `microservices/<Service>/README.md` (Wallet also `docs/api.md`) |
| Clients and tools | `clients/web/README.md`, `clients/mobile/README.md`, `tools/message-sandbox/README.md` |
| Cross-service E2E | `tests/Storyline.EndToEndTests/README.md` |
