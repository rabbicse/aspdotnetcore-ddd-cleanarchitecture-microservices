# Getting Started

Run the whole digital wallet in Docker, walk the six core cases with `curl`, then develop a service from your IDE.
The full version of this page is chapter 5 of the
[manual](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/manual/05-getting-started.md).

## What you need

- **Docker** with Compose v2: every service, database and broker runs in containers (the .NET and Go SDKs run inside
  the build containers).
- **`curl` and `jq`** for the walk-through.
- **Optional, for IDE work:** the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (C# services),
  Go (Audit, Analytics, Realtime), Node.js (web client), Flutter (mobile client).

## Run everything

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env     # replace every CHANGE_ME value
devops/scripts/up.sh all               # Windows: .\devops\scripts\up.ps1 all
```

- **`all`** = `postgres search minio wallet screening payout partners notification accounting web realtime gateway
  analytics audit observability`.
- **Auth is off** in `all`. Add `identity` (`up.sh all identity`) to run Chabi and turn token checks on everywhere;
  run E2E and k6 on a stack without it.
- **`up.sh` waits** until every container is healthy (`up --build --detach --wait`); the first build takes a few minutes.
  Migrations run on startup in the `Docker` environment, and one-shot init containers create databases, Kafka topics,
  buckets and users on every start.
- **Smaller sets:** every overlay and combination is in
  [devops/README.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/devops/README.md)
  (for example `up.sh postgres wallet screening payout notification` for the wallet cases only).
- **Stop:** `devops/scripts/up.sh all down` (add `--volumes` to delete the data). Pass the same overlays to every command.

## Where things are

Host ports are non-default (bound to `127.0.0.1`) so the stack runs next to locally installed databases.

| What | URL |
|---|---|
| KYC API · OpenAPI | http://localhost:8080 · http://localhost:8080/openapi/v1.json |
| Wallet · Screening · Payout | http://localhost:18081 · http://localhost:18082 · http://localhost:18083 |
| Accounting · Analytics · Audit | http://localhost:18087 · http://localhost:18085 · http://localhost:8090 |
| API gateway (YARP) | http://localhost:18090 (`/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`, `/realtime`) |
| Realtime (WebSocket) | ws://localhost:18086/ws |
| Web client | http://localhost:13080 |
| Message sandbox (emails, SMS) | http://localhost:18099 (SMTP on 11025) |
| Grafana · Jaeger · Prometheus | http://localhost:13000 · http://localhost:16686 · http://localhost:19090 |
| EventStoreDB UI · MinIO console | http://localhost:12113 · http://localhost:19901 |
| Kafka Connect (Debezium) | http://localhost:18084 |
| Chabi (with `identity`) | http://localhost:18080 |
| Health (every API) | `/health/live` · `/health/ready` |

## Walk the six cases

Amounts are in poisha (1 BDT = 100 poisha). Everything after a request is asynchronous: where a comment says
"poll", repeat the request for a few seconds.

```bash
KYC=http://localhost:8080 WALLET=http://localhost:18081 SCREENING=http://localhost:18082
SANDBOX=http://localhost:18099 ACCOUNTING=http://localhost:18087

# 1. Onboarding: register two customers; Screening clears the names, KYC verifies, Wallet opens wallets
A=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Rahim","lastName":"Uddin","dob":"1990-05-17"}' | jq -r .id)
B=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Lovelace","dob":"1985-12-10"}' | jq -r .id)
curl -s $KYC/api/customers/$A | jq .status                           # poll: "Pending", then "Verified"
WA=$(curl -s "$WALLET/api/wallets?customerId=$A" | jq -r .walletId)  # poll until 200
WB=$(curl -s "$WALLET/api/wallets?customerId=$B" | jq -r .walletId)

# 2. A flagged customer is rejected and gets no wallet
X=$(curl -s -X POST $KYC/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ivan","lastName":"Sanctioned","dob":"1970-01-01"}' | jq -r .id)
curl -s $KYC/api/customers/$X | jq .status                           # poll: "Rejected"

# 3. Top up (202 Pending; Partners' card gateway answers over Kafka), then replay: charged and credited once
TU=$(curl -s -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-1' -d '{"amount":1000000}' | jq -r .topUpId)
curl -s $WALLET/api/top-ups/$TU | jq .status                         # poll: "Completed"
curl -si -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-1' -d '{"amount":1000000}' | grep -i replayed   # Idempotency-Replayed: true

# 4. A cleared transfer (hold -> screening -> capture)
T1=$(curl -s -X POST $WALLET/api/transfers -H 'Content-Type: application/json' -H 'Idempotency-Key: transfer-1' \
  -d "{\"fromWalletId\":\"$WA\",\"toWalletId\":\"$WB\",\"amount\":250000}" | jq -r .transferId)
curl -s $WALLET/api/transfers/$T1 | jq .status                       # poll: "Completed"

# 5. Over 50,000 BDT is flagged: the hold is released (compensation)
curl -s -X POST $WALLET/api/wallets/$WA/top-ups -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: topup-2' -d '{"amount":6000000}'      # wait until it is Completed
T2=$(curl -s -X POST $WALLET/api/transfers -H 'Content-Type: application/json' -H 'Idempotency-Key: transfer-2' \
  -d "{\"fromWalletId\":\"$WA\",\"toWalletId\":\"$WB\",\"amount\":5000001}" | jq -r .transferId)
curl -s $WALLET/api/transfers/$T2 | jq '{status, rejectionReason}'   # poll: "Rejected", "amount-over-limit"

# 6. A withdrawal through the flaky fake bank: retried until paid out
W1=$(curl -s -X POST $WALLET/api/withdrawals -H 'Content-Type: application/json' -H 'Idempotency-Key: withdrawal-1' \
  -d "{\"walletId\":\"$WA\",\"amount\":100000,\"bankAccountRef\":\"FLAKY-001\"}" | jq -r .withdrawalId)
curl -s $WALLET/api/withdrawals/$W1 | jq .status                     # poll: "Completed" (about 6 s)

# Afterwards: the emails, the books, the trail
curl -s "$SANDBOX/api/messages?to=customer-$A@wallet.example" | jq '.items[].subject'
curl -s $ACCOUNTING/api/trial-balance | jq .balanced                 # true
curl -s "http://localhost:8090/api/audit?subjectId=$A" | jq '.items[].eventName'
```

- **Through the gateway:** prefix the paths, e.g. `http://localhost:18090/kyc/api/customers`.
- **In the browser:** the web client on :13080, the sandbox inbox on :18099, Grafana dashboards *KYC API overview*,
  *Wallet services* and *Wallet business*, and Jaeger to follow one request through the outbox, Kafka and every consumer.
- **The same cases, automated:** `STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests`.

## Develop from your IDE

- **Dependencies only:** start the infrastructure, then run one service from the IDE (the row "Infrastructure only"
  in [devops/README.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/devops/README.md)
  has the exact service list).
- **C# services** (KYC, Screening, Wallet, Payout, Notification, Accounting, Gateway), from `microservices/<S>`:

  ```bash
  dotnet build <S>.slnx
  dotnet test  <S>.slnx --filter "Category!=Integration&Category!=E2E"   # fast: no Docker
  dotnet test  <S>.slnx                                                   # + Testcontainers integration tests
  ```

  KYC's walk-through (user-secrets, migrations for both write providers, troubleshooting) is
  [microservices/KYC/docs/getting-started.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/getting-started.md).
- **Go services** (Audit, Analytics, Realtime), from `microservices/<S>`: `go test ./...`, and
  `go test -tags integration ./internal/...` with Docker.
- **Web client** (`clients/web`): `npm ci`, then `npm run lint`, `typecheck`, `test`, `build`.
- **Mobile client** (`clients/mobile`): `flutter pub get`, `flutter analyze`, `flutter test`; base URLs via `--dart-define`.
- **Adding a service:** follow [[How to add a service]].

## Common problems

| Symptom | Fix |
|---|---|
| Compose stops, asking for a password variable | `cp devops/.env.example devops/.env` and replace every `CHANGE_ME`. |
| `up.sh` fails on a port already in use | Another program owns it (on Windows often `http.sys` on 8080); set the matching `*_PORT` variable in `devops/.env`, e.g. `KYC_API_PORT=18080`. |
| SQL Server container exits immediately | `MSSQL_SA_PASSWORD` needs 8+ characters with upper, lower, digit and symbol. |
| `GET` returns 404 right after a `POST` | Reads are eventually consistent (relay, Kafka, projection); poll. If it stays 404, check the worker logs and the `*.dlq` topics; see [[CQRS and Read Models]]. |
| A wallet never appears | The customer is still Pending or was Rejected; check `GET $SCREENING/api/screenings?customerId=...`. Screening retries while Elasticsearch is behind. |
| 401 everywhere | The stack runs with `identity`; get a token from Chabi or start without that overlay. |
| Kafka errors from the host | Use `localhost:29092` from the host, `kafka:9092` inside containers. |
