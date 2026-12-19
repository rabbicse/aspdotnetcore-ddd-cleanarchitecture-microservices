# CLAUDE.md: Accounting

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Accounting**: general ledger (not a wallet case; `microservices/Accounting/README.md`). Worker group `accounting`
posts balanced journal entries from the money events of `wallet.events`, `screening.requests`, `payout.requests` and
`payout.results` (inbox only, publishes nothing; dead letters `accounting.dlq`). One entry per `(kind, source id)`
with a stable id; append-only tables and a deferred debits = credits check are PostgreSQL triggers (in the
migration); corrections are reversals. Read API (:18087) `accounts`, `balances?asOf`, `journal-entries`,
`trial-balance`, `reconciliation` (`accounting:read`); `POST journal-entries/{id}/reversal` (`accounting:adjust` only: its own `JournalAdjustmentsController`).
