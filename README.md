<h1 align="center">Digital Wallet</h1>

<p align="center">
  <b>The system design of a scalable and resilient digital wallet, in code you can run and break.</b><br>
  .NET 10 and Go microservices that talk only through Kafka, with sagas, an outbox, an inbox and idempotency at every layer.
</p>

<p align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="assets/preview-still.webp">
    <img src="assets/preview.webp" width="100%" alt="Twenty-five second preview, without sound: what the design has to survive, the whole system, the outbox, a transfer saga, one to four copies of a worker, killing one of three workers, one payment traced across ten processes, and the whole design on one page">
  </picture>
</p>

<p align="center">
  ▶️ <b>Watch the system design on YouTube:</b> <a href="https://youtu.be/ORz2db3ZdAg">the full film (35 min)</a> · <a href="https://youtu.be/vWdNPD1XjgU">the short version (6 min)</a>
</p>

> [!NOTE]
> This is a **proof of concept**: an architectural skeleton that runs end to end, not a finished product. The money, the
> card gateway, the bank and the sanctions list are fake.

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white" alt="C# 14">
  <img src="https://img.shields.io/badge/Go-1.26-00ADD8?logo=go&logoColor=white" alt="Go 1.26">
  <img src="https://img.shields.io/badge/Apache%20Kafka-event--driven-231F20?logo=apachekafka&logoColor=white" alt="Apache Kafka">
  <a href="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml"><img src="https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml/badge.svg?branch=master" alt="Storyline E2E"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices?color=blue" alt="License"></a>
</p>

<p align="center">
  <a href="#-quick-start">Quick start</a> ·
  <a href="#-what-happens-when-i-break-it">I break it</a> ·
  <a href="#-the-story">The story</a> ·
  <a href="#-screenshots">Screenshots</a> ·
  <a href="#-services">Services</a> ·
  <a href="#-system-design">System design</a> ·
  <a href="#-documentation">Docs</a> ·
  <a href="docs/manual/digital-wallet-manual.pdf">Manual (PDF)</a>
</p>

<p align="center">
  <a href="docs/system-design/README.md#0-system-landscape"><img src="docs/system-design/system-landscape.svg" width="100%" alt="Digital Wallet reference architecture: Next.js and Flutter clients; the YARP API gateway and Chabi identity; KYC, Wallet, Screening, Payout and Partners publish to and consume from Apache Kafka, the only link between services, and Accounting, Notification, Realtime, Audit and Analytics consume from it, each card listing its topics and data stores; observability with OpenTelemetry, Jaeger, Prometheus, Loki and Grafana; platform with Docker Compose, GitHub Actions, PgBouncer, Debezium and k6"></a>
</p>

## 🧨 What happens when I break it

| I did this | This happened |
|---|---|
| Sent the **same payment 50 times** at the same instant | One transfer. The money moved once |
| Delivered **20 extra copies** of one real event | Nothing changed: same balances, same number of ledger rows |
| **Stopped Screening**, then sent a payment | It waited in Kafka, and finished 3.4 s after the restart |
| **Killed one of three workers** at 10 payments a second | All 450 payments finished, none twice. 63% of those sent after the kill did not notice; the rest waited, 45 s at most |
| Ran **1, 2, 3 and 4 copies** of the screening worker | 87, 107, 142 and 141 checks a second: three partitions, so a fourth copy adds nothing |
| Followed **one payment** | 58 spans across 10 processes, in one trace |

<sub>Measured on one desktop computer (Intel i7-4790). For the copies, the services that test did not need were switched off; with the whole stack on the same machine it was 35, 35, 39 and 39.</sub>

## ✨ What's inside

- 🔁 **Sagas with compensation:** Wallet orchestrates transfers (hold → screen → capture) and withdrawals (hold → pay out), and releases the hold when a step fails.
- 📬 **Outbox and inbox:** every event commits with the change that caused it; every consumer dedupes by event id; dead letters per service.
- 🔑 **Idempotency at three layers:** `Idempotency-Key` on requests, inbox plus state checks on messages, fixed keys on partner calls ([rules](docs/idempotency.md)).
- 📚 **DDD, Clean Architecture, CQRS, event sourcing:** rich aggregates, a dependency-free domain, KYC's customer event sourced on EventStoreDB, separate read models (MongoDB, Elasticsearch, ClickHouse).
- 💸 **Double-entry ledgers:** the wallet's postings sum to zero; Accounting keeps an append-only general ledger with a trial balance.
- 🏦 **An unreliable bank, handled:** `SKIP LOCKED` work queue, retries with backoff and jitter; a timeout means "ask again", never "failed".
- 🔍 **CDC with Debezium:** Screening's sanctions index on Elasticsearch follows its PostgreSQL tables.
- 🐹 **Go where it fits:** audit trail and business analytics on ClickHouse, live WebSocket push.
- 🔭 **Observable:** OpenTelemetry to Jaeger, Prometheus (with alert rules), Loki and Grafana; trace context rides in Kafka headers.
- 🧪 **Tested end to end:** unit, in-memory API, Testcontainers, an E2E of all six cases against the running stack, k6.

## 🚀 Quick start

You only need [Docker](https://docs.docker.com/get-docker/) with Compose v2.

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env      # replace every CHANGE_ME value
devops/scripts/up.sh all                # Windows: .\devops\scripts\up.ps1 all
```

Then open:

| | |
|---|---|
| 🌐 Web client | <http://localhost:13080> |
| 🚪 API gateway | <http://localhost:18090> (`/kyc`, `/wallet`, `/screening`, `/payout`, `/accounting`, `/analytics`, `/realtime`) |
| ✉️ Customers' emails | <http://localhost:18099> |
| 📈 Grafana · Jaeger | <http://localhost:13000> · <http://localhost:16686> |

- **Walk the six cases with curl:** [Getting Started](docs/wiki/Getting-Started.md) (every port is listed there too).
- **Sign-in and token checks:** add the `identity` overlay (`up.sh all identity`).
- **Smaller stacks, all overlays:** [devops/README.md](devops/README.md).
- **Stop and delete the data:** `devops/scripts/up.sh all -- down --volumes`.

## ⏱ The story

| # | Case | What happens | Pattern |
|---|---|---|---|
| 1 | Onboarding | Register → Screening clears the name → KYC verifies → Wallet opens a wallet → welcome email | Choreography |
| 2 | Onboarding, flagged | A sanctioned name → KYC rejects → "we could not verify you" email | Failure branch |
| 3 | Top-up | `202 Pending` → a fake card gateway (Partners) answers over Kafka → credited once however often the client retries | `Idempotency-Key`, request/result |
| 4 | Transfer | Hold → Screening checks it → both wallets post together (no answer in 10 min → rejected, hold released) | Orchestrated saga |
| 5 | Transfer, flagged | Over 50,000 BDT or a flagged party → hold released | Compensation |
| 6 | Withdrawal | Hold → Payout asks a bank (Partners, over Kafka) that fails 1 request in 5 → retried → captured or released | Retries + compensation |

All six run in CI against the full stack ([storyline E2E](tests/Storyline.EndToEndTests/README.md)); the design is in
[docs/wallet](docs/wallet/README.md).

## 📸 Screenshots

The [web client](clients/web/README.md) and the [mobile app](clients/mobile/README.md) in their B3 *Pine and mint*
design (light and dark, following the device), on a local stack, playing the six cases with fictional demo customers:
every operation rides a saga line to its terminus.

<table>
<tr>
<td width="50%" valign="top">
<a href="docs/screenshots/web/06-wallet.png"><img src="docs/screenshots/web/06-wallet.png" alt="Web wallet in the light theme: the pine rail, the available balance on a pine card, money on hold, the live saga line of a declined withdrawal, and the top up, send and withdraw tiles"></a>
<p align="center"><b>Wallet</b> · balance, holds, and the live saga line</p>
</td>
<td width="50%" valign="top">
<a href="docs/screenshots/web/06-wallet-dark.png"><img src="docs/screenshots/web/06-wallet-dark.png" alt="The same web wallet in the dark theme: deep pine page, mint balance card, the live saga line of a declined withdrawal"></a>
<p align="center"><b>Wallet, dark</b> · the same page in the dark theme</p>
</td>
</tr>
<tr>
<td valign="top">
<a href="docs/screenshots/web/03-kyc-verified.png"><img src="docs/screenshots/web/03-kyc-verified.png" alt="Web onboarding: the identity line of a registered customer arrived at Verified after screening"></a>
<p align="center"><b>Onboarding</b> · registered, screened, verified</p>
</td>
<td valign="top">
<a href="docs/screenshots/web/04-kyc-rejected.png"><img src="docs/screenshots/web/04-kyc-rejected.png" alt="Web onboarding: a customer on the fictional sanctions list, the identity line branching to Rejected at screening"></a>
<p align="center"><b>Flagged</b> · a sanctioned name is rejected</p>
</td>
</tr>
<tr>
<td valign="top">
<a href="docs/screenshots/web/19-network-map.png"><img src="docs/screenshots/web/19-network-map.png" alt="Web overview: the network map of the six cases, onboarding, top-up, transfer and withdrawal lines through the wallet interchange, with the failure branches"></a>
<p align="center"><b>Network map</b> · the six cases as lines through the wallet</p>
</td>
<td valign="top">
<a href="docs/screenshots/web/16-mfa-step.png"><img src="docs/screenshots/web/16-mfa-step.png" alt="Web sign-in through Chabi: the two-step sign-in asks for the authenticator app's code"></a>
<p align="center"><b>Sign-in with Chabi</b> · the two-step (TOTP) step</p>
</td>
</tr>
</table>

<p align="center">
  <a href="docs/screenshots/mobile/03-wallet.png"><img src="docs/screenshots/mobile/03-wallet.png" width="19%" alt="Mobile wallet tab in the light theme: balance card under the pine header, the live line of a declined withdrawal, top up, send and withdraw, activity history"></a>
  <a href="docs/screenshots/mobile/03-wallet-dark.png"><img src="docs/screenshots/mobile/03-wallet-dark.png" width="19%" alt="The same mobile wallet tab in the dark theme"></a>
  <a href="docs/screenshots/mobile/07-transfers.png"><img src="docs/screenshots/mobile/07-transfers.png" width="19%" alt="Mobile transfer history: sent and received transfers, each on its saga line with its status"></a>
  <a href="docs/screenshots/mobile/05-send-confirm.png"><img src="docs/screenshots/mobile/05-send-confirm.png" width="19%" alt="Mobile send money: the confirmation step with the amount, the recipient and their wallet"></a>
  <a href="docs/screenshots/mobile/13-totp-setup.png"><img src="docs/screenshots/mobile/13-totp-setup.png" width="19%" alt="Mobile Security: setting up an authenticator app with a QR code and a setup key"></a>
</p>
<p align="center"><sub>Mobile: rendered from the Flutter app's web build at phone size (390 × 844) in Chromium, not on a device.</sub></p>

All 42 screenshots (the developer panel and the failure arrival boards among them), with what each one shows and how
they were made: [docs/screenshots](docs/screenshots/README.md).

## 🧱 Services

| Service | Stack | Role |
|---|---|---|
| [KYC](microservices/KYC/README.md) | C# · EventStoreDB (event sourced), PostgreSQL / SQL Server, MongoDB, Elasticsearch | Customer onboarding; the reference service for every pattern |
| [Screening](microservices/Screening/README.md) | C# · PostgreSQL, Elasticsearch, Debezium | Sanctions screening of customers and transfers |
| [Wallet](microservices/Wallet/README.md) | C# · PostgreSQL | Wallets, top-ups, transfer and withdrawal sagas |
| [Payout](microservices/Payout/README.md) | C# · PostgreSQL | Pays withdrawals through a flaky fake bank, asked over Kafka |
| [Partners](microservices/Partners/README.md) | C# · PostgreSQL | The fake card gateway and bank, reached only through Kafka |
| [Notification](microservices/Notification/README.md) | C# · PostgreSQL | Emails customers about onboarding and money |
| [Accounting](microservices/Accounting/README.md) | C# · PostgreSQL | General ledger, trial balance, reconciliation |
| [Gateway](microservices/Gateway/README.md) | C# · YARP | One entry point: routes, rate limits, CORS, edge auth |
| [Audit](microservices/Audit/README.md) | Go · ClickHouse | Append-only trail of every event's envelope |
| [Analytics](microservices/Analytics/README.md) | Go · ClickHouse | Business facts and daily aggregates |
| [Realtime](microservices/Realtime/README.md) | Go · Kafka | Live updates to the clients over WebSocket |
| [Web](clients/web/README.md) · [Mobile](clients/mobile/README.md) | Next.js · Flutter | The customer apps, through the gateway |

Services talk only through Kafka ([event contract](docs/events.md)); each owns its database, solution or Go module,
Dockerfile and CI workflow. Identity is [Chabi](https://github.com/rabbicse/chabi) (Go, RS512 JWTs).

## 🧩 System design

<table>
<tr>
<td width="50%" valign="top">
<a href="docs/system-design/system-architecture.svg"><img src="docs/system-design/system-architecture.svg" alt="System architecture: clients, Chabi, the API gateway, Realtime, every service and data store, Kafka, CDC and observability"></a>
<p align="center"><b>System architecture</b> · <a href="docs/system-design/system-architecture.html">interactive</a></p>
</td>
<td width="50%" valign="top">
<a href="docs/system-design/event-backbone.svg"><img src="docs/system-design/event-backbone.svg" alt="Event-driven backbone: outbox, relay, Kafka, inbox, dead letters, Audit, Analytics and Realtime; CDC from Screening's database to its Elasticsearch indexer"></a>
<p align="center"><b>Event backbone</b> · <a href="docs/system-design/event-backbone.html">interactive</a></p>
</td>
</tr>
<tr>
<td valign="top">
<a href="docs/system-design/transfer-saga.svg"><img src="docs/system-design/transfer-saga.svg" alt="P2P transfer saga: hold, screening, capture or release (also after a screening timeout), notifications and journal entries"></a>
<p align="center"><b>Transfer saga</b> · <a href="docs/system-design/transfer-saga.html">interactive</a></p>
</td>
<td valign="top">
<a href="docs/system-design/withdrawal-saga.svg"><img src="docs/system-design/withdrawal-saga.svg" alt="Withdrawal saga: Payout claims with SKIP LOCKED, asks the fake bank in Partners over Kafka with the same key on every attempt, then Wallet captures or releases and Accounting posts"></a>
<p align="center"><b>Withdrawal saga</b> · <a href="docs/system-design/withdrawal-saga.html">interactive</a></p>
</td>
</tr>
</table>

More (idempotency layers, KYC onboarding, Clean Architecture inside a service, delivery guarantees):
[docs/system-design](docs/system-design/README.md).

## 📚 Documentation

- 📘 **[Manual](docs/manual/README.md)** ([PDF](docs/manual/digital-wallet-manual.pdf)): the whole system in one place.
- 📐 **[Design documents](docs/design/README.md):** requirements, high-level and low-level design per service, C4 diagrams, data (ERDs) and API design, security, test plan, deployment and operations.
- 🧭 **[Wiki](docs/wiki/Home.md):** getting started, concepts, a page per service, roadmap.
- 📨 **[Event contract](docs/events.md)** · 🔑 **[Idempotency](docs/idempotency.md)** · 🪪 **[Identity](docs/identity.md)** · 🐳 **[DevOps](devops/README.md)**
- 🏛 **KYC deep dive:** [architecture](microservices/KYC/docs/architecture.md), [API](microservices/KYC/docs/api.md), [testing](microservices/KYC/docs/testing.md), [decisions](microservices/KYC/docs/adr).
- 🗺 **What's next:** [development to-do](docs/development-todo.md).

## 📦 Built on my open-source packages and projects

**NuGet packages used here**

- [Mehedi.Core.SharedKernel](https://www.nuget.org/packages/Mehedi.Core.SharedKernel): domain-layer building blocks (entities, aggregates, value objects, query-side repository ports). [Source](https://github.com/rabbicse/mehedi.core.sharedkernel)
- [Mehedi.Application.SharedKernel](https://www.nuget.org/packages/Mehedi.Application.SharedKernel): application-layer building blocks (`Result<T>`, pipeline behaviors such as logging). [Source](https://github.com/rabbicse/mehedi.application.sharedkernel)
- [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator): a small, fast in-process mediator (requests, notifications, streams, pipeline behaviors); used by every .NET service instead of MediatR. [Source](https://github.com/rabbicse/mehedi.mediator)
- [Mehedi.EventBus.Abstractions](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions): integration events, versioned event names and the event bus contracts. [Source](https://github.com/rabbicse/mehedi.eventbus.abstractions)
- [Mehedi.EventBus.Kafka](https://www.nuget.org/packages/Mehedi.EventBus.Kafka): the Apache Kafka producer and consumers of the .NET services. [Source](https://github.com/rabbicse/mehedi.eventbus.kafka)
- [Mehedi.EventBus.Outbox](https://www.nuget.org/packages/Mehedi.EventBus.Outbox): transactional outbox and idempotent inbox on EF Core, with the relay. [Source](https://github.com/rabbicse/mehedi.eventbus.outbox)

**Projects used here**

- [Chabi](https://github.com/rabbicse/chabi): a lightweight identity and authentication platform in Go; issues the RS512 JWTs every API verifies. [Watch: getting started with Chabi (13 min)](https://youtu.be/1h99Wk0FDQ8)
- [DistCache](https://github.com/rabbicse/distcache): a Redis-compatible in-memory server in Go that runs commands on all CPU cores; KYC's default cache.

**More packages**

- [Mehedi.Write.Rdbms.Infrastructure.Abstractions](https://www.nuget.org/packages/Mehedi.Write.Rdbms.Infrastructure.Abstractions): base classes for a relational write side. [Source](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions)
- [Mehedi.Read.NoSql.Infrastructure.Abstractions](https://www.nuget.org/packages/Mehedi.Read.NoSql.Infrastructure.Abstractions): base classes for a NoSQL read side. [Source](https://github.com/rabbicse/mehedi.read.nosql.infrastructure.abstractions)
- [mehedi-cleanarch-template](https://github.com/rabbicse/mehedi-cleanarch-template): a .NET Clean Architecture template with DDD, CQRS and event-driven parts.

<details>
<summary><b>Build status</b></summary>

| .NET | Go and tools | Clients |
|---|---|---|
| [![KYC](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/kyc-ci.yml) | [![Audit](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/audit-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/audit-ci.yml) | [![Web](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/web-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/web-ci.yml) |
| [![Wallet](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/wallet-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/wallet-ci.yml) | [![Analytics](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/analytics-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/analytics-ci.yml) | [![Mobile](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/mobile-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/mobile-ci.yml) |
| [![Screening](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/screening-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/screening-ci.yml) | [![Realtime](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/realtime-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/realtime-ci.yml) | [![Storyline E2E](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/storyline-e2e.yml) |
| [![Payout](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/payout-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/payout-ci.yml) | [![Message sandbox](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/message-sandbox-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/message-sandbox-ci.yml) | |
| [![Notification](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/notification-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/notification-ci.yml) | | |
| [![Partners](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/partners-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/partners-ci.yml) | | |
| [![Accounting](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/accounting-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/accounting-ci.yml) | | |
| [![Gateway](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/gateway-ci.yml/badge.svg?branch=master)](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/actions/workflows/gateway-ci.yml) | | |

</details>

## 👤 Author

Created and maintained by **[Md Mehedi Hasan](https://github.com/rabbicse)**. If it helped you understand sagas,
outboxes or Clean Architecture, a ⭐ helps others find it. Issues and pull requests are welcome.

Released under the [GNU GPL v3.0](LICENSE).
