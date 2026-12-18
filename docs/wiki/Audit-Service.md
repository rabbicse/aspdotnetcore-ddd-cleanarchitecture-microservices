# Audit Service

An append-only record of every integration event on the bus: "what happened to X, and when?", across all services,
without anyone's personal data. **Go** on ClickHouse.

- **Code and docs:** [microservices/Audit](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Audit) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Audit/README.md)
- **Processes:** `audit-consumer` (Kafka → ClickHouse) and `audit-api` (read only, `:8090`, overlay `audit`)
- **Shows:** a service joins through the event contract (topic, key, headers), not a shared library or language

## What it stores

- The **envelope only**: key, `event-id`, `event-name`, `occurred-on`, `traceparent`, topic, partition, offset.
  It never reads the payload, so the name in KYC's two events never reaches it.
- Every domain topic (`AUDIT_KAFKA_TOPICS`).
- ClickHouse database `audit`, table `audit_events_v2`: `ReplacingMergeTree` read with `FINAL`, so the table is
  idempotent by event id; a redelivery never moves `recorded_on`.
- Users `audit_writer` and `audit_reader` (`devops/clickhouse/audit-init.sh`).

## Delivery

- Batch insert, then commit; retries forever while ClickHouse is down.
- Only a message that can never be audited (no event id, unversioned name, bad time) goes to `audit.dlq`.
- Continues the publisher's trace.

## API

- `GET /api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=` (cursor paging, newest first)
- `GET /api/audit/{eventId}`
- No auth yet.

```bash
cd microservices/Audit
go test ./...
go test -tags integration ./internal/...   # Testcontainers
```
