# Accounting service

> **Status: implemented** (general ledger, trial balance, reconciliation, reversals). See the
> [wallet design](../../docs/wallet/README.md) and the [event contract](../../docs/events.md).

The business's **general ledger**. Wallet keeps a double-entry ledger per wallet (what each customer has); nobody kept
the books of the business: how much is owed to customers in total, how much of it is on hold, what the card gateway
owes us, what left the bank. Accounting builds those books from the published integration events only (never from
another service's database), checks that they balance, and reconciles them against what Wallet and Payout reported.

Pattern it teaches: a **downstream ledger built from events**: posting rules per event, balanced and append-only
journal entries (enforced in the domain *and* in the database), business-key idempotency that survives redelivery,
republishing and any arrival order across four topics, a clearing account where two services' views of one fact meet,
and reconciliation as a report rather than a hope.

Owns: `JournalEntry` (with its `JournalLine`s), the chart of accounts, and two settlement records (`PayoutOutcome`,
`WalletBalanceReport`).

## Chart of accounts

Seeded by the initial migration (table `accounts`) from `ChartOfAccounts` in the Domain. Money is in minor units
(poisha; 1 BDT = 100) and every entry carries its currency (BDT only today: the chart's `FunctionalCurrency`, which
an empty ledger's balances are shown in). Amounts and currencies are the `Money` and `Currency` value objects in the
Domain; the columns stay `bigint` and `varchar(3)`.

| Number | Code | Type | Meaning |
|---|---|---|---|
| 1100 | `card-clearing` | Asset | Due from the card gateway for approved top-ups, until it settles to the bank |
| 1200 | `bank-settlement` | Asset | Our settlement account at the bank; confirmed payouts are paid from it |
| 2100 | `customer-wallets` | Liability | Owed to customers and spendable: all wallets' available balances |
| 2110 | `customer-holds` | Liability | Owed to customers but on hold: transfers in screening, withdrawals waiting for the bank |
| 2200 | `payout-clearing` | Liability | Clearing between Wallet (captured a withdrawal) and Payout (the bank paid it); zero when they agree |

The two customer accounts are **sub-ledgers**: every line on them names the wallet. A wallet's
`customer-wallets + customer-holds` is exactly Wallet's `Balance` (holds included); `customer-wallets` alone is its
available balance. There are no fee, revenue or equity accounts: no event carries a fee, and amounts are never invented.

**Deviation from the brief**: the brief named `payouts-in-transit` ("sent to the bank, not yet confirmed"). With
today's events, money sent to the bank but not confirmed *is* the withdrawal's hold (`customer-holds`): Wallet holds
it from `wallet.payout-requested.v1` until Payout answers. What does need an account of its own is the point where two
services report the same payout: Payout's `payout.succeeded.v1` (the bank paid) and Wallet's
`wallet.withdrawal-completed.v1` (Wallet captured the hold). They post to `payout-clearing` from opposite sides, so it
nets to zero per withdrawal when both agree, whatever order they arrive in, and a non-zero item is a reconciliation
finding. Holds are a liability account with the wallet as sub-ledger (not a separate sub-ledger table), so they
appear in the trial balance.

## Posting rules

`PostingPolicy` (Domain) drafts the entry of each business fact and owns which outcomes exclude each other;
`SettlementPolicy` (Domain) decides when a withdrawal's bank leg is due. `AccountingEventTranslator` (Application) only
translates each event's payload into their inputs (ids, `Money`) and one command; the handler loads the entries about
the source, asks the policies and saves. Every rule is unit-tested in the Domain. Kind (`EntryKind`, stored as its
code) + source id is the entry's **business key** (unique index), and the entry id is derived from it (UUID v8 of
`SHA-256("journal-entry:{kind}:{sourceId}")`), so the same fact always has the same id.

| Event (topic) | Entry kind, source id | Debit | Credit |
|---|---|---|---|
| `wallet.topped-up.v1` (`wallet.events`) | `top-up`, topUpId | `card-clearing` | `customer-wallets` (wallet) |
| `wallet.transfer-screening-requested.v1` (`screening.requests`) | `transfer-hold`, transferId | `customer-wallets` (sender) | `customer-holds` (sender) |
| `wallet.transfer-completed.v1` (`wallet.events`) | `transfer-completed`, transferId | `customer-holds` (sender) | `customer-wallets` (recipient) |
| `wallet.transfer-rejected.v1` (`wallet.events`) | `transfer-released`, transferId | `customer-holds` (sender) | `customer-wallets` (sender) |
| `wallet.payout-requested.v1` (`payout.requests`) | `withdrawal-hold`, withdrawalId | `customer-wallets` | `customer-holds` |
| `wallet.withdrawal-completed.v1` (`wallet.events`) | `withdrawal-completed`, withdrawalId | `customer-holds` | `payout-clearing` |
| `wallet.withdrawal-failed.v1` (`wallet.events`) | `withdrawal-released`, withdrawalId | `customer-holds` | `customer-wallets` |
| `payout.succeeded.v1` (`payout.results`) | `payout-settled`, withdrawalId (amount: see below) | `payout-clearing` | `bank-settlement` |
| `payout.failed.v1` (`payout.results`) | no entry: recorded in `payout_outcomes` (Wallet's `withdrawal-failed` releases the hold) | | |
| operator reversal (API) | `reversal`, the reversed entry's id | the original's credits | the original's debits |

- A transfer moves money between two customers' sub-ledgers; the total owed to customers does not change.
- `wallet.topped-up.v1` also stores the `balance` Wallet reported (`wallet_balance_reports`), the checkpoint for the
  wallet reconciliation. `wallet.opened.v1` and screening/KYC events post nothing (no money moves) and are skipped.
- **`payout.succeeded.v1` carries no amount.** Accounting records the outcome (`payout_outcomes`) and posts the bank
  leg with the amount of the withdrawal's own entries (any of Wallet's three withdrawal events), as soon as both are
  known. If the payout result arrives first, the bank leg waits (listed as an *unsettled payout* in the
  reconciliation) and is posted by the first withdrawal event that brings the amount. The contract change that would
  remove this wait is listed under [Contract gaps](#contract-gaps).
- A late or contradicting end of a finished transfer or withdrawal (`transfer-rejected` after `transfer-completed`,
  `withdrawal-completed` after `withdrawal-released`, a `payout.failed` after a recorded success) is logged as a
  warning and ignored, never posted, never dead-lettered. The database backs the exclusion: a filtered unique index
  per pair (`ux_journal_entries_transfer_outcome`, `ux_journal_entries_withdrawal_outcome`: one row per `source_id`
  where `kind` is either end), so two consumers racing with both ends cannot both commit. The migration that adds them
  (`ExclusiveOutcomeIndexes`) fails on a ledger that already holds both ends for one source id; its comment has the
  query to run before deploying on an existing database.
- `card-clearing` grows and `bank-settlement` goes into credit, because the card gateway's settlement to the bank (Dr
  `bank-settlement` / Cr `card-clearing`) and any funding of the bank account are not events today.

## Invariants: balanced and append-only

| Rule | Domain (`JournalEntry`) | Database (initial migration, `LedgerGuards`) |
|---|---|---|
| At least two lines, amounts > 0, debits = credits | `Post`/`Reverse` throw `DomainException` | deferred constraint trigger `journal_*_balanced` checks each entry at commit (also amount = debits, lines' currency/time/source = the entry's); check constraints `amount > 0`, `side IN ('Debit','Credit')` |
| Accounts from the chart | `ChartOfAccounts.Find` | foreign key `journal_lines.account_code → accounts.code` |
| Customer lines name a wallet, others never | checked per line | |
| One entry per business key | `PostingPolicy.Decide` on the source's entries before posting | unique index `(kind, source_id)`; primary key = derived id |
| A transfer or withdrawal ends one way | `PostingPolicy.Decide` (`ExclusiveOutcomes`) | filtered unique indexes on `source_id` per pair of ends |
| Append-only | no method changes an entry; repositories have no update/delete; the unit of work refuses modified or deleted rows | `BEFORE UPDATE OR DELETE` row triggers and `BEFORE TRUNCATE` statement triggers on `journal_entries`, `journal_lines`, `payout_outcomes`, `wallet_balance_reports` (SQLSTATE 55000) |
| Corrections | `Reverse`: a new entry with the sides swapped, effective now; a reversal cannot be reversed; an entry is reversed at most once (business key `reversal` + original id) | the same unique index |

The tables' owner (role `accounting`, which also runs the migrations) could drop a trigger; that is a schema change and
goes through a reviewed migration. A separate, non-owning runtime role would close that gap (see the to-do list).

## Idempotency

Following [docs/idempotency.md](../../docs/idempotency.md):

- **Messages**: Accounting.Worker (group `accounting`) runs behind Mehedi.EventBus.Outbox's inbox, so a redelivered
  event id is dropped in the same transaction as the posting. On top, every handler is idempotent on **business
  state**: an entry whose business key exists, a balance report for a known top-up, a payout outcome already recorded
  are no-ops. So the same fact republished under a new event id posts nothing.
- **Concurrent duplicates**: two consumers posting the same fact at once both pass the existence check; the unique
  index lets one commit, the other fails (`DuplicateEntryException`), the transport retries it, and the retry finds the
  entry and does nothing. Two consumers posting *opposite* ends of one transfer or withdrawal at once meet the same
  way on the filtered outcome index; the retry finds the winner's end and ignores itself as a contradiction.
- **Out of order**: four topics, no ordering between them. Every rule posts on its own, holds and releases net per
  transfer or withdrawal whatever the order, and the bank leg waits for whichever of its two inputs comes last.
- **Requests**: the only `POST` is a state transition (reverse an entry), idempotent by state: asking again returns
  the existing reversal with `200` (the first answer is `201`), so it needs no `Idempotency-Key`.

## Reconciliation

`GET /api/reconciliation` computes, now:

| Check | How | Finding |
|---|---|---|
| Trial balance | debits = credits per currency over all lines | `trialBalance.balanced = false` |
| Wallets | for every wallet, the latest balance Wallet reported (`wallet.topped-up.v1`) against the wallet's sub-ledger (`customer-wallets + customer-holds`) as of that top-up's `occurred-on` | `wallets.mismatches` (difference = ledger − reported) |
| Payout clearing | `payout-clearing` per withdrawal not netting to zero | `paid-by-bank-not-captured-by-wallet` or `captured-by-wallet-not-confirmed-by-bank` |
| Unsettled payouts | payouts the bank confirmed whose amount is not known yet | `unsettledPayouts` |
| Contradictions | Payout said failed but Wallet captured, or succeeded but Wallet released | `contradictions` |
| Open holds | `customer-holds` per transfer or withdrawal not netting to zero, oldest first, with the wallet | `openHolds` (ageing) |

`clean` is true when the trial balance balances and there is no wallet mismatch and no contradiction. Clearing items,
unsettled payouts and open holds are usually timing (a saga in flight) and are listed with their age; one that stays
is a finding. Lists stop at 100 items. A reversal of a top-up shows up as a wallet mismatch, as it should: Wallet still
reports the money.

## HTTP API

Port `127.0.0.1:18087` in compose (`accounting-api:8080`; the gateway routes `/accounting/**` there). All reads need
`accounting:read`, the reversal `accounting:adjust` alone (its own controller, so the read policy does not apply to it; both in the `operator` role of `identity-init`); auth is off in
Development, Docker and Testing. Times are UTC; `asOf` filters by the entries' business time (`occurred-on`), and an
`asOf` balance includes the entries effective at or before it.

| Endpoint | Answer |
|---|---|
| `GET /api/accounts` | the chart of accounts |
| `GET /api/accounts/{code}/balance?asOf=` | one account's debits, credits and balance per currency (404 for an unknown code) |
| `GET /api/balances?asOf=` | every account's balance |
| `GET /api/trial-balance?asOf=` | every account's debits and credits, totals per currency, `balanced` |
| `GET /api/journal-entries?kind=&account=&walletId=&sourceId=&from=&to=&page=1&pageSize=50` | entries with lines, newest first (`pageSize` ≤ 200), `total` |
| `GET /api/journal-entries/{id}` | one entry with its lines, and `reversedByEntryId` |
| `POST /api/journal-entries/{id}/reversal` `{"reason":"…"}` | `201` the new reversal, `200` the existing one, `404`, `409` (a reversal), `400` (no reason) |
| `GET /api/reconciliation` | the report above |
| `GET /api/me` | the caller's token as seen by the API |
| `GET /health/live`, `/health/ready` | probes (anonymous) |

A reversal's `postedBy` is the operator's token `sub` (pseudonymous). No endpoint shows personal data: the ledger holds
ids, amounts, currencies, reason codes and times only.

## Contract gaps

Found while mapping [docs/events.md](../../docs/events.md); none is guessed around:

1. **`payout.succeeded.v1` / `payout.failed.v1` carry no `amount` and `currency`.** Accounting takes them from
   Wallet's withdrawal events, so a bank leg can wait. Proposed additive change (stays v1): add `amount` (long) and
   `currency` to both, from the `Payout` aggregate. Then the bank leg posts from Payout's own figure, and a difference
   between Payout's and Wallet's amount becomes a reconciliation item.
2. **No card settlement event.** Nothing says when the card gateway pays the top-ups out to our bank, so
   `card-clearing` only grows. A `payments.card-settled.v1` (batch id, amount, currency, period) would post Dr
   `bank-settlement` / Cr `card-clearing`.
3. **No fees.** No event carries a fee or revenue amount, so there is no revenue account.
4. **Only top-ups report a balance.** The wallet check runs at each wallet's latest top-up. A `balance` (after) on
   `wallet.transfer-completed.v1` (both wallets) and `wallet.withdrawal-completed.v1` would let it check after every
   movement.

## Run it

```bash
dotnet build Accounting.slnx
dotnet test  Accounting.slnx --filter "Category!=Integration&Category!=E2E"   # fast: domain, application, SQLite API/worker
dotnet test  tests/Accounting.Infrastructure.IntegrationTests                  # Testcontainers PostgreSQL: needs Docker

# migrations (Accounting.API is the startup project)
dotnet ef migrations add <Name> --project src/Infrastructures/Accounting.Infrastructure \
  --startup-project src/Presentation/Accounting.API --output-dir Persistence/Migrations

# in the stack (from the repo root): API on http://localhost:18087
devops/scripts/up.sh postgres wallet screening payout accounting
curl -s localhost:18087/api/trial-balance
curl -s localhost:18087/api/reconciliation
```

In compose the one-shot `accounting-migrate` (the API image with `--migrate`) applies the migrations once; API and
worker start after it (`Database:MigrateOnStartup` stays for a single instance run by hand). Configuration: `ConnectionStrings:AccountingConnection` (through PgBouncer, transaction mode),
`ConnectionStrings:Kafka`, `Messaging:Consumer:*` (group `accounting`, dead letters `accounting.dlq`, `MaxAttempts`),
`Auth:*`, `Observability:*`.

## Layout

```text
src/Core/Accounting.Domain                    Accounts/ (chart), Journal/ (JournalEntry, JournalLine, EntryKind, PostingPolicy,
                                              port), Settlements/ (PayoutOutcome, WalletBalanceReport, SettlementPolicy,
                                              port), Monetary/ (Money, Currency), SeedWork/
src/Application/Accounting.Application        IntegrationEvents/ (topics, consumed events, AccountingEventTranslator,
                                              AccountingConsumer), UseCases/Posting (RecordAccountingEventCommand),
                                              UseCases/Journal (ReverseEntryCommand), UseCases/Reports (queries, DTOs, LedgerReports)
src/Infrastructures/Accounting.Infrastructure Persistence/ (DbContext, configurations, repositories, unit of work,
                                              queries, LedgerGuards, migrations), Messaging/, Authentication/, Observability/
src/Presentation/Accounting.API               LedgerController, /api/me, health
src/Presentation/Accounting.Worker            the consumer host
tests/                                        Domain, Application, Infrastructure (unit: SQLite; integration: PostgreSQL),
                                              API (SQLite), Worker (dispatcher + inbox on SQLite)
```

Not built (yet): a daily close (period-end snapshot of balances) and a non-owning runtime database role; both are on
the [to-do list](../../docs/development-todo.md).
