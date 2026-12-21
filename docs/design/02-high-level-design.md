# 02 High-level design

This document describes the structure of the Digital Wallet System: its parts, how they communicate, where data
lives, and why. It implements the [requirements](01-requirements.md). Per-service internals are in the
[low-level design](03-low-level-design/README.md); diagrams in C4 notation are in [04-c4](04-c4/README.md).

## 1. Goals and drivers

| Driver | Consequence for the design |
|---|---|
| Show how a regulated money product is built from small services | Each service has a business reason to exist (KYC, AML screening, wallet, payout, notification, ledger; the partners are faked by a service of their own) and owns one or two aggregates |
| Money must never be created, lost or moved twice | Holds instead of up-front debits; double-entry ledger; optimistic concurrency; idempotency on requests, messages and partner calls; database-enforced journal invariants |
| Every message and request can arrive more than once | Transactional outbox, idempotent inbox, business-state idempotency, stable event ids |
| Services must keep working while another is down | Kafka is the only link between services; no synchronous service-to-service calls |
| Personal data must be minimal and contained | Events carry ids and statuses; one deliberate exception (the name for Screening); retention owned by the consumer that stores it |
| Partners are unreliable | Reached only through Kafka (request and result topics, Partners service); fixed idempotency keys, the request committed with its attempt, an answer deadline, unknown outcomes asked again, retries with backoff |
| Teachable, testable code | DDD aggregates, Clean Architecture with a dependency-free domain, CQRS, a fast test filter without Docker |

## 2. Architecture style

| Style | Where | Why |
|---|---|---|
| Microservices, database per service | Every service | Independent deployment, clear data ownership; one PostgreSQL server in compose, one database and role per service |
| Domain-Driven Design | Every .NET service | The aggregate is the sole authority on validity (`Customer`, `Wallet`, `Transfer`, `Withdrawal`, `Payout`, `ScreeningCheck`, `JournalEntry`); broken rules throw `DomainException` (`409`) |
| Clean Architecture | Every .NET service | Dependencies point inward: `API / Worker → Infrastructure → Application → Domain`. KYC's Domain has no package dependency; the wallet services' Domains depend only on `Mehedi.Core.SharedKernel` |
| CQRS | KYC fully; reads and writes separated by use case elsewhere | KYC writes to an event store and reads from MongoDB behind a cache; read models are rebuilt by a worker from events |
| Event sourcing | KYC's `Customer` only ([ADR 0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md)) | The customer's history is its record; optimistic concurrency on the stream revision; idempotency records travel with the events. The wallet services use relational state: the ledger already gives them an audit trail |
| Event-driven choreography | Onboarding (UC-01, UC-02) | Each step only reacts to the previous event; no service needs to know the whole flow |
| Orchestrated sagas | Transfer and withdrawal (UC-04 to UC-06); the top-up is a request/result exchange with the card gateway | Moving money needs one owner that knows the state and the compensation: Wallet, with the saga state as aggregates in its own database |
| Polyglot services | Audit, Analytics, Realtime in Go | The event contract is language-neutral; consumers that need only the envelope or payload facts are small Go programs on ClickHouse or no database |

The internal layout of a .NET service:

![Clean Architecture inside a service](../system-design/clean-architecture.svg)

## 3. System context

![C4 system context](04-c4/c4-context.svg)

| External party | Interaction |
|---|---|
| Customer (web or mobile client) | Registers, uploads documents, uses the wallet over HTTP; receives emails and live pushes |
| Operator | Reviews customers, manages the sanctions list, reads payouts, ledger, analytics and audit through the same APIs with operator permissions |
| Chabi (identity provider) | Issues RS512 access tokens; the APIs fetch only its JWKS. Runs from the compose overlay `identity`, not part of this repository |
| Fake card gateway | In the Partners service, reached only over Kafka (`partners.card-charge-requests/-results`); always approves unless a decline rate is set; durable idempotency in `fake_card.charges` |
| Fake bank | In the Partners service, reached only over Kafka (`partners.bank-payment-requests/-results`); fails about 1 request in 5 (declines, 503s, lost answers); durable idempotency in `fake_bank.payments` |
| SMTP (message sandbox) | Receives Notification's emails; inbox page and JSON API on :18099 |

## 4. Containers

![C4 container diagram](04-c4/c4-container.svg)

The same system with tool logos, as a one-page landscape:

![System landscape](../system-design/system-landscape.svg)

Both draw the clients behind the gateway, as built: every client call to KYC, Wallet and Realtime goes through it
(see [section 6.1](#61-synchronous-http)); the partners are the Partners service, reached only through Kafka.

### 4.1 Service responsibilities and data ownership

| Service | Hosts | Responsibility | Owns (aggregates) | Data stores (owned) |
|---|---|---|---|---|
| KYC (.NET) | `KYC.API`, `KYC.Worker` | Customer registration, lifecycle, documents, applying screening results, read models | `Customer` (with `CustomerDocument`s) | EventStoreDB streams `customer-{id}` (source of truth); PostgreSQL `kyc` or SQL Server (idempotency index, publisher checkpoint, outbox, inbox, legacy tables); job store schema `jobs`; MongoDB read model; DistCache or Redis; Elasticsearch `kyc-customers`; ClickHouse `kyc`; MinIO `kyc-documents` |
| Screening (.NET) | `Screening.API`, `Screening.Worker` | Sanctions screening of customers and transfers; sanctions list admin | `ScreeningCheck`, `SanctionsEntry` | PostgreSQL `screening`; Elasticsearch `screening-sanctions`, `screening-checks` (fed by Debezium CDC) |
| Wallet (.NET) | `Wallet.API`, `Wallet.Worker` | Wallets, asynchronous top-ups, transfer and withdrawal sagas (transfer timeout), ledger | `Wallet` (with `Hold`s), `TopUp`, `Transfer`, `Withdrawal`, `LedgerEntry` | PostgreSQL `wallet` |
| Payout (.NET) | `Payout.API`, `Payout.Worker` | Paying withdrawals through the bank (over Kafka): work queue, answer deadline, retries, idempotent partner requests | `Payout` | PostgreSQL `payout` |
| Partners (.NET) | `Partners.Worker` only | The fake card gateway and fake bank, answering requests from Wallet and Payout over Kafka | `CardCharge`, `BankPayment` | PostgreSQL `partners` (`fake_card.charges`, `fake_bank.payments`) |
| Notification (.NET) | `Notification.Worker` only | Emails about onboarding and money | `CustomerNotification` | PostgreSQL `notification` |
| Accounting (.NET) | `Accounting.API`, `Accounting.Worker` | General ledger from events: journal, balances, trial balance, reconciliation, reversals | `JournalEntry` (with `JournalLine`s), chart of accounts | PostgreSQL `accounting` |
| Gateway (.NET, YARP) | `Gateway.API` | Single entry point: routing over each service's replicas, safe retries, timeouts, correlation ids, rate limits shared by its replicas, `Idempotency-Key` on money movements, CORS, health, optional edge auth | Valkey (`gateway-limits`, rate-limit buckets only) | none |
| Audit (Go) | `audit-consumer`, `audit-api` | Append-only trail of every event envelope | `AuditEntry` | ClickHouse `audit` |
| Analytics (Go) | `analytics-consumer`, `analytics-api` | Business facts and daily aggregates; Grafana dashboard *Wallet business* | read model only | ClickHouse `analytics`, `analytics_daily` |
| Realtime (Go) | `realtime` | WebSocket pushes of a user's own KYC and wallet events | none | compacted Kafka topic `realtime.owners` (no database) |
| Chabi (Go, external) | `chabi`, `identity-init` | Users, sessions, roles, tokens | — | PostgreSQL `identity` |
| Message sandbox (Go, tool) | `message-sandbox` | Fake SMTP and SMS provider | — | memory or PostgreSQL |
| Web client (Next.js) | `web` | Customer and demo operator UI through server-side proxy routes | — | httpOnly cookies |
| Mobile client (Flutter) | — | Customer UI | — | device |

No service reads another's database. A role can connect only to its own database. Shared infrastructure is limited to
the PostgreSQL server (separate databases), the Elasticsearch cluster (separate indexes), the ClickHouse server
(separate databases and users) and Kafka.

## 5. Key flows

The six core cases are specified in [01-requirements.md](01-requirements.md#3-use-cases) and drawn in the system
design set:

| Flow | Diagram |
|---|---|
| Onboarding (UC-01, UC-02), choreography | ![KYC onboarding](../system-design/kyc-onboarding.svg) |
| Top-up (UC-03), request/result over Kafka | ![Top-up sequence](../wallet/diagrams/topup-sequence.svg) |
| Transfer saga (UC-04, UC-05) | ![Transfer saga](../system-design/transfer-saga.svg) |
| Withdrawal saga (UC-06) | ![Withdrawal saga](../system-design/withdrawal-saga.svg) |

Lifecycles: [customer](../wallet/diagrams/customer-lifecycle.svg), [transfer](../wallet/diagrams/transfer-lifecycle.svg),
[withdrawal](../wallet/diagrams/withdrawal-lifecycle.svg).

## 6. Communication

### 6.1 Synchronous HTTP

- **Clients to APIs.** JSON over HTTP, RFC 9457 problem details for errors, `/openapi/v1.json` outside Production.
  The web client calls only its own origin; its route handlers proxy `/backend/kyc` and `/backend/wallet` to the
  gateway (`{GATEWAY_URL}/kyc`, `/wallet`) and `/backend/sandbox` to the message sandbox (a dev tool, not behind the
  gateway). The mobile client derives `/kyc`, `/wallet` and `/realtime/ws` from one `GATEWAY_URL` (`--dart-define`).
- **Gateway.** YARP routes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting` and `/realtime`
  (WebSockets) to the services, prefix stripped, on :18090 (overlay `gateway`, part of `all`). It adds correlation ids,
  rate limits, body limits, CORS, health aggregation and an optional edge token check, and forwards `Authorization`
  and `Idempotency-*` unchanged. **All client traffic goes through it**, the WebSocket included; only the message
  sandbox and Chabi (sign-in) are reached directly. A `Location` the gateway rewrote (`/wallet/...`) is mapped back
  to the web app's `/backend/wallet/...` by its proxy.
- **Service to service: none.** No service calls another over HTTP, and neither Wallet nor Payout calls a partner:
  the card gateway and the bank (Partners) are reached through Kafka. The only outbound HTTP a service makes is to
  Chabi's JWKS (cached) and its own stores.
- **WebSocket.** Realtime serves `GET /ws` (:18086, or `/realtime/ws` through the gateway). Delivery is best effort;
  clients re-read through the APIs.

API contracts: [06-api-design.md](06-api-design.md), [KYC API](../../microservices/KYC/docs/api.md),
[Wallet API](../../microservices/Wallet/docs/api.md).

### 6.2 Asynchronous messaging (Kafka)

The contract is [docs/events.md](../events.md). Every domain topic has 3 partitions, 7-day retention and is keyed by
the aggregate the events are about, so one aggregate's events stay in order.

| Topic | Key | Producer | Consumers |
|---|---|---|---|
| `kyc.customers` | customerId | KYC | KYC.Worker (projections), Screening, Wallet, Notification, Audit, Analytics, Realtime |
| `screening.requests` | transferId | Wallet | Screening, Accounting, Audit, Analytics |
| `screening.results` | customerId or transferId | Screening | KYC.Worker (`kyc-screening`), Wallet, Audit, Analytics |
| `wallet.events` | walletId | Wallet | Notification, Accounting, Audit, Analytics, Realtime |
| `payout.requests` | withdrawalId | Wallet | Payout, Accounting, Audit, Analytics |
| `payout.results` | withdrawalId | Payout | Wallet, Accounting, Audit, Analytics |
| `partners.card-charge-requests` | topUpId | Wallet | Partners, Audit, Analytics |
| `partners.card-charge-results` | topUpId | Partners | Wallet, Audit, Analytics |
| `partners.bank-payment-requests` | payoutId | Payout | Partners, Audit, Analytics |
| `partners.bank-payment-results` | payoutId | Partners | Payout, Audit, Analytics |

- **Envelope.** Every message carries `event-name` (`<area>.<event>.v<n>`), `event-id` (the idempotency key),
  `occurred-on` (business time) and W3C `traceparent` / `tracestate`. Consumers dispatch on `event-name`.
- **Dead letters.** Each consumer has its own `<service>.dlq` (`kyc.customers.dlq`, `kyc.dlq`, `screening.dlq`,
  `wallet.dlq`, `payout.dlq`, `partners.dlq`, `notification.dlq`, `accounting.dlq`, `audit.dlq`, `analytics.dlq`).
- **Private topics, not part of the contract.** Screening's CDC topics `screening.cdc.*` (Debezium row images, read
  only by Screening.Worker) and Realtime's compacted `realtime.owners`.
- **Versioning.** Additive changes keep the name; a breaking change is a new `v<n+1>` published side by side; topics
  are never renamed or repartitioned in place.

![Event-driven backbone](../system-design/event-backbone.svg)

## 7. Consistency and transactions

### 7.1 Local transactions, outbox and inbox

- **Outbox.** A command changes the aggregate and stages its integration events in `outbox_messages` in one
  transaction (Mehedi.EventBus.Outbox). The relay in each API claims rows with a lease, publishes in order per key and
  retries with backoff. In KYC the write model is EventStoreDB, so a catch-up subscription (`CustomerEventPublisher`,
  one replica by lease) stages each stored event in the outbox together with its checkpoint; the outbox row id is the
  stored event id.
- **Inbox.** Each consumer records the `event-id` in `inbox_messages` in the same transaction as its change and skips
  a known id. KYC.Worker's screening consumer is the exception: the append to the event store comes first, then the
  inbox mark, and a redelivery is absorbed by the transitions' idempotency by state.
- **Failure.** A consumer retries with backoff, then dead-letters and moves on. A dead-lettered outbox row stays for
  an operator.

### 7.2 Sagas

| Saga | Orchestrator and state | Steps | Compensation |
|---|---|---|---|
| Onboarding | None (choreography) | KYC → Screening → KYC → Wallet → Notification | Rejection branch; no money involved |
| Top-up | Wallet, `TopUp` aggregate | `Pending` → card charge request (Partners) → credit | None needed: a decline credits nothing (`Declined`) |
| Transfer | Wallet, `Transfer` aggregate | Hold → screening request → capture and post both wallets | Release the hold, `Rejected` (also after `Sagas:TransferTimeout`, 10 min, `screening-timeout`) |
| Withdrawal | Wallet, `Withdrawal` aggregate; Payout owns the `Payout` work item | Hold → payout request → bank request over Kafka (Partners; retries, answer deadline) → capture | Release the hold, `Failed` |

A transfer posts both wallets in one local transaction: both live in the Wallet database, so splitting the posting
would need another saga. Optimistic concurrency on `wallets.version` stops two operations from spending the same
money. There is no distributed transaction anywhere.

### 7.3 Idempotency layers

![Idempotency at three layers](../system-design/idempotency-layers.svg)

1. **Requests**: `Idempotency-Key` per caller and operation, stored with the change, replayed with
   `Idempotency-Replayed: true`, `422` on another body, `409` in flight, expiring after 24 hours.
2. **Messages**: inbox by `event-id` plus idempotency on business state (unique business keys, finished sagas ignore
   later results, stale results ignored, stable event ids for republished facts).
3. **Partner calls**: a fixed key, the request committed in the outbox with its attempt (card gateway and bank over
   Kafka; SMTP: `Sending` committed before the call), unknown outcomes asked again.

Details: [docs/idempotency.md](../idempotency.md).

### 7.4 Read-side consistency

Read models are eventually consistent ([ADR 0005](../../microservices/KYC/docs/adr/0005-projections-from-the-outbox.md)).
A customer is readable after the relay poll (0.5 s), the broker hop and the projection; the k6 target for that lag is
p95 under 5 s. Clients poll or listen to Realtime; a `404` right after a write means "not there yet".

## 8. Security overview

Details are in [07-security-design.md](07-security-design.md) and [docs/identity.md](../identity.md).

- **Authentication.** Chabi issues RS512 JWTs for the public application `wallet-app`. Every API (and optionally the
  gateway) verifies them locally against the cached JWKS: algorithm, issuer, audience, lifetime, `token_use = access`.
  Auth is off in `Development`, `Docker` and `Testing`; the `identity` overlay turns it on.
- **Authorization.** Operator permissions (`kyc:*`, `screening:*`, `wallet:*`, `payout:read`, `accounting:*`,
  `analytics:read`, `realtime:read`) carried by the `operator` role; customers are recognised by ownership: the token
  `sub` recorded as the customer's owner and passed to Wallet in `kyc.customer-verified.v1`. Decisions are made in the
  Application layer through `ICurrentCaller`. The Audit API has no authentication yet.
- **Data protection.** Least-privilege database roles; no personal data in events (except the name for Screening and
  the pseudonymous `ownerId` for Wallet), logs or search indexes beyond what is needed; Screening erases names after
  30 days; documents in a private bucket behind short-lived presigned URLs; secrets only from `devops/.env` or the
  environment.
- **Edge.** Rate limits (shared by the gateway replicas), the `Idempotency-Key` requirement on money movements,
  body size limit, security headers and CORS at the gateway; compose host ports bound to `127.0.0.1`.

## 9. Deployment overview

Details are in [09-deployment-and-release.md](09-deployment-and-release.md) and the
[C4 deployment diagram](04-c4/c4-deployment.svg).

- Every deployable is a Docker image from its own multi-stage Dockerfile (targets `api` and `worker` for .NET
  services; `consumer` and `api` for Audit and Analytics).
- Docker Compose in `devops/compose` is the reference deployment for development and CI, assembled from overlays by
  `devops/scripts/up.sh` (`up.ps1` on Windows): `postgres`, `mssql`, `redis`, `search`, `analytics`, `audit`,
  `observability`, `minio`, `identity`, `gateway`, `wallet`, `screening`, `payout`, `partners`, `notification`, `accounting`,
  `web`, `realtime`, `loadtest`. `all` is every overlay except `mssql`, `redis`, `identity` and `loadtest`.
- One-shot init containers (`postgres-init`, `kafka-init`, `minio-init`, `audit-init`, `analytics-init`,
  `identity-init`, `debezium-init`) prepare roles, databases, topics, buckets and the CDC connector on every start and
  are idempotent.
- In compose each service's migrations run once, in its `<svc>-migrate` one-shot (the image with `--migrate`), before
  its replicas start; elsewhere migrations are a deployment step.
- The stack has been run on a single Linux Docker host (a lab server) as well as on developer machines; there is no
  deployment pipeline in the repository and no orchestrator (Kubernetes) configuration.
- CI: one GitHub Actions workflow per deployable plus `storyline-e2e.yml`, which runs the six cases against the stack.

## 10. Observability

- OpenTelemetry in every .NET service (`builder.AddObservability()`), exporting traces, metrics and logs over OTLP to
  the collector; the Go services export traces.
- The `observability` overlay runs the OpenTelemetry Collector, Jaeger (traces), Prometheus (metrics, alert rules),
  Loki (logs) and Grafana (dashboards *KYC API overview*, *Wallet services*, *Wallet business*).
- One trace follows a request through every service: the outbox stores the W3C context, the relay's producer span and
  the consumers' spans are its children.
- Health: `/health/live` and `/health/ready` on every service; the gateway aggregates YARP's active checks.
- Alerts: Prometheus rules in `devops/observability/alerts` (today one rule, `PayoutsStuckPending`); no Alertmanager,
  so alerts are shown, not sent.

Details: [manual 8](../manual/08-observability.md), [10-operations-and-maintenance.md](10-operations-and-maintenance.md).

## 11. Technology choices

| Concern | Choice |
|---|---|
| Runtime | .NET 10 / ASP.NET Core 10 / C# 14; Go for Audit, Analytics, Realtime, the sandbox and Chabi |
| In-process messaging | Mehedi.Mediator (no MediatR) with `LoggingBehavior → ValidationBehavior → handler` |
| Integration | Apache Kafka 3.9 (KRaft) via Mehedi.EventBus.Kafka 3.2.0 and Mehedi.EventBus.Outbox 1.0.0 |
| Write stores | PostgreSQL through PgBouncer (transaction mode); KYC optionally SQL Server; KYC customers in EventStoreDB |
| Read stores | MongoDB + DistCache/Redis (KYC), Elasticsearch (KYC, Screening), ClickHouse (KYC, Audit, Analytics) |
| Background work | KYC's own PostgreSQL job store; Payout's table as a `SKIP LOCKED` work queue; no Hangfire |
| Edge | YARP |
| Identity | Chabi (RS512 JWTs) |
| Clients | Next.js (App Router, React 19, Tailwind); Flutter (Riverpod) |

## 12. Trade-offs and risks

| Decision or risk | Trade-off | Mitigation |
|---|---|---|
| Kafka as the only link between services | Flows are asynchronous and eventually consistent; clients must poll or listen | `202` with status endpoints; Realtime pushes; client-side polling rules |
| Event sourcing only for KYC | Two persistence styles to learn; KYC has no shared transaction between event store and inbox | Transitions idempotent by state; the publisher stages events with its checkpoint in one transaction |
| One transaction over two `Wallet` aggregates in a transfer | Breaks the usual one-aggregate-per-transaction rule | Both live in one database; the ledger proves conservation |
| Name in `kyc.customer-created/updated.v1` | Personal data on the bus (7-day retention) | Only Screening stores it, normalised, erased after 30 days; Audit and Analytics never decode it; erased at once on `kyc.customer-deleted.v1` |
| Payouts with unknown outcomes | A payout the bank never answers keeps the hold open | `PayoutsStuckPending` and `WithdrawalsStuckPending` alerts; resolution is manual (no review state) |
| Partners behind Kafka | Each partner call is two outbox relays and two consumer hops (a second or two); a lost answer costs `BankTimeout` plus a backoff | Stable answer event ids and re-sending; `TopUpsStuckPending` and `PayoutsStuckPending` watch the long tails |
| Notification crash window | An email can be sent twice | Stable `Message-ID`; business-key log |
| Single-node Kafka, replication factor 1 (data on the volume `kyc-kafka-data`) | Messages lost if that one disk or volume is lost (`down --volumes`); not production-grade | Outbox remains the source for unpublished events; a real cluster would use 3 replicas with `min.insync.replicas=2` |
| Auth off by default in compose | Anyone on the host can call the APIs | Ports bound to `127.0.0.1`; `identity` overlay for real use |
| A browser can choose its address bucket when it talks to the web app directly | Next.js keeps a client-sent `X-Forwarded-For` and the gateway trusts the web app's | Put a proxy that overwrites it in front of the web app (`WEB_TRUSTED_PROXY_HOPS`), or use the `identity` overlay (buckets per verified `sub`) |
| Audit API without auth | Envelope data readable by anyone who reaches it | No payload or personal data stored; host port bound to `127.0.0.1` |
| Dead letters are not replayed automatically | Needs an operator | Replay is safe by design (inbox and business-state idempotency); procedure in [manual 11.4](../manual/11-operations.md#114-dead-letters-and-replay) |

## 13. Architecture decisions

| ADR | Decision |
|---|---|
| [0001](../../microservices/KYC/docs/adr/0001-net10-and-central-package-management.md) | Target .NET 10; central package management |
| [0002](../../microservices/KYC/docs/adr/0002-validation-pipeline-and-problem-details.md) | Validation in the mediator pipeline; RFC 9457 problem details |
| [0003](../../microservices/KYC/docs/adr/0003-integration-event-publishing.md) | Publish after commit (superseded by the transactional outbox) |
| [0004](../../microservices/KYC/docs/adr/0004-read-model-consistency.md) | CQRS with an eventually consistent read model |
| [0005](../../microservices/KYC/docs/adr/0005-projections-from-the-outbox.md) | Read models driven from the outbox through a worker with an inbox |
| [0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md) | The customer is event sourced on EventStoreDB |

Decisions recorded outside ADRs: orchestration for money and choreography for onboarding, holds instead of up-front
debits, one transaction for both wallets of a transfer, Kafka only between services
([docs/wallet/README.md](../wallet/README.md#decisions)); events rather than CDC for Analytics and Accounting, CDC only
inside Screening ([manual 2.6](../manual/02-architecture.md#26-transactional-outbox-and-idempotent-inbox)).
