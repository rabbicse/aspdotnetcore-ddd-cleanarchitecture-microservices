# Configuration

ASP.NET Core configuration layers, later wins: `appsettings.json` → `appsettings.{Environment}.json` →
user-secrets (Development) → **environment variables** → command line.
In environment variables, `:` becomes `__` (`ConnectionStrings__SqlConnection`).

## Settings

| Key | Purpose | Example |
|---|---|---|
| `ConnectionStrings:SqlConnection` | SQL Server write model (**required**) | `Server=localhost,1433;Database=Kyc;User Id=sa;Password=...;TrustServerCertificate=True;` |
| `ConnectionStrings:NoSqlConnection` | MongoDB read model | `mongodb://localhost:27017` |
| `ConnectionStrings:CacheConnection` | Redis | `localhost:6379` |
| `ConnectionStrings:EventStoreDbConnection` | EventStoreDB | `esdb://localhost:2113?tls=false` |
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
| `eventsTopicName` | Kafka topic for integration events | `events` |
| `CacheOptions:AbsoluteExpirationInHours` | Hard cache lifetime (must be > 0) | `2` |
| `CacheOptions:SlidingExpirationInSeconds` | Sliding cache lifetime (must be > 0) | `60` |
| `Database:MigrateOnStartup` | Apply EF migrations at startup | `true` in Development/Docker, `false` otherwise |

A missing required setting fails fast at startup with a message that names the key.

## Secrets

- Nothing sensitive is committed. `appsettings.Development.json` contains `CHANGE_ME` placeholders on purpose.
- Docker: passwords come from `.env` (copy `.env.example`; `.env` is git-ignored).
- Local runs: `dotnet user-secrets` (see [getting started](getting-started.md#option-b--run-the-api-from-your-ide-dependencies-in-docker)).
- Real deployments: your platform's secret store, mapped to environment variables.

## Environments

| Environment | Used by | Notes |
|---|---|---|
| `Development` | IDE runs | Migrates on startup; OpenAPI enabled |
| `Docker` | `docker compose` | Container hostnames, migrates on startup, no HTTPS redirect |
| `Testing` | `KYC.API.Tests` | Dummy connection strings; job workers disabled (`BackgroundJobs:Enabled=false`); infrastructure replaced by fakes |
| anything else | production | Nothing migrated automatically |
