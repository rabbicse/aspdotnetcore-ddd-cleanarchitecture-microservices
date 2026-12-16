# Audit trail

An append-only record of every integration event on the bus. It answers "what happened to customer X, and when?"
across all services, without holding anyone's personal data.

It is the one service in this repository written in **Go**, and it stores to **ClickHouse**. It shows that a service
joins the system through the event contract (topic, key and headers), not through a shared library or language.

| | |
|---|---|
| Reads | `kyc.customers` (more topics as the wallet services land; see `AUDIT_KAFKA_TOPICS`) |
| Writes | ClickHouse database `audit`, table `audit_events` |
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
| `recorded_on` | consumer clock when stored | |
| `topic`, `kafka_partition`, `kafka_offset` | where it was read | `kyc.customers`, `0`, `41` |
| `trace_id` | `traceparent` header | links to the trace in Jaeger |

## How it works

```
KYC API ──outbox──▶ kyc.customers ──▶ audit-consumer ──batch insert──▶ ClickHouse audit.audit_events ◀── audit-api ◀── GET /api/audit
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

Delivery is **at least once**. The outbox may publish an event twice, and a crash between insert and commit
redelivers a batch. ClickHouse has no transactions to pair with an inbox table, so idempotency comes from the table
itself:

- `audit_events` is a `ReplacingMergeTree` sorted by `(source, occurred_on, event_id)`. A redelivered event has the same
  three values, so its rows collapse into one.
- Readers query with `FINAL`, so they never see a duplicate, even before ClickHouse merges the parts in the background.
- The consumer also drops duplicates within one batch.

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
| `audit_writer` | `CREATE TABLE`, `INSERT`, `SELECT` on `audit.*` | `audit-consumer` (creates the table at startup) |
| `audit_reader` | `SELECT` on `audit.*` | `audit-api` |

An integration test runs that script and checks each forbidden statement is refused.

### Tracing

The consumer continues the trace from each message's `traceparent` (span `process <event-name>`, kind consumer). With
the observability overlay, Jaeger shows a KYC request, the outbox publish, the KYC worker's projection and the audit
write in one trace. `audit-api` traces its HTTP requests.

## API

Read only, on port 8080 in the container (`http://localhost:8090` in compose). Errors are RFC 9457 problem details.

| Request | Returns |
|---|---|
| `GET /api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=` | One page, newest first. All filters optional. `from` is inclusive and `to` exclusive (RFC 3339). `limit` is 1–500 (default 50). Pass `nextCursor` back as `cursor` for the next page. |
| `GET /api/audit/{eventId}` | One entry, or `404` |
| `GET /health/live`, `GET /health/ready` | `200`; ready means ClickHouse answers and the table exists |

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
| `AUDIT_CLICKHOUSE_ADDR` | `localhost:19000` | both (native protocol) |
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

The integration tests cover the store (round trip, a redelivery stored once, filters and cursor paging, the
append-only grants) and the consumer end to end: a duplicate delivery stored once, a malformed message
dead-lettered with its headers, and offsets committed so a restart adds nothing.

## Decisions

- **Envelope, not payload.** An audit trail lives for years and is read widely, so it is the worst place for personal
  data. The envelope already answers who, what and when. The full payload stays in the owning service (for KYC, the
  EventStoreDB stream `customer-{id}`).
- **ClickHouse.** The trail is append-only, write-heavy and queried by time range and subject. That is ClickHouse's
  sweet spot, and the stack already runs it for KYC analytics (separate database and users).
- **Idempotency in the table, not an inbox.** ClickHouse cannot commit an inbox row and the entry atomically.
  `ReplacingMergeTree` plus `FINAL` gives the same effect: one visible row per event id.
- **Retry forever on store errors, dead-letter only invalid messages.** A transient outage must not cost entries. A
  message without an event id can never be stored, so retrying it would block the partition forever.
- **Go.** The rest of the system is .NET. The audit trail depends only on the wire contract (topic, key and the
  `event-*` headers), which shows the contract is the real boundary.
