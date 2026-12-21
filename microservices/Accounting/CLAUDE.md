# CLAUDE.md: Accounting

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Accounting**: general ledger (not a wallet case; `microservices/Accounting/README.md`). Worker group `accounting`
posts balanced journal entries from the money events of `wallet.events`, `screening.requests`, `payout.requests` and
`payout.results` (inbox only, publishes nothing; dead letters `accounting.dlq`). One entry per `(kind, source id)`
with a stable id; append-only tables and a deferred debits = credits check are PostgreSQL triggers (in the
migration); corrections are reversals. Read API (:18087) `accounts`, `balances?asOf`, `journal-entries`,
`trial-balance`, `reconciliation` (`accounting:read`); `POST journal-entries/{id}/reversal` (`accounting:adjust` only: its own `JournalAdjustmentsController`).

Domain design (follow `.claude/skills/kyc-ddd-patterns`):

- The accounting policy lives in the Domain. `PostingPolicy` (Journal/) drafts each fact's lines from domain inputs
  (ids, `Money`) and owns `ExclusiveOutcomes` (completed vs released per transfer/withdrawal) and `Decide` (post,
  already posted, contradicted); `SettlementPolicy` (Settlements/) decides when the bank leg is due from the payout
  outcome and the withdrawal's entries. `AccountingEventTranslator` (Application, `IntegrationEvents/Consumed`) only
  maps payloads to those inputs; `RecordAccountingEventCommandHandler` loads `IJournalRepository.FindBySourceAsync`,
  asks the policies, saves. No accounting `if` in the Application.
- `EntryKind`, `Currency` and `Money` are sealed-record value objects (`Create` validates and throws
  `DomainException`; internal `Restore` for the EF converters, hence `InternalsVisibleTo Accounting.Infrastructure`).
  Columns stay `kind varchar(32)`, `currency varchar(3)`, `amount`/`balance bigint`: converters in
  `LedgerConfigurations`, so a VO change is not a model change. `Total`/`ReportedBalance` are computed and ignored.
- The mutual exclusion is also a database guarantee: one filtered unique index on `source_id` per
  `ExclusiveOutcomes` group (`ux_journal_entries_{transfer|withdrawal}_outcome`), generated from the domain table. A
  new exclusive pair is a model change and needs a migration.
- `ChartOfAccounts.FunctionalCurrency` (BDT) is the reports' fallback currency; never hard-code a currency.
