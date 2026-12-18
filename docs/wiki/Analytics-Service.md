# Analytics Service

Business analytics for the whole wallet: registrations and verifications, money topped up, transferred and withdrawn
per day, why transfers are rejected, how often and how fast the bank pays out. **Go** on ClickHouse.

- **Code and docs:** [microservices/Analytics](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Analytics) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Analytics/README.md)
- **Processes:** `analytics-consumer` (group `analytics`) and `analytics-api` (`:18085`, overlay `analytics`)
- **Dashboard:** Grafana *Wallet business* (with the `observability` overlay)

## Design

- Source is the **integration events** (the public contract), never another service's database: no CDC
  (README, "Why events, not CDC").
- Reads every domain topic's payloads but never decodes the name, `ownerId`, `beneficiaryRef` or `bankReference`.
- Facts in database `analytics` (`ReplacingMergeTree` by event id, append only).
- Refreshable materialized views recompute daily aggregates per business id into `analytics_daily`, so a redelivery
  or a republish never double counts.
- Least-privilege users `analytics_writer` / `analytics_reader` (`devops/clickhouse/analytics-init.sh`).
- Dead letters `analytics.dlq` (a bad envelope or a payload that breaks the contract; unknown events are skipped).

## API

- `GET /api/analytics/overview`, `volumes`, `transfers/outcomes`, `kyc/funnel`, `payouts`, `screenings`
- Optional Chabi auth (`analytics:read`), on with the `identity` overlay.
- KYC's own `/api/analytics/*` (database `kyc`) is a separate, internal projection; see the [[KYC Service]].

```bash
cd microservices/Analytics
go test ./...
go test -tags integration ./internal/...   # Testcontainers
```
