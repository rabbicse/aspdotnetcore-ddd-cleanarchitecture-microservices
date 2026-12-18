# Accounting Service

The business's **general ledger**, built from the integration events only. Not one of the six wallet cases. C# on
.NET 10.

- **Code and docs:** [microservices/Accounting](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Accounting) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Accounting/README.md)
- **Hosts:** Accounting.API (`:18087`, overlay `accounting`) and Accounting.Worker (group `accounting`)
- **Patterns:** a downstream ledger from events, posting rules per event, balanced append-only journal, business-key
  idempotency, reconciliation as a report
- **Owns:** `JournalEntry` with its lines, the chart of accounts, settlement records (database `accounting`)

## What it does

- Chart of accounts: `card-clearing`, `bank-settlement`, `customer-wallets`, `customer-holds` (both with a per-wallet
  sub-ledger) and `payout-clearing`.
- Posts a balanced journal entry for each money event of `wallet.events`, `screening.requests`, `payout.requests` and
  `payout.results`.
- One entry per `(kind, source id)` with a stable id: any arrival order or redelivery posts the same ledger.
- Append only, enforced twice: in the domain and by PostgreSQL triggers (a deferred debits = credits check; UPDATE,
  DELETE and TRUNCATE refused). Corrections are reversals.
- Reconciles its books against what Wallet and Payout reported.

## HTTP API

- Reads (`accounting:read`): `accounts`, `balances?asOf`, `trial-balance`, `journal-entries`, `reconciliation`
- `POST /api/journal-entries/{id}/reversal` (`accounting:adjust`)

## Events

- **Consumes:** `wallet.events`, `screening.requests`, `payout.requests`, `payout.results` (inbox only)
- **Produces:** nothing; dead letters on `accounting.dlq`

Contract gaps and open items: README, "Contract gaps".

```bash
cd microservices/Accounting && dotnet test Accounting.slnx
```
