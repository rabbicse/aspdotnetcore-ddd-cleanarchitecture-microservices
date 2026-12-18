# Audit: low-level design

Service folder: [`microservices/Audit`](../../../microservices/Audit/README.md) (Go, own `go.mod`). See also the wiki
page [Audit Service](../../wiki/Audit-Service.md).

## 1. Purpose and boundaries

The audit trail is an append-only record of every integration event on the bus. It answers "what happened to subject
X, and when?" across all services.

- **Owns**: ClickHouse database `audit` (table `audit_events_v2`).
- **Reads**: the envelope of every message on the domain topics: the Kafka key and the `event-id`, `event-name`,
  `occurred-on` and `traceparent` headers.
- **Never**: decodes a payload (so it holds no names or other personal data, even for KYC's `customer-created` and
  `customer-updated`), updates or deletes a row, synthesises an event id, or publishes anything but `audit.dlq`.

## 2. Project structure

Go layers matching KYC's; dependencies point inward: `cmd → api / infrastructure → application → domain`.

| Package | Contents |
|---|---|
| `cmd/audit-consumer` | composition root: config, ClickHouse (`Migrate`), Kafka consumer, health endpoint (`AUDIT_HEALTH_ADDR`) |
| `cmd/audit-api` | composition root: config, ClickHouse (reader), HTTP |
| `internal/domain/audit` | `Entry`, `Position`, `NewEntry` validation, `ErrInvalidEntry`; standard library only |
| `internal/application` | `Recorder` (messages → entries, rejects), `Queries` (`Search`, `Get`, cursors), ports `Store`, `StoreQuery`, `Cursor`, `Message` |
| `internal/api` | HTTP handlers, RFC 9457 problems, readiness handler |
| `internal/infrastructure/clickhouse` | `Store` (`Open`, `Migrate`, `Ready`, `Append`, `Find`, `Get`), `schema.sql` |
| `internal/infrastructure/kafka` | franz-go `Consumer` (batch poll, retry, dead-lettering, spans) |
| `internal/infrastructure/telemetry` | W3C propagator and OTLP tracer provider |
| `internal/config`, `internal/platform` | environment variables; logger, startup retry, HTTP server, container health check |
| `internal/testsupport`, `test/e2e` | Testcontainers helpers; end-to-end test against a running stack |

## 3. Domain model

`audit.Entry` is immutable (unexported fields, getters only): `eventID`, `eventName`, `source`, `subjectID`,
`occurredOn`, `recordedOn`, `position` (`Topic`, `Partition`, `Offset`), `traceID`.

`NewEntry(NewEntryParams)` enforces, each failure wrapping `ErrInvalidEntry`:

- the event id is a lowercase UUID and not the zero UUID (input is trimmed and lowercased);
- the event name is a versioned wire name, `^[a-z0-9-]+(\.[a-z0-9-]+)+\.v[0-9]+$`;
- the subject id (message key) is at most 200 characters;
- `occurred-on`, `recorded-on` and the topic are present; partition and offset are not negative;
- a trace id, when present, is 32 hex characters.

`source` is the event name up to the first dot (`kyc`, `wallet`, ...). Times are UTC truncated to milliseconds.
`Restore` rebuilds an entry read from the store without validation.

## 4. Application layer

- **`Recorder.Record(ctx, []Message) ([]Rejected, error)`** turns each message into an entry (`toEntry`, with
  `parseOccurredOn` and `TraceIDFrom(traceparent)`; a broken `traceparent` yields no trace id rather than a reject),
  drops duplicates within the batch (keeping the first), appends the valid entries in one `Store.Append`, and returns
  the invalid ones as `Rejected` for dead-lettering. A store error is returned to the caller.
- **`Queries.Search(SearchRequest) (Page, error)`** validates filters (`subjectId`, `source`, `eventName`, `from`
  inclusive, `to` exclusive, `limit` 1–500, default 50, opaque `cursor`) into a `StoreQuery`; invalid input wraps
  `ErrInvalidQuery`. `EncodeCursor` / `DecodeCursor` encode `(OccurredOn, EventID)`.
- **`Queries.Get(eventID)`** returns one entry or not found.

## 5. API

`audit-api`, container port 8080, `http://localhost:8090` in compose. Read only; no auth yet. Errors are RFC 9457
problem details. Reference: [README, API](../../../microservices/Audit/README.md#api).

| Method | Route | Responses |
|---|---|---|
| GET | `/api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=` | `200` `{items, nextCursor}` newest first; `400` invalid query |
| GET | `/api/audit/{eventId}` | `200` entry, `404` |
| GET | `/health/live` | `200` |
| GET | `/health/ready` | `200` when ClickHouse answers and `audit_events_v2` exists |

Paging is by cursor on `(occurred_on, event_id)`, so events arriving while a client pages never shift or repeat rows.
The gateway has no `/audit` route.

## 6. Messaging

| Direction | Topic | Notes |
|---|---|---|
| Consumes | `kyc.customers`, `screening.requests`, `screening.results`, `wallet.events`, `payout.requests`, `payout.results` | compose sets `AUDIT_KAFKA_TOPICS`; the binary's default is `kyc.customers` only |
| Publishes | `audit.dlq` | only messages that can never be valid; created at startup if missing |

- Consumer group `audit-trail`; a new group starts from the earliest retained offset.
- No inbox: ClickHouse cannot commit an inbox row and the entry atomically. Idempotency is in the table (section 7).
- Offsets are committed only after the batch is stored and its rejects dead-lettered.
- Dead letters carry the `dlq-*` headers of [docs/events.md](../../events.md#dead-letters); a re-sent dead letter has
  the same `dlq-source-position`.
- Every event name is accepted as long as it is a valid versioned name; the audit trail does not filter by event.

## 7. Persistence

ClickHouse database `audit`, table `audit_events_v2` (`internal/infrastructure/clickhouse/schema.sql`):

| Aspect | Value |
|---|---|
| Columns | `event_id` UUID, `event_name`, `source`, `subject_id`, `occurred_on` and `recorded_on` `DateTime64(3, 'UTC')`, `topic`, `kafka_partition`, `kafka_offset`, `trace_id` |
| Version column | `first_recorded_rank UInt64 MATERIALIZED 9999999999999 - toUnixTimestamp64Milli(recorded_on)` |
| Engine | `ReplacingMergeTree(first_recorded_rank)`: the highest version, that is the first recording, survives |
| Sorting key | `ORDER BY (source, occurred_on, event_id)` |
| Partitioning | `PARTITION BY toYYYYMM(occurred_on)` |
| Skip indexes | bloom filters on `event_id` and `subject_id` |

- A redelivery has the same three key values and collapses into one row; both copies land in the same monthly
  partition because `occurred_on` is in the key.
- Every read uses `FINAL`, so duplicates are invisible before background merges. `Get` orders by `recorded_on` before
  `LIMIT 1`, so a conflicting reuse of an event id still gets a deterministic answer.
- `Migrate` creates `audit_events_v2` and `audit_schema_migrations`, and copies the version 1 table `audit_events`
  once (`INSERT ... SELECT`), recording `0002-copy-audit_events-into-audit_events_v2`. `audit_events` stays, unread.
- Append only by grants (`devops/clickhouse/audit-init.sh`): `audit_writer` has `CREATE TABLE`, `INSERT`, `SELECT`
  on `audit.*` (consumer); `audit_reader` has `SELECT` (API). Neither can `ALTER`, `DELETE`, `UPDATE`, `TRUNCATE` or
  `DROP`.

## 8. Key sequences

### Batch recording

```mermaid
sequenceDiagram
    participant K as Kafka
    participant C as audit-consumer
    participant R as Recorder
    participant CH as ClickHouse audit_events_v2
    participant D as audit.dlq
    C->>K: PollRecords (up to AUDIT_KAFKA_BATCH_SIZE)
    K-->>C: records
    C->>C: ToMessage (key + headers, no payload), span per record
    C->>R: Record(messages)
    R->>R: NewEntry per message, drop in-batch duplicates
    R->>CH: Append (one batch insert)
    alt ClickHouse error
        CH-->>R: error
        R-->>C: error
        C->>C: back off (up to AUDIT_KAFKA_MAX_BACKOFF), retry until it succeeds
    end
    R-->>C: rejected messages
    C->>D: dead-letter each reject with dlq-* headers
    C->>K: CommitRecords
```

### Redelivery after a crash

```mermaid
sequenceDiagram
    participant K as Kafka
    participant C as audit-consumer
    participant CH as ClickHouse
    C->>CH: insert batch (recorded_on t1)
    Note over C: crash before commit
    K-->>C: same batch again
    C->>CH: insert batch (recorded_on t2 > t1)
    Note over CH: same (source, occurred_on, event_id); rank(t1) > rank(t2): first recording kept
    C->>K: CommitRecords
```

## 9. Background processing

`audit-consumer` is a long-running poll loop (`Consumer.Run`); at start it runs `Store.Migrate` and
`EnsureDeadLetterTopic`, with startup retries (`platform.Retry`). ClickHouse merges parts in the background. `audit-api`
waits until `audit_events_v2` exists before it reports ready.

## 10. Configuration

| Variable | Default | Used by |
|---|---|---|
| `AUDIT_KAFKA_BROKERS` | `localhost:29092` | consumer |
| `AUDIT_KAFKA_TOPICS` | `kyc.customers` | consumer (comma-separated; compose lists the six domain topics) |
| `AUDIT_KAFKA_GROUP_ID` | `audit-trail` | consumer |
| `AUDIT_KAFKA_DEAD_LETTER_TOPIC` | `audit.dlq` | consumer |
| `AUDIT_KAFKA_BATCH_SIZE` / `AUDIT_KAFKA_MAX_BACKOFF` | `500` / `30s` | consumer |
| `AUDIT_HEALTH_ADDR` / `AUDIT_HTTP_ADDR` | `:8081` / `:8080` | consumer / API |
| `AUDIT_CLICKHOUSE_ADDR`, `AUDIT_CLICKHOUSE_DATABASE` | `localhost:19000`, `audit` | both |
| `AUDIT_CLICKHOUSE_WRITER_USER` / `_PASSWORD` | `audit_writer` / required | consumer |
| `AUDIT_CLICKHOUSE_READER_USER` / `_PASSWORD` | `audit_reader` / required | API |
| `AUDIT_LOG_LEVEL` | `info` | both |
| `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME` | unset: no tracing | both |

Passwords have no default; the process refuses to start without one. Compose overlay `audit` (shares
`compose.clickhouse.yml` with `analytics`; `audit-init` creates the users).

## 11. Error handling and resilience

- **ClickHouse down**: the batch is retried with exponential backoff for as long as it takes; nothing is committed
  meanwhile, so no entry is lost.
- **Invalid message** (no or bad event id, unversioned name, missing or bad time): dead-lettered once and committed.
  Retrying it would block the partition forever.
- **Broken `traceparent`**: stored without a trace id.
- **Commit failure**: logged; the batch is redelivered and absorbed by the table.
- **Shutdown**: an uncommitted batch is redelivered to whoever takes the partitions.
- Delivery is at least once end to end; readers see one row per event id.

## 12. Observability

The consumer continues each message's `traceparent` (span `process <event-name>`, kind consumer), so Jaeger shows a
request, the outbox publish, projections and the audit write in one trace. `audit-api` traces its HTTP requests.
Structured logs (`log/slog`); `AUDIT_LOG_LEVEL=debug` logs every batch. No custom metrics. Overlay
`compose.audit.observability.yml`.

## 13. Testing

```bash
go test ./...                              # unit: domain, use cases, HTTP handlers, Kafka mapping
go test -tags integration ./internal/...   # Testcontainers ClickHouse 25.8 and Kafka
KYC_E2E_BASE_URL=http://localhost:8080 AUDIT_E2E_BASE_URL=http://localhost:8090 go test -tags e2e ./test/e2e
```

Integration tests cover the store (round trip, a redelivery stored once with the first recording kept, the version 1
table copied once, filters and cursor paging, the append-only grants by running `audit-init.sh`) and the consumer end
to end (duplicate stored once, malformed message dead-lettered with headers, offsets committed). The E2E test skips
unless both variables are set. CI: `.github/workflows/audit-ci.yml`.

## 14. Known limitations

- The read API has no authentication yet and is not behind the gateway.
- Only the envelope is stored: questions that need payload fields must go to the owning service.
- A ClickHouse outage stalls the consumer (by design) and grows consumer lag.
- `FINAL` costs a merge at read time over the selected granules.
- The version 1 table `audit_events` stays until an administrator drops it.
