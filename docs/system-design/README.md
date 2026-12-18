# System design: the Digital Wallet System

How the services fit together, drawn from the code. Every diagram is an [Archify](https://github.com/tt-a1i/archify)
source (`<name>.json`) with an interactive page (`<name>.html`, open it locally for notes, focus and playback) and a
static SVG that follows GitHub's light or dark theme. To change one, edit the JSON and run Archify's `finalize`, then
`bin/export-svg.mjs <name>.html <name>.svg auto` (Archify is installed as a project skill in `.claude/skills`).

The edge is drawn as built: the [YARP gateway](../../microservices/Gateway) (overlay `gateway`, :18090) routes to every
API, and [Realtime](../../microservices/Realtime) (Go, :18086) pushes each user their own events over WebSocket. The
web and mobile clients reach KYC, Wallet and Realtime only through the gateway, and the sequences draw that hop. The
card gateway and the bank are the [Partners](../../microservices/Partners/README.md) service, which Wallet and Payout
reach only through Kafka request and result topics.

| # | Diagram | Kind | Shows |
|---|---|---|---|
| 0 | [System landscape](system-landscape.svg) | Overview with tool logos | Every service, its runtimes and data stores, the edge, Kafka and observability at a glance |
| 0b | [How work and data flow](system-flows.svg) | Flows, in clusters | Who publishes and consumes each topic, the six core cases as step chains, and the data paths inside KYC and Screening |
| 1 | [System architecture](system-architecture.svg) ([interactive](system-architecture.html)) | Architecture | Clients, Chabi, the gateway, Realtime, every service and data store, Kafka, CDC, observability |
| 2 | [Event-driven backbone](event-backbone.svg) ([interactive](event-backbone.html)) | Data flow | Outbox, relay, topics, inbox, dead letters, Audit, Analytics and Realtime; CDC kept apart |
| 3 | [P2P transfer saga](transfer-saga.svg) ([interactive](transfer-saga.html)) | Sequence | Hold, screening request, cleared → capture, flagged or timed out → compensate, emails, journal entries |
| 4 | [Withdrawal saga](withdrawal-saga.svg) ([interactive](withdrawal-saga.html)) | Sequence | `SKIP LOCKED` leases, the bank (Partners) asked over Kafka with a fixed key, unknown outcomes asked again, capture or release, journal entries |
| 5 | [Idempotency at three layers](idempotency-layers.svg) ([interactive](idempotency-layers.html)) | Workflow | `Idempotency-Key` on requests, inbox + business state on messages, fixed keys on partner calls |
| 6 | [KYC onboarding](kyc-onboarding.svg) ([interactive](kyc-onboarding.html)) | Sequence | Sign-in, ownership by token `sub`, the screening loop, the wallet opening, `/me` |
| 7 | [Clean Architecture inside a service](clean-architecture.svg) ([interactive](clean-architecture.html)) | Architecture | KYC's projects and the direction of their dependencies |

More detailed diagrams: the wallet's lifecycles, domain model and database in [`docs/wallet/diagrams`](../wallet/diagrams)
(listed in the [wallet design](../wallet/README.md#all-diagrams)), and KYC's write path, async jobs and document upload
in [`docs/diagrams`](../diagrams).

## 0. System landscape

![System landscape: every service with its tools and data stores](system-landscape.svg)

A one-picture overview in the style of [dotnet/eShop](https://github.com/dotnet/eShop)'s, top to bottom: the clients
and the edge (gateway with its routes, identity), the services, the Kafka event bus, and two bands for observability and
for the platform (Docker Compose, GitHub Actions, PgBouncer, Kafka Connect with Debezium, k6).

Services never call each other, so the only lines between them go through the Kafka band: each service has one
orange arrow when it publishes and one blue arrow when it consumes, and its card lists the exact topics on each side
(from [docs/events.md](../events.md)). The services that publish (KYC, Wallet, Screening, Payout, Partners) sit above
the band; the ones that only consume (Accounting, Notification, Realtime, Audit, Analytics) sit below it. Realtime
also writes its own compacted `realtime.owners` index. The band lists the ten domain topics, plus the internal ones
(`realtime.owners`, Screening's `screening.cdc.*` change data capture, Kafka Connect's offsets) and the dead letters,
one `<service>.dlq` per consumer group. Each service publishes through an outbox in its own database and consumes
behind an inbox.

Inside each card an icon marks the role of each part (HTTP API, background worker) and a logo marks each data store or
fake partner; the legend at the top explains the icons and the line styles. The gateway routes `/kyc`, `/wallet`,
`/screening`, `/payout`, `/accounting`, `/analytics` and the `/realtime` WebSocket; Partners, Notification and Audit
have no route. Outside the gateway the clients reach only Chabi (sign-in), MinIO (presigned document uploads) and,
in development, the mail sandbox page. Logos are [Simple Icons](https://simpleicons.org) (CC0); DistCache, Debezium,
Loki, PgBouncer, the fake partners and the role icons are drawn glyphs. It is not an Archify diagram:
`system-landscape.gen.js` writes the SVG (`npm install simple-icons`, then
`node system-landscape.gen.js system-landscape.svg`).

## 0b. How work and data flow

![How work and data flow: event map, workflows and data paths](system-flows.svg)

The landscape's companion, in the same style and drawn as clusters. **Event flow** is a metro map: the services,
clustered by domain (onboarding, money movement, engagement, insight), are columns and the ten domain topics are lanes;
a filled mark means the service publishes to the topic, a ring means it consumes from it, and the small labels say which
events a consumer keeps (from [docs/events.md](../events.md)). **Workflows** draws the six core cases of
[docs/wallet/README.md](../wallet/README.md) as step chains. Services never call each other: HTTP (solid) is drawn only
from a client to an API, every hop between services is a Kafka topic (dashed), and a dotted hop stays inside one service
(its own store). The partners are a service like the others: Wallet and Payout reach Partners' card gateway and bank
over the `partners.*` request and result topics. **Data flow inside
the services** shows KYC's event-sourced write path to its projections, its cache-aside read path, and Screening's
search index fed by change data capture. `system-flows.gen.js` writes it with the same drawing kit as the landscape
(`diagram-kit.js`): `node system-flows.gen.js system-flows.svg`.

## 1. System architecture

![System architecture](system-architecture.svg)

- **Kafka is the only link between services.** No service calls another over HTTP, so every flow keeps working while
  one service is down; it catches up from its topic.
- **Each service owns its data**: one PostgreSQL database per service (`kyc`, `wallet`, `screening`, `payout`,
  `partners`, `notification`, `accounting`, and `identity` for Chabi), all reached through PgBouncer in transaction mode. KYC adds EventStoreDB
  (event history), a MongoDB read model behind DistCache or Redis, ClickHouse (verification funnel) and MinIO
  (documents, by presigned URL).
- **One shared Elasticsearch cluster**: KYC.Worker projects customers into `kyc-customers`; Screening.Worker's CDC
  indexer keeps `screening-sanctions` and `screening-checks` in sync with Screening's tables. Debezium (Kafka Connect,
  REST on `127.0.0.1:18084`) reads them over logical replication (`pgoutput`, role and slot `screening_cdc`), connecting
  to PostgreSQL directly, not through PgBouncer.
- **Two services are written in Go**: Audit records every event's envelope in ClickHouse; Analytics turns the
  integration events into business facts and daily aggregates in ClickHouse, with a read API (`:18085`) and a Grafana
  dashboard.
- **Partners** (C#, worker only) fakes the card gateway and the bank: it consumes `partners.card-charge-requests` and
  `partners.bank-payment-requests` and answers on `partners.card-charge-results` and `partners.bank-payment-results`,
  idempotent per key in its own database `partners` ([microservices/Partners](../../microservices/Partners/README.md)).
- **Accounting** (C#) keeps the general ledger: it consumes the money events of `wallet.events`,
  `screening.requests`, `payout.requests` and `payout.results` into balanced, append-only journal entries in its own
  database `accounting`, and reconciles them with the balances Wallet reports and the outcomes Payout reports (read
  API on `127.0.0.1:18087`, [microservices/Accounting](../../microservices/Accounting/README.md)).
- **Edge**: the YARP gateway (`127.0.0.1:18090`) routes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`,
  `/accounting` and `/realtime` (WebSockets) with rate limits, CORS, correlation ids and trace context; the web and
  mobile clients reach KYC, Wallet and Realtime only through it (the message sandbox and Chabi stay direct). Realtime (Go, `127.0.0.1:18086`) pushes the ids and statuses of a user's own KYC and wallet events,
  never names or amounts; it reads `kyc.customers` and `wallet.events` from the end and keeps its customer → owner
  index in the compacted topic `realtime.owners`, with no database.
- **Identity**: Chabi (Go) issues RS512 JWTs; the APIs, Realtime and the gateway verify them locally against Chabi's
  JWKS (overlay `identity`).
- **Observability**: OpenTelemetry to the Collector, then Jaeger, Prometheus and Loki, all in Grafana. With the
  `observability` overlay every service exports (the scripts add `compose.<svc>.observability.yml`).

## 2. Event-driven backbone

![Event-driven backbone](event-backbone.svg)

| Step | Guarantee | On failure |
|---|---|---|
| Command → write DB | ACID, one transaction with the outbox (KYC: an append to its EventStoreDB stream; a publisher then stages the outbox row with its checkpoint in one transaction) | The request fails; nothing is announced |
| Outbox → Kafka | At least once, ordered per aggregate (key = aggregate id) | Retried with backoff; a broker outage only delays events |
| Kafka → consumer | At least once; the inbox and business-state checks make the effect exactly once | Retried, then dead-lettered to `<service>.dlq`; the partition moves on |
| Kafka → Audit, Analytics | At least once; ClickHouse `ReplacingMergeTree` keyed by event id | Malformed messages go to `audit.dlq` / `analytics.dlq` |
| Kafka → Realtime | Best effort: read from the end, no consumer group, no inbox | Nothing is replayed; clients re-read through the API on (re)connect |
| Cross-service flow | Eventually consistent; saga state lives in the orchestrator's database | Compensation (release the hold), never a distributed transaction |

**Outbox vs CDC.** Integration events between services always leave through the outbox, as a versioned contract
([docs/events.md](../events.md)). Change data capture is used inside one service only: Debezium streams Screening's
`sanctions_entries` and `screening_checks` to the internal topics `screening.cdc.sanctions_entries` (compacted) and
`screening.cdc.screening_checks`, and Screening.Worker's `CdcIndexerService` (group `screening-indexer`) writes them to
Elasticsearch: the document id is the row id and the LSN is the external version, so a stale write is refused. A row is
searchable about 1 s after its commit. Before screening a customer the worker checks that the index has caught up with
the table; if it is behind or Elasticsearch is down, the message is retried and then dead-lettered, never wrongly
cleared. The CDC topics are not part of the event contract: Audit and Analytics never read them, and Analytics
deliberately consumes events, not CDC, so it never couples to another service's schema.

## 3. P2P transfer saga (cases 4 and 5)

![P2P transfer saga](transfer-saga.svg)

Wallet orchestrates; the `Transfer` aggregate is the saga state. A hold (not a debit) keeps the money while Screening
decides; capture posts both wallets and two ledger entries in one transaction, and compensation releases the hold.
If Screening has not answered within `Sagas:TransferTimeout` (10 minutes), Wallet.Worker's timeout sweep rejects the
transfer with `screening-timeout` and releases the hold; a late result is then ignored.
Accounting follows along without steering: it posts a journal entry for the hold, the capture or the release.

## 4. Withdrawal saga with an unreliable bank (case 6)

![Withdrawal saga](withdrawal-saga.svg)

Payout's table is its work queue (`FOR UPDATE SKIP LOCKED` claims with leases, no `LISTEN`, so it works through
PgBouncer). Each attempt is a `payout.bank-payment-requested.v1` on `partners.bank-payment-requests`, committed with the
attempt and keyed by the payout id, the bank's idempotency key; Partners' fake bank answers on
`partners.bank-payment-results`. No answer within `BankTimeout` is an unknown outcome, asked again with the same key
rather than failed. Demo beneficiaries: `FAIL-…` is
declined, `FLAKY-…` succeeds on the third attempt, `OK-…` succeeds at once. Accounting posts the hold, then moves the
money to payout clearing and on to the bank when the withdrawal completes, or back to the wallet when it fails.

## 5. Idempotency at three layers

![Idempotency at three layers](idempotency-layers.svg)

The rules and where each service applies them: [docs/idempotency.md](../idempotency.md).

## 6. KYC onboarding (cases 1 and 2)

![KYC onboarding](kyc-onboarding.svg)

Choreography: no service is in charge. The customer belongs to the token's `sub`; `kyc.customer-verified.v1` carries it
as `ownerId`, so Wallet opens the wallet for that user and no one else. Register as **Ivan Sanctioned** to see the
flagged branch.

Screening asks Elasticsearch for up to 25 candidates from the sanctions list (fuzzy, plus an edge-ngram prefix), and
the domain's `SanctionsMatchRule` decides: every listed word must appear, words of six or more letters may have one
typo, and the score must be at least 0.9. The list itself is a table, `sanctions_entries`, managed through the admin API
`/api/sanctions` (`screening:admin`).

## 7. Inside a service: Clean Architecture and DDD

![Clean Architecture inside a service](clean-architecture.svg)

| Concern | How it is done | Why |
|---|---|---|
| **Layers** | `API → Infrastructure → Application → Domain`; the Domain has no package dependencies (a test enforces it) | Business rules stay testable and independent of frameworks |
| **Domain** | One aggregate per consistency boundary guards its invariants and raises a domain event for every change | Validity is decided in one place |
| **CQRS** | [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator) pipeline `Logging → Validation → handler`; commands write through EF Core (KYC: appends to its event stream), queries never touch the write database | Each side is shaped and scaled for its own job |
| **Write store** | PostgreSQL behind PgBouncer; SQL Server as a drop-in alternative for KYC | Transactions and constraints; many short connections stay cheap |
| **Workers** | Each service has a `Worker` host next to its API (same image, another target); scale by replicas up to the partition count | Requests stay fast; background work scales on its own |
| **Read models** | Workers project events into MongoDB, Elasticsearch and ClickHouse from the aggregate's current state | Fast reads; replays and reordering converge |
| **Caching** | Cache-aside on DistCache (a Redis-protocol cache in Go) or Redis; workers invalidate keys | Hot reads skip the database |
| **Async jobs** | A PostgreSQL job queue: `SKIP LOCKED` claims, `LISTEN/NOTIFY` wake-ups, leases, retries, `202 Accepted` + status endpoint | Long work leaves the request path without a second broker |
| **Documents** | MinIO, private bucket, short-lived presigned URLs; only metadata in the database | Large files stay out of the database and the API |
| **Event sourcing** | KYC's customer is event sourced: its EventStoreDB stream `customer-{id}` is the source of truth ([ADR 0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md)) | Full history, optimistic concurrency per stream, read models rebuilt from the stream |

The full story, with the consistency trade-offs: KYC's [architecture guide](../../microservices/KYC/docs/architecture.md)
and [decision records](../../microservices/KYC/docs/adr).
