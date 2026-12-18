# 5. Getting started

## 5.1 Prerequisites

| To do this | You need |
|---|---|
| Run the whole stack | Docker with Compose v2 (the .NET SDK and Go toolchains run inside the build containers) |
| Build and test the .NET services | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (each service pins it in `global.json`) |
| Build and test Audit, Analytics, Realtime, the message sandbox | Go (Audit's README states Go 1.26+) |
| Run integration tests | Docker running (Testcontainers starts the databases) |
| Web client from source | Node.js 22 or later (CI uses 24) |
| Mobile client | Flutter (CI uses 3.44.0); Android SDK; Xcode for iOS |
| Load tests | Docker (k6 runs in a container) or a local k6 |
| The walk-through below | `curl`; `jq` to pick fields from the JSON answers |

A Linux host running Elasticsearch needs `vm.max_map_count=262144` (`sudo sysctl -w vm.max_map_count=262144`);
Docker Desktop already sets it.

## 5.2 Configure secrets: `devops/.env`

Every secret comes from `devops/.env`, which is git-ignored. Copy the template and replace every `CHANGE_ME` value:

```bash
cp devops/.env.example devops/.env           # Linux, macOS, Git Bash
Copy-Item devops/.env.example devops/.env    # PowerShell
```

The required secrets (Compose stops with *Set … in devops/.env* when one is missing for an overlay in the list):

| Variable | Overlay | Used for |
|---|---|---|
| `POSTGRES_ADMIN_PASSWORD` | postgres | Superuser `postgres` (init scripts and you; never given to a service) |
| `POSTGRES_PASSWORD` | postgres | Role `kyc` |
| `WALLET_DB_PASSWORD`, `SCREENING_DB_PASSWORD`, `PAYOUT_DB_PASSWORD`, `NOTIFICATION_DB_PASSWORD`, `ACCOUNTING_DB_PASSWORD` | postgres | The service roles |
| `SCREENING_CDC_PASSWORD` | postgres, screening | Replication role `screening_cdc` (Debezium) |
| `IDENTITY_DB_PASSWORD` | identity | Role `identity` (Chabi; URL-safe characters only) |
| `MSSQL_SA_PASSWORD` | mssql | SQL Server `sa` (8+ characters with upper, lower, digit and symbol) |
| `DISTCACHE_PASSWORD` | base | DistCache |
| `CLICKHOUSE_PASSWORD` | analytics, audit | ClickHouse administrator `kyc` |
| `AUDIT_CLICKHOUSE_WRITER_PASSWORD`, `AUDIT_CLICKHOUSE_READER_PASSWORD` | audit | `audit_writer`, `audit_reader` |
| `ANALYTICS_CLICKHOUSE_WRITER_PASSWORD`, `ANALYTICS_CLICKHOUSE_READER_PASSWORD` | analytics | `analytics_writer`, `analytics_reader` |
| `GRAFANA_ADMIN_PASSWORD` | observability | Grafana `admin` |
| `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD` | minio | MinIO root (console login, `minio-init`) |
| `KYC_DOCUMENTS_S3_SECRET` | minio | Secret key of MinIO user `kyc-documents` |
| `CHABI_ADMIN_KEY` | identity | Chabi's root management key (32+ characters: `openssl rand -hex 32`) |

Avoid `$` in values (Compose would interpolate it). The optional settings (host ports, tuning, identity) are commented
out in the template with their defaults; appendix B lists them.

## 5.3 Start the stack: `up.sh` and `up.ps1`

The stack is split into Compose files under `devops/compose` that are layered with `-f`; the helper scripts do the
layering for you, in the right order, and pass `--env-file devops/.env`.

```bash
devops/scripts/up.sh [overlay ...] [-- <docker compose args>]      # Linux, macOS, Git Bash
.\devops\scripts\up.ps1 [overlay ...] [-- <docker compose args>]   # Windows PowerShell
```

Without compose arguments the command is `up --build --detach --wait`: it returns once every container is healthy.
The first word that is not an overlay name also starts the compose arguments (`--` is optional). `KYC_ENV_FILE`
overrides the env file.

| Overlay | Adds |
|---|---|
| (base, always) | Network `kyc-net`, KYC API + worker, MongoDB, DistCache, Kafka (KRaft) + `kafka-init`, EventStoreDB |
| `postgres` | PostgreSQL 19 + PgBouncer + `postgres-init` (every service database); the default write store |
| `mssql` | SQL Server 2022 write store for KYC (implies `postgres`: jobs stay there) |
| `redis` | Redis 7 as KYC's cache instead of DistCache |
| `search` | Elasticsearch 8.15 |
| `minio` | MinIO + `minio-init` (bucket `kyc-documents`) |
| `identity` | Chabi + `identity-init`; turns auth on for every API in the list (opt-in, not in `all`) |
| `wallet`, `screening`, `payout` | Each service's API and worker; `screening` implies `search` and adds Kafka Connect/Debezium + `debezium-init`; `wallet` and `payout` imply `partners` |
| `partners` | Partners.Worker: the fake card gateway and fake bank, reached only through Kafka |
| `notification` | Notification.Worker + the message sandbox |
| `accounting` | Accounting API + worker |
| `web` | The Next.js web client |
| `realtime` | The WebSocket push service |
| `gateway` | The YARP API gateway |
| `analytics` | KYC's ClickHouse analytics + the Analytics service (adds `compose.clickhouse.yml`) |
| `audit` | The audit trail (adds `compose.clickhouse.yml`) |
| `observability` | OpenTelemetry Collector, Jaeger v2, Prometheus, Loki 3, Grafana (and each service's OTLP export) |
| `loadtest` | k6 (profile `loadtest`) |
| `all` | `postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability` |

Common combinations:

| Goal | Command |
|---|---|
| Everything, auth off | `up.sh all` |
| Everything with Chabi sign-in | `up.sh all identity` |
| KYC and its core only | `up.sh` |
| The six wallet cases | `up.sh postgres wallet screening payout notification` |
| General ledger | `up.sh postgres wallet screening payout accounting` |
| Web client | `up.sh postgres minio wallet notification web` |
| API gateway | `up.sh postgres wallet gateway` |
| Business analytics + dashboard | `up.sh postgres wallet screening payout notification analytics observability` |
| SQL Server write store | `up.sh mssql` |
| Infrastructure only, API in your IDE | `up.sh all -- up -d mongo distcache kafka kafka-init eventstore postgres postgres-init pgbouncer elasticsearch minio minio-init clickhouse otel-collector jaeger loki prometheus grafana` |
| Merged configuration | `up.sh all -- config` |
| Logs and status | `up.sh all -- logs -f api` · `up.sh all -- ps` |
| Stop (keep data) / stop and delete data | `up.sh all -- down` / `up.sh all -- down --volumes` |

**Pass the same overlay list to every command** (`ps`, `logs`, `down`); otherwise Compose does not know about the
services of the missing files. Order matters when layering by hand: later files override earlier ones
(`compose.mssql.yml` after `compose.postgres.yml`).

## 5.4 Ports

All host ports bind to `127.0.0.1` and are deliberately non-default, so the stack runs next to locally installed
databases. Each can be changed in `devops/.env`.

| Once it is up | Where |
|---|---|
| Web client | <http://localhost:13080> |
| KYC API · OpenAPI | <http://localhost:8080> · <http://localhost:8080/openapi/v1.json> |
| API gateway | <http://localhost:18090> (for example `/wallet/api/wallets/me`) |
| Wallet · Screening · Payout APIs | <http://localhost:18081> · <http://localhost:18082> · <http://localhost:18083> |
| Analytics API · Audit API | <http://localhost:18085/api/analytics/overview> · <http://localhost:8090> |
| Accounting API | <http://localhost:18087/api/trial-balance> · `/api/reconciliation` |
| Realtime WebSocket | `ws://localhost:18086/ws` |
| Message sandbox (inbox page and API) · SMTP | <http://localhost:18099> · `localhost:11025` |
| Chabi (with `identity`) · Kafka Connect | <http://localhost:18080> · <http://127.0.0.1:18084> |
| Grafana · Jaeger · Prometheus | <http://localhost:13000> · <http://localhost:16686> · <http://localhost:19090> |
| EventStoreDB UI · MinIO console | <http://localhost:12113> · <http://localhost:19901> |

The full port map, with variables and in-network addresses, is appendix C.

## 5.5 First walk-through with curl

Start everything with auth off, then walk the six cases from the command line. Amounts are in poisha
(1 BDT = 100 poisha). Results are asynchronous: where a step says "poll", repeat the request until the answer changes
(a few seconds).

```bash
cp devops/.env.example devops/.env      # replace every CHANGE_ME value first
devops/scripts/up.sh all
KYC=http://localhost:8080 WALLET=http://localhost:18081 SCREENING=http://localhost:18082
PAYOUT=http://localhost:18083 SANDBOX=http://localhost:18099 ACCOUNTING=http://localhost:18087
```

### Step 1: register two customers (case 1)

```bash
A=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Rahim","lastName":"Uddin","dob":"1990-05-17",
       "customerAddress":{"street":"12 Lake Road","city":"Dhaka","country":"Bangladesh","zipCode":"1212"}}' | jq -r .id)
B=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1985-12-10"}' | jq -r .id)

curl -s $KYC/api/customers/$A | jq .status                # poll: "Pending", then "Verified"
curl -s "$SCREENING/api/screenings?customerId=$A" | jq '.[0].status'   # "Cleared"
```

Screening cleared the name, KYC.Worker verified the customer and Wallet.Worker opened a wallet.

### Step 2: find the wallets

```bash
WA=$(curl -s "$WALLET/api/wallets?customerId=$A" | jq -r .walletId)   # poll until 200
WB=$(curl -s "$WALLET/api/wallets?customerId=$B" | jq -r .walletId)
curl -s $WALLET/api/wallets/$WA       # balance 0, availableBalance 0, currency "BDT"
```

### Step 3: top up, and replay the same request (case 3)

```bash
TU=$(curl -s -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-1' -d '{"amount":1000000}' | jq -r .topUpId)   # 202 Pending, 10,000 BDT
curl -s $WALLET/api/top-ups/$TU | jq .status       # poll: "Pending", then "Completed" once Partners approves
curl -si -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-1' -d '{"amount":1000000}' | grep -i replayed   # Idempotency-Replayed: true
curl -s -o /dev/null -w '%{http_code}\n' -X POST $WALLET/api/wallets/$WA/top-ups \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: topup-1' -d '{"amount":5}'   # 422
```

The top-up is asynchronous: Wallet asks Partners' card gateway over Kafka and credits the wallet when it approves.
The card was charged once and the wallet credited once; the replay answers the original `202`.

### Step 4: a cleared transfer (case 4)

```bash
T1=$(curl -s -X POST $WALLET/api/transfers -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: transfer-1' \
  -d "{\"fromWalletId\":\"$WA\",\"toWalletId\":\"$WB\",\"amount\":250000}" | jq -r .transferId)   # 202 Screening
curl -s $WALLET/api/transfers/$T1 | jq .status            # poll: "Screening", then "Completed"
curl -s "$WALLET/api/wallets/$WA/ledger" | jq             # TopUp +1000000, Transfer -250000
```

### Step 5: a flagged transfer, compensated (case 5)

A transfer above 50,000 BDT is flagged; fund it first so the hold can be placed.

```bash
curl -s -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-2' -d '{"amount":6000000}'   # wait until it is Completed (GET /api/top-ups/{id})
T2=$(curl -s -X POST $WALLET/api/transfers -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: transfer-2' \
  -d "{\"fromWalletId\":\"$WA\",\"toWalletId\":\"$WB\",\"amount\":5000001}" | jq -r .transferId)
curl -s $WALLET/api/transfers/$T2 | jq '{status, rejectionReason}'   # poll: "Rejected", "amount-over-limit"
curl -s $WALLET/api/wallets/$WA | jq '{balance, availableBalance}'   # the hold was released
```

### Step 6: withdrawals through the flaky bank (case 6)

```bash
W1=$(curl -s -X POST $WALLET/api/withdrawals -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: withdrawal-1' \
  -d "{\"walletId\":\"$WA\",\"amount\":100000,\"bankAccountRef\":\"FLAKY-001\"}" | jq -r .withdrawalId)
curl -s $WALLET/api/withdrawals/$W1 | jq .status          # "PayoutPending", then "Completed" (about 6 s)
curl -s "$PAYOUT/api/payouts?withdrawalId=$W1" | jq '{status, attempts, beneficiaryRef}'   # Succeeded, 3, masked

W2=$(curl -s -X POST $WALLET/api/withdrawals -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: withdrawal-2' \
  -d "{\"walletId\":\"$WA\",\"amount\":100000,\"bankAccountRef\":\"FAIL-001\"}" | jq -r .withdrawalId)
curl -s $WALLET/api/withdrawals/$W2 | jq '{status, failureReason}'   # "Failed", "bank-declined"; hold released
```

### Step 7: a flagged customer (case 2)

```bash
X=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ivan","lastName":"Sanctioned","dob":"1970-01-01"}' | jq -r .id)
curl -s $KYC/api/customers/$X | jq .status                           # poll: "Rejected"
curl -s "$SCREENING/api/screenings?customerId=$X" | jq '.[0] | {status, reasonCode}'   # Flagged, sanctions-match
curl -s -o /dev/null -w '%{http_code}\n' "$WALLET/api/wallets?customerId=$X"           # 404: no wallet
```

### Step 8: the customers' emails

```bash
curl -s "$SANDBOX/api/messages?to=customer-$A@wallet.example" | jq '.items[].subject'
curl -s "$SANDBOX/api/messages?to=customer-$X@wallet.example" | jq '.items[].subject'
```

Or open `http://localhost:18099/?to=customer-<id>@wallet.example` in a browser. Customer A has a welcome email, a
top-up email per top-up, "You sent", "was not sent", "was paid out" and "failed" emails; customer B a welcome and a
"You received" email; customer X "We could not verify your identity".

### Step 9: the books, the trail and the numbers

```bash
curl -s $ACCOUNTING/api/trial-balance | jq                 # balanced: true
curl -s $ACCOUNTING/api/reconciliation | jq .clean          # true once the sagas have settled
curl -s "http://localhost:8090/api/audit?subjectId=$A" | jq '.items[].eventName'   # every event about customer A
curl -s http://localhost:18085/api/analytics/overview | jq  # aggregates lag by up to 30 s
```

Then open Grafana (<http://localhost:13000>, dashboards *KYC API overview*, *Wallet services*, *Wallet business*)
and Jaeger (<http://localhost:16686>) to follow one request through the outbox, Kafka and every consumer.

The same flows can be driven through the gateway by prefixing paths: `http://localhost:18090/kyc/api/customers`,
`http://localhost:18090/wallet/api/transfers`, and so on.

## 5.6 Running a service from your IDE

Start the infrastructure only, then point the service at the host ports with user-secrets. For the KYC API (from
`microservices/KYC/src/Presentation/KYC.API`):

```bash
dotnet user-secrets set "Database:Provider" "Postgres"
dotnet user-secrets set "ConnectionStrings:PostgresConnection" "Host=localhost;Port=16432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>;No Reset On Close=true;Max Auto Prepare=0"
dotnet user-secrets set "ConnectionStrings:JobsConnection"     "Host=localhost;Port=15432;Database=kyc;Username=kyc;Password=<POSTGRES_PASSWORD>"
dotnet user-secrets set "ConnectionStrings:NoSqlConnection"    "mongodb://localhost:27117"
dotnet user-secrets set "ConnectionStrings:CacheConnection"    "localhost:16379,abortConnect=false"
dotnet user-secrets set "ConnectionStrings:EventStoreDbConnection" "esdb://localhost:12113?tls=false"
dotnet user-secrets set "ConnectionStrings:Kafka"              "localhost:29092"
dotnet user-secrets set "ConnectionStrings:Elasticsearch"      "http://localhost:19200"
dotnet run --launch-profile http          # http://localhost:5085
```

Run KYC.Worker next to it (it fills the read models), with its own user-secrets. Use `localhost:29092` for Kafka from
the host and `kafka:9092` from containers; PgBouncer is `16432`, PostgreSQL directly `15432`. The other services'
local URLs: Wallet `5185`/`5186`, Screening `5385`/`5386` (expects Elasticsearch on `localhost:19200`), Payout
`5485`/`5486`, Partners.Worker `5885`, Notification.Worker `5286`, Gateway `5190`.
