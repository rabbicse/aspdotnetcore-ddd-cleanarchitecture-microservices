# devops: local and CI infrastructure

Everything needed to run the KYC service and its dependencies in Docker, for development and for CI.
The stack is split into Compose files that you layer with `-f`; the helper scripts do the layering for you.

```text
devops/
├── .env.example                 every variable; copy to devops/.env (git-ignored)
├── compose/
│   ├── compose.yml              base: network kyc-net, the API, MongoDB, DistCache, Kafka (KRaft), EventStoreDB
│   ├── compose.postgres.yml     PostgreSQL 19 + PgBouncer (default write store) and the background-job connection
│   ├── compose.mssql.yml        SQL Server 2022 write store (layered on top of compose.postgres.yml)
│   ├── compose.redis.yml        Redis 7 as the cache instead of DistCache (Cache__Provider=Redis)
│   ├── compose.search.yml       Elasticsearch 8.15 single node
│   ├── compose.clickhouse.yml   ClickHouse 25.8 server (added automatically with analytics or audit)
│   ├── compose.analytics.yml    KYC analytics on ClickHouse (database "kyc")
│   ├── compose.audit.yml        audit trail: audit-init, audit-consumer, audit-api (Go; database "audit")
│   ├── compose.observability.yml  OpenTelemetry Collector, Jaeger v2, Prometheus, Loki 3, Grafana
│   ├── compose.audit.observability.yml  traces from the audit services (added with audit + observability)
│   └── compose.loadtest.yml     k6 (profile "loadtest")
├── clickhouse/audit-init.sh     creates database "audit" and users audit_writer / audit_reader (every start)
├── observability/               collector, Prometheus, Loki and Grafana configuration + KYC dashboard
├── postgres/
│   ├── init/01-kyc.sh           creates role and database "kyc" on first start
│   └── pgbouncer/               pgbouncer.ini.template + entrypoint.sh (renders config and userlist from env)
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
| Everything | `up.sh all` (= `postgres search analytics audit observability`) |
| Audit trail | `up.sh postgres audit` (audit API on <http://localhost:8090>) |
| SQL Server write store | `up.sh mssql` (adds `postgres` automatically: jobs live there) |
| SQL Server + everything | `up.sh mssql search analytics observability` |
| Infrastructure only, API in your IDE | `up.sh all -- up -d mongo distcache kafka eventstore postgres pgbouncer elasticsearch clickhouse otel-collector jaeger loki prometheus grafana` |
| k6 smoke against a running stack | `up.sh all loadtest -- --profile loadtest run --rm k6` |
| k6 other scenario | `K6_SCENARIO=load up.sh all loadtest -- --profile loadtest run --rm k6` (`smoke`, `load`, `stress`, `spike`) |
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
| Audit consumer | none | | health on `audit-consumer:8081` |
| PostgreSQL | 15432 | `KYC_POSTGRES_PORT` | `postgres:5432` |
| PgBouncer | 16432 | `KYC_PGBOUNCER_PORT` | `pgbouncer:6432` |
| SQL Server | 11433 | `KYC_MSSQL_PORT` | `mssql:1433` |
| MongoDB | 27117 | `KYC_MONGO_PORT` | `mongo:27017` |
| DistCache (Redis protocol) | 16379 | `KYC_DISTCACHE_PORT` | `distcache:6379` |
| Redis (redis overlay) | 16380 | `KYC_REDIS_PORT` | `redis:6379` |
| Kafka (host listener) | 29092 | `KYC_KAFKA_PORT` | `kafka:9092` |
| EventStoreDB UI / gRPC | 12113 | `KYC_EVENTSTORE_PORT` | `eventstore:2113` |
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

### PostgreSQL and PgBouncer

- `postgres:19-alpine`, tuned with `-c` flags for a developer machine: `shared_buffers=256MB`, `wal_compression=zstd`,
  `io_method=worker`, `jit=off`, `pg_stat_statements` preloaded (extension created in `kyc`), slow statements (>500 ms)
  logged. Override the image with `KYC_POSTGRES_IMAGE` (18+, because of `io_method`).
- Two roles: `postgres` (superuser, `POSTGRES_ADMIN_PASSWORD`, never given to the API) and `kyc`
  (`POSTGRES_PASSWORD`, owns database `kyc` and its `public` schema). `init/01-kyc.sh` runs only when the data volume
  is empty; after changing a password in `.env`, either `ALTER ROLE` it or recreate the volume.
- `edoburu/pgbouncer:v1.26.1-p1` in **transaction** pooling mode with `max_prepared_statements=200`,
  `ignore_startup_parameters=extra_float_digits`, SCRAM auth, pool sizes from `PGBOUNCER_*` variables.
  `pgbouncer/entrypoint.sh` renders `pgbouncer.ini` from the template and writes `userlist.txt` from the environment
  at start-up, inside the container: no password is committed or bind-mounted.
- Session features (`LISTEN/NOTIFY`, advisory locks, `SET`) do not survive transaction pooling, so background jobs use
  `ConnectionStrings__JobsConnection` straight to `postgres:5432`. Anything else that needs a real session
  (for example a migration tool that takes a session-level lock) should use the direct port too.

```bash
# psql through PgBouncer, from a throwaway container on the stack network
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d kyc
# PgBouncer admin console
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d pgbouncer -c 'SHOW POOLS;'
```

### Elasticsearch and ClickHouse

- Elasticsearch 8.15.0, single node, security off, 512 MB heap (`ES_JAVA_OPTS`), disk watermarks disabled.
- ClickHouse 25.8 with user `kyc` / database `kyc` created from the environment; `curl -u kyc:<pwd> 'http://localhost:18123/?query=SELECT%201'`.
  `kyc` is the server's administrator.
- The audit overlay's one-shot `audit-init` runs `devops/clickhouse/audit-init.sh` on every start: it creates database
  `audit`, user `audit_writer` (create table, insert, select) and user `audit_reader` (select), and resets their
  passwords from `AUDIT_CLICKHOUSE_WRITER_PASSWORD` / `AUDIT_CLICKHOUSE_READER_PASSWORD`. Neither can alter or delete
  rows. See `microservices/Audit/README.md`.

### Observability

```text
API --OTLP/gRPC--> otel-collector --+--> Jaeger v2 (traces)
                                    +--> Prometheus exporter :8889 <-- Prometheus scrape (metrics)
                                    +--> Loki /otlp (logs, native OTLP)
Grafana: Prometheus + Jaeger + Loki datasources, dashboard "KYC / KYC API overview"
```

- Collector pipelines: `memory_limiter` on every signal, batching in the exporters' sending queue (the `batch` processor
  is deprecated in current collectors). Config: `observability/otel-collector.yaml`.
- Jaeger 2.2x only serves its `api/v3` query API, so Grafana runs with the `jaegerEnableGrpcEndpoint` feature toggle;
  without it the Jaeger datasource reports *404 Not Found*. The Jaeger UI itself is at <http://localhost:16686>.
- Prometheus `job` label = `service.namespace/service.name` (`kyc/kyc-api`); the dashboard's *Service* variable uses it.
- Grafana: <http://localhost:13000>, anonymous read-only access, `admin` / `GRAFANA_ADMIN_PASSWORD` to edit.
  Traces link to logs (by trace id) and log lines link back to Jaeger.
- The starter dashboard expects these metric names (OpenTelemetry names converted by the Prometheus exporter):
  `http_server_request_duration_seconds_*` (ASP.NET Core), `outbox_messages_pending` (gauge `outbox.messages.pending`),
  `kyc_customers_*_total` (counters `kyc.customers.*`), `dotnet_*` (.NET runtime meter). If the API names an
  instrument differently, edit `observability/grafana/dashboards/kyc-overview.json`.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `Missing devops/.env` from the script, or Compose says *Set … in devops/.env* | Copy `devops/.env.example` to `devops/.env` and fill it in. Run Compose with `--env-file devops/.env`. |
| `service "x" depends on undefined service` or a service is missing from `ps` | Pass the same overlay list (`-f` files) to every command. |
| `Bind for 127.0.0.1:NNNN failed: port is already allocated` | Change that port's `KYC_*_PORT` in `devops/.env`. |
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
