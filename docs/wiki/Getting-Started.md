# Getting Started

## Run everything in Docker

You need Docker with Compose v2. The .NET SDK runs inside the build container.

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/KYC
cp .env.example .env            # set MSSQL_SA_PASSWORD and POSTGRES_PASSWORD
docker compose up --build       # API on http://localhost:8080
```

The first start takes a few minutes. The API applies its EF Core migrations on startup in the `Docker` environment.

| Endpoint | URL |
|---|---|
| REST API | http://localhost:8080 |
| OpenAPI document | http://localhost:8080/openapi/v1.json |
| Liveness / readiness | http://localhost:8080/health/live · http://localhost:8080/health/ready |
| EventStoreDB UI | http://localhost:2113 |

## Try the KYC lifecycle

```bash
ID=$(curl -s -X POST http://localhost:8080/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1990-05-17"}' | sed -E 's/.*"id":"([^"]+)".*/\1/')

curl -X POST http://localhost:8080/api/customers/$ID/verify      # 204: Pending -> Verified
curl http://localhost:8080/api/customers/$ID                     # read model, served via Redis
curl -X POST http://localhost:8080/api/customers/$ID/verify      # 409: already verified, the aggregate refuses
```

## Develop and debug from your IDE

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), start only the dependencies, and run the
API locally. The full walkthrough (user-secrets, migrations, troubleshooting) is in the
[getting started guide](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/getting-started.md).

```bash
docker compose up -d mssql mongo redis postgres kafka eventstore
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"
```

## Common problems

| Symptom | Fix |
|---|---|
| Compose stops with *Set MSSQL_SA_PASSWORD in .env* | Run `cp .env.example .env` first. |
| SQL Server container exits immediately | The password must have 8+ characters with upper, lower, digit and symbol. |
| `GET` returns 404 right after a `POST` | The read model lags or the projection failed; see [[CQRS and Read Models]]. |
| Kafka errors from the host | Use `localhost:29092` from the host, `kafka:9092` inside containers. |
