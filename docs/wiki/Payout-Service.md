# Payout Service

Pays withdrawals out to a bank: the unreliable partner. C# on .NET 10.

- **Code and docs:** [microservices/Payout](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Payout) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Payout/README.md)
- **Hosts:** Payout.API (`:18083`, overlay `payout`; read only, runs the outbox relay) and Payout.Worker (consumers and
  payout processor)
- **Patterns:** request/result messaging with a partner, an answer deadline, retry with backoff and jitter, an
  idempotency key the partner honours, failure reported back for compensation
- **Owns:** `Payout` (database `payout`)

## How a payout runs

- `wallet.payout-requested.v1` → a `Payout` keyed by withdrawal id (a duplicate is ignored).
- The `payouts` table is the work queue: `SKIP LOCKED` claims with leases (no `LISTEN`, so it works through PgBouncer).
- Each attempt stages `payout.bank-payment-requested.v1` on `partners.bank-payment-requests` with the attempt, in one
  transaction; the bank is the fake in [[Partners Service]], which answers on `partners.bank-payment-results`.
- The fake bank fails or loses its answer about 1 request in 5; `FAIL-` / `FLAKY-` / `OK-` beneficiary prefixes force
  an outcome for demos.
- 5 attempts by default; a permanent decline is never retried.
- The idempotency key is the payout id; Partners remembers it durably (`fake_bank.payments`, in its own database).
- No answer within `BankTimeout` (30 s) is an unknown outcome, asked again with the same key; it **never fails** the
  payout.
- Results carry stable event ids derived from the payout id.

## Operations

- Gauges `payout.pending.*` feed the Prometheus alert `PayoutsStuckPending` (threshold
  `Payout:Monitoring:StuckAfter`).
- Read API: `GET /api/payouts/{id}`, `GET /api/payouts?withdrawalId=` (`payout:read`); the beneficiary is masked.

## Events

- **Consumes:** `payout.requests`, `partners.bank-payment-results`
- **Produces:** `payout.results` (`payout.succeeded.v1`, `payout.failed.v1` with `bank-declined` or
  `attempts-exhausted`), `partners.bank-payment-requests`; dead letters `payout.dlq`

```bash
cd microservices/Payout && dotnet test Payout.slnx
```
