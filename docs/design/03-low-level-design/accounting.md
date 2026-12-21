# Accounting: low-level design

Service folder: [`microservices/Accounting`](../../../microservices/Accounting/README.md). The README is the detailed
reference (posting rules, reconciliation, contract gaps); this page summarises the design.

## 1. Purpose and boundaries

Accounting keeps the business's general ledger, built only from published integration events, and reconciles it
against what Wallet and Payout reported. It is not one of the wallet's core cases.

- **Owns**: `JournalEntry` with its `JournalLine`s, the chart of accounts, and two settlement records
  (`PayoutOutcome`, `WalletBalanceReport`), in its own PostgreSQL database `accounting`.
- **Consumes**: `wallet.events`, `screening.requests`, `payout.requests`, `payout.results`.
- **Never**: reads another service's database, publishes events (inbox only; the only produced topic is
  `accounting.dlq`), changes or deletes a posted entry (corrections are reversals), invents amounts (no fee, revenue
  or equity accounts), or stores personal data (ids, amounts, currencies, reason codes, times only).

## 2. Project structure

Slim KYC layout; dependencies point inward: API / Worker → Infrastructure → Application → Domain.

| Project | Contents |
|---|---|
| `src/Core/Accounting.Domain` | `Accounts/` (`Account`, `AccountType`, `EntrySide`, `ChartOfAccounts`), `Journal/` (`JournalEntry`, `JournalLine`, `EntryKind`, `PostingPolicy`, `PostingDraft`, `IJournalRepository`), `Settlements/` (`PayoutOutcome`, `WalletBalanceReport`, `SettlementPolicy`, `ISettlementRepository`), `Monetary/` (`Currency`, `Money`), `SeedWork/`. Only dependency: `Mehedi.Core.SharedKernel`. |
| `src/Application/Accounting.Application` | `IntegrationEvents/` (`AccountingTopics`, consumed events, `AccountingConsumer`, `AccountingEventTranslator`), `UseCases/Posting` (`RecordAccountingEventCommand`), `UseCases/Journal` (`ReverseEntryCommand`), `UseCases/Reports` (queries, DTOs, `IAccountingQueries`, `LedgerReports`), `Abstractions/DuplicateEntryException`, `Behaviors/ValidationBehavior` |
| `src/Infrastructures/Accounting.Infrastructure` | `Persistence/` (`AccountingDbContext`, `LedgerConfigurations`, repositories, `UnitOfWork`, `AccountingQueries`, `LedgerGuards`, migrations), `Messaging/ConsumerSettings`, `Authentication/`, `Observability/` |
| `src/Presentation/Accounting.API` | `LedgerController`, `/api/me` (`MeEndpoints`), `GlobalExceptionHandler`, `ResultExtensions`, health; applies migrations in Docker |
| `src/Presentation/Accounting.Worker` | the Kafka consumer host |

## 3. Domain model

```mermaid
classDiagram
    class JournalEntry {
        Guid Id
        string Kind
        Guid SourceId
        string SourceEvent
        Guid? SourceEventId
        string Currency
        long Amount
        DateTime EffectiveAt
        DateTime RecordedAt
        string Description
        string PostedBy
        Guid? ReversesEntryId
        +IdFor(kind, sourceId)$ Guid
        +Post(...)$ JournalEntry
        +Reverse(reason, postedBy, now) JournalEntry
    }
    class JournalLine {
        Guid EntryId
        int LineNumber
        string AccountCode
        EntrySide Side
        long Amount
        Guid? WalletId
        string Currency
        DateTime EffectiveAt
        Guid SourceId
    }
    class Account {
        string Code
        int Number
        string Name
        AccountType Type
        +NormalSide EntrySide
    }
    class PayoutOutcome {
        Guid WithdrawalId
        Guid PayoutId
        bool Succeeded
        string? ReasonCode
        Guid EventId
        DateTime OccurredAt
    }
    class WalletBalanceReport {
        Guid TopUpId
        Guid WalletId
        long Balance
        string Currency
        DateTime AsOf
    }
    JournalEntry "1" *-- "2..*" JournalLine
    JournalLine --> Account : AccountCode
```

Chart of accounts (`ChartOfAccounts`, seeded into `accounts`): `card-clearing` (1100, asset), `bank-settlement`
(1200, asset), `customer-wallets` (2100, liability), `customer-holds` (2110, liability), `payout-clearing` (2200,
liability). The two customer accounts are sub-ledgers: every line on them names the wallet.

Entry kinds (`EntryKind`, a value object; `Currency` and `Money` are value objects too, stored in the same columns
through converters): `top-up`, `transfer-hold`, `transfer-completed`, `transfer-released`, `withdrawal-hold`,
`withdrawal-completed`, `withdrawal-released`, `payout-settled`, `reversal`.

**`PostingPolicy`** drafts each kind's lines from ids and `Money`, and owns the exclusive outcomes
(`ExclusiveOutcomes`: `transfer-completed` / `transfer-released`, `withdrawal-completed` / `withdrawal-released`):
`Decide` returns post, already posted, or contradicted. The database backs it with the partial unique indexes
`ux_journal_entries_transfer_outcome` and `ux_journal_entries_withdrawal_outcome` (one outcome per source id), so two
consumers racing with opposite outcomes cannot both post. **`SettlementPolicy`** decides the bank leg: unconfirmed,
already settled, waiting for the amount, or due.

Invariants enforced by `JournalEntry.Post` and `Reverse` (`DomainException`):

- a known kind, a source id, a source event name, who posted it, an ISO 4217 currency;
- at least two lines, each amount > 0, accounts from the chart, debits = credits;
- customer-account lines name a wallet, other lines never do;
- a reversal is posted with `Reverse` only, needs a reason (1–200 characters), and cannot itself be reversed.

The entry id is derived from the business key: `JournalEntry.IdFor(kind, sourceId)` is a UUID v8 of
`SHA-256("journal-entry:{kind}:{sourceId}")`, so the same fact always has the same id. A reversal's source id is the
reversed entry's id.

## 4. Application layer

- **`AccountingConsumer`** handles `WalletToppedUpIntegrationEvent`, `TransferScreeningRequestedIntegrationEvent`,
  `TransferCompletedIntegrationEvent`, `TransferRejectedIntegrationEvent`, `PayoutRequestedIntegrationEvent`,
  `WithdrawalCompletedIntegrationEvent`, `WithdrawalFailedIntegrationEvent`, `PayoutSucceededIntegrationEvent` and
  `PayoutFailedIntegrationEvent`, maps each through **`AccountingEventTranslator`** (payload to policy inputs only) and sends one
  `RecordAccountingEventCommand`; the handler loads the entries for the source id, asks `PostingPolicy` and
  `SettlementPolicy`, and saves.
- **`RecordAccountingEventCommand`** (`EventName`, `EventId`, `OccurredOn`, optional `PostingDraft`,
  `WalletBalanceReportDraft`, `PayoutOutcomeDraft`, `SettleWithdrawalId`) is handled in one transaction (the inbox's):
  - posts the draft unless its business key exists or a conflicting kind (`ConflictsWith`) already finished the same
    transfer or withdrawal (logged warning, ignored);
  - records a balance report or payout outcome unless already recorded (a contradicting payout outcome is logged and
    ignored);
  - posts the bank leg (`payout-settled`) once Payout confirmed success and a withdrawal entry gives the amount;
    otherwise the outcome waits ("parked").
- **`ReverseEntryCommand`** (`EntryId`, `Reason`, `RequestedBy`) returns `Result<ReverseEntryResult>`: `NotFound`,
  the existing reversal (`Created: false`), `Conflict` on a `DomainException` (reversing a reversal), or the new
  reversal. A concurrent duplicate (`DuplicateEntryException`) returns the winner. Validator: a reason is required.
- **Queries** (`LedgerQueryHandlers` over `IAccountingQueries`): `GetChartOfAccountsQuery`, `GetBalancesQuery`,
  `GetAccountBalanceQuery`, `GetTrialBalanceQuery`, `GetJournalEntryQuery`, `ListJournalEntriesQuery`,
  `GetReconciliationQuery` (lists capped at `ReportLimit` = 100).
- Errors: validation failures are `400` problem details; expected failures are `Result<T>` mapped in
  `ResultExtensions`; an unhandled `DomainException` becomes `422` (`GlobalExceptionHandler`).

## 5. API

Accounting.API, port `127.0.0.1:18087` in compose; the gateway routes `/accounting/**`. Policies: `accounting:read`
(all reads, `LedgerController`) and `accounting:adjust` (the reversal alone, `JournalAdjustmentsController`, so it
does not also need `accounting:read`), both in the `operator` role. Auth is off in
Development, Docker and Testing. Full reference: [README, HTTP API](../../../microservices/Accounting/README.md#http-api).

| Method | Route | Policy | Responses |
|---|---|---|---|
| GET | `/api/accounts` | `accounting:read` | 200 chart of accounts |
| GET | `/api/accounts/{code}/balance?asOf=` | `accounting:read` | 200, 404 unknown code |
| GET | `/api/balances?asOf=` | `accounting:read` | 200 |
| GET | `/api/trial-balance?asOf=` | `accounting:read` | 200 (`balanced`) |
| GET | `/api/journal-entries?kind=&account=&walletId=&sourceId=&from=&to=&page=&pageSize=` | `accounting:read` | 200 page (newest first, `pageSize` ≤ 200) |
| GET | `/api/journal-entries/{id}` | `accounting:read` | 200 with `reversedByEntryId`, 404 |
| POST | `/api/journal-entries/{id}/reversal` | `accounting:adjust` | 201 new, 200 existing, 400 no reason, 404, 409 reversing a reversal |
| GET | `/api/reconciliation` | `accounting:read` | 200 report |
| GET | `/api/me` | authenticated | the caller's token as seen by the API |
| GET | `/health/live`, `/health/ready` | anonymous | probes (ready: database) |

The reversal is idempotent by state, so it takes no `Idempotency-Key` ([docs/idempotency.md](../../idempotency.md)).

## 6. Messaging

| Topic | Event | Entry (kind, source id) |
|---|---|---|
| `wallet.events` | `wallet.topped-up.v1` | `top-up`, topUpId (also a `WalletBalanceReport`) |
| `screening.requests` | `wallet.transfer-screening-requested.v1` | `transfer-hold`, transferId |
| `wallet.events` | `wallet.transfer-completed.v1` | `transfer-completed`, transferId |
| `wallet.events` | `wallet.transfer-rejected.v1` | `transfer-released`, transferId |
| `payout.requests` | `wallet.payout-requested.v1` | `withdrawal-hold`, withdrawalId |
| `wallet.events` | `wallet.withdrawal-completed.v1` | `withdrawal-completed`, withdrawalId |
| `wallet.events` | `wallet.withdrawal-failed.v1` | `withdrawal-released`, withdrawalId |
| `payout.results` | `payout.succeeded.v1` | `PayoutOutcome`, then `payout-settled`, withdrawalId when the amount is known |
| `payout.results` | `payout.failed.v1` | `PayoutOutcome` only |

Debit and credit accounts per rule: [README, Posting rules](../../../microservices/Accounting/README.md#posting-rules).
`wallet.opened.v1`, screening results and KYC events post nothing.

- Consumer group `accounting`; Mehedi.EventBus.Outbox inbox (`AddInbox<AccountingDbContext>`), so a redelivered event
  id is dropped in the posting's transaction.
- Dead letters: `accounting.dlq`, after `Messaging:Consumer:MaxAttempts` (5).
- Ordering: none across the four topics, by design. Every rule posts on its own, holds and releases net per transfer
  or withdrawal in any order, and the bank leg waits for whichever of its two inputs comes last.
- Publishes nothing else; no outbox.

## 7. Persistence

PostgreSQL database `accounting` (role `accounting`, which also runs the migrations), through PgBouncer in transaction
mode. One EF migration, `InitialCreate`, creates the schema, seeds the chart and installs the guards.

| Table | Notes |
|---|---|
| `accounts` | the chart; unique `ux_accounts_number` |
| `journal_entries` | unique `ux_journal_entries_business_key` on `(kind, source_id)`; indexes on `source_id`, `effective_at`; check `ck_journal_entries_amount` (`amount > 0`) |
| `journal_lines` | FK `account_code → accounts.code`; checks `ck_journal_lines_amount` (`amount > 0`) and `ck_journal_lines_side` (`side IN ('Debit', 'Credit')`); indexes `(account_code, effective_at)`, `(wallet_id, effective_at)`, `(account_code, source_id)` |
| `payout_outcomes` | keyed by withdrawal id |
| `wallet_balance_reports` | keyed by top-up id; index `(wallet_id, as_of)` |
| `inbox_messages` | Mehedi.EventBus.Outbox inbox |

**Database guards** (`LedgerGuards`, in the migration):

- `accounting_reject_change()`: `BEFORE UPDATE OR DELETE` row triggers (`{table}_append_only`) and
  `BEFORE TRUNCATE` statement triggers (`{table}_no_truncate`) on `journal_entries`, `journal_lines`,
  `payout_outcomes` and `wallet_balance_reports`, raising SQLSTATE 55000.
- `accounting_check_entry_balanced()`: deferred constraint triggers `journal_entries_balanced` and
  `journal_lines_balanced` (`AFTER INSERT ... DEFERRABLE INITIALLY DEFERRED`) check at commit that each entry has at
  least two lines, debits = credits = the entry's amount, and that every line's currency, effective time and (except
  reversals) source id match the entry.

The `UnitOfWork` also refuses modified or deleted tracked rows and turns a unique violation (SQLSTATE 23505) into
`DuplicateEntryException`.

## 8. Key sequences

### Withdrawal with the payout result arriving first

```mermaid
sequenceDiagram
    participant K as Kafka
    participant W as Accounting.Worker
    participant H as RecordAccountingEventCommandHandler
    participant DB as accounting DB
    K->>W: wallet.payout-requested.v1 (payout.requests)
    W->>H: Posting withdrawal-hold
    H->>DB: Dr customer-wallets / Cr customer-holds
    K->>W: payout.succeeded.v1 (payout.results)
    W->>H: PayoutOutcome + SettleWithdrawalId
    H->>DB: record PayoutOutcome (succeeded)
    H->>DB: find withdrawal entry: withdrawal-hold, amount known
    H->>DB: payout-settled: Dr payout-clearing / Cr bank-settlement
    K->>W: wallet.withdrawal-completed.v1 (wallet.events)
    W->>H: Posting withdrawal-completed
    H->>DB: Dr customer-holds / Cr payout-clearing
    Note over DB: payout-clearing nets to zero for this withdrawal
```

If `payout.succeeded.v1` arrives before any withdrawal entry, the outcome is recorded and the bank leg is posted by
the first withdrawal event that brings the amount; until then the reconciliation lists it as an unsettled payout.

### Operator reversal

```mermaid
sequenceDiagram
    participant O as Operator
    participant A as Accounting.API
    participant H as ReverseEntryCommandHandler
    participant DB as accounting DB
    O->>A: POST /api/journal-entries/{id}/reversal {reason}
    A->>H: ReverseEntryCommand (RequestedBy = token sub)
    H->>DB: find original
    H->>DB: reversal IdFor("reversal", id) exists?
    alt exists
        H-->>A: existing (200)
    else
        H->>DB: insert reversal (sides swapped, effective now)
        DB-->>H: commit (balance trigger checks)
        H-->>A: created (201)
    end
```

## 9. Background processing

`Accounting.Worker` runs the Kafka consumer behind the inbox. The one-shot `accounting-migrate` (Accounting.API
with `--migrate`) applies the migrations; API and worker start after it. No scheduled jobs; reconciliation is
computed on request.

## 10. Configuration

| Key | Notes |
|---|---|
| `ConnectionStrings:AccountingConnection` | database `accounting` through PgBouncer |
| `ConnectionStrings:Kafka` | the broker |
| `Messaging:Consumer:Enabled` / `GroupId` / `DeadLetterTopic` / `MaxAttempts` | `true` / `accounting` / `accounting.dlq` / `5` (`Enabled=false` in Testing) |
| `Auth:*` | Chabi token verification (`Enabled`, `Authority`, `Issuer`, `Audiences`, ...); off in Development, Docker, Testing |
| `Database:MigrateOnStartup` | `false` (compose: `accounting-migrate`, `--migrate`) |
| `Observability:*`, `OTEL_EXPORTER_OTLP_*` | OTLP export |

## 11. Error handling and resilience

- Idempotent on business state on top of the inbox: an existing business key, balance report or payout outcome is a
  no-op, so the same fact under a new event id posts nothing.
- Concurrent duplicates: both pass the existence check, the unique index lets one commit, the other gets
  `DuplicateEntryException`, the consumer retries, and the retry finds the entry.
- Late or contradicting ends of a finished transfer or withdrawal are logged as warnings and ignored, never posted
  and never dead-lettered.
- Anything else that keeps failing is retried by the consumer and then dead-lettered to `accounting.dlq`.
- No `EnableRetryOnFailure`; balance and append-only rules hold even against a bug in the application, because the
  database enforces them.

## 12. Observability

OpenTelemetry over OTLP: traces from the `Accounting` and `Mehedi.EventBus` activity sources, ASP.NET Core and
HttpClient; metrics from the `Accounting` meter, ASP.NET Core, HttpClient and the runtime. Service names
`accounting-api` and `accounting-worker` are set in `appsettings.json` (`Observability:ServiceName`). Overlay
`compose.accounting.observability.yml`. The reconciliation report is the business health signal.

## 13. Testing

| Project | What |
|---|---|
| `Accounting.Domain.UnitTests` | `JournalEntryTests`, `SettlementTests`, `DomainDependencyTests` |
| `Accounting.Application.UnitTests` | every posting rule (`PostingTests`), reports (`ReportTests`) |
| `Accounting.Infrastructure.UnitTests` | ledger store on SQLite, migrations up to date (`WriteModelTests`) |
| `Accounting.API.Tests` | ledger API on SQLite, auth with a test RSA key, host |
| `Accounting.Worker.Tests` | dispatcher and inbox on SQLite, host |
| `Accounting.Infrastructure.IntegrationTests` | Testcontainers PostgreSQL: the triggers (`LedgerGuardTests`) and idempotency under redelivery and concurrency |

Fast run: `dotnet test Accounting.slnx --filter "Category!=Integration&Category!=E2E"`. CI:
`.github/workflows/accounting-ci.yml`. The cross-service storyline E2E runs with the `accounting` overlay.

## 14. Known limitations

- `payout.succeeded.v1` / `payout.failed.v1` carry no amount, so the bank leg may wait for Wallet's events.
- No card settlement event: `card-clearing` only grows and `bank-settlement` goes into credit.
- No fee events, so no revenue account.
- Only `wallet.topped-up.v1` reports a balance, so the wallet check runs at each wallet's latest top-up.
- The table owner (role `accounting`) could drop a trigger; a non-owning runtime role is not built yet.
- No daily close (period-end snapshot of balances).
