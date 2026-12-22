# CLAUDE.md: Analytics

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Analytics` is the business-analytics
service, also **Go** on ClickHouse (own `go.mod`, README, `analytics-ci.yml`; same layout and test commands as Audit):
group `analytics` reads every domain topic's payloads (from the event contract, never another service's database),
drops the name, `ownerId`, `beneficiaryRef` and `bankReference` (never decoded), stores facts in database `analytics`
(`ReplacingMergeTree` by event id, append only) and lets refreshable materialized views recompute daily aggregates
per business id in `analytics_daily` (so nothing double counts); read API `/api/analytics/*` on :18085 (optional
`analytics:read`), Grafana dashboard *Wallet business*; dead letters `analytics.dlq`; users from
`devops/clickhouse/analytics-init.sh`; analytics-api also computes case 1's gap (verified, no `wallet.opened.v1`:
alert `VerifiedCustomersWithoutWallet`; kyc-worker's Pending gauges drive `CustomersStuckPending`). KYC's own `/api/analytics/*` (database `kyc`) is a separate, internal projection.
With the `ha` overlay ClickHouse is two replicas with Keeper: the init script makes the databases `Replicated`, the
store picks `Replicated*MergeTree` from the database engine (keep new tables on `ENGINE = ...MergeTree` so the
rewrite applies), `*_CLICKHOUSE_ADDR` lists both replicas, and inserts carry a deduplication token; integration tests
run on a plain and a `Replicated` server (README, "Replicated").
