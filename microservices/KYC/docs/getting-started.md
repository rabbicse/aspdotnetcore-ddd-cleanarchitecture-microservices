# Getting started

## Prerequisites

| To do this | You need |
|---|---|
| Run the whole stack | Docker with Compose v2 |
| Build and test from the command line | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see `global.json`) |
| Run the integration tests | Docker running (Testcontainers starts the databases) |
| Run the load tests | Docker, or a local [k6](https://k6.io/docs/get-started/installation/) |

## Option A — everything in Docker (recommended first run)

The Docker setup lives in [`devops/`](../../../devops) at the repository root: a base compose file plus overlays
(PostgreSQL + PgBouncer by default, SQL Server, Elasticsearch, ClickHouse, observability, k6) that the helper
scripts layer for you. [`devops/README.md`](../../../devops/README.md) lists every combination, port and variable.

```bash
# from the repository root
cp devops/.env.example devops/.env      # replace every CHANGE_ME value
devops/scripts/up.sh all                # Linux/macOS/Git Bash; Windows: .\devops\scripts\up.ps1 all
```

The first start takes a few minutes (images, restore, build). `up.sh` returns when every container reports healthy:

| What | Where |
|---|---|
| API | <http://localhost:8080> |
| OpenAPI document | <http://localhost:8080/openapi/v1.json> |
| Liveness / readiness | <http://localhost:8080/health/live> · <http://localhost:8080/health/ready> |
| EventStoreDB UI | <http://localhost:12113> |
| Grafana / Jaeger / Prometheus | <http://localhost:13000> / <http://localhost:16686> / <http://localhost:19090> |
| PostgreSQL / PgBouncer / MongoDB / DistCache | `localhost:15432` / `16432` / `27117` / `16379` |
| Elasticsearch / ClickHouse (HTTP) | `localhost:19200` / `18123` |
| Kafka (from the host) | `localhost:29092` |

Host ports are deliberately non-default so the stack can run next to locally installed databases; the full table
(and how to change them) is in [`devops/README.md`](../../../devops/README.md#ports).

The one-shot `kyc-migrate` (the API image with `--migrate`) applies the database migrations before the API and the
worker start, so the database is created for you. For the SQL Server write store use `devops/scripts/up.sh mssql` instead.

Stop and keep the data: `devops/scripts/up.sh all down`. Stop and **delete** the data: `devops/scripts/up.sh all down --volumes`.

## Option B — run the API from your IDE, dependencies in Docker

Useful for debugging.

```bash
# from the repository root: every dependency, but not the API
cp devops/.env.example devops/.env
devops/scripts/up.sh all -- up -d mongo distcache kafka eventstore postgres pgbouncer elasticsearch clickhouse \
  otel-collector jaeger loki prometheus grafana
```

Point the API at the host ports, with the passwords from `devops/.env` (they are `CHANGE_ME` in
`appsettings.Development.json` on purpose). The complete user-secrets list is in
[`devops/README.md`](../../../devops/README.md#running-the-api-on-the-host-against-this-stack); for example:

```bash
cd microservices/KYC/src/Presentation/KYC.API
dotnet user-secrets set "ConnectionStrings:PostgresConnection" \
  "Host=localhost;Port=16432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>;No Reset On Close=true;Max Auto Prepare=0"
dotnet user-secrets set "ConnectionStrings:JobsConnection" \
  "Host=localhost;Port=15432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>"
dotnet run --launch-profile http          # http://localhost:5085
```

Environment variables work too (`ConnectionStrings__SqlConnection=...`); they override every JSON file.

Reads come from the read models, which **KYC.Worker** fills from the Kafka events, so run it next to the API (it has its
own user-secrets; it needs no job-store connection):

```bash
cd microservices/KYC/src/Presentation/KYC.Worker
dotnet user-secrets set "ConnectionStrings:PostgresConnection" \
  "Host=localhost;Port=16432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>;No Reset On Close=true;Max Auto Prepare=0"
dotnet user-secrets set "ConnectionStrings:CacheConnection" "localhost:16379,password=<DISTCACHE_PASSWORD>,abortConnect=false"
dotnet run                                # start the API first: it applies the migrations
```

## Database migrations

The write model's schema is managed by EF Core migrations in `KYC.Write.MsSql.Infrastructure`.

```bash
dotnet tool restore            # or: dotnet tool install --global dotnet-ef
dotnet ef migrations add AddCustomerEmail \
  --project src/Infrastructures/KYC.Write.MsSql.Infrastructure \
  --startup-project src/Presentation/KYC.API
```

Run it with `ASPNETCORE_ENVIRONMENT=Development` so the startup project finds its connection strings. A unit test
(`WriteModelTests.The_migrations_are_up_to_date_with_the_model`) fails the build if you change the entity model
and forget to add a migration.

Migrations run on start when `Database:MigrateOnStartup` is `true` (`Development`), or once with
`dotnet KYC.API.dll --migrate` (what compose's `kyc-migrate` does). Leave the setting `false` in production and
apply migrations as a deployment step (`dotnet ef database update` or a migration bundle).

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| Compose stops with *Set POSTGRES_PASSWORD in devops/.env* (or another variable) | You skipped `cp devops/.env.example devops/.env`, or ran Compose without `--env-file devops/.env`. |
| SQL Server container exits immediately | The password failed SQL Server's complexity rules (8+ characters with upper, lower, digit and symbol). |
| API container restarts, logs show a connection error | A dependency was not ready yet. `devops/scripts/up.sh all -- ps` shows health; the API waits for every database it is configured for. More in [`devops/README.md`](../../../devops/README.md#troubleshooting). |
| `/health/ready` returns 503 | The write database, the job store, EventStoreDB, MongoDB, Kafka or DistCache is unreachable (each check gives up after 5 s). |
| `POST /api/customers` works but `GET` returns 404 right after | The read model (MongoDB) failed to update. Look for *Failed to project CustomerCreatedDomainEvent* in the API log; see [architecture](architecture.md#consistency). |
| `POST /api/customers/async` jobs stay `Queued` | No worker is running: check `BackgroundJobs:Enabled` and that `ConnectionStrings:JobsConnection` reaches PostgreSQL directly (port 15432), not through PgBouncer. |
| Integration tests fail with *Docker is either not running or misconfigured* | Start Docker Desktop / the Docker daemon. |
| Kafka connection errors on the host | Use `localhost:29092` from the host and `kafka:9092` from containers. |
