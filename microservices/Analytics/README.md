# Analytics

Business analytics for the whole digital wallet: how many customers register and get verified, how much money is
topped up, transferred and withdrawn per day, why transfers are rejected, how often the bank pays out and how long it
takes. One ClickHouse store fed by every service, read by a small JSON API and a Grafana dashboard.

Like the [audit trail](../Audit/README.md) it is written in **Go** and joins the system through the event contract
([docs/events.md](../../docs/events.md)) only: no shared library, no access to another service's database.

| | |
|---|---|
| Reads | every domain topic: `kyc.customers`, `screening.requests`, `screening.results`, `wallet.events`, `payout.requests`, `payout.results` and the four `partners.*` request/result topics (group `analytics`; it has no decoder for the partners events yet, so it skips them) |
| Writes | ClickHouse database `analytics` (facts) and `analytics_daily` (aggregates) |
| Publishes | `analytics.dlq`, only for messages that break the contract |
| Processes | `analytics-consumer` (Kafka → ClickHouse), `analytics-api` (read-only HTTP, host port 18085; also the [onboarding check](#onboarding-check), alert `VerifiedCustomersWithoutWallet`) |
| Dashboard | Grafana → *Wallet business* (with the observability overlay) |

## Why events, not CDC

The obvious alternative is change data capture: stream each service's PostgreSQL tables into ClickHouse (Debezium,
ClickHouse's `MaterializedPostgreSQL`). It was rejected:

- **It couples analytics to private schemas.** Every service owns its database and changes it freely (a migration per
  release). With CDC, renaming a Wallet column breaks a dashboard in another team's service. The integration events
  are the published, versioned contract (`<area>.<event>.v<n>`, additive changes only), so they are what another
  service may depend on.
- **Events say what happened; rows say what is.** "A transfer was rejected because the amount was over the limit, six
  seconds after it was requested" is one event plus one request. From tables it is a diff of `transfers.status` over
  time, which CDC only gives you if nothing was compacted.
- **No personal data by construction.** The events carry ids, statuses, amounts, reason codes and times (with the two
  named exceptions below). A table copy would bring names, birth dates, addresses and beneficiary details along.
- **Nothing new to run or to grant.** No replication slot or connector of its own on the shared PostgreSQL (Screening's
  Debezium slot is Screening's internal replication, not a source for analytics), and no second path into the service
  databases (each role can connect only to its own database).

The cost: analytics sees only what the events carry. A number that needs a field no event has (a customer's country,
a wallet's balance history) needs an additive change to the contract, which is the right conversation to have.

## Personal data

Two events carry more than ids, and analytics drops it:

| Event | Field | What analytics does |
|---|---|---|
| `kyc.customer-created.v1`, `kyc.customer-updated.v1` | `firstName`, `lastName` (for Screening) | never decoded |
| `kyc.customer-verified.v1` | `ownerId` (Chabi `sub`, for Wallet) | never decoded |
| `wallet.payout-requested.v1` | `beneficiaryRef` | never decoded |
| `payout.succeeded.v1` | `bankReference` | never decoded |

The payload structs in `internal/application/contract.go` simply have no field for these, and `encoding/json` skips
what a struct does not declare. The fact types in `internal/domain/facts` have no such column either, and free-text
values are refused: a reason code must be a kebab-case word, a status or document kind a single word, so a name
cannot slip in through them (the message is dead-lettered instead). Tests check that a name, owner id, beneficiary
or bank reference sent on the wire is nowhere in a stored fact (unit, and against real ClickHouse).

## How it works

```text
kyc.customers ──┐
screening.*  ───┤                        ┌──────── analytics (facts) ────────┐   refreshable views,    ┌── analytics_daily ──┐
wallet.events ──┼─▶ analytics-consumer ─▶│ customer_events  wallet_operations│── every 30 s, FINAL ──▶ │ daily_volumes       │◀── analytics-api ◀── /api/analytics/*
payout.*     ───┘   (group analytics)    │ transfer_requests payout_requests │   per business id     │ daily_transfers     │◀── Grafana "Wallet business"
                        │                │ payout_results   screening_results│                       │ daily_kyc           │
                        └─ breaks the    └───────────────────────────────────┘                       │ daily_payouts       │
                           contract ──▶ analytics.dlq                                                 │ daily_screenings    │
                                                                                                      └─────────────────────┘
```

1. `analytics-consumer` polls a batch (`ANALYTICS_KAFKA_BATCH_SIZE`) as group `analytics`. A new group starts from the
   earliest retained offset, so it picks up the topics' whole history (7 days).
2. The `Ingestor` use case dispatches on the `event-name` header. A known event becomes one fact; an unknown name (a
   new event, a `v2` not read yet) is skipped, not dead-lettered, because a consumer must not fail on what it does not
   know. A message with a bad envelope (no `event-id`, unversioned name, bad time) or a payload that breaks the
   contract (bad UUID, non-positive amount, currency not ISO 4217, missing reason code) goes to `analytics.dlq` with
   the `dlq-*` headers Mehedi.EventBus uses.
3. The facts go to ClickHouse, one insert per table; then the offsets are committed. A failed insert is retried with
   backoff for as long as it takes (dropping an event would leave a hole in the numbers).
4. ClickHouse itself keeps the aggregates current with **refreshable materialized views**: every
   `ANALYTICS_REFRESH_INTERVAL` (30 s) one per aggregate rewrites the last `ANALYTICS_RECENT_DAYS` (7) days from the
   recent facts, and every `ANALYTICS_REBUILD_INTERVAL` (24 h, and on every start) another rebuilds every day from all
   facts (see [Keeping the aggregates current](#keeping-the-aggregates-current)). The API and Grafana read only the
   aggregates.

### Tables

Facts (`analytics`, `ReplacingMergeTree`, `ORDER BY (event_name, occurred_on, event_id)`, monthly partitions):

| Table | From | Columns besides `event_id`, `event_name`, `occurred_on`, `recorded_on` |
|---|---|---|
| `customer_events` | `kyc.customer-*.v1` | `customer_id`, `status` (created/updated), `document_kind` (document uploaded) |
| `wallet_operations` | `wallet.events` | `operation` (`wallet-opened`, `top-up`, `top-up-declined`, `transfer-completed`, `transfer-rejected`, `withdrawal-completed`, `withdrawal-failed`), `wallet_id`, `customer_id`, `operation_id` (the wallet, top-up, transfer or withdrawal id), `counterparty_wallet_id`, `counterparty_customer_id`, `amount`, `currency`, `reason_code` |
| `transfer_requests` | `wallet.transfer-screening-requested.v1` | `transfer_id`, sender and recipient wallet and customer ids, `amount`, `currency` |
| `payout_requests` | `wallet.payout-requested.v1` | `withdrawal_id`, `wallet_id`, `amount`, `currency` |
| `payout_results` | `payout.succeeded/failed.v1` | `payout_id`, `withdrawal_id`, `outcome`, `attempts`, `reason_code` |
| `screening_results` | `screening.*.v1` | `screening_id`, `subject_kind` (`customer`, `transfer`), `subject_id`, `outcome` (`cleared`, `flagged`), `reason_code` |

Amounts are `Int64` minor units (poisha) with their currency, as on the wire; "none" in a UUID column is the zero UUID.

Aggregates (`analytics_daily`; each is a view `daily_X` over `daily_X_versions`, one row per UTC day and dimensions):

| Table | Per day and | Measures |
|---|---|---|
| `daily_volumes` | operation (`wallet-opened`, `top-up`, `transfer` completed, `withdrawal` completed), currency | count, amount |
| `daily_transfers` | outcome (`completed`, `rejected`, `pending`), reason code, currency; by **request** day (an outcome whose request analytics never saw is not counted here; `daily_volumes` still counts a completed transfer) | count, amount, time to decision (avg and p50/p95 states) |
| `daily_kyc` | registration day (a cohort) | registered, verified, rejected, pending (where each customer stands now: the latest of created/updated, verified, rejected), deleted, time from registration to first decision (states) |
| `daily_payouts` | outcome (`succeeded`, `failed`, `pending`), reason code, currency; by request day (a result without its request is not counted) | count, amount, attempts (sum, max), latency request → result (states) |
| `daily_screenings` | subject, outcome, reason code | count |

Durations are kept as `avgState` / `quantilesState(0.5, 0.95)`, so the API merges any range of days exactly
(`avgMerge`, `quantilesMerge`) instead of averaging daily averages.

### Why refreshable views, not incremental ones

ClickHouse's usual pattern is an incremental materialized view that aggregates each inserted block into an
`AggregatingMergeTree`. Here it would be wrong twice:

- **It would double count.** An incremental view fires on every insert, before `ReplacingMergeTree` collapses
  anything, so a redelivered event is added again. A refresh reads the facts with `FINAL`, so it cannot.
- **It cannot join.** The interesting numbers pair events that arrive at different times: a transfer's request and its
  outcome, a payout's request (amount) and its result (attempts), a customer's registration and decision. An
  incremental view sees only the block being inserted.

The cost is freshness: the aggregates lag the facts by up to the refresh interval.

### Keeping the aggregates current

Recomputing everything every 30 s grows with all history. So each aggregate `X` has two refreshable views that run the
same query with different bounds, appending into one versioned table, and a reading view:

| Object | What it does |
|---|---|
| `daily_X_mv` (recent) | every 30 s: rewrites the days from today − `ANALYTICS_RECENT_DAYS` (7) to today, reading only the facts of the last 2 × 7 days |
| `daily_X_full_mv` (full) | every 24 h and on every start: rewrites every day from all facts |
| `daily_X_versions` | `ReplacingMergeTree(version)`, `ORDER BY (day, dimensions)`: each refresh **appends** complete rows for the days it rewrote, `version` = the refresh's start time; merges keep the newest row per key |
| `daily_X` (a plain view) | what the API and Grafana read: per day, only the rows of that day's newest version |

So a day is always one refresh's complete answer, never a mix: a transfer that was pending and is now completed leaves
the `pending` row behind in an older version, which the view no longer shows. The recent refresh also writes an empty
"seed" row for each day of its window (hidden by the view), so even a day that lost every row gets a new version.

**Bounded work.** The facts are sorted by `(event_name, occurred_on, event_id)` and partitioned by month, so the recent
refresh's `occurred_on >= today − 14 days` prunes partitions and granules: it reads about two weeks of facts however
long the history is. The integration test puts 300,000 facts 60 to 90 days back and checks (`system.query_log`
`read_rows`) that the recent query reads a small fraction of them while the full one reads them all.

**Exactly once, still.** Both refreshes count business ids, from facts read with `FINAL`, exactly as before. A business
id belongs to the day of its **anchor**: the request (transfers, payouts), the registration (KYC cohort), its first
fact (volumes, screenings). An id whose anchor is not among the facts a refresh reads is left out, never moved:

- **A late outcome inside the window** (a transfer requested on day D completed on D + 2): D is rewritten by the next
  recent refresh, with the outcome and the time to decision.
- **A late outcome outside the window** (completed 10 days after its request, a customer verified a month after
  registering): the recent refresh cannot see the request, so it leaves the outcome out (it is not counted on its own
  day); day D still shows `pending` until the next full rebuild rewrites it.
- **A copy under a new event id** (a re-sent request, a replayed outbox row) a little later than the original: the
  recent refresh reads 7 days more than it writes, so the copy still collapses into the original's id and day. A copy
  more than 7 days after an original that has left the window would count once more on its own day until the next full
  rebuild.
- An outcome whose request analytics never saw (only at the very start, a request older than Kafka's 7-day retention)
  is not counted in `daily_transfers` or `daily_payouts` by either refresh, so the two always agree.

Durations stay `avgState` / `quantilesState`, so any day range still merges exactly.

**Alternatives considered.**

- *Incremental views into an `AggregatingMergeTree` with `uniqExact`/`argMax` states.* Idempotent aggregates
  (`uniqExact` of ids, `min`, `argMax`) would survive redeliveries, but a sum of amounts or a duration needs each id
  once, an outcome must move a transfer from `pending` to `completed` (states cannot be retracted), and the request and
  outcome arrive in different inserts. Rejected for the same reasons as before.
- *Replacing whole partitions per day* (`REPLACE PARTITION` from a staging table): exact and cheap, but it needs a
  scheduler outside ClickHouse and `ALTER` rights, and a refreshable view cannot do it. The versions table gets the same
  "a day is replaced as a whole" effect with `INSERT` only.
- *A per-business-id state table* so late outcomes always find their anchor: exact for any lateness, but it is another
  table growing with all history and every refresh has to look ids up in it. The daily full rebuild is simpler, and
  the window covers realistic lateness (transfers decide in seconds, payouts in minutes to hours).

Choosing the numbers: `ANALYTICS_RECENT_DAYS` should exceed the longest normal gap between a request and its outcome
(and is the lag for the rest until the next rebuild); the full rebuild costs what the old 30-second refresh cost, once a
day.

### Idempotency

Delivery is at least once (outbox relays, rebalances, a crash before the offset commit). See
[docs/idempotency.md](../../docs/idempotency.md). Three layers make sure nothing is counted twice:

1. **Within a batch**, a repeated `event-id` is skipped.
2. **The facts** are `ReplacingMergeTree` sorted by `(event_name, occurred_on, event_id)`. A redelivery has the same
   headers, so the same key, and collapses into one row; the views read with `FINAL`, so they never see the copy, even
   before parts merge.
3. **The aggregates count business ids, not events.** Each view first groups by the transfer, withdrawal, customer,
   screening or operation id (`top-up` id, wallet id for an opening). So the same fact published again under a *new*
   event id (a re-sent screening request, a replayed outbox row) still counts once. This is the "idempotent on
   business state" rule of the other services, applied to analytics.

With the ha overlay a fourth layer works on insert: each insert carries `insert_deduplication_token` = a hash of its
table and event ids, so the retry of a batch that did reach ClickHouse (the consumer retries with a new
`recorded_on`) is dropped whole by the `ReplicatedReplacingMergeTree` instead of adding copies for `FINAL` to hide.

The integration tests insert the same batch twice and then again under new event ids, and the numbers do not move.
They run once on a plain server and once on `Replicated` databases (one replica with an embedded Keeper), where they
also check the engines and that a retried insert adds no rows.

### Replicated (the ha overlay)

`analytics-init` creates `analytics`, `analytics_daily` (and KYC's `kyc`) with the `Replicated` engine on both
replicas (`CLICKHOUSE_REPLICATED=true`). `Migrate` reads each database's engine and creates `ReplicatedReplacingMergeTree`
tables in a `Replicated` one (default Keeper path), the plain engines elsewhere; every statement, the dropped and
recreated refreshable views included, reaches the other replica through the database's DDL log. In a `Replicated`
database ClickHouse runs each refresh on one replica at a time, appending to a replicated versions table, so both
replicas answer the same aggregates. `ANALYTICS_CLICKHOUSE_ADDR` takes a comma-separated list of replicas
(`clickhouse:9000,clickhouse-2:9000`; round robin, a replica that does not answer is skipped). A replica that was
down answers from its own copy while it catches up (`ClickHouseReplicationDelayHigh` if that takes long).

### Least privilege

`devops/clickhouse/analytics-init.sh` (the `analytics-init` one-shot container, every start) creates the two databases
and two users:

| User | `analytics` (facts) | `analytics_daily` (aggregates) | Used by |
|---|---|---|---|
| `analytics_writer` | `CREATE TABLE`, `INSERT`, `SELECT` | `CREATE TABLE`, `CREATE VIEW`, `DROP TABLE`, `DROP VIEW`, `INSERT`, `SELECT` | analytics-consumer |
| `analytics_reader` | `SELECT` | `SELECT` | analytics-api, Grafana |

A refreshable view swaps its result in through a temporary table, which ClickHouse only allows with `DROP TABLE` on the
view's database (it refuses a partial revoke). That is why the aggregates have a database of their own: there the
writer may drop (they are rebuilt from the facts on the next refresh), while the facts stay append only. Neither user
can `ALTER`, `DELETE`, `TRUNCATE` or `DROP` a fact; the tests try. Neither can touch `audit` or KYC's `kyc` database.
Passwords come from `ANALYTICS_CLICKHOUSE_WRITER_PASSWORD` / `ANALYTICS_CLICKHOUSE_READER_PASSWORD` in `devops/.env`.

### Migrations

The consumer runs `Migrate` on start (`facts.sql`, then `daily.sql`): tables `CREATE ... IF NOT EXISTS`, refreshable
views dropped and recreated (so a changed query takes effect on deploy and the full rebuild runs at once), reading views
`CREATE OR REPLACE`. A changed fact or versions table needs a new name (`..._v2`), the way Audit moved to
`audit_events_v2`. The API's user cannot create anything, so `analytics-api` waits for a healthy consumer.

Upgrading from the first schema (where `daily_X` was an `AggregatingMergeTree` filled by a refreshable `daily_X_mv`
that recomputed everything): `Migrate` finds `daily_X` is still a table (`system.tables`), drops it and its old view,
and creates the new objects; the first full rebuild fills them from the facts within seconds. Only derived data is
dropped (the writer can drop in `analytics_daily` only); the facts are never touched. The integration test builds the
first schema (`testdata/daily_first_schema.sql`), upgrades twice and checks the facts and the numbers.

## API

Read only, JSON, errors are RFC 9457 problem details. `from` and `to` are UTC days (`YYYY-MM-DD`), both inclusive;
the default is the last 30 days and the longest range 366 days. `currency` (optional) filters money figures. Amounts
are minor units. A duration or rate with no data is `null`.

| Endpoint | Answers |
|---|---|
| `GET /api/analytics/overview?from=&to=&currency=` | customers registered/verified/rejected/pending, wallets opened, top-ups, transfers completed and rejected, withdrawals completed (count and amount per currency), payouts succeeded/failed/pending and success rate |
| `GET /api/analytics/volumes?from=&to=&currency=` | daily count and amount per operation and currency, plus totals |
| `GET /api/analytics/transfers/outcomes?from=&to=&currency=` | transfers by outcome and reason code: count, amount, time to decision (avg, p50, p95 seconds) |
| `GET /api/analytics/kyc/funnel?from=&to=` | registration cohorts per day and in total, verified rate, time to decision |
| `GET /api/analytics/payouts?from=&to=&currency=` | payouts by outcome and reason: count, amount, average and max attempts, latency; success rate |
| `GET /api/analytics/screenings?from=&to=` | screenings by subject, outcome and reason code |
| `GET /health/live`, `GET /health/ready` | ready = ClickHouse answers and the consumer has migrated |

```bash
curl -s 'http://localhost:18085/api/analytics/overview?from=2026-12-01&to=2026-12-17'
```

```json
{
  "period": { "from": "2026-12-01", "to": "2026-12-17" },
  "customers": { "registered": 86, "verified": 79, "rejected": 7, "pending": 0 },
  "walletsOpened": 79,
  "topUps": [ { "currency": "BDT", "count": 26, "amount": 101540005 } ],
  "transfersCompleted": [ { "currency": "BDT", "count": 11, "amount": 1790000 } ],
  "transfersRejected": [ { "currency": "BDT", "count": 7, "amount": 35000007 } ],
  "withdrawalsCompleted": [ { "currency": "BDT", "count": 14, "amount": 1400000 } ],
  "payouts": { "succeeded": 14, "failed": 7, "pending": 0, "successRate": 0.6667 }
}
```

### Auth

Off by default, like every API in the stack outside the `identity` overlay. With `ANALYTICS_AUTH_ENABLED=true` (the
`identity` overlay sets it through `compose.analytics.identity.yml`) every `/api/analytics/*` request needs a Chabi
access token with the permission **`analytics:read`** (granted to the `operator` role by `identity-init`); the health
endpoints stay open. Verification follows the .NET APIs ([docs/identity.md](../../docs/identity.md)): RS512 only, keys
from `{authority}/.well-known/jwks.json` (cached; an unknown `kid` re-reads them at most every 30 s), `iss`, `aud`,
`exp`/`nbf` with a 5 s skew, `token_use` = `access`. No token or a bad one is `401`; a token without the permission is
`403`. The audit API, by contrast, has no auth yet.

## Grafana

With the `analytics` and `observability` overlays, Grafana installs the `grafana-clickhouse-datasource` plugin
(`GF_PLUGINS_PREINSTALL_SYNC`, kept in volume `kyc-grafana-data`) and provisions the datasource *Analytics*
(`analytics_reader`, database `analytics_daily`) and the dashboard **Wallet business**
(`devops/observability/grafana/dashboards/wallet-business.json`): headline stats (registrations, verified rate,
wallets, top-up volume, transfer rejection rate, payout success rate), daily volume and counts, transfer outcomes,
screenings, the KYC funnel by registration day and payouts with attempts and latency. Open
<http://localhost:13000/d/wallet-business>.

## Onboarding check

Case 1 has two halves in two services: KYC verifies the customer (`kyc.customer-verified.v1`) and Wallet.Worker opens
the wallet (`wallet.opened.v1`). Neither can see the gap between them. Wallet records the verified customer and opens
the wallet in one transaction, so its database never holds a verified customer without a wallet, and a verification
that never reached it (KYC's outbox stuck, wallet-worker down or behind, the event dead-lettered to `wallet.dlq`) is not
in its database at all; KYC knows nothing of wallets. This service reads both events from the contract, so it is the
one place the gap can be computed truthfully.

`analytics-api` checks every `ANALYTICS_ONBOARDING_INTERVAL` (30 s): customers whose first `kyc.customer-verified.v1`
is older than `ANALYTICS_ONBOARDING_STUCK_AFTER` (15 min) with no `wallet.opened.v1` for their customer id, both fact
tables read with `FINAL` (a redelivery counts once; a customer verified again after a change of details counts from
the first verification; a wallet opened at any time closes it). It reports on meter `Analytics`, over OTLP (only when
`OTEL_EXPORTER_OTLP_ENDPOINT` is set, i.e. with the observability overlay):

| Instrument | Prometheus | Meaning |
|---|---|---|
| `analytics.onboarding.verified_without_wallet.count` | `analytics_onboarding_verified_without_wallet_count` | verified longer ago than the threshold, no wallet |
| `analytics.onboarding.verified_without_wallet.oldest.age` (s) | `..._oldest_age_seconds` | how long the longest-waiting one has been verified |
| `analytics.onboarding.verified_without_wallet.threshold` (s) | `..._threshold_seconds` | `ANALYTICS_ONBOARDING_STUCK_AFTER` |

A check older than five intervals is not reported (the series go stale instead of repeating it). The Prometheus alert
`VerifiedCustomersWithoutWallet` (`devops/observability/alerts/analytics.rules.yml`, promtool tests in
`analytics.rules.test.yml`) fires when the count stays above zero for 5 minutes.

The limits, stated plainly: the answer is exact for what analytics has ingested. If `analytics-consumer` is behind on
`wallet.events` by more than the threshold but not on `kyc.customers`, it reports a gap that is not there (look at
`analytics.dlq` and the consumer's logs first); with Wallet not deployed, every verified customer is reported, which is
true. Rejected alternatives: Kafka consumer-group lag of `wallet` on `kyc.customers` (the stack has no lag exporter,
and lag says "behind", not "this customer has no wallet"); `wallet.dlq` (no metric, and it mixes every event Wallet
consumes); comparing KYC's verified count with Wallet's wallet count (deleted and re-pending customers make the
numbers differ without a missing wallet).

List them (as `analytics_reader`):

```sql
SELECT customer_id, min(occurred_on) AS verified_on
FROM analytics.customer_events FINAL
WHERE event_name = 'kyc.customer-verified.v1'
GROUP BY customer_id
HAVING verified_on <= now() - INTERVAL 15 MINUTE
   AND customer_id NOT IN (SELECT customer_id FROM analytics.wallet_operations FINAL WHERE operation = 'wallet-opened')
ORDER BY verified_on;
```

## Analytics here and in KYC

KYC has analytics of its own (`/api/analytics/*` on the KYC API, ClickHouse database `kyc`, overlay `analytics`). They
are different things and both stay:

| | KYC analytics | Analytics service |
|---|---|---|
| Scope | one service: customers only | the whole wallet: KYC, Screening, Wallet, Payout |
| Fed by | KYC.Worker's projection of KYC's **own state** (it reloads the customer) | the **integration events** on Kafka |
| Can use | internal attributes that never leave KYC (country, age band) | only what the contract publishes |
| Owner | KYC (an internal read model, like its MongoDB and Elasticsearch projections) | the analytics service |

KYC's is an internal projection: it may use fields no other service may see, and it answers KYC's back office. This
service answers cross-service questions from the public contract.

## Layout

```text
cmd/analytics-consumer     Kafka → facts; migrates; health on :8081
cmd/analytics-api          read-only HTTP on :8080
internal/domain/facts      fact types and validation (standard library only)
internal/application       Ingestor (contract decoding, dedupe, reject), Queries (ranges, overview), OnboardingMonitor, ports
internal/infrastructure    clickhouse (facts.sql, daily.sql, store, reader), kafka (franz-go consumer, DLQ), telemetry
internal/api               handlers, problem details, JWT verification
internal/testsupport       Testcontainers ClickHouse (runs the real init script) and Kafka
```

## Configuration

| Variable | Default | |
|---|---|---|
| `ANALYTICS_CLICKHOUSE_ADDR` | `localhost:19000` | native protocol; a comma-separated list of replicas with ha |
| `ANALYTICS_CLICKHOUSE_DATABASE` / `_DAILY_DATABASE` | `analytics` / `analytics_daily` | |
| `ANALYTICS_CLICKHOUSE_WRITER_USER` / `_PASSWORD` | `analytics_writer` / required | consumer |
| `ANALYTICS_CLICKHOUSE_READER_USER` / `_PASSWORD` | `analytics_reader` / required | API |
| `ANALYTICS_REFRESH_INTERVAL` | `30s` | how often the recent refresh rewrites the last days (consumer; at least 1s) |
| `ANALYTICS_RECENT_DAYS` | `7` | days before today the recent refresh rewrites; it reads twice as many days of facts |
| `ANALYTICS_REBUILD_INTERVAL` | `24h` | how often the full rebuild recomputes every day (also on every start; not shorter than the refresh) |
| `ANALYTICS_KAFKA_BROKERS` | `localhost:29092` | |
| `ANALYTICS_KAFKA_TOPICS` | the ten domain topics | |
| `ANALYTICS_KAFKA_GROUP_ID` / `_CLIENT_ID` | `analytics` / `analytics-consumer` | |
| `ANALYTICS_KAFKA_DEAD_LETTER_TOPIC` | `analytics.dlq` | |
| `ANALYTICS_KAFKA_BATCH_SIZE` / `_MAX_BACKOFF` | `500` / `30s` | |
| `ANALYTICS_HTTP_ADDR` / `ANALYTICS_HEALTH_ADDR` | `:8080` / `:8081` | |
| `ANALYTICS_AUTH_ENABLED` | `false` | then `ANALYTICS_AUTH_AUTHORITY`, `ANALYTICS_AUTH_AUDIENCES` (comma separated) are required; `ANALYTICS_AUTH_ISSUER` defaults to the authority; `ANALYTICS_AUTH_CLOCK_SKEW` `5s` |
| `ANALYTICS_ONBOARDING_MONITOR` | `true` | the API's [onboarding check](#onboarding-check) |
| `ANALYTICS_ONBOARDING_INTERVAL` / `_STUCK_AFTER` | `30s` / `15m` | how often it checks; how long a verified customer may wait for a wallet |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset | traces (the consumer continues each event's `traceparent`); the API's onboarding gauges |
| `ANALYTICS_LOG_LEVEL` | `info` | `debug` logs every batch |

## Running

```bash
devops/scripts/up.sh all                         # or: up.sh postgres wallet screening payout notification analytics
curl -s http://localhost:18085/api/analytics/overview
devops/scripts/up.sh all -- logs -f analytics-consumer
```

## Testing

From `microservices/Analytics`:

```bash
go test ./...                                   # unit: contract mapping, personal data dropped, dedupe, rejects, queries, API, auth
go test -tags integration ./internal/...        # Testcontainers ClickHouse + Kafka (needs Docker)
```

The integration tests run `devops/clickhouse/analytics-init.sh` in the container, so the real users and grants are
tested: the storyline's aggregates (volumes, transfer outcomes with decision times, KYC funnel, payouts with attempts
and latency, screenings), a redelivery and a republish under new ids that change nothing, the recent window (a late outcome inside it, one
outside it that only the full rebuild counts, a re-sent request across its edge, the two refreshes agreeing, and the
rows a recent refresh reads), the upgrade from the first schema, the append-only grants, and
the consumer end to end (no name or owner id in any fact, the duplicate counted once, the malformed message
dead-lettered and the unknown one skipped, offsets committed). CI: `.github/workflows/analytics-ci.yml`.
