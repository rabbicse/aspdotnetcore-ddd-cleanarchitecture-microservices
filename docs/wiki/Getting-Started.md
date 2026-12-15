# Getting Started

## Run everything in Docker

You need Docker with Compose v2. The .NET SDK runs inside the build container.

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env     # replace every CHANGE_ME value
devops/scripts/up.sh all               # Windows: .\devops\scripts\up.ps1 all
```

The first start takes a few minutes; `up.sh` returns when every container is healthy. The API applies its EF Core
migrations on startup in the `Docker` environment. The Compose setup is a base file plus overlays (`postgres`, `mssql`,
`search`, `analytics`, `observability`, `loadtest`); [devops/README.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/devops/README.md)
lists every combination, port and variable.

| Endpoint | URL |
|---|---|
| REST API · OpenAPI document | http://localhost:8080 · http://localhost:8080/openapi/v1.json |
| Liveness / readiness | http://localhost:8080/health/live · http://localhost:8080/health/ready |
| Grafana · Jaeger · Prometheus | http://localhost:13000 · http://localhost:16686 · http://localhost:19090 |
| EventStoreDB UI | http://localhost:12113 |

Host ports are deliberately non-default so the stack runs next to locally installed databases. If port 8080 is taken,
set `KYC_API_PORT` in `devops/.env`.

## Try the KYC lifecycle

```bash
ID=$(curl -s -X POST http://localhost:8080/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1990-05-17"}' | sed -E 's/.*"id":"([^"]+)".*/\1/')

curl -X POST http://localhost:8080/api/customers/$ID/verify      # 204: Pending -> Verified
curl http://localhost:8080/api/customers/$ID                     # read model, served via the DistCache cache
curl -X POST http://localhost:8080/api/customers/$ID/verify      # 409: already verified, the aggregate refuses
curl "http://localhost:8080/api/customers/search?q=lovelase"     # typo-tolerant search on Elasticsearch
curl http://localhost:8080/api/analytics/funnel                  # verification funnel from ClickHouse
```

## Develop and debug from your IDE

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), start only the dependencies, and run the
API locally. The full walkthrough (user-secrets, migrations, troubleshooting) is in the
[getting started guide](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/getting-started.md).

```bash
devops/scripts/up.sh all -- up -d mongo distcache kafka eventstore postgres pgbouncer elasticsearch clickhouse
cd microservices/KYC
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"
```

## Common problems

| Symptom | Fix |
|---|---|
| Compose stops asking for a password variable | Run `cp devops/.env.example devops/.env` and replace every `CHANGE_ME`. |
| The API container cannot bind port 8080 | Another program (on Windows often `http.sys`) owns it; set `KYC_API_PORT=18080` in `devops/.env`. |
| SQL Server container exits immediately | `MSSQL_SA_PASSWORD` needs 8+ characters with upper, lower, digit and symbol. |
| `GET` returns 404 right after a `POST` | The read model lags or the projection failed; see [[CQRS and Read Models]]. |
| Kafka errors from the host | Use `localhost:29092` from the host, `kafka:9092` inside containers. |
