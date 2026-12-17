<p align="center">
  <img src="assets/banner.svg" alt="Digital Wallet System: DDD, Clean Architecture and event-driven microservices on .NET 10 and Go" width="100%">
</p>

<p align="center">
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/stargazers"><img src="https://img.shields.io/github/stars/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices?style=flat&logo=github" alt="GitHub stars"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white" alt="C# 14">
  <img src="https://img.shields.io/badge/Go-services-00ADD8?logo=go&logoColor=white" alt="Go">
  <img src="https://img.shields.io/badge/Apache%20Kafka-event--driven-231F20?logo=apachekafka&logoColor=white" alt="Apache Kafka">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices?color=blue" alt="License"></a>
  <img src="https://img.shields.io/badge/PRs-welcome-brightgreen" alt="PRs welcome">
</p>

<p align="center">
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml/badge.svg?branch=master" alt="KYC CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/wallet-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/wallet-ci.yml/badge.svg?branch=master" alt="Wallet CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/screening-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/screening-ci.yml/badge.svg?branch=master" alt="Screening CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/payout-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/payout-ci.yml/badge.svg?branch=master" alt="Payout CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/notification-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/notification-ci.yml/badge.svg?branch=master" alt="Notification CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/accounting-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/accounting-ci.yml/badge.svg?branch=master" alt="Accounting CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/audit-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/audit-ci.yml/badge.svg?branch=master" alt="Audit CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/analytics-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/analytics-ci.yml/badge.svg?branch=master" alt="Analytics CI"></a>
  <br>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml/badge.svg?branch=master" alt="Storyline E2E"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/web-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/web-ci.yml/badge.svg?branch=master" alt="Web CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/mobile-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/mobile-ci.yml/badge.svg?branch=master" alt="Mobile CI"></a>
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/message-sandbox-ci.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/message-sandbox-ci.yml/badge.svg?branch=master" alt="Message sandbox CI"></a>
</p>

<h3 align="center">A Digital Wallet System built the way real money systems are built:<br>sagas, transactional outbox and inbox, idempotency at every layer, CQRS and event sourcing,<br>on .NET 10 and Go, running with one command.</h3>

<p align="center">
  <a href="#-whats-inside">What's inside</a> ·
  <a href="#-the-story-in-60-seconds">The story</a> ·
  <a href="#-quick-start">Quick start</a> ·
  <a href="#-system-design">System design</a> ·
  <a href="#-services">Services</a> ·
  <a href="#-documentation">Docs</a> ·
  <a href="#-roadmap">Roadmap</a>
</p>

---

Most DDD samples stop at a to-do list with a repository pattern. This one is a **small but complete digital wallet**: a
customer signs up, passes KYC and sanctions screening, tops up, sends money to another customer and withdraws to a
bank that fails one call in five. Seven services own their own data and talk only through Kafka; every money movement
survives retries, crashes and redeliveries. It is a showcase, not a compliance product: each service is kept to its
core cases, and everything below is built, tested and in CI unless it is marked *planned*.

## ✨ What's inside

<table>
<tr>
<td width="33%" valign="top">

**🔁 Sagas with compensation**<br>
Wallet orchestrates transfers and withdrawals: a hold, then capture or release. The saga state is an aggregate, so a
restart loses nothing. Onboarding is choreography.

</td>
<td width="33%" valign="top">

**📬 Transactional outbox and inbox**<br>
Every event commits with the change that caused it; every consumer records the event id in its own transaction.
Retries with backoff, then a dead-letter topic per service.

</td>
<td width="33%" valign="top">

**🔑 Idempotency at every layer**<br>
`Idempotency-Key` on requests (replay, `422`, `409`), inbox plus business-state checks on messages, fixed keys on
partner calls. A timeout is "unknown", never "failed".

</td>
</tr>
<tr>
<td valign="top">

**📚 CQRS and event sourcing**<br>
KYC writes through EF Core to PostgreSQL (or SQL Server), appends every domain event to EventStoreDB, and reads from a
MongoDB read model behind a cache.

</td>
<td valign="top">

**💸 Double-entry ledger**<br>
Every posting writes entries that sum to zero; money in minor units, optimistic concurrency on `wallets.version`, so
two transfers can never spend the same money.

</td>
<td valign="top">

**🏦 An unreliable partner, handled**<br>
Payout's table is its work queue (`FOR UPDATE SKIP LOCKED` with leases), retries with exponential backoff and jitter,
and asks the bank again with the same key after a timeout.

</td>
</tr>
<tr>
<td valign="top">

**🐹 Go services on ClickHouse**<br>
The Audit trail stores every event's envelope (never the payload); Analytics turns the events into business facts and
daily aggregates, with an API and a Grafana dashboard.

</td>
<td valign="top">

**🔍 Debezium CDC + Elasticsearch**<br>
Screening matches names on Elasticsearch, kept in sync from its own PostgreSQL by Debezium (logical replication, about
1 s to searchable). CDC inside a service; the outbox between services.

</td>
<td valign="top">

**🛡 Chabi auth with ownership**<br>
[Chabi](https://github.com/rabbicse/chabi) (Go) issues RS512 JWTs; every API verifies them locally. Customers reach only
their own customer and wallet (token `sub`); operators need permissions.

</td>
</tr>
<tr>
<td valign="top">

**🧪 A full test pyramid**<br>
Unit, in-memory API, Testcontainers integration, a storyline E2E of all six wallet cases against the running stack,
and k6 load tests, in 11 CI workflows.

</td>
<td valign="top">

**🔭 OpenTelemetry**<br>
Traces, metrics and logs to Jaeger, Prometheus, Loki and Grafana; the trace context rides in Kafka headers, so one trace
follows a request through the outbox to the consumers.

</td>
<td valign="top">

**📱 Next.js and Flutter clients**<br>
A web app and a mobile app walk the whole story: KYC with document uploads, wallet, top-up, transfer, withdrawal and
the customer's inbox.

</td>
</tr>
</table>

## 🧭 The architecture

<p align="center">
  <a href="docs/system-design/system-architecture.svg"><img src="docs/system-design/system-architecture.svg" alt="System architecture: web and mobile clients call KYC and Wallet over REST with Chabi tokens; KYC, Wallet, Payout and Screening each own a PostgreSQL database and publish through an outbox to Kafka; KYC.Worker, Notification, Audit, Analytics and Screening consume; KYC keeps EventStoreDB, MongoDB, a cache and MinIO; Debezium streams Screening's database into internal Kafka topics that Screening indexes into the shared Elasticsearch, where KYC's customer search also lives; Audit and Analytics write ClickHouse; OpenTelemetry feeds Grafana" width="100%"></a>
</p>

**Kafka is the only link between services**: no service calls another over HTTP, and each owns its database. Topics,
keys and payloads are fixed in the [event contract](docs/events.md). More diagrams, including both sagas and the
idempotency layers, are under [System design](#-system-design).

## ⏱ The story in 60 seconds

| # | Case | What happens | Pattern |
|---|---|---|---|
| 1 | **Onboarding, cleared** | Register with KYC → Screening clears the name → KYC verifies → Wallet opens a wallet → "welcome" email | Choreography, outbox + inbox at every hop |
| 2 | **Onboarding, flagged** | Register as *Ivan Sanctioned* → Screening flags the name → KYC rejects → "we could not verify you" email | Choreography, failure branch |
| 3 | **Top-up** | A fake card always approves; the wallet is credited once, however often the client retries | Local ACID transaction, `Idempotency-Key` |
| 4 | **P2P transfer** | The sender's money is held → Screening checks the transfer → both wallets and two ledger entries post together | Orchestrated saga |
| 5 | **Transfer flagged** | Over 50,000 BDT, or a sanctioned party → the hold is released, the transfer is rejected | Saga compensation |
| 6 | **Withdrawal** | Money held → Payout calls a bank that fails 1 call in 5 → retried → captured, or released when it fails | Saga with retries and compensation |

The [storyline E2E test](tests/Storyline.EndToEndTests/README.md) runs all six against the compose stack in CI. The
design behind them is in the [wallet design](docs/wallet/README.md).

## 🚀 Quick start

All you need is [Docker](https://docs.docker.com/get-docker/) with Compose v2; the .NET SDK runs inside the build container.

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env     # replace every CHANGE_ME value
devops/scripts/up.sh all               # Windows: .\devops\scripts\up.ps1 all
```

`up.sh` returns once every container is healthy. Then open the **web client on <http://localhost:13080>** and walk the
story, or use the APIs directly. `all` runs every service with auth off; add `identity` (`up.sh all identity`) for Chabi
sign-in. Want less? `up.sh` alone starts KYC and its core; see [devops/README.md](devops/README.md) for every overlay.

| Once it is up | Where |
|---|---|
| Web client | <http://localhost:13080> |
| KYC API · OpenAPI | <http://localhost:8080> · <http://localhost:8080/openapi/v1.json> |
| API gateway (YARP: `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, ...) | <http://localhost:18090> (e.g. <http://localhost:18090/wallet/api/wallets/me>) |
| Wallet · Screening · Payout APIs | <http://localhost:18081> · <http://localhost:18082> · <http://localhost:18083> |
| Analytics API · Audit API | <http://localhost:18085/api/analytics/overview> · <http://localhost:8090> |
| Accounting API (trial balance, reconciliation) | <http://localhost:18087/api/trial-balance> · <http://localhost:18087/api/reconciliation> |
| Realtime (live updates, WebSocket) | `ws://localhost:18086/ws` |
| Message sandbox (the customers' emails) | <http://localhost:18099> (SMTP on 11025) |
| Chabi identity (with `identity`) · Kafka Connect (Debezium) | <http://localhost:18080> · <http://127.0.0.1:18084> |
| Grafana · Jaeger · Prometheus | <http://localhost:13000> · <http://localhost:16686> · <http://localhost:19090> |
| EventStoreDB UI · MinIO console | <http://localhost:12113> · <http://localhost:19901> |

Host ports are deliberately non-default so the stack runs next to locally installed databases.

### Try the story from the command line

```bash
# 1. Register a customer; Screening clears the name, KYC verifies, Wallet opens a wallet
curl -s -X POST http://localhost:8080/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Rahim","lastName":"Uddin","dob":"1990-05-17",
       "customerAddress":{"street":"12 Lake Road","city":"Dhaka","country":"Bangladesh","zipCode":"1212"}}'
# {"id":"<customerId>"}            (register "Ivan" / "Sanctioned" to see case 2)

curl -s "http://localhost:18081/api/wallets?customerId=<customerId>"      # a few seconds later: the wallet

# 3. Top up 10,000 BDT (amounts are in poisha); send it again with the same key: same answer, charged once
curl -s -X POST http://localhost:18081/api/wallets/<walletId>/top-ups \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: topup-1' -d '{"amount":1000000}'

# 4-5. Transfer to another customer's wallet (over 5000000 poisha is flagged and compensated)
curl -s -X POST http://localhost:18081/api/transfers -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: transfer-1' -d '{"fromWalletId":"<walletId>","toWalletId":"<otherWalletId>","amount":250000}'

# 6. Withdraw: OK-… is paid, FAIL-… is declined (hold released), FLAKY-… is paid on the third attempt
curl -s -X POST http://localhost:18081/api/withdrawals -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: withdrawal-1' -d '{"walletId":"<walletId>","amount":100000,"bankAccountRef":"FLAKY-001"}'

curl -s "http://localhost:18099/api/messages?to=customer-<customerId>@wallet.example"   # the emails
```

The demo sanctions list is fictional: *Ivan Sanctioned*, *Olga Embargo*, *Boris Blacklist*, *Mallory Watchlist*,
*Victor Frozen-Assets*. KYC also has search, analytics, documents and async jobs; see its [API reference](microservices/KYC/docs/api.md).

### Developer workflow

Each service is self-contained (its own solution or Go module, CI workflow and README). Requires the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and, for Audit and Analytics, Go.

```bash
cd microservices/KYC                     # or Wallet, Screening, Payout, Notification, Accounting
dotnet test KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests, no Docker
dotnet test tests/KYC.Infrastructure.IntegrationTests                  # real databases via Testcontainers
cd ../Audit && go test ./...             # Go services (integration: go test -tags integration ./internal/...)

# from the repository root, against the running stack
STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests
devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # k6 smoke (K6_SCENARIO=load|stress|spike)
```

Prefer to debug from your IDE? [Getting started](microservices/KYC/docs/getting-started.md) runs the API locally with
only the dependencies in Docker.

## 🧩 System design

Every diagram is drawn from the code with [Archify](https://github.com/tt-a1i/archify): a JSON source, an interactive
HTML page and an SVG that follows your light or dark theme. The walkthrough is in [docs/system-design](docs/system-design/README.md).

<table>
<tr>
<td width="50%" valign="top">
<a href="docs/system-design/event-backbone.svg"><img src="docs/system-design/event-backbone.svg" alt="Event-driven backbone: state and outbox in one transaction, relay to Kafka, inbox and handler, dead letters, Audit and Analytics; CDC from Screening's database through Debezium to its Elasticsearch indexer"></a>
<p align="center"><b>Event-driven backbone</b><br>outbox → relay → Kafka → inbox, dead letters, and CDC kept apart</p>
</td>
<td width="50%" valign="top">
<a href="docs/system-design/idempotency-layers.svg"><img src="docs/system-design/idempotency-layers.svg" alt="Idempotency at three layers: Idempotency-Key on requests, inbox and business state on messages, fixed keys on partner calls"></a>
<p align="center"><b>Idempotency at three layers</b><br>requests, messages and partner calls</p>
</td>
</tr>
<tr>
<td valign="top">
<a href="docs/system-design/transfer-saga.svg"><img src="docs/system-design/transfer-saga.svg" alt="P2P transfer saga: hold, screening request over Kafka, cleared captures, flagged releases the hold, notifications"></a>
<p align="center"><b>P2P transfer saga</b><br>hold → screen → capture or compensate</p>
</td>
<td valign="top">
<a href="docs/system-design/withdrawal-saga.svg"><img src="docs/system-design/withdrawal-saga.svg" alt="Withdrawal saga: Payout claims with SKIP LOCKED, calls the fake bank with the payout id as key, retries a 503, asks again after a timeout, then Wallet captures or releases the hold"></a>
<p align="center"><b>Withdrawal saga</b><br>SKIP LOCKED leases, retries with the same key</p>
</td>
</tr>
<tr>
<td valign="top">
<a href="docs/system-design/kyc-onboarding.svg"><img src="docs/system-design/kyc-onboarding.svg" alt="KYC onboarding: sign in with Chabi, register with the token sub as owner, screening loop, wallet opened for the owner, emails"></a>
<p align="center"><b>KYC onboarding</b><br>ownership by token <code>sub</code> and the screening loop</p>
</td>
<td valign="top">
<a href="docs/system-design/clean-architecture.svg"><img src="docs/system-design/clean-architecture.svg" alt="Clean Architecture inside KYC: hosts, infrastructure adapters, application, domain with no dependencies"></a>
<p align="center"><b>Inside a service</b><br>Clean Architecture and DDD (KYC)</p>
</td>
</tr>
</table>

### Delivery guarantees

| Step | Guarantee | On failure |
|---|---|---|
| Command → write DB | ACID, one transaction with the outbox | The request fails; nothing is announced |
| Outbox → Kafka | At least once, ordered per aggregate | Retried with backoff; a broker outage only delays events |
| Kafka → consumer | At least once; inbox + business state make the effect exactly once | Retried, then dead-lettered; the partition moves on |
| Partner call (card, bank, SMTP) | Fixed key, attempt committed first | Unknown outcomes are asked again, never compensated blindly |
| Cross-service flow | Eventually consistent; saga state in the orchestrator's database | Compensation (release the hold), never a distributed transaction |

KYC's own flows have diagrams too: [a write end to end](docs/diagrams/write-path.svg), [async jobs](docs/diagrams/async-jobs.svg),
[document upload](docs/diagrams/document-upload.svg) and [CQRS with outbox and workers](docs/diagrams/system-design.svg);
the wallet's lifecycles, domain model and database are in the [wallet design](docs/wallet/README.md#all-diagrams).

## 🧱 Services

| Service | Language | Status | What it does |
|---|---|---|---|
| [**KYC**](microservices/KYC) | C# | ✅ Complete, in CI | Customer registration and verification: the reference for every pattern here (CQRS, event store, outbox, jobs, cache, search, documents) |
| [**Screening**](microservices/Screening) (AML) | C# | ✅ Core cases, in CI | Screens customers against a fictional sanctions list (an admin API, Elasticsearch candidates kept in sync by Debezium CDC, a domain rule that decides) and transfers against three rules; KYC verifies or rejects from the result |
| [**Wallet**](microservices/Wallet) | C# | ✅ Core cases, in CI | Wallets for verified customers: top-up, transfer and withdrawal sagas over a double-entry ledger; each customer reaches only their own wallet |
| [**Payout**](microservices/Payout) | C# | ✅ Core cases, in CI | Pays withdrawals out through a fake bank that fails 1 call in 5: work queue with leases, retries, idempotent partner calls |
| [**Notification**](microservices/Notification) | C# | ✅ Core cases, in CI | Emails customers about their onboarding and money (to the message sandbox); inbox, retries, dead letters |
| [**Accounting**](microservices/Accounting) | C# | ✅ Core cases, in CI | General ledger from the integration events: a chart of accounts, balanced append-only journal entries (reversals, never edits), trial balance and reconciliation against Wallet and Payout |
| [**Audit**](microservices/Audit) | Go | ✅ Complete, in CI | Append-only trail of every event's envelope (never the payload) in ClickHouse, with a read API |
| [**Analytics**](microservices/Analytics) | Go | ✅ Complete, in CI | Business analytics from the integration events (not CDC): facts and daily aggregates in ClickHouse, an API and the Grafana dashboard *Wallet business* |
| [**Realtime**](microservices/Realtime) | Go | ✅ In CI | Live updates over WebSocket: pushes each user ids and statuses of their own KYC and wallet events; the clients re-read instead of polling |
| [**Gateway**](microservices/Gateway) | C# | ✅ In CI | YARP reverse proxy, the single entry point: prefix routes to every API and the realtime WebSocket, correlation ids, per-client rate limits, CORS, active health checks, optional token check at the edge |
| [**Identity**](docs/identity.md) ([Chabi](https://github.com/rabbicse/chabi)) | Go | 🔌 Compose overlay `identity` | Users, sessions, roles; issues RS512 JWTs that the APIs verify locally |
| [**Message sandbox**](tools/message-sandbox) | Go | 🧪 Dev tool, in CI | A fake SMTP and SMS provider with an inbox page and a JSON API |
| [**Web client**](clients/web) | TypeScript | ✅ In CI | Next.js (App Router, Tailwind) through a server-side proxy; demo customers or Chabi sign-in |
| [**Mobile client**](clients/mobile) | Dart | ✅ Android in CI | Flutter (Riverpod) with camera uploads; the iOS build has not been tried yet |

## ⚙️ Tech stack

- **Platform:** .NET 10, ASP.NET Core 10, C# 14, central package management, `.slnx` solutions; Go for Audit, Analytics, Realtime, the message sandbox and Chabi
- **Application:** Mehedi.Mediator pipeline, FluentValidation, `Result<T>`, RFC 9457 problem details, `TimeProvider`
- **Persistence:** EF Core 10 on PostgreSQL + PgBouncer or SQL Server, MongoDB, DistCache or Redis, EventStoreDB, MinIO
- **Search and analytics:** Elasticsearch, ClickHouse (refreshable materialized views)
- **Messaging and jobs:** Apache Kafka with a transactional outbox and idempotent inbox, worker hosts, a PostgreSQL job queue; Debezium on Kafka Connect (CDC)
- **Clients:** Next.js (React, TypeScript, Tailwind) and Flutter (Riverpod)
- **Observability:** OpenTelemetry, Jaeger, Prometheus, Loki, Grafana
- **Quality:** xUnit, NSubstitute, Testcontainers, k6, GitHub Actions, Dependabot
- **Delivery:** Docker multi-stage builds, layered Docker Compose files, health checks, one-shot init containers

## 📦 Built on Mehedi.* packages

The cross-cutting building blocks are separate open-source NuGet packages, so other projects can reuse them:

- [![Mehedi.Core.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Core.SharedKernel?label=Mehedi.Core.SharedKernel&color=512BD4)](https://www.nuget.org/packages/Mehedi.Core.SharedKernel)
  DDD building blocks and query-side repository ports. [Source](https://github.com/rabbicse/mehedi.core.sharedkernel)
- [![Mehedi.Application.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Application.SharedKernel?label=Mehedi.Application.SharedKernel&color=512BD4)](https://www.nuget.org/packages/Mehedi.Application.SharedKernel)
  Application-layer primitives such as `Result<T>`. [Source](https://github.com/rabbicse/mehedi.application.sharedkernel)
- [![Mehedi.Mediator](https://img.shields.io/nuget/v/Mehedi.Mediator?label=Mehedi.Mediator&color=512BD4)](https://www.nuget.org/packages/Mehedi.Mediator)
  A small, fast in-process mediator with pipeline behaviors; it replaced MediatR.
- [![Mehedi.EventBus.Abstractions](https://img.shields.io/nuget/v/Mehedi.EventBus.Abstractions?label=Mehedi.EventBus.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions)
  [![Mehedi.EventBus.Kafka](https://img.shields.io/nuget/v/Mehedi.EventBus.Kafka?label=Mehedi.EventBus.Kafka&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Kafka)
  Broker-agnostic event bus and its Kafka implementation. [Source](https://github.com/rabbicse/mehedi.eventbus.kafka)
- [![Mehedi.EventBus.Outbox](https://img.shields.io/nuget/v/Mehedi.EventBus.Outbox?label=Mehedi.EventBus.Outbox&color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Outbox)
  Transactional outbox, relay and inbox on EF Core. [Source](https://github.com/rabbicse/mehedi.eventbus.outbox)
- [![Mehedi.Write.RDBMS.Infrastructure.Abstractions](https://img.shields.io/nuget/v/Mehedi.Write.RDBMS.Infrastructure.Abstractions?label=Mehedi.Write.RDBMS.Infrastructure.Abstractions&color=512BD4)](https://www.nuget.org/packages/Mehedi.Write.RDBMS.Infrastructure.Abstractions)
  Write-side EF Core base classes, for the wallet services. [Source](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions)

## 📚 Documentation

| | |
|---|---|
| [System design](docs/system-design/README.md) | The diagrams above with their walkthrough, delivery guarantees and building blocks |
| [Digital wallet](docs/wallet/README.md) | The storyline: services, the six core cases, sagas, topics, wallet model, decisions |
| [Event contract](docs/events.md) | Every topic, key, event, payload field, header and dead-letter topic |
| [Idempotency](docs/idempotency.md) | The three rules and where each service applies them |
| [Identity](docs/identity.md) | Chabi: token flow, roles and permissions, dev tokens, the `identity` overlay |
| [DevOps](devops/README.md) | Compose overlays, ports, environment variables, init containers |
| [KYC architecture](microservices/KYC/docs/architecture.md) | Layers, domain model, write and read flows, outbox, jobs, search, consistency |
| [KYC API](microservices/KYC/docs/api.md) · [Wallet API](microservices/Wallet/docs/api.md) | Endpoints with request and response examples |
| [Configuration](microservices/KYC/docs/configuration.md) · [Observability](microservices/KYC/docs/observability.md) | Settings and secrets; traces, metrics, logs and dashboards |
| [Testing](microservices/KYC/docs/testing.md) | The test pyramid and how to run and write each kind of test |
| [Decision records](microservices/KYC/docs/adr) · [Review findings](microservices/KYC/docs/review-findings.md) | Why the key decisions were made; known open issues |
| [Adding a service](docs/wiki/How-to-add-a-service.md) | The checklist: layout, database, topics, compose, CI, diagrams |
| [Project wiki](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/wiki) | Concept guides, design walkthroughs, FAQ |

## 🗺 Roadmap

Done:

- [x] KYC: rich domain model, CQRS, EventStoreDB, outbox to Kafka, inbox-driven projections, PostgreSQL job queue, Elasticsearch search, ClickHouse funnel, MinIO documents
- [x] The digital wallet: Screening, Wallet, Payout and Notification with all six core cases, sagas and compensation
- [x] Idempotency across every service (requests, messages, partner calls)
- [x] Audit trail and business Analytics in Go on ClickHouse
- [x] Accounting: a general ledger posted from the integration events, with trial balance and reconciliation
- [x] Screening's sanctions matching on Elasticsearch, kept in sync by Debezium CDC
- [x] Chabi identity: JWT validation in every API, customers limited to their own data
- [x] Web (Next.js) and mobile (Flutter) clients; the message sandbox
- [x] Live updates for the clients over WebSocket (Realtime, Go)
- [x] A YARP API gateway in front of the APIs (overlay `gateway`, :18090)
- [x] OpenTelemetry from every service, an alert on stuck payouts, Screening's 30-day name purge
- [x] Testcontainers integration tests, a storyline E2E of all six cases, k6 load tests, 14 CI workflows

Next:

- [ ] The web and mobile clients call the gateway only
- [ ] Screening erases the name when a customer is deleted; an Alertmanager to route alerts

The full list is in [docs/development-todo.md](docs/development-todo.md).

## 🤝 Contributing

Issues and pull requests are welcome. Please open an issue first for larger changes, keep the domain free of
infrastructure concerns, and add tests at the right level of the pyramid (see [Testing](microservices/KYC/docs/testing.md)).
[Adding a service](docs/wiki/How-to-add-a-service.md) lists everything a new service needs.

## ⭐ Like it?

If this repository helped you understand sagas, outboxes or Clean Architecture, **give it a star**: it helps other
developers find it. Questions and ideas are welcome in [issues](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/issues).

## 📖 Further reading

- [CQRS](https://martinfowler.com/bliki/CQRS.html) and [Event Sourcing](https://martinfowler.com/eaaDev/EventSourcing.html) by Martin Fowler
- [Pattern: Saga](https://microservices.io/patterns/data/saga.html) and [Transactional outbox](https://microservices.io/patterns/data/transactional-outbox.html) on microservices.io
- [eShop](https://github.com/dotnet/eShop), the .NET reference application
- [Clean Architecture Solution Template](https://github.com/jasontaylordev/CleanArchitecture) by Jason Taylor
- [CodeOpinion](https://www.youtube.com/@CodeOpinion) and [Milan Jovanović](https://www.youtube.com/@MilanJovanovicTech) on YouTube

## 📄 License

Released under the [GNU GPL v3.0](LICENSE). Created and maintained by [Md Mehedi Hasan](https://github.com/rabbicse).
