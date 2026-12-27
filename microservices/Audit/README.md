# Audit trail

An append-only record of every integration event on the bus. It answers "what happened to customer X, and when?"
across all services, without holding anyone's personal data.

It is the one service in this repository written in **Go**, and it stores to **ClickHouse**. It shows that a service
joins the system through the event contract (topic, key and headers), not through a shared library or language.

| | |
|---|---|
| Reads | every domain topic in compose: `kyc.customers`, `screening.requests`, `screening.results`, `wallet.events`, `wallet.transfer-legs`, `payout.requests`, `payout.results` and the four `partners.*` topics (`AUDIT_KAFKA_TOPICS`; the binary's default is `kyc.customers` only) |
| Writes | ClickHouse database `audit`, table `audit_events_v2` (version 1, `audit_events`, is copied in once; see [Upgrading](#upgrading-from-audit_events)) |
| Publishes | `audit.dlq`, only for messages that can never be audited |
| Processes | `audit-consumer` (Kafka → ClickHouse), `audit-api` (read-only HTTP) |

## What it stores

One row per event, built from the **message envelope only**: the Kafka key and the `event-id`, `event-name`,
`occurred-on` and `traceparent` headers that every service already sends. The consumer never reads the payload.
KYC's `customer-created` and `customer-updated` events carry the customer's name for Screening, and the audit trail
still holds none of it.

| Column | From | Example |
|---|---|---|
| `event_id` | `event-id` header | `3f2504e0-4f89-41d3-9a0c-0305e82c3301` |
| `event_name` | `event-name` header | `kyc.customer-verified.v1` |
| `source` | event name up to the first dot | `kyc` |
| `subject_id` | message key | the customer id |
| `occurred_on` | `occurred-on` header (UTC, ms) | `2026-12-16 09:30:00.123` |
| `recorded_on` | consumer clock when **first** stored | |
| `topic`, `kafka_partition`, `kafka_offset` | where it was first read | `kyc.customers`, `0`, `41` |
| `trace_id` | `traceparent` header | links to the trace in Jaeger |

## How it works

```
KYC API ──outbox──▶ kyc.customers ──▶ audit-consumer ──batch insert──▶ ClickHouse audit.audit_events_v2 ◀── audit-api ◀── GET /api/audit
                                          │
                                          └─ malformed message ──▶ audit.dlq
```

1. `audit-consumer` polls a batch (up to `AUDIT_KAFKA_BATCH_SIZE`) as consumer group `audit-trail`. A new group starts
   from the earliest retained offset, so it audits the topic's whole history.
2. The `Recorder` use case turns each message into an `audit.Entry`. The domain checks the event id is a UUID, the name
   is a versioned wire name (`source.event-name.v1`) and the time is present.
3. Valid entries go to ClickHouse in **one batch insert**. Messages that can never be valid go to `audit.dlq`, with the
   same `dlq-*` headers Mehedi.EventBus uses.
4. Only then are the offsets committed.

### Delivery and idempotency

Delivery is **at least once**. The outbox may publish an event twice (two offsets, same `event-id`), and a crash
between the insert and the offset commit redelivers a whole batch. ClickHouse has no transactions to pair with an
inbox table, so idempotency comes from the table itself. The event id is the idempotency key; a reader never sees an
event twice.

- `audit_events_v2` is a `ReplacingMergeTree` sorted by `(source, occurred_on, event_id)`. A redelivery carries the
  same headers (the outbox stores them with the event), so it has the same three values and collapses into one row.
  Keeping `source` and `occurred_on` in front keeps the key useful for the time-range and subject queries; dedup
  happens within a monthly partition, and both copies always land in the same one because `occurred_on` is in the key.
- **The first recording wins.** The version column `first_recorded_rank` is computed on insert from `recorded_on` and
  falls as it rises, and `ReplacingMergeTree` keeps the highest version. So `recorded_on` and the Kafka position of an
  entry stay those of its first delivery, however often it is redelivered. (Version 1 had no version column: the last
  inserted row won, so a redelivery silently moved `recorded_on`.)
- **Every read uses `FINAL`** (`GET /api/audit` and `GET /api/audit/{eventId}`), so duplicates are invisible even
  before ClickHouse merges the parts in the background. Paging stays stable because the cursor is the sorting key.
  `FINAL` costs a merge at read time over the granules the filters select. That is cheap here: rows are small, the
  `occurred_on` range and the primary key prune most parts, and duplicates are rare, so background merges keep the
  number of parts low. It is the price of exact answers; `argMax`/`GROUP BY` would have to aggregate every matching
  row before `ORDER BY … LIMIT`, which costs more for the unfiltered "newest first" listing.
- **A retried batch is dropped on insert** with the ha overlay. The consumer retries a failed store call with the same
  events (and a new `recorded_on`); each insert carries `insert_deduplication_token` = a hash of its event ids, which a
  `ReplicatedReplacingMergeTree` remembers (`replicated_deduplication_window`), so the retry of an insert that did
  reach the server adds nothing. A single server's `ReplacingMergeTree` keeps no such window: there `FINAL` alone
  hides the copy, as above.

#### Replicated (the ha overlay)

`audit-init` creates `audit` with the `Replicated` engine on both replicas (`CLICKHOUSE_REPLICATED=true`), and
`Migrate` reads the database engine: in a `Replicated` database it creates `ReplicatedReplacingMergeTree` /
`ReplicatedMergeTree` (default Keeper path), elsewhere the plain engines. `AUDIT_CLICKHOUSE_ADDR` takes a comma-separated
list of replicas (`clickhouse:9000,clickhouse-2:9000`): connections go round robin and skip a replica that does not
answer, so one stopped replica costs a retried batch at most. See devops/README.md, "High availability".
- The consumer also drops duplicates within one batch (keeping the first), so one insert never carries two.
- `GET /api/audit/{eventId}` orders by `recorded_on` before `LIMIT 1`, so even a publisher that reused an event id for
  a different time or name (a contract breach, kept visible on purpose: the audit trail does not hide conflicting
  claims) gets a deterministic answer.

Rejected alternatives: `insert_deduplication_token` per batch only catches a byte-identical retry of the same insert
(a redelivered batch is rarely the same batch, `recorded_on` differs, and non-replicated tables need
`non_replicated_deduplication_window`), and it misses an event the outbox published twice. A lookup of the batch's ids
before each insert costs a query per batch and still races with a rebalance; the table already gives the guarantee.

### Messages without an `event-id`

Without an event id there is no idempotency key, so the message is **dead-lettered**, never stored. Synthesizing one
(for example from topic, partition and offset) would dedupe only a re-read of the same offset, not a second publish,
and would let a contract breach pass unnoticed. The same holds for an id that is not a UUID (or is the zero UUID).
Ids are compared lowercased and trimmed, as the column stores them. Dead-lettering is itself at least once: a crash
between the dead-letter publish and the commit sends the message to `audit.dlq` again, with the same
`dlq-source-position`, which identifies it.

### Failures

- **ClickHouse down:** the batch is retried with exponential backoff (up to `AUDIT_KAFKA_MAX_BACKOFF`) **for as long as it
  takes**. Nothing is committed meanwhile. Skipping an event would leave a hole in an audit trail, so waiting is the
  right trade.
- **Malformed message** (no event id, unversioned name, bad time): dead-lettered once to `audit.dlq` and committed.
- **Broken `traceparent`:** stored without a trace id. Tracing is no reason to lose an audit entry.

### Append only

The services cannot change history: [`devops/clickhouse/audit-init.sh`](../../devops/clickhouse/audit-init.sh) creates
two users, and neither can `ALTER`, `DELETE`, `UPDATE`, `TRUNCATE` or `DROP`.

| User | Grants | Used by |
|---|---|---|
| `audit_writer` | `CREATE TABLE`, `INSERT`, `SELECT` on `audit.*` | `audit-consumer` (creates the tables and runs the copy at startup) |
| `audit_reader` | `SELECT` on `audit.*` | `audit-api` |

An integration test runs that script and checks each forbidden statement is refused.

### Upgrading from `audit_events`

Deployments before the first-recording-wins change have the version 1 table `audit_events` (`ReplacingMergeTree`
without a version). ClickHouse cannot add a version column to the engine in place, and the services may not `ALTER`
or `DROP`, so the change is a new table:

1. Stop the old consumer (recreating the container does: `devops/scripts/up.sh … audit` after pulling). A row it
   writes to `audit_events` after the copy would not reach the new table.
2. The new consumer's `Migrate` creates `audit_events_v2` and `audit_schema_migrations`, copies every row of
   `audit_events` (`INSERT … SELECT`, server side) and records `0002-copy-audit_events-into-audit_events_v2`. Rows
   that were duplicated in version 1 collapse to their first recording. A crash before the record just copies again,
   which is harmless for the same reason.
3. Consumer offsets are untouched: it carries on where the old one stopped.
4. `audit_events` stays, unread. An administrator may drop it once satisfied (`DROP TABLE audit.audit_events` as the
   ClickHouse admin user); the services cannot.

The old API keeps reading `audit_events` until it is replaced; the new API reports not-ready until `audit_events_v2`
exists.

### Tracing

The consumer continues the trace from each message's `traceparent` (span `process <event-name>`, kind consumer). With
the observability overlay, Jaeger shows a KYC request, the outbox publish, the KYC worker's projection and the audit
write in one trace. `audit-api` traces its HTTP requests.

## API

Read only, on port 8080 in the container (`http://localhost:8090` in compose). Errors are RFC 9457 problem details.
Every result is deduplicated by event id (see [Delivery and idempotency](#delivery-and-idempotency)).

| Request | Returns |
|---|---|
| `GET /api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=` | One page, newest first. All filters optional. `from` is inclusive and `to` exclusive (RFC 3339). `limit` is 1–500 (default 50). Pass `nextCursor` back as `cursor` for the next page. |
| `GET /api/audit/{eventId}` | One entry, or `404` |
| `GET /health/live`, `GET /health/ready` | `200`; ready means ClickHouse answers and `audit_events_v2` exists |

```bash
curl "http://localhost:8090/api/audit?subjectId=<customer id>"
```

```json
{
  "items": [
    {
      "eventId": "9b0c…", "eventName": "kyc.customer-verified.v1", "source": "kyc",
      "subjectId": "6b1d…", "occurredOn": "2026-12-16T09:31:02.417Z", "recordedOn": "2026-12-16T09:31:02.903Z",
      "topic": "kyc.customers", "partition": 0, "offset": 42, "traceId": "4bf92f35…"
    }
  ],
  "nextCursor": "MTc2NTg3…"
}
```

Paging is by cursor on `(occurred_on, event_id)`, so new events arriving while a client pages never shift or repeat rows.

## Layout

The layers match KYC's, in Go idiom. Dependencies point inward: `cmd → api / infrastructure → application → domain`.

```
cmd/audit-consumer        composition root: config, ClickHouse, Kafka, health endpoint
cmd/audit-api             composition root: config, ClickHouse, HTTP
internal/domain/audit     Entry: validation, no dependencies beyond the standard library
internal/application      Recorder (messages → entries) and Queries (search, get); the Store port
internal/api              HTTP handlers
internal/infrastructure   clickhouse (store + schema.sql), kafka (franz-go consumer, dead-lettering), telemetry
internal/config           environment variables
```

## Configuration

Environment variables. Passwords have no default: the process refuses to start without one.

| Variable | Default | Used by |
|---|---|---|
| `AUDIT_KAFKA_BROKERS` | `localhost:29092` | consumer |
| `AUDIT_KAFKA_TOPICS` | `kyc.customers` | consumer (comma-separated) |
| `AUDIT_KAFKA_GROUP_ID` | `audit-trail` | consumer |
| `AUDIT_KAFKA_DEAD_LETTER_TOPIC` | `audit.dlq` | consumer (created at startup if missing) |
| `AUDIT_KAFKA_BATCH_SIZE` | `500` | consumer |
| `AUDIT_KAFKA_MAX_BACKOFF` | `30s` | consumer |
| `AUDIT_HEALTH_ADDR` | `:8081` | consumer |
| `AUDIT_HTTP_ADDR` | `:8080` | API |
| `AUDIT_CLICKHOUSE_ADDR` | `localhost:19000` | both (native protocol; a comma-separated list of replicas with ha) |
| `AUDIT_CLICKHOUSE_DATABASE` | `audit` | both |
| `AUDIT_CLICKHOUSE_WRITER_USER` / `_PASSWORD` | `audit_writer` / **required** | consumer |
| `AUDIT_CLICKHOUSE_READER_USER` / `_PASSWORD` | `audit_reader` / **required** | API |
| `AUDIT_LOG_LEVEL` | `info` | both (`debug` for per-batch logs) |
| `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME`, … | unset: no tracing | both |

## Running

With the rest of the stack, from the repository root (the `audit` overlay adds ClickHouse, `audit-init`, the consumer
and the API; `all` includes it):

```bash
cp devops/.env.example devops/.env           # then replace the CHANGE_ME values
devops/scripts/up.sh postgres audit          # KYC API on :8080, audit API on :8090
curl -s -X POST localhost:8080/api/customers -H 'Content-Type: application/json' -d '{…}'
curl -s "localhost:8090/api/audit?source=kyc"
```

On its own (Go 1.26+), against the compose ClickHouse and Kafka:

```bash
cd microservices/Audit
AUDIT_CLICKHOUSE_WRITER_PASSWORD=… go run ./cmd/audit-consumer
AUDIT_CLICKHOUSE_READER_PASSWORD=… AUDIT_HTTP_ADDR=:8090 go run ./cmd/audit-api
```

## Testing

```bash
go test ./...                                   # unit: domain, use cases, HTTP handlers, Kafka mapping
go test -tags integration ./internal/...        # Testcontainers: ClickHouse 25.8 and Kafka (needs Docker)
```

The integration tests cover the store (round trip, a redelivery stored once with the first recording kept, the
version 1 table copied once, filters and cursor paging, the append-only grants) and the consumer end to end: a duplicate delivery stored once, a malformed message
dead-lettered with its headers, and offsets committed so a restart adds nothing.

## Decisions

- **Envelope, not payload.** An audit trail lives for years and is read widely, so it is the worst place for personal
  data. The envelope already answers who, what and when. The full payload stays in the owning service (for KYC, the
  EventStoreDB stream `customer-{id}`).
- **ClickHouse.** The trail is append-only, write-heavy and queried by time range and subject. That is ClickHouse's
  sweet spot, and the stack already runs it for KYC analytics (separate database and users).
- **Idempotency in the table, not an inbox.** ClickHouse cannot commit an inbox row and the entry atomically.
  `ReplacingMergeTree` with a first-recording version, plus `FINAL` on every read, gives the same effect: one visible
  row per event id, and it is the first one.
- **Retry forever on store errors, dead-letter only invalid messages.** A transient outage must not cost entries. A
  message without an event id can never be stored, so retrying it would block the partition forever.
- **Go.** The rest of the system is .NET. The audit trail depends only on the wire contract (topic, key and the
  `event-*` headers), which shows the contract is the real boundary.
