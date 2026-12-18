# Analytics: low-level design

Service folder: [`microservices/Analytics`](../../../microservices/Analytics/README.md) (Go, own `go.mod`). See also
the wiki page [Analytics Service](../../wiki/Analytics-Service.md).

## 1. Purpose and boundaries

Business analytics for the whole wallet: registrations and verifications, top-up, transfer and withdrawal volumes,
transfer rejection reasons, payout outcomes, attempts and latency, screenings.

- **Owns**: ClickHouse databases `analytics` (facts) and `analytics_daily` (daily aggregates), the read API
  `/api/analytics/*`, and the Grafana dashboard *Wallet business*.
- **Reads**: the payloads of every domain topic, through the event contract ([docs/events.md](../../events.md)) only.
- **Never**: reads another service's database (no CDC), decodes personal fields (`firstName`, `lastName`, `ownerId`,
  `beneficiaryRef`, `bankReference`), updates or deletes a fact, or publishes anything but `analytics.dlq`.
- **Not to be confused with** KYC's own `/api/analytics/*` (ClickHouse database `kyc`), an internal projection of
  KYC's state.

## 2. Project structure

Same Go layout as Audit; dependencies point inward: `cmd → api / infrastructure → application → domain`.

| Package | Contents |
|---|---|
| `cmd/analytics-consumer` | Kafka → facts; runs `Migrate`; health on `:8081` |
| `cmd/analytics-api` | read-only HTTP on `:8080` |
| `internal/domain/facts` | `Envelope`, fact types, `Batch`, validators (`ID`, `OptionalID`, `Money`, `Currency`, `Reason`, `Label`), `ErrInvalidEvent`; standard library only |
| `internal/application` | `contract.go` (wire names and payload structs), `Ingestor` (decode, dedupe, reject), `Queries` (ranges, overview), ports `Store` and `Reader` |
| `internal/api` | handlers, RFC 9457 problems, JWT verification (`auth.go`) |
| `internal/infrastructure/clickhouse` | `facts.sql`, `daily.sql`, store (writer, `Migrate`), reader |
| `internal/infrastructure/kafka` | franz-go consumer and dead-lettering |
| `internal/infrastructure/telemetry`, `internal/config`, `internal/platform` | tracing, environment, logging and servers |
| `internal/testsupport` | Testcontainers ClickHouse (runs the real init script) and Kafka |

## 3. Domain model

Every fact carries an `Envelope` (`EventID` lowercase UUID, `EventName` versioned wire name, `OccurredOn`,
`RecordedOn`, UTC to the millisecond). Fact types in `internal/domain/facts`:

| Type | From | Fields besides the envelope |
|---|---|---|
| `CustomerEvent` | `kyc.customer-*.v1` | customer id, status, document kind |
| `WalletOperation` | `wallet.events` | operation, wallet, customer, operation id, counterparty wallet and customer, amount, currency, reason code |
| `TransferRequest` | `wallet.transfer-screening-requested.v1` | transfer id, sender and recipient wallet and customer, amount, currency |
| `PayoutRequest` | `wallet.payout-requested.v1` | withdrawal id, wallet id, amount, currency |
| `PayoutResult` | `payout.succeeded.v1`, `payout.failed.v1` | payout id, withdrawal id, outcome, attempts, reason code |
| `ScreeningResult` | `screening.{customer,transfer}-{cleared,flagged}.v1` | screening id, subject kind, subject id, outcome, reason code |

Validation (each failure wraps `ErrInvalidEvent`): ids are non-zero UUIDs (optional ids default to the zero UUID);
amounts are positive with an ISO 4217 currency (`^[A-Z]{3}$`); reason codes are kebab-case (`^[a-z0-9][a-z0-9-]{0,63}$`);
labels such as a status or document kind are a single alphanumeric word of at most 32 characters. Free text cannot
slip in, so a name cannot reach a fact. The payload structs in `contract.go` have no fields for personal data, and
`encoding/json` ignores what a struct does not declare.

## 4. Application layer

- **`Ingestor.Ingest(ctx, []Message) (Result, error)`**: per message, builds the envelope (a bad envelope is
  rejected), skips unknown event names (`Known`; not dead-lettered, so a new event or a `v2` never fails the
  consumer), skips a repeated event id within the batch, decodes the payload into the right fact (a contract breach
  is rejected), then appends the whole `facts.Batch` in one `Store.Append`. `Result` reports stored, skipped and
  rejected messages; a store error is returned.
- **`Queries`** (`NewQueries(reader, now)`): `ParseRange` validates `from`/`to` (UTC days, inclusive, default the
  last 30 days, at most 366) and `currency` into a `Filter` (invalid input wraps `ErrInvalidQuery`); `Overview`,
  `Volumes`, `TransferOutcomes`, `KycFunnel`, `Payouts`, `Screenings` read the aggregates through the `Reader` port
  and compute totals and rates (`null` when there is no data).

## 5. API

`analytics-api`, host port `18085` in compose; the gateway routes `/analytics/**`. Read only, JSON, RFC 9457 errors,
amounts in minor units. Reference: [README, API](../../../microservices/Analytics/README.md#api).

| Method | Route | Scope | Answers |
|---|---|---|---|
| GET | `/api/analytics/overview?from=&to=&currency=` | `analytics:read` | headline numbers for the period |
| GET | `/api/analytics/volumes?from=&to=&currency=` | `analytics:read` | daily count and amount per operation and currency, totals |
| GET | `/api/analytics/transfers/outcomes?from=&to=&currency=` | `analytics:read` | by outcome and reason: count, amount, time to decision (avg, p50, p95) |
| GET | `/api/analytics/kyc/funnel?from=&to=` | `analytics:read` | registration cohorts, verified rate, time to decision |
| GET | `/api/analytics/payouts?from=&to=&currency=` | `analytics:read` | by outcome and reason: count, amount, attempts, latency, success rate |
| GET | `/api/analytics/screenings?from=&to=` | `analytics:read` | by subject, outcome and reason |
| GET | `/health/live`, `/health/ready` | anonymous | ready: ClickHouse answers and the consumer has migrated |

Responses: `200`; `400` invalid range or currency; with auth on, `401` no or bad token, `403` token without
`analytics:read`. Auth is off by default and on with `ANALYTICS_AUTH_ENABLED=true` (`compose.analytics.identity.yml`):
RS512 only, JWKS from `{authority}/.well-known/jwks.json` (cached; an unknown `kid` re-reads at most every 30 s),
`iss`, `aud`, `exp`/`nbf` with skew, `token_use` = `access`.

## 6. Messaging

| Direction | Topic | Events used |
|---|---|---|
| Consumes | `kyc.customers` | `kyc.customer-created/updated/verified/rejected/deleted.v1`, `kyc.customer-document-uploaded.v1` |
| Consumes | `wallet.events` | `wallet.opened/topped-up/transfer-completed/transfer-rejected/withdrawal-completed/withdrawal-failed.v1` |
| Consumes | `screening.requests` | `wallet.transfer-screening-requested.v1` |
| Consumes | `screening.results` | `screening.customer-cleared/flagged.v1`, `screening.transfer-cleared/flagged.v1` |
| Consumes | `payout.requests` | `wallet.payout-requested.v1` |
| Consumes | `payout.results` | `payout.succeeded.v1`, `payout.failed.v1` |
| Publishes | `analytics.dlq` | messages with a bad envelope or a payload that breaks the contract, with `dlq-*` headers |

- Consumer group `analytics`; a new group starts from the earliest retained offset (7 days).
- No inbox. Idempotency comes from three layers: in-batch dedupe by event id, `ReplacingMergeTree` facts keyed by
  event id read with `FINAL`, and aggregates that count business ids (so a republish under a new event id still counts
  once).
- Offsets are committed after the facts are stored and rejects dead-lettered. No ordering is assumed: requests and
  outcomes are joined in the refresh queries.

## 7. Persistence

**Facts** (`analytics`, `facts.sql`): `customer_events`, `wallet_operations`, `transfer_requests`, `payout_requests`,
`payout_results`, `screening_results`. Engine `ReplacingMergeTree`, `ORDER BY (event_name, occurred_on, event_id)`,
monthly partitions. Amounts are `Int64` minor units with their currency.

**Aggregates** (`analytics_daily`, `daily.sql`). For each `X` in `daily_volumes`, `daily_transfers`, `daily_kyc`,
`daily_payouts`, `daily_screenings`:

| Object | Kind | What it does |
|---|---|---|
| `daily_X_versions` | table, `ReplacingMergeTree(version)`, `ORDER BY (day, dimensions)` | each refresh appends complete rows for the days it rewrote; `version` = the refresh's start time |
| `daily_X_mv` | refreshable materialized view, `REFRESH EVERY ... SECOND APPEND` | recent: every `ANALYTICS_REFRESH_INTERVAL` (30 s) rewrites the last `ANALYTICS_RECENT_DAYS` (7) days, reading 2 × 7 days of facts with `FINAL`; writes a seed row per day |
| `daily_X_full_mv` | refreshable materialized view, `APPEND` | full: every `ANALYTICS_REBUILD_INTERVAL` (24 h) and on every start rewrites every day from all facts |
| `daily_X` | plain view | per day, only the rows of that day's newest version; what the API and Grafana read |

Durations are stored as `avgState` / `quantilesState(0.5, 0.95)` and merged with `avgMerge` / `quantilesMerge` over
any range of days. A business id belongs to the day of its anchor (request, registration, or first fact).

Why refreshable, not incremental views: an incremental view fires on every insert before `ReplacingMergeTree`
collapses duplicates (double counting) and cannot join a request with its later outcome.

**Least privilege** (`devops/clickhouse/analytics-init.sh`, run by `analytics-init` on every start):

| User | `analytics` | `analytics_daily` | Used by |
|---|---|---|---|
| `analytics_writer` | `CREATE TABLE`, `INSERT`, `SELECT` | `CREATE TABLE`, `CREATE VIEW`, `DROP TABLE`, `DROP VIEW`, `INSERT`, `SELECT` | consumer |
| `analytics_reader` | `SELECT` | `SELECT` | API, Grafana |

The aggregates have their own database because a refreshable view needs `DROP TABLE` there; facts stay append only.

**Migrations**: `Migrate` runs `facts.sql` then `daily.sql` on consumer start: tables `CREATE ... IF NOT EXISTS`,
refreshable views dropped and recreated, reading views `CREATE OR REPLACE`. A changed fact or versions table needs a
new name. Upgrading from the first schema (`daily_X` as an `AggregatingMergeTree` table) drops only derived objects.

## 8. Key sequences

### Ingest

```mermaid
sequenceDiagram
    participant K as Kafka (six topics)
    participant C as analytics-consumer
    participant I as Ingestor
    participant F as ClickHouse analytics (facts)
    participant D as analytics.dlq
    C->>K: PollRecords (batch)
    C->>I: Ingest(messages)
    I->>I: envelope, Known(name)? dedupe, decode payload (no personal fields)
    I->>F: Append (one insert per fact table)
    alt store error
        F-->>I: error
        C->>C: back off, retry until stored
    end
    I-->>C: Result (stored, skipped, rejected)
    C->>D: dead-letter rejects
    C->>K: CommitRecords
```

### Refresh and read

```mermaid
sequenceDiagram
    participant MV as daily_transfers_mv (every 30 s)
    participant F as facts (FINAL)
    participant V as daily_transfers_versions
    participant RV as daily_transfers (view)
    participant A as analytics-api
    participant U as Client or Grafana
    MV->>F: requests and outcomes, last 14 days
    MV->>MV: group by transfer id, anchor day = request day
    MV->>V: APPEND complete rows for the last 7 days, version = refresh start
    U->>A: GET /api/analytics/transfers/outcomes?from=&to=
    A->>RV: SELECT (newest version per day)
    RV->>V: read
    A-->>U: counts, amounts, avg/p50/p95 via avgMerge/quantilesMerge
```

## 9. Background processing

- `analytics-consumer`: the Kafka poll loop and `Migrate` on start.
- ClickHouse: the refreshable materialized views (recent every 30 s, full every 24 h and on start) and background
  merges. No scheduler outside ClickHouse.
- `analytics-api` waits for a healthy consumer (its user cannot create anything).

## 10. Configuration

| Variable | Default |
|---|---|
| `ANALYTICS_CLICKHOUSE_ADDR` | `localhost:19000` |
| `ANALYTICS_CLICKHOUSE_DATABASE` / `_DAILY_DATABASE` | `analytics` / `analytics_daily` |
| `ANALYTICS_CLICKHOUSE_WRITER_USER` / `_PASSWORD` | `analytics_writer` / required (consumer) |
| `ANALYTICS_CLICKHOUSE_READER_USER` / `_PASSWORD` | `analytics_reader` / required (API) |
| `ANALYTICS_REFRESH_INTERVAL` | `30s` (at least 1 s) |
| `ANALYTICS_RECENT_DAYS` | `7` |
| `ANALYTICS_REBUILD_INTERVAL` | `24h` (not shorter than the refresh) |
| `ANALYTICS_KAFKA_BROKERS` | `localhost:29092` |
| `ANALYTICS_KAFKA_TOPICS` | the six domain topics |
| `ANALYTICS_KAFKA_GROUP_ID` / `_CLIENT_ID` | `analytics` / `analytics-consumer` |
| `ANALYTICS_KAFKA_DEAD_LETTER_TOPIC` | `analytics.dlq` |
| `ANALYTICS_KAFKA_BATCH_SIZE` / `_MAX_BACKOFF` | `500` / `30s` |
| `ANALYTICS_HTTP_ADDR` / `ANALYTICS_HEALTH_ADDR` | `:8080` / `:8081` |
| `ANALYTICS_AUTH_ENABLED` | `false`; then `ANALYTICS_AUTH_AUTHORITY`, `ANALYTICS_AUTH_AUDIENCES` required, `ANALYTICS_AUTH_ISSUER` (default: the authority), `ANALYTICS_AUTH_CLOCK_SKEW` (`5s`) |
| `ANALYTICS_LOG_LEVEL` | `info` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset: no tracing |

Compose overlay `analytics` (shares `compose.clickhouse.yml` with `audit`), plus
`compose.analytics.observability.yml` and `compose.analytics.identity.yml`.

## 11. Error handling and resilience

- Store errors: the batch is retried with exponential backoff (up to `ANALYTICS_KAFKA_MAX_BACKOFF`) for as long as it
  takes; nothing is committed meanwhile, so no event is lost.
- Contract breaches (bad envelope, bad UUID, non-positive amount, bad currency, missing or malformed reason code,
  free text in a label): dead-lettered to `analytics.dlq` and committed.
- Unknown event names: skipped, counted, committed.
- Duplicates and republishes under new event ids never change a number (three idempotency layers above).
- A late outcome outside the recent window is left out until the next full rebuild; it is never counted on the wrong
  day.

## 12. Observability

The consumer continues each event's `traceparent` over OTLP; the API traces its requests. Structured logs;
`ANALYTICS_LOG_LEVEL=debug` logs every batch. No custom metrics. With the `analytics` and `observability` overlays,
Grafana provisions the *Analytics* datasource (`analytics_reader`, database `analytics_daily`, plugin
`grafana-clickhouse-datasource`) and the dashboard *Wallet business*
(`devops/observability/grafana/dashboards/wallet-business.json`).

## 13. Testing

```bash
go test ./...                              # unit: contract mapping, personal data dropped, dedupe, rejects, queries, API, auth
go test -tags integration ./internal/...   # Testcontainers ClickHouse + Kafka
```

Integration tests run `analytics-init.sh` in the container, so the real users and grants are tested. They cover the
storyline's aggregates, a redelivery and a republish under new ids that change nothing, the recent window (late
outcome inside and outside it, a re-sent request across its edge, both refreshes agreeing, rows read checked in
`system.query_log`), the upgrade from the first schema (`testdata/daily_first_schema.sql`), the append-only grants,
and the consumer end to end (no name or owner id in any fact, malformed message dead-lettered, unknown one skipped,
offsets committed). CI: `.github/workflows/analytics-ci.yml`.

## 14. Known limitations

- Freshness: aggregates lag the facts by up to the refresh interval (30 s).
- An outcome more than `ANALYTICS_RECENT_DAYS` after its request shows as `pending` until the next full rebuild; a
  copy under a new event id more than 7 days after an original that left the window counts once more until then.
- An outcome whose request was never seen (older than Kafka's 7-day retention at first start) is not counted in
  `daily_transfers` or `daily_payouts`.
- Only what the events carry can be measured; a new dimension needs an additive contract change.
- A changed fact or versions table requires a new table name.
