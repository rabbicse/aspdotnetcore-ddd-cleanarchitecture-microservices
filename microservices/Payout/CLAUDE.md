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

Domain shape (follow `.claude/skills/kyc-ddd-patterns`): `Payout` decides through three entry points only:
`Request` (a request that can never be paid fails at once with `invalid-request` and publishes `payout.failed.v1`, so
Wallet compensates; only an empty withdrawal id is refused, by `RequestPayoutCommandValidator`), `Advance` (the
processor: attempt, timeout as unknown outcome, or `attempts-exhausted`) and `ApplyBankAnswer` (returns `Applied`,
`Ignored`, `Contradicting` or `Stale`; a repeat is a no-op without event). Handlers and `PayoutAttemptRunner` load,
call, save, log. Every change bumps `Version` (concurrency token next to the lease token); the unit of work throws
`ConcurrencyConflictException` (Domain SeedWork), the API maps it to 409. A model change needs a migration
(`dotnet ef migrations add ... --output-dir Persistence/Migrations`).
