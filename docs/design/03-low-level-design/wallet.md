# Wallet: low-level design

Source: `microservices/Wallet`. Detailed references: [README](../../../microservices/Wallet/README.md),
[HTTP API](../../../microservices/Wallet/docs/api.md), [wallet design](../../wallet/README.md) (cases 1, 3, 4-5, 6),
[event contract](../../events.md), [idempotency](../../idempotency.md). Shared conventions:
[README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

Wallet owns the money. It opens a wallet for every verified customer, credits top-ups once the card gateway (the
Partners service, reached over Kafka) approves them, and orchestrates the two sagas that move money out of a wallet: peer-to-peer transfers (screened by Screening) and
withdrawals (paid out by Payout).

Owns: `WalletAccount` (with its `Hold`s; `Money` in BDT minor units), `TopUp`, `Transfer` and `Withdrawal` (saga
state), `LedgerEntry` (append-only double-entry ledger), `VerifiedCustomer` (the customers KYC verified), the database
`wallet` and the topics `wallet.events`, `partners.card-charge-requests`, `screening.requests` and `payout.requests`
(as producer). Clients reach its API through the gateway (`/wallet/...`, prefix stripped). Optionally (overlay
`scylla`) it also owns the activity feed: a read model in the ScyllaDB keyspace `wallet_activity`, projected from its
own `wallet.events`.

Never:

- debits money up front for a transfer or withdrawal (it places a hold, then captures or releases it);
- lets a balance go negative, or a posting not sum to zero;
- calls another service or a partner over HTTP (Kafka only: the card gateway is asked on
  `partners.card-charge-requests`); decides screening or talks to a bank itself;
- fails a top-up or withdrawal on a timer (only a transfer waiting for Screening times out);
- opens a wallet over HTTP (only `kyc.customer-verified.v1` opens one);
- logs `bankAccountRef` or personal data.

## 2. Project structure

```text
src/
├── Core/Wallet.Domain                 Wallets/ (WalletAccount, Hold, Money, events), TopUps/, Transfers/,
│                                      Withdrawals/, Ledger/ (LedgerEntry, Posting, ILedger), Customers/VerifiedCustomer,
│                                      SeedWork
├── Application/Wallet.Application     UseCases/{Wallets,TopUps,Transfers,Withdrawals,Activity}, Idempotency/,
│                                      Sagas/SagaOptions, Abstractions/ (IIdempotencyStore, ICurrentCaller,
│                                      Activity/IWalletActivityStore), IntegrationEvents/ (published,
│                                      Consumed/, WalletIntegrationEventMapper, WalletTopics), Behaviors/ValidationBehavior
├── Infrastructures/Wallet.Infrastructure   Persistence/ (WalletDbContext, configurations, repositories, UnitOfWork,
│                                      IdempotencyKeyCleanupService, PendingSagaStatisticsReader, migrations),
│                                      Sagas/TransferTimeoutService, Monitoring/PendingSagaMonitor, Authentication/,
│                                      Messaging/ConsumerSettings, Observability/, Activity/ (ScyllaSession,
│                                      ScyllaWalletActivityStore, WalletActivitySchema, WalletActivityConsumer, options,
│                                      metrics, the disabled store)
└── Presentation/
    ├── Wallet.API                     WalletsController (incl. POST top-ups), TopUpsController, TransfersController,
    │                                  WithdrawalsController, /api/me, health
    └── Wallet.Worker                  Kafka consumers behind the inbox, transfer timeout sweep, stuck-saga gauges;
                                       /health/* only
```

`Wallet.API / Wallet.Worker → Wallet.Infrastructure → Wallet.Application → Wallet.Domain`. The Domain depends only on
`Mehedi.Core.SharedKernel` (plus a local `AggregateRoot` and `DomainException`); `DomainDependencyTests` enforces it.

## 3. Domain model

```mermaid
classDiagram
    class WalletAccount {
        <<aggregate root>>
        Guid Id
        Guid CustomerId
        string? OwnerId
        Money Balance
        Money AvailableBalance
        int Version
        Open(walletId, customerId, clock, ownerId)$
        TopUp(topUpId, amount, clock) Posting
        Credit(amount)
        PlaceHold(holdId, amount, reason, reasonId, clock) Hold
        CaptureHold(holdId, clock) Money
        ReleaseHold(holdId, clock)
    }
    class Hold {
        <<entity>>
        Money Amount
        HoldReason Reason
        Guid ReasonId
        HoldStatus Status
    }
    class TopUp {
        <<aggregate root>>
        Guid WalletId
        Money Amount
        TopUpStatus Status
        string? DeclineReason
        string? CardReference
        Request(topUpId, wallet, amount, clock)$
        Complete(wallet, cardReference, clock) Posting
        Decline(reasonCode, clock)
    }
    class Transfer {
        <<aggregate root>>
        Guid FromWalletId
        Guid ToWalletId
        Money Amount
        Guid HoldId
        TransferStatus Status
        string? RejectionReason
        Request(id, sender, recipient, amount, clock)$
        Complete(sender, recipient, clock) Posting
        Reject(sender, reasonCode, clock)
        Expire(sender, clock)
    }
    class Withdrawal {
        <<aggregate root>>
        Guid WalletId
        Money Amount
        string BankAccountRef
        Guid HoldId
        WithdrawalStatus Status
        string? FailureReason
        Request(...)$
        Complete(wallet, clock) Posting
        Fail(wallet, reasonCode, clock)
    }
    class Posting {
        Guid Id
        PostingKind Kind
        TopUp(...)$
        Transfer(...)$
        Withdrawal(...)$
    }
    class LedgerEntry {
        <<entity, append only>>
        Guid PostingId
        LedgerAccount Account
        Guid? WalletId
        long AmountMinor
    }
    class VerifiedCustomer { <<aggregate root>> }
    WalletAccount "1" *-- "*" Hold
    TopUp ..> WalletAccount : credits on approval
    Transfer ..> WalletAccount : hold on sender
    Withdrawal ..> WalletAccount : hold on wallet
    Posting "1" *-- "2..*" LedgerEntry
    WalletAccount ..> VerifiedCustomer : customer_id FK
```

- **`Money`** (value object): non-negative minor units, `BDT` only; `Subtract` refuses a negative result.
- **`WalletAccount`**: `AvailableBalance = Balance - open holds`. A top-up is more than zero and at most
  `MaxTopUp` (100,000,000 minor units); a hold is more than zero and at most the available balance ("Not enough
  available balance."). `CaptureHold` debits the balance by the held amount; `ReleaseHold` frees it. A hold closes once
  (`DomainException` "The hold is already captured/released").
- **`Hold`**: `HoldReason` `Transfer` | `Withdrawal` with the reason's id; `HoldStatus` `Open` → `Captured` |
  `Released`.
- **`Posting`**: the legs of one top-up, transfer or withdrawal; must sum to zero and have no zero line.
  `LedgerAccount` `Wallet` | `CardGateway` | `Bank`; `PostingKind` `TopUp` | `Transfer` | `Withdrawal`.
  Top-up: wallet +, card gateway -. Transfer: sender -, recipient +. Withdrawal: wallet -, bank +.
- **`TopUp`** (`Pending` → `Completed` | `Declined`): `Request` checks the amount (more than zero, at most
  `MaxTopUp`) and raises `TopUpRequestedDomainEvent` (mapped to the card charge request); nothing is credited yet.
  `Complete` calls `WalletAccount.TopUp` (credit and posting) and keeps the card reference; `Decline` stores the
  gateway's reason code (normalised, at most 100 characters) and raises `TopUpDeclinedDomainEvent`. Only a `Pending`
  top-up can finish.
- **`Transfer`** needs two different wallets and an amount above zero; `Request` places the hold on the sender.
  `Complete` captures the hold, credits the recipient and returns the posting; `Reject` releases the hold and stores
  Screening's reason code (normalised, at most 100 characters); `Expire` is `Reject` with `screening-timeout`
(`HasTimedOut(cutoff)`: still in `Screening` and created at or before the cutoff). Only a `Screening` transfer can
finish.
- **`Withdrawal`** needs an amount above zero and a `bankAccountRef` of 1 to 64 characters; `Complete` captures and
  posts, `Fail` releases. Only a `PayoutPending` withdrawal can finish.
- A transfer changes two `WalletAccount` aggregates in one transaction: a deliberate decision, since both live in one
  database (wallet design, "Decisions").

```mermaid
stateDiagram-v2
    state "TopUp" as U {
        [*] --> Pending: Request (charge request staged)
        Pending --> UCompleted: partners.card-charge-approved.v1 (credit, post)
        Pending --> Declined: partners.card-charge-declined.v1
        state "Completed" as UCompleted
    }
    state "Transfer" as T {
        [*] --> Screening: Request (hold placed)
        Screening --> Completed: screening.transfer-cleared.v1, one shard (capture, credit, post)
        Screening --> Settling: screening.transfer-cleared.v1, two legs (capture, debit into clearing)
        Settling --> Completed: wallet.transfer-credited.v1
        Settling --> Rejected: wallet.transfer-credit-refused.v1 (refund from clearing)
        Screening --> Rejected: screening.transfer-flagged.v1 (release)
        Screening --> Rejected: Sagas TransferTimeout, screening-timeout (release)
    }
    state "Withdrawal" as W {
        [*] --> PayoutPending: Request (hold placed)
        PayoutPending --> WCompleted: payout.succeeded.v1 (capture, post)
        PayoutPending --> Failed: payout.failed.v1 (release)
        state "Completed" as WCompleted
    }
```

Domain events: `WalletOpenedDomainEvent`, `WalletToppedUpDomainEvent`, `TopUpRequestedDomainEvent`,
`TopUpDeclinedDomainEvent`, `HoldPlacedDomainEvent`,
`HoldCapturedDomainEvent`, `HoldReleasedDomainEvent`, `TransferRequested/Completed/RejectedDomainEvent`,
`WithdrawalRequested/Completed/FailedDomainEvent`. Hold events stay internal (not mapped).

## 4. Application layer

Pipeline: `LoggingBehavior` (Mehedi.Application.SharedKernel) → `ValidationBehavior` (local) → handler.

| Request | Handler | Validation | Result and errors |
|---|---|---|---|
| `TopUpWalletCommand(WalletId, Amount, IdempotencyKey)` | `TopUpWalletCommandHandler` | `TopUpWalletCommandValidator`: amount 1..`MaxTopUp`, key 1..200 | `Result<IdempotentResponse<TopUpAcceptedResponse>>` (`{ topUpId, "Pending" }`, `202`); `NotFound`, `Forbidden` (`CanOperate`), `Conflict` (rule, a racing request with the same key) |
| `CompleteTopUpCommand(TopUpId, Amount, Currency, CardReference)` / `DeclineTopUpCommand(TopUpId, ReasonCode)` | `CardChargeResultHandlers` | validators | `Result<Unit>`: `NotFound`, `Error` (approval for another amount or currency, wallet missing), `Conflict` (concurrency); a finished top-up is a logged no-op |
| `ExpireTransferCommand(TransferId)` | `ExpireTransferCommandHandler` | validator | `Result<Unit>`: re-checks `HasTimedOut` (a result that arrived meanwhile wins), then rejects with `screening-timeout`; `Conflict` on a race with a result (next sweep retries) |
| `RequestTransferCommand(FromWalletId, ToWalletId, Amount, IdempotencyKey)` | `RequestTransferCommandHandler` | different wallets, amount > 0, key | `Result<IdempotentResponse<TransferAcceptedResponse>>`; `NotFound` (either wallet), `Forbidden` (sender), `Conflict` |
| `RequestWithdrawalCommand(WalletId, Amount, BankAccountRef, IdempotencyKey)` | `RequestWithdrawalCommandHandler` | amount > 0, ref 1..64, key | `Result<IdempotentResponse<WithdrawalAcceptedResponse>>`; as above |
| `OpenWalletCommand(CustomerId, VerifiedOn, OwnerId)` | `OpenWalletCommandHandler` | `OpenWalletCommandValidator` | `Result<Guid>`: records the `VerifiedCustomer` if new, returns the existing wallet if there is one, `Conflict` on a racing open |
| `CompleteTransferCommand` / `RejectTransferCommand` | `TransferScreeningResultHandlers` | validators | `Result<Unit>`: `NotFound`, `Error` (wallet missing), `Conflict` (concurrency); a finished transfer is a logged no-op |
| `CompleteWithdrawalCommand` / `FailWithdrawalCommand` | `PayoutResultHandlers` | validators | as above, for withdrawals |
| `GetWalletQuery`, `GetMyWalletQuery`, `GetWalletByCustomerQuery`, `GetLedgerQuery` | `WalletQueryHandlers` | customer id not empty; ledger `limit` 1..500 | `WalletResponse`, `WalletLookup` (full or summary), `LedgerEntryResponse[]` newest first |
| `GetTopUpQuery` | `GetTopUpQueryHandler` | - | `TopUpResponse`; wallet owner or operator |
| `GetTransferQuery` | `GetTransferQueryHandler` | - | sender's or recipient's owner, or operator |
| `GetWithdrawalQuery` | `GetWithdrawalQueryHandler` | - | wallet owner or operator |
| `GetWalletActivityQuery(walletId, limit, pageState)` | `GetWalletActivityQueryHandler` | limit 1..500, `pageState` well formed | `WalletActivityPageResponse`; owner or `wallet:read` |
| `ProjectWalletActivityCommand(event)` | `ProjectWalletActivityCommandHandler` | - | `Result<int>` rows written; `Unavailable` when the feed is off or its store is down |

Queries read through `IWalletReadStore` (`Abstractions/IWalletReadStore.cs`), never the domain repositories: wallets
(by id, customer, owner), the ledger, transfers, top-ups and withdrawals, untracked. The write ports keep only what
commands need (the lists and the owner lookup moved to the read store). `IReadConsistency`
(`Abstractions/ReadConsistency`) is the read-your-writes port: the write position after a commit and the wait for the
standby; `ReadPosition` is its token (`hex/hex`, validated). Neither touches the Domain.

Activity feed (`UseCases/Activity`, port `IWalletActivityStore`): `WalletActivityProjection.EntriesFor(event)` turns a
`wallet.*` integration event into `WalletActivityEntry` rows (one per wallet it touches: a completed transfer gives the
sender's `transfer-sent` and the recipient's `transfer-received`), keyed by wallet, month (`yyyyMM` of `occurredAt`)
and event id. The query checks, in order: feed off (`Unavailable`, "turned off"), wallet unknown (`NotFound`, read
through `IWalletReadStore`), `CanRead` (`Forbidden`), a `pageState` minted for another wallet or one the store rejects
(`Invalid`), store down (`Unavailable`). `WalletActivityPageToken` is the opaque `pageState`: base64url of a version
byte, the wallet id, the month and the store's cursor, so a token cannot be replayed against another wallet.

Ownership: `ICurrentCaller` with the extensions `CanRead(ownerId)` and `CanOperate(ownerId)`: the owner (token `sub`
= `ownerId`), `wallet:read` operators read any wallet, `wallet:operate` operators also move money; with auth off every
caller may. Ownership is checked before an idempotency replay.

Idempotency (`Wallet.Application/Idempotency`, `IIdempotencyStore`): the key is scoped as `top-up:{walletId}:{key}`,
`transfer:{fromWalletId}:{key}`, `withdrawal:{walletId}:{key}`; the request hash is SHA-256 of the meaningful fields.
All three `POST`s store the key and response in the same transaction as their change: the `Pending` top-up and its
charge request, or the hold, the saga row and the outbox row. There is no in-flight state; a top-up's replay always
answers the original `202`.

## 5. API

Full contract: [microservices/Wallet/docs/api.md](../../../microservices/Wallet/docs/api.md).

| Method | Route | Who | Request | Success | Errors | Idempotency |
|---|---|---|---|---|---|---|
| `GET` | `/api/wallets/me` | signed-in user | - | `200` `WalletResponse` | `404` | - |
| `GET` | `/api/wallets?customerId=` | signed-in user | - | `200` full (owner, operator) or `{ walletId, customerId, currency }` | `400`, `404` | - |
| `GET` | `/api/wallets/{walletId}` | owner, `wallet:read` | - | `200` | `403`, `404` | - |
| `GET` | `/api/wallets/{walletId}/ledger?limit=50` | owner, `wallet:read` | - | `200` entries | `400`, `403`, `404` | - |
| `GET` | `/api/wallets/{walletId}/activity?limit=50&pageState=` | owner, `wallet:read` | - | `200` `{ items, nextPageState }`, newest first | `400`, `403`, `404`, `503` (feed off: "The activity feed is turned off."; store down) | - |
| `POST` | `/api/wallets/{walletId}/top-ups` | owner, `wallet:operate` | `{ amount }` | `202` `{ topUpId, status: "Pending" }` + `Location: /api/top-ups/{topUpId}` | `400`, `403`, `404`, `409`, `422` | `Idempotency-Key` required |
| `GET` | `/api/top-ups/{topUpId}` | owner, operator | - | `200` `TopUpResponse` (`Pending`, `Completed`, `Declined` with `declineReason`) | `403`, `404` | - |
| `POST` | `/api/transfers` | owner of `fromWalletId`, `wallet:operate` | `{ fromWalletId, toWalletId, amount }` | `202` `{ transferId, status: "Screening" }` + `Location` | `400`, `403`, `404`, `409`, `422` | required |
| `GET` | `/api/transfers/{transferId}` | either side's owner, operator | - | `200` | `403`, `404` | - |
| `POST` | `/api/withdrawals` | owner, `wallet:operate` | `{ walletId, amount, bankAccountRef }` | `202` `{ withdrawalId, status: "PayoutPending" }` + `Location` | `400`, `403`, `404`, `409`, `422` | required |
| `GET` | `/api/withdrawals/{withdrawalId}` | owner, operator | - | `200` | `403`, `404` | - |
| `GET` | `/api/me` | signed-in user | - | `200` caller echo | `401` | - |

Every successful write answers `X-Read-After: <lsn>`; a `GET` that sends it back waits for the standby to replay it
(or reads the primary after `Wallet:ReadConsistency:WaitTimeout`), and a malformed one is `400`
(`Http/ReadAfterMiddleware.cs`, after authorization; section 7).

Amounts are `long` minor units (1 BDT = 100). A declined card is not an error: the top-up ends `Declined`. Through
the gateway every route gets the `/wallet` prefix, and `Location` comes back as `/wallet/api/...`.

## 6. Messaging

Published (outbox, relay in Wallet.API), mapped by `WalletIntegrationEventMapper`:

| Topic | Key | Events |
|---|---|---|
| `wallet.events` | walletId (transfers: the sender's) | `wallet.opened.v1`, `wallet.topped-up.v1`, `wallet.top-up-declined.v1`, `wallet.transfer-completed.v1`, `wallet.transfer-rejected.v1`, `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1` |
| `partners.card-charge-requests` | topUpId | `wallet.card-charge-requested.v1` (`topUpId`, `walletId`, `amount`, `currency`) |
| `screening.requests` | transferId | `wallet.transfer-screening-requested.v1` (transfer, both wallets and customers, amount, currency) |
| `payout.requests` | withdrawalId | `wallet.payout-requested.v1` (`withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` = `bankAccountRef`) |

Consumed by Wallet.Worker, group `wallet`, behind the inbox, dead letters `wallet.dlq`
(`IntegrationEvents/Consumed/WalletConsumers.cs`):

| Topic | Event | Consumer → command |
|---|---|---|
| `kyc.customers` | `kyc.customer-verified.v1` | `CustomerVerifiedConsumer` → `OpenWalletCommand(customerId, occurredOnUtc, ownerId)` |
| `partners.card-charge-results` | `partners.card-charge-approved.v1` / `-declined.v1` | `CardChargeResultConsumer` → `CompleteTopUpCommand` / `DeclineTopUpCommand(reasonCode)` |
| `screening.results` | `screening.transfer-cleared.v1` / `-flagged.v1` | `TransferScreeningResultConsumer` → `CompleteTransferCommand` / `RejectTransferCommand(reasonCode)` |
| `payout.results` | `payout.succeeded.v1` / `payout.failed.v1` | `PayoutResultConsumer` → `CompleteWithdrawalCommand` / `FailWithdrawalCommand(reasonCode)` |

Consumers throw `ConsumerFailedException` on any non-`Ok` result, so a message is never marked handled without its
effect; other events on those topics are skipped.

With the activity feed on (`WalletActivity:Enabled` and the consumer enabled) Wallet.Worker runs a second
`KafkaConsumerService` on `wallet.events`, group `wallet-activity`, with its own `IMessageDispatcher`
(`Activity/WalletActivityConsumer`) and no inbox: the rows are upserts keyed by event id, so a redelivery or a replay
rewrites the same rows. The dispatcher skips event types it does not project, sends `ProjectWalletActivityCommand`,
and while the store is `Unavailable` waits and retries the same message (1 s doubling to 30 s) instead of burning its
attempts into `wallet.dlq`; any other failure throws and goes the usual way (5 attempts, then `wallet.dlq`). Resetting
the group's offsets to the earliest rebuilds the feed for the topic's retention.

## 7. Persistence

`WalletDbContext` on PostgreSQL (`ConnectionStrings:WalletConnection`, database `wallet`, through PgBouncer):

| Table | Key columns | Indexes and constraints |
|---|---|---|
| `verified_customers` | id, verified_on, owner_id | PK id |
| `wallets` | id, customer_id, owner_id, balance_minor, currency, opened_on, `version` | unique `customer_id` (FK to `verified_customers`), index `owner_id`; `version` is the concurrency token |
| `holds` | id, wallet_id, amount_minor, reason, reason_id, status, created_on, closed_on | index `(wallet_id, status)` |
| `ledger_entries` | id, posting_id, kind, account, wallet_id, amount_minor, currency, created_on | unique `(posting_id, wallet_id)`; index `(wallet_id, created_on)`; append only |
| `transfers` | id, from_wallet_id, to_wallet_id, sender_customer_id, recipient_customer_id, amount_minor, currency, hold_id, status, rejection_reason, created_on, updated_on | unique `hold_id`; index `(status, created_on)` (timeout sweep); FKs to wallets and holds |
| `withdrawals` | id, wallet_id, customer_id, amount_minor, currency, bank_account_ref, hold_id, status, failure_reason, created_on, updated_on | unique `hold_id`; index `(status, created_on)` |
| `top_ups` | id, wallet_id, customer_id, amount_minor, currency, status, decline_reason, card_reference, created_on, updated_on | FK `wallet_id`; index `(status, created_on)` (stuck-saga counts) |
| `idempotency_keys` | key (scoped), request_hash, resource_id, response_status, response_body, created_on, `expires_on`, `version` | PK key; index `expires_on`; `version` concurrency token |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

Migrations (`Persistence/Migrations`): `InitialCreate` (outbox, inbox), `WalletCore`, `WalletOwner`,
`IdempotencyExpiry` (key expiry, unique ledger posting per wallet), `AsyncTopUps` (`top_ups`, the `(status,
created_on)` indexes of transfers and withdrawals; drops `idempotency_keys.locked_until` and deletes keys an older
version left in flight). Compose's one-shot `wallet-migrate` (Wallet.API with `--migrate`) applies them.

Read side (`Persistence/Reads`): with `ConnectionStrings:WalletReadConnection` (a PostgreSQL 19 streaming standby,
PgBouncer database `wallet_ro`) the queries read a second `WalletDbContext` on it, registered as a keyed scoped
service (`ReadOnlyWalletContext.ServiceKey`, so EF's tools still see one context type), untracked and with a
`SaveChanges` interceptor that throws. `WalletReadStore` picks its context at the first query: the standby, or the
write context when this request's wait fell back (`ReadRoute`), or always the write context when no read connection
is set. With a standby, a single-row read that finds nothing there is run again on the write context and the request
stays there (`StandbyMissFallback`): no false `404` for a row the standby has not replayed yet; lists are not re-read. Read-your-writes (`PostgresReadConsistency`): after a write, `SELECT pg_current_wal_insert_lsn()` on the write
connection (at or past the commit record); before a `GET` with `X-Read-After`, `WAIT FOR LSN '<lsn>' WITH (MODE
'standby_replay', TIMEOUT '<ms>ms', NO_THROW)` on a plain `NpgsqlConnection` to the read connection, as its own
autocommit statement (WAIT must be top level, with no snapshot or locks held). `ReadAfterWriteRouter` maps `success` /
`not in recovery` to the standby and `timeout` / a failed wait to the primary. WAIT takes no bind parameters, so the
position is a literal; `ReadPosition`'s `\A[0-9A-Fa-f]{1,8}/[0-9A-Fa-f]{1,8}\z` is what makes that safe. Through
PgBouncer the WAIT and the query may use different server connections to the standby, which is fine: replay is per
server.

Activity feed (ScyllaDB, keyspace `wallet_activity`, `NetworkTopologyStrategy`; schema in
`devops/scylla/wallet-activity.cql`, kept equal to `WalletActivitySchema` by a unit test; `scylla-init` creates it):

| Table | Partition key | Clustering | Columns |
|---|---|---|---|
| `activity_by_wallet` | `(wallet_id, month)` | `occurred_at DESC, event_id ASC` | kind, reference_id, counterparty_wallet_id, amount, balance_change, currency, balance_after, reason_code |
| `activity_months` | `wallet_id` | `month DESC` | (none: one marker row per month that has activity) |

A month bucket bounds a partition (a busy wallet does not grow one partition for ever); `activity_months` tells the
reader which buckets to visit, newest first, so a read never scans empty months. Writes are an `INSERT` (an upsert)
of the marker then the row, prepared, idempotent, at `WalletActivity:Consistency` (`LocalQuorum`; with one node RF 1
that is one replica, under `ha` RF 3 it is two of three). A read pages one month with the driver's paging state and
moves to the next month when that one is exhausted; the position (month and paging state) is what `pageState`
carries. No TTL: the feed is as long-lived as the ledger it mirrors. Driver: ScyllaDB's fork of the DataStax C#
driver (`ScyllaDBCSharpDriver`, shard-aware), token-aware over DC-aware round robin, the idempotence-aware retry
policy, exponential reconnection, a constant speculative execution (250 ms, one extra) for the idempotent statements.
`ScyllaSession` connects lazily on first use; a failure to connect or prepare (including a missing keyspace) is
`WalletActivityStoreUnavailableException`, and the next call tries again.

Concurrency: every wallet change bumps `wallets.version`. `UnitOfWork` stages the mapped events with `IOutbox`, saves,
and turns `DbUpdateConcurrencyException` and PostgreSQL unique violations (`23505`: a racing idempotency key, a second
wallet for a customer, a second ledger posting to a wallet) into `ConcurrencyConflictException`.

## 8. Key sequences

### Top-up (request and result over Kafka)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant GW as Gateway
    participant A as Wallet.API
    participant DB as wallet DB
    participant K as Kafka
    participant P as Partners (card gateway)
    participant W as Wallet.Worker
    C->>GW: POST /wallet/api/wallets/{id}/top-ups (Idempotency-Key)
    GW->>A: POST /api/wallets/{id}/top-ups
    A->>DB: load wallet; CanOperate? (403); look up top-up:{walletId}:{key} (replay / 422)
    A->>DB: one transaction: TopUp (Pending), key + 202 body, outbox wallet.card-charge-requested.v1
    A-->>C: 202 { topUpId, "Pending" }, Location /wallet/api/top-ups/{id}
    A->>K: relay publishes to partners.card-charge-requests (key topUpId)
    K->>P: charge (idempotent by top-up id)
    P->>K: partners.card-charge-approved.v1 or -declined.v1 on partners.card-charge-results
    K->>W: deliver (group wallet, inbox)
    alt approved
        W->>DB: credit, ledger (wallet +, card gateway -), Completed, outbox wallet.topped-up.v1
    else declined
        W->>DB: Declined with reason code, outbox wallet.top-up-declined.v1
    end
    C->>GW: GET /wallet/api/top-ups/{id}
```

An approval for another amount or currency fails the consumer (retried, then `wallet.dlq`) and credits nothing. A
top-up that never gets an answer stays `Pending`; it is counted by `PendingSagaMonitor` and alerted on, never failed.

### Transfer saga (orchestrated, with compensation)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as Wallet.API (through the gateway)
    participant DB as wallet DB
    participant K as Kafka
    participant S as Screening
    participant W as Wallet.Worker
    C->>A: POST /wallet/api/transfers (Idempotency-Key)
    A->>DB: one transaction: hold on sender, transfer (Screening), key + 202 body, outbox wallet.transfer-screening-requested.v1
    A-->>C: 202 { transferId, "Screening" }
    A->>K: relay publishes to screening.requests (key transferId)
    K->>S: screen the transfer
    S->>K: screening.transfer-cleared.v1 or -flagged.v1 on screening.results
    K->>W: deliver (group wallet, inbox)
    alt cleared
        W->>DB: capture hold, credit recipient, ledger (sender -, recipient +), Completed, outbox wallet.transfer-completed.v1
    else flagged
        W->>DB: release hold (compensation), Rejected with reason code, outbox wallet.transfer-rejected.v1
    else no answer within Sagas:TransferTimeout (10 min)
        W->>DB: TransferTimeoutService: ExpireTransferCommand, release hold, Rejected (screening-timeout), outbox wallet.transfer-rejected.v1
    end
    C->>A: GET /wallet/api/transfers/{id}
```

### Withdrawal saga

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as Wallet.API (through the gateway)
    participant DB as wallet DB
    participant K as Kafka
    participant P as Payout
    participant W as Wallet.Worker
    C->>A: POST /wallet/api/withdrawals (Idempotency-Key)
    A->>DB: one transaction: hold, withdrawal (PayoutPending), key, outbox wallet.payout-requested.v1
    A-->>C: 202 { withdrawalId, "PayoutPending" }
    A->>K: payout.requests (key withdrawalId)
    K->>P: pay out through Partners' bank over Kafka (retries, unknown outcomes)
    P->>K: payout.succeeded.v1 or payout.failed.v1 on payout.results
    K->>W: deliver (group wallet, inbox)
    alt succeeded
        W->>DB: capture hold, ledger (wallet -, bank +), Completed, outbox wallet.withdrawal-completed.v1
    else failed
        W->>DB: release hold, Failed with reason code, outbox wallet.withdrawal-failed.v1
    end
```

### Opening a wallet

`kyc.customer-verified.v1` → `OpenWalletCommand`: record `verified_customers` if new; if the customer already has a
wallet return it; otherwise `WalletAccount.Open` (balance zero, owner from the event) and `wallet.opened.v1`, one
transaction with the inbox row.

## 9. Background processing

| Hosted service | Host | What | Schedule |
|---|---|---|---|
| Outbox relay (Mehedi.EventBus.Outbox) | API (`Messaging:Outbox:RelayEnabled`; off in the worker) | publishes `outbox_messages` | batch 50, 10 attempts |
| `IdempotencyKeyCleanupService` | API (`Idempotency:Cleanup:Enabled`; off in Testing) | deletes expired `idempotency_keys` in batches | every 15 min, batch 1000 |
| Kafka consumers | worker (`Messaging:Consumer:Enabled`) | group `wallet` on the five topics | 5 attempts, then `wallet.dlq` |
| Activity projection | worker (`Messaging:Consumer:Enabled` and `WalletActivity:Enabled`) | group `wallet-activity` on `wallet.events`, upserts into ScyllaDB | waits while the store is down; other failures 5 attempts, then `wallet.dlq` |
| `TransferTimeoutService` | worker (`Sagas:TimeoutSweep:Enabled`; off in Testing) | finds transfers in `Screening` since `Sagas:TransferTimeout` (oldest first) and sends `ExpireTransferCommand` for each | every 30 s, batch 100; a full batch sweeps again at once |
| `PendingSagaMonitor` | worker (`Sagas:Monitoring:Enabled`; off in Testing) | counts pending and stuck top-ups and withdrawals (`PendingSagaStatisticsReader`) and reports them as gauges | every 30 s |
| `TransferCreditResendService` | worker (`Sagas:TransferCreditResendSweep:Enabled`; off in Testing) | per shard: transfers `Settling` longer than `Sagas:TransferCreditResendAfter`, asked again at most `TransferCreditMaxResends` times (`ResendTransferCreditCommand`) | every 30 s, batch 100 |
| `ClearingReconciliationMonitor` | worker (with `Sagas:Monitoring`) | per shard: the clearing account against the Settling and two-leg totals, and stuck Settling transfers, as gauges tagged `shard` | every 30 s |

Only the transfer saga has a timeout: Screening's silence moves no money, so releasing the hold is safe. Top-ups and
withdrawals wait for their answer, because the card gateway or the bank may still move the money.

## 10. Configuration

| Key | Default | Notes |
|---|---|---|
| `ConnectionStrings:WalletConnection` | - | PostgreSQL `wallet` through PgBouncer |
| `ConnectionStrings:WalletReadConnection` | unset (queries read `WalletConnection`) | the standby, PgBouncer `wallet_ro` (`ha` overlay) |
| `Wallet:ReadConsistency:WaitTimeout` | 2 s | how long a `GET` with `X-Read-After` waits for the standby before it reads the primary; 1 ms to 2147483647 ms |
| `ConnectionStrings:Kafka` / `Messaging:Kafka:BootstrapServers`, `Messaging:Kafka:ClientId` | - / `wallet-api`, `wallet-worker` | |
| `Messaging:Outbox:{RelayEnabled,BatchSize,MaxAttempts}` | `true` (API), 50, 10 | |
| `Messaging:Consumer:{Enabled,GroupId,DeadLetterTopic,MaxAttempts}` | `true`, `wallet`, `wallet.dlq`, 5 | `Enabled=false` in Testing |
| `Idempotency:KeyLifetime` | 24 h | |
| `Idempotency:Cleanup:{Enabled,Interval,BatchSize}` | `true`, 15 min, 1000 | |
| `Sagas:TransferTimeout` | 10 min (`WALLET_TRANSFER_TIMEOUT`) | worker |
| `Sagas:TimeoutSweep:{Enabled,Interval,BatchSize}` | `true`, 30 s, 100 | worker; off in Testing |
| `Sagas:Monitoring:{Enabled,Interval,TopUpStuckAfter,WithdrawalStuckAfter}` | `true`, 30 s, 5 min, 30 min | worker; `WALLET_TOPUP_STUCK_AFTER`, `WALLET_WITHDRAWAL_STUCK_AFTER`; off in Testing |
| `Wallet:Sharding:{Shards,Version,LegacyShard}` | unset: one shard `wallet` on `WalletConnection` (overlay `shard`: `wallet` 0-31, `wallet_02` 32-63 on `WalletShard02Connection`) | the shard map (Wallet README, *Sharding and two-leg transfers*) |
| `Wallet:Sharding:ForceTwoLegTransfers` | `false` (compose: `true`, `WALLET_FORCE_TWO_LEG_TRANSFERS`; `false` with the overlay `shard`) | worker; settle even same-shard transfers in two legs |
| `Sagas:TransferCreditResendAfter`, `Sagas:TransferCreditMaxResends` | 2 min (`WALLET_TRANSFER_CREDIT_RESEND_AFTER`), 5 | worker |
| `Sagas:Monitoring:TransferSettlingStuckAfter` | 10 min (`WALLET_TRANSFER_SETTLING_STUCK_AFTER`) | worker |
| `Database:MigrateOnStartup` | `false` | Compose migrates once in `wallet-migrate` (`--migrate`) |
| `WalletActivity:Enabled` | `false` | the activity feed; off, the endpoint answers `503` and no projection runs |
| `WalletActivity:{ContactPoints,Port,LocalDatacenter,Keyspace}` | `[]` (localhost), 9042, `datacenter1`, `wallet_activity` | overlay `scylla`: `scylla` (plus `scylla-2`, `scylla-3` under `ha`) |
| `WalletActivity:{Username,Password}` | unset | Scylla's default overlay runs without authentication |
| `WalletActivity:Consistency` | `LocalQuorum` | reads and writes |
| `WalletActivity:{ConnectTimeout,ReadTimeout,SpeculativeDelay,SpeculativeExecutions}` | 5 s, 5 s, 250 ms, 1 | |
| `WalletActivity:Consumer:{GroupId,MaxAttempts,UnavailableBackoff,MaxUnavailableBackoff}` | `wallet-activity`, 5, 1 s, 30 s | worker |
| `Auth:*`, `Observability:*` | auth on; off in Development, Docker, Testing | |

Compose: overlay `compose.wallet.yml` (`wallet-api` on `127.0.0.1:18081`, `wallet-worker`, `WALLET_DB_PASSWORD`); the
scripts add the `partners` overlay with it, since a top-up never finishes without Partners. With `scylla`,
`compose.wallet.scylla.yml` turns the feed on for both hosts (`compose.wallet.scylla.ha.yml` adds the other two contact
points under `ha`).

## 11. Error handling and resilience

- **Optimistic concurrency** on `wallets.version`: two results or requests touching one wallet cannot both commit; the
  loser gets `409` (HTTP) or is retried (consumer).
- **Holds as compensation**: a flagged or timed-out transfer, or a failed withdrawal, releases its hold; nothing was
  debited.
- **Idempotency by state**: a finished transfer or withdrawal ignores any later result (a contradicting one is logged
  as a warning); a second verification opens no second wallet (unique `customer_id`); the ledger's unique
  `(posting_id, wallet_id)` stops a double posting even if code misbehaves. This keeps a redelivery safe after the
  inbox row has expired (`InboxRetention`).
- **Top-up**: the request, its key and the charge request commit together, so there is no crash window on the HTTP
  side. The card gateway is idempotent by top-up id (a repeated request gets the stored answer under the same event
  id); a finished top-up ignores a later answer (a contradicting one is logged).
- **Transfer timeout**: `ExpireTransferCommand` re-checks the transfer under the wallet's version; a screening result
  that arrived meanwhile wins, and a timed-out transfer ignores a late result like any finished one.
- **Outgoing events** keep their outbox id as `event-id` on every relay attempt; requests to Partners, Screening and
  Payout are keyed by, and carry, the top-up, transfer or withdrawal id so they can deduplicate.
- **Failures in consumers** (database down, a missing wallet) throw; retried with backoff, then `wallet.dlq`.
- **Activity store down**: the projection holds its partition (waits and retries the same event) and the endpoint
  answers `503`; the ledger and the sagas do not depend on ScyllaDB at all. Under `ha` one node down still makes
  `LOCAL_QUORUM` (two of three).

## 12. Observability

- **Traces**: OpenTelemetry over OTLP; sources `Wallet`, `Mehedi.EventBus` (relay sends and consumer handling) and
  `Npgsql`; the W3C context in the message headers links a request to Screening's or Payout's processing.
- **Metrics**: meter `Wallet` with `PendingSagaMonitor`'s gauges (`wallet.topups.pending.count`, `.stuck.count`,
  `.oldest.age`, `.stuck.threshold` and the same four for `wallet.withdrawals.pending.*`; a count older than five
  intervals is not reported), `Mehedi.EventBus.Outbox` (relay backlog, failures,
  dead letters, oldest pending age) and `Npgsql`, plus ASP.NET Core and runtime instruments. Read-your-writes:
  `wallet.read_consistency.fallbacks` (counter, `reason` = `timeout` | `error`: reads the primary served because the
  standby was behind or the wait failed), `wallet.read_consistency.wait.duration` (histogram, s, by `outcome`) and
  `wallet.read_consistency.standby_misses` (counter, `found` = `true` | `false`: single-row reads the standby lacked,
  asked again on the primary; `true` means the standby was behind). A fallback is also a warning log with the
  position, a miss found on the primary an information log. Activity feed: `wallet.activity.entries.written` (counter),
  `wallet.activity.store.unavailable` (counter) and `wallet.activity.projection.lag` (histogram, s,
  event time to the row written).
- **Logs**: `LoggerMessage` source-generated, ids and amounts only.
- **Health**: `/health/live`; `/health/ready` checks the database (`db`). The overlay
  `compose.wallet.observability.yml` wires the exporter.
- **Alerts**: `TopUpsStuckPending` and `WithdrawalsStuckPending` (`devops/observability/alerts/wallet.rules.yml`,
  promtool tests in `wallet.rules.test.yml`) fire when a stuck count stays above zero for 2 minutes. A withdrawal stuck
  at the bank usually shows up first through Payout's `PayoutsStuckPending`. With `scylla`:
  `ScyllaNodeDown`, `ScyllaPeerUnreachable`, `ScyllaNodeNotNormal` (Scylla's own metrics on `:9180`) and
  `WalletActivityStoreUnavailable` (`devops/observability/alerts-scylla/`, promtool tests beside them).

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Wallet.Domain.UnitTests` | no | `WalletAccount`, `Money`, postings, `TopUp`, `Transfer`, `Withdrawal`, seed work, `DomainDependencyTests` |
| `Wallet.Application.UnitTests` | no | `TopUpHandlerTests` (pending with key and `202`, replay, approval, decline, contradicting answers), `TransferTimeoutHandlerTests`, transfer and withdrawal handlers, ownership, integration event mapper, `WalletActivityTests` (projection of every event, the page token, the query's checks in order, the command) |
| `Wallet.Infrastructure.UnitTests` | no | `ReadConsistencyTests` (routing on each WAIT answer with a fake port, the fallback counter, the WAIT statement, the read-only context, which context reads), `StandbyMissTests` (a row the standby lacks is read on the primary, a real 404 asks once, lists stay, on SQLite), migrations up to date, unit of work and outbox staging, concurrency, idempotency store, `SagaStoreTests` (top-up with its charge request, timeout lookup, the monitor's gauges), observability (SQLite), `ActivityTests` (the projection consumer's skip, retry-while-unavailable and failure paths, registration of the second group, the C# schema equals `devops/scylla/wallet-activity.cql`) |
| `Wallet.Infrastructure.IntegrationTests` | yes | `WriteStoreTests` on Testcontainers PostgreSQL (`WALLET_TEST_POSTGRES_IMAGE`), including the top-up request and approval and the timeout lookup; `ReadConsistencyTests`: `WAIT` on a lone primary (`not in recovery`, no bind parameters) and, through Wallet.API, a primary plus a `pg_basebackup -R` standby with `recovery_min_apply_delay` (with the token it waits and sees the write, with a short timeout it falls back to the primary, without it a row the standby lacks is answered by the primary and a real 404 stays one); `ScyllaActivityStoreTests` on a generic Testcontainers ScyllaDB (`WALLET_TEST_SCYLLA_IMAGE`): idempotent upsert, ordering, paging across months at several limits, the token round trip, a transfer in both wallets, a bad cursor, no reachable node |
| `Wallet.API.Tests` | no | HTTP contract, health, errors, `ReadConsistencyApiTests` (`X-Read-After` on writes, `400` on a malformed one, waits), `AuthTests`, `OwnershipApiTests`, `IdempotencyApiTests`, `ActivityApiTests` (a fake store: paging, `400`, `404`, `403`, `503` turned off and store down), messaging wiring |
| `Wallet.Worker.Tests` | no | `ConsumerTests`: consumers through the dispatcher and inbox (card charge approved and declined, screening and payout results), the timeout sweep, host wiring |

The storyline suite (`tests/Storyline.EndToEndTests`) runs cases 1, 3, 4-5 and 6 across services, including the top-up
replay and `422`.

## 14. Known limitations and open issues

- The card gateway is a fake in the Partners service (approves every charge unless a decline rate is set). There is
  no real gateway.
- Top-ups and withdrawals left waiting are not resolved automatically: they raise `TopUpsStuckPending` /
  `WithdrawalsStuckPending` and a person resolves them (a withdrawal's hold stays open meanwhile).
- Expired idempotency keys (after 24 h) can be reused and start a new operation.
- Reads without `X-Read-After` may be a little stale on the standby (an older status, a list without the newest row;
  never a false `404`), and saga results written by Wallet.Worker carry no position to the client. A standby that is down fails the reads that do not wait; point `wallet_ro` at the
  primary meanwhile.
- The activity feed is a projection: it trails the ledger by the projection lag, and a replay can rebuild it only
  as far back as `wallet.events` retains (7 days). Older history would need a backfill from the ledger, which does not
  exist yet. The feed is off unless the `scylla` overlay is used.
