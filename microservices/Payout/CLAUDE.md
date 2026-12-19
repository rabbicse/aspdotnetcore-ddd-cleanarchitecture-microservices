# CLAUDE.md: Payout

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Payout**: `Payout` aggregate; the bank is Partners' fake bank, reached only through Kafka: each attempt publishes
`payout.bank-payment-requested.v1` (`partners.bank-payment-requests`, key and idempotency key = payout id, the same on
every attempt) and the answer arrives on `partners.bank-payment-results` (accepted / declined / unavailable). Retries
with exponential backoff and jitter, `SKIP LOCKED` claims with leases (no `LISTEN`, so it works through PgBouncer);
no answer within `Payout:Processor:BankTimeout` is an unknown outcome, asked again with the same key and never
failing the payout; results on `payout.results` (stable event ids from the payout id); read API `GET /api/payouts`
(`payout:read`); payout-worker's `payout.pending.*` gauges drive the Prometheus alert `PayoutsStuckPending`
(`devops/observability/alerts`, threshold `Payout:Monitoring:StuckAfter`).
