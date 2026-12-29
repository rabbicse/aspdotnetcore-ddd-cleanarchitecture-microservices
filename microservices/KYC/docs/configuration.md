# Configuration

ASP.NET Core configuration layers, later wins: `appsettings.json` → `appsettings.{Environment}.json` →
user-secrets (Development) → **environment variables** → command line.
In environment variables, `:` becomes `__` (`ConnectionStrings__PostgresConnection`).

## Settings

| Key | Purpose | Example |
|---|---|---|
| `Database:Provider` | Write database: `Postgres` (default when unset) or `SqlServer` | `Postgres` |
| `Cache:Provider` | Cache server: `DistCache` (default when unset) or `Redis`; both speak the Redis protocol | `DistCache` |
| `ConnectionStrings:PostgresConnection` | PostgreSQL write model (**required** when the provider is `Postgres`) | `Host=pgbouncer;Port=6432;Database=kyc;Username=kyc;Password=...;No Reset On Close=true;Max Auto Prepare=0;` |
| `ConnectionStrings:SqlConnection` | SQL Server write model (**required** when the provider is `SqlServer`) | `Server=localhost,1433;Database=Kyc;User Id=sa;Password=...;TrustServerCertificate=True;` |
| `ConnectionStrings:NoSqlConnection` | MongoDB read model | `mongodb://localhost:27017` |
| `ConnectionStrings:CacheConnection` | The cache server selected by `Cache:Provider` (a StackExchange.Redis configuration string) | `localhost:16379,password=CHANGE_ME,abortConnect=false` |
| `ConnectionStrings:EventStoreDbConnection` | EventStoreDB, where the customers live (**required** by the API and the worker; `esdb://` or `kurrentdb://`) | `esdb://localhost:2113?tls=false` |
| `EventSourcing:Publisher:Enabled` | Run the event publisher (store → outbox) in this process | `true` in the API; `false` in `Testing` |
| `EventSourcing:Publisher:SubscriptionName` | Name of the publisher's checkpoint row (`event_subscription_checkpoints`) | `kyc-customer-events` |
| `EventSourcing:Publisher:LeaseDuration` | How long one API replica holds the publishing lease without renewing it | `00:00:30` |
| `EventSourcing:Publisher:RetryDelay` | Wait before resubscribing after a failure, or before trying for a lease another replica holds | `00:00:05` |
| `EventSourcing:OwnerReservationGrace` | How long a reservation of an owner whose customer stream does not exist (yet) still holds | `00:00:30` |
| `EventSourcing:ImportLegacyCustomers` | At startup, copy the customers of the pre-event-sourcing tables into streams (idempotent; see [architecture](architecture.md#write-store-one-model-two-providers)) | `false`; `true` in `Docker` |
| `ConnectionStrings:Kafka` | Kafka bootstrap servers | `localhost:29092` |
| `ConnectionStrings:JobsConnection` | PostgreSQL for the background job store (**required**; connect directly, not through PgBouncer in transaction mode, because workers hold a `LISTEN` session) | `Host=localhost;Port=5432;Database=kyc_jobs;Username=postgres;Password=...;` |
| `BackgroundJobs:Enabled` | Run job workers in this process (`false`: jobs can still be queued and read; another instance runs them) | `true`; `false` in `Testing` |
| `BackgroundJobs:Concurrency` | Jobs one process runs at the same time (1-256) | `4` |
| `BackgroundJobs:PollInterval` | Idle workers look for due jobs this often; new jobs wake them at once through `LISTEN/NOTIFY` | `00:00:05` |
| `BackgroundJobs:LeaseDuration` | How long a claimed job stays locked to its worker (renewed while it runs); bounds recovery after a crash | `00:01:00` |
| `BackgroundJobs:MaxAttempts` | Default attempts before a job fails for good (a job kind may declare its own) | `5` |
| `BackgroundJobs:InitialBackoff` / `MaxBackoff` | Retry delay base (doubles per attempt, with jitter) and cap | `00:00:02` / `00:05:00` |
| `BackgroundJobs:MaintenanceInterval` | How often expired leases are recovered and old jobs purged | `00:00:30` |
| `BackgroundJobs:RetentionPeriod` | How long finished jobs stay readable at `GET /api/jobs/{id}` | `7.00:00:00` |
| `BackgroundJobs:IdempotencyKeyLifetime` | How long a job's `Idempotency-Key` returns that job; then the maintenance loop clears it (the job stays readable) | `1.00:00:00` |
| `Idempotency:KeyLifetime` | How long a stored `Idempotency-Key` answer (`idempotency_keys`, write database) replays | `1.00:00:00` |
| `Idempotency:CleanupInterval` | How often the API deletes keys past their lifetime | `01:00:00` |
| `Idempotency:CleanupEnabled` | Run that cleanup in this process (the API) | `true`; `false` in `Testing` |
| `ConnectionStrings:Elasticsearch` | Elasticsearch node URL for customer search (**required**). With security on, put credentials in the user-info (`https://user:password@host:9200`) and supply it from secrets/env vars only | `http://localhost:9200` (Development), `http://elasticsearch:9200` (Docker) |
| `Search:IndexAlias` | Alias that search reads and writes through (lowercase) | `kyc-customers` |
| `Search:IndexVersion` | Version of the concrete index behind the alias (`{alias}-v{version}`); bump when the mapping changes | `1` |
| `Search:RequestTimeout` | Timeout of one Elasticsearch request | `00:00:10` |
| `ConnectionStrings:ClickHouse` | ClickHouse over HTTP (8123) for analytics; **required only when `Analytics:Enabled`** | `Host=localhost;Port=8123;Username=kyc;Password=CHANGE_ME;Database=kyc` |
| `Analytics:Enabled` | Turns the analytics feed and endpoints on (otherwise they answer `503` and nothing touches ClickHouse) | `false` (default, and in `Testing`) |
| `Analytics:BatchSize` | Rows per ClickHouse insert, at most (1–100000) | `500` |
| `Analytics:FlushInterval` | Longest a row waits before its batch is written | `00:00:02` |
| `Analytics:BufferCapacity` | Rows held in memory; when full, new rows are dropped and logged | `10000` |
| `Analytics:MaxInsertAttempts` | Attempts per batch before it is dropped (retries are safe: the table de-duplicates) | `3` |
| `Documents:S3:ServiceUrl` | S3 endpoint the API calls for customer documents; **unset: document storage is off** (the document endpoints answer `503`) | `http://minio:9000` (Docker, `minio` overlay) |
| `Documents:S3:PublicUrl` | S3 endpoint that presigned URLs are signed for (what clients reach); defaults to `ServiceUrl` | `http://localhost:19900` |
| `Documents:S3:Bucket` / `AccessKey` | Bucket and access key | `kyc-documents` / `kyc-documents` |
| `Documents:S3:SecretKey` | Secret key (**required** when `ServiceUrl` is set; env var / user-secrets only; compose passes `KYC_DOCUMENTS_S3_SECRET`) | |
| `Documents:S3:Region` | Signing region (MinIO accepts any) | `us-east-1` |
| `Documents:S3:UploadUrlLifetime` / `DownloadUrlLifetime` | How long presigned URLs work | `00:15:00` / `00:05:00` |
| `CacheOptions:ExpirationInSeconds` | Lifetime of a cache entry from when it is written; reads do not extend it (must be > 0). See [read flow](architecture.md#read-flow) | `60` |
| `Database:MigrateOnStartup` | Apply the selected provider's EF migrations at startup | `true` in Development, `false` otherwise (compose migrates once in `kyc-migrate`, `--migrate`) |
| `Observability:Enabled` | Collect and export OpenTelemetry traces, metrics and logs | `true`; `false` in `Testing` |
| `Observability:ServiceName` | `service.name` resource attribute | `kyc-api` |
| `Observability:Otlp:Endpoint` | Collector address; `OTEL_EXPORTER_OTLP_ENDPOINT` wins when set | `http://localhost:4317` (Docker: `http://otel-collector:4317`) |
| `Observability:Otlp:Protocol` | `grpc` or `http/protobuf`; `OTEL_EXPORTER_OTLP_PROTOCOL` wins when set | `grpc` |
| `Observability:Traces:SamplingRatio` | Share of new traces kept (parent-based) | `1.0` |
| `Observability:Traces:RecordSqlText` | Put EF Core SQL on spans (`db.query.text`) | `false` |
| `Observability:Traces:DropOrphanClientSpans` | Drop DB/cache/HTTP spans that have no parent (polling noise) | `true` |
| `Observability:Traces:Npgsql` | Also trace raw Npgsql commands (mostly the job store; EF Core commands are traced anyway) | `false` |
| `Auth:Enabled` | Require a Chabi access token on every endpoint but `/health/*` and `/openapi` ([API](api.md#authentication)). Also switches on [ownership](api.md#ownership): customers own what they register; off, there is no owner and every caller may act on every customer | `true`; `false` in `Development`, `Docker` and `Testing` (the compose `identity` overlay turns it on) |
| `Auth:Authority` | Chabi's base URL as the API reaches it; keys from `{Authority}/.well-known/jwks.json` (**required** when enabled) | `http://chabi:8080` (compose) |
| `Auth:Issuer` | Expected `iss` (Chabi's `CHABI_ISSUER`); defaults to the authority | `http://localhost:18080` |
| `Auth:Audiences` | Accepted `aud` values: the `client_id` of `wallet-app` (**required** when enabled) | `[ "app_…" ]` (`Auth__Audiences__0`, from `WALLET_APP_CLIENT_ID`) |
| `Auth:Algorithms` | Pinned signing algorithms | `[ "RS512" ]` |
| `Auth:ClockSkew` | Tolerance on `exp`/`nbf` | `00:00:05` |
| `Auth:RequireHttpsMetadata` | Refuse an `http://` authority; `false` for a local stack only | `true`; `false` in compose |
| `Messaging:Kafka:BootstrapServers` | Kafka brokers; falls back to `ConnectionStrings:Kafka` when unset | (unset) |
| `Messaging:Kafka:ClientId` | Client id the broker sees | `kyc-api`; `kyc-worker` in the worker |
| `Messaging:Kafka:Settings:*` | Any librdkafka setting, passed through (for example `Settings:security.protocol`) | |
| `Messaging:Outbox:RelayEnabled` | Run the outbox relay in this process | `true` in the API; `false` in `Testing` and in the worker |
| `Messaging:Outbox:BatchSize` | Messages the relay claims per round (1-1000) | `50` |
| `Messaging:Outbox:PollInterval` | How long the relay sleeps when nothing was due | `00:00:00.500` |
| `Messaging:Outbox:LeaseDuration` | How long a claimed message stays locked to one relay | `00:00:30` |
| `Messaging:Outbox:MaxAttempts` | Failed publishes before a message is dead-lettered in the table | `10` |
| `Messaging:Outbox:InitialBackoff` / `MaxBackoff` | Retry delay after a failed publish (doubles each attempt) and its cap | `00:00:02` / `00:02:00` |
| `Messaging:Outbox:PublishedRetention` / `InboxRetention` | Published outbox rows and the worker's inbox rows are deleted after this | `7.00:00:00` / `30.00:00:00` |
| `Messaging:Outbox:MetricsInterval` | How often the relay measures the backlog for the `outbox.*` gauges | `00:00:15` |
| `Messaging:Consumer:GroupId` | KYC.Worker's consumer group (its offsets and inbox rows are kept under it) | `kyc-projections` |
| `Messaging:Consumer:MaxAttempts` | Attempts per message before it goes to the dead-letter topic | `5` |
| `Messaging:Consumer:InitialBackoff` / `MaxBackoff` | Retry delay between attempts (doubles each time) and its cap | `00:00:01` / `00:00:30` |
| `Messaging:Consumer:DeadLetterTopic` | Where failed messages go (`{topic}` is replaced) | `{topic}.dlq` |
| `Messaging:Consumer:CreateMissingTopics` | Create the topic and its dead-letter topic at start (3 partitions) | `true` |
| `Messaging:ScreeningConsumer:Enabled` | KYC.Worker consumes Screening's customer results and verifies or rejects the customer ([architecture](architecture.md#screening-results)) | `true` |
| `Messaging:ScreeningConsumer:GroupId` | Its consumer group (offsets and inbox rows are kept under it) | `kyc-screening` |
| `Messaging:ScreeningConsumer:Topics` | What it reads | `[ "screening.results" ]` |
| `Messaging:ScreeningConsumer:DeadLetterTopic` | Where results that kept failing go | `kyc.dlq` |
| `Monitoring:PendingCustomers:Enabled` | KYC.Worker counts the Pending customers for the `kyc.customers.pending.*` gauges ([observability](observability.md#metrics), alert `CustomersStuckPending`) | `true` |
| `Monitoring:PendingCustomers:Interval` | How often it counts | `00:00:30` |
| `Monitoring:PendingCustomers:StuckAfter` | A customer Pending longer than this counts as stuck (`KYC_PENDING_STUCK_AFTER` in compose) | `00:15:00` |
| `Messaging:ScreeningConsumer:*` | Any other consumer setting (`MaxAttempts`, `InitialBackoff`, `CreateMissingTopics`, ...); unset ones are taken from `Messaging:Consumer` | |

KYC.Worker reads the same keys as the API for the write database, MongoDB, the cache, Elasticsearch (optional there:
without `ConnectionStrings:Elasticsearch` it does not maintain the index), analytics and observability. It needs
`ConnectionStrings:EventStoreDbConnection`: it rebuilds customers from their streams for the projections and appends
the verifications and rejections that screening results cause. It does not use the job store and does not publish:
the API's publisher stages those events from the store, and the API's relay sends them (the worker's relay stays off,
`Messaging:Outbox:RelayEnabled=false`).

Against an EventStoreDB cluster (the `ha` overlay, `devops/compose/compose.eventstore.ha.yml`) the connection string
lists every node and asks for the leader:
`esdb://eventstore:2113,eventstore-2:2113,eventstore-3:2113?tls=false&nodePreference=leader&maxDiscoverAttempts=20&discoveryInterval=500&gossipTimeout=3000`.
With several hosts the client discovers the cluster by gossip and follows the leader after an election; one host
(`esdb://eventstore:2113?tls=false`) is a single node, as before. `KurrentEventStreamStore` tries a read or append
again (twice, after 250 ms and 1 s) when it failed because the leader changed (`NotLeaderException`,
`DiscoveryException`, gRPC `Unavailable`, `DeadlineExceeded` with the outcome unknown, and the "Server Is Not Ready"
answer of a leader that is shutting down; `EventStoreRetry`). An append keeps its expected revision and event ids
on every attempt, which EventStoreDB treats as idempotent, so a write whose first answer was lost is not doubled; a
wrong expected revision is never retried (`409` as before).

A missing required setting fails fast at startup with a message that names the key.

## Write database

`Database:Provider` selects the write store; an unknown value fails at startup. Only the selected provider's
connection string is needed. Each provider has its own migrations (see [architecture](architecture.md#write-store-one-model-two-providers)).

### PostgreSQL through PgBouncer

In production the API reaches PostgreSQL through PgBouncer in **transaction** pooling mode: each transaction may run on
a different server connection, so nothing may rely on session state. The write side doesn't (no `SET`, `LISTEN`,
session advisory locks, temporary tables; every unit of work is one explicit transaction). Npgsql settings for the
connection string:

| Setting | Value | Why |
|---|---|---|
| `No Reset On Close` | `true` | PgBouncer resets server connections; Npgsql's `DISCARD ALL` on every close is wasted work |
| `Max Auto Prepare` | `0` (the default) | Automatic prepared statements are per server connection. Raise it only with PgBouncer 1.21+ and `max_prepared_statements` > 0 |
| `Pooling` | `true` (the default) | Npgsql's client pool in front of PgBouncer's pool is fine; size it with `Maximum Pool Size` |

Retries on transient failures (`EnableRetryOnFailure`) stay **off** on purpose; see the comment on
`AddWriteStore`. Apply migrations against PostgreSQL directly (or a session-mode pool) where possible: they are a
multi-statement DDL job and gain nothing from transaction pooling.

## Analytics (ClickHouse)

The database named in `ConnectionStrings:ClickHouse` (a plain identifier) and its table are created at first use, so the
ClickHouse user needs `CREATE DATABASE`/`CREATE TABLE` on it, plus `INSERT` and `SELECT`. To try analytics locally, start the stack with the analytics overlay (`devops/scripts/up.sh analytics`), which
runs ClickHouse 25.8 with a `kyc` user and sets `Analytics__Enabled=true` and `ConnectionStrings__ClickHouse` for the API.

## Secrets

- Nothing sensitive is committed. `appsettings.Development.json` contains `CHANGE_ME` placeholders on purpose.
- Docker: passwords come from `devops/.env` at the repository root (copy `devops/.env.example`; `.env` is git-ignored).
  The compose overlays in `devops/compose` set every connection string; see [`devops/README.md`](../../../devops/README.md#what-the-api-receives).
- Local runs: `dotnet user-secrets` (see [getting started](getting-started.md#option-b--run-the-api-from-your-ide-dependencies-in-docker)).
- Real deployments: your platform's secret store, mapped to environment variables.

## Environments

| Environment | Used by | Notes |
|---|---|---|
| `Development` | IDE runs | Migrates on startup; OpenAPI enabled |
| `Docker` | `devops/compose` stack | Container hostnames, no HTTPS redirect (migrations: the `kyc-migrate` one-shot) |
| `Testing` | `KYC.API.Tests` | Dummy connection strings; job workers (`BackgroundJobs:Enabled=false`), OpenTelemetry, analytics and auth disabled (`AuthTests` turns auth on); infrastructure replaced by fakes |
| anything else | production | Nothing migrated automatically |
