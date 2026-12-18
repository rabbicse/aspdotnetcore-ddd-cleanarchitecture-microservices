# Wallet: low-level design

Source: `microservices/Wallet`. Detailed references: [README](../../../microservices/Wallet/README.md),
[HTTP API](../../../microservices/Wallet/docs/api.md), [wallet design](../../wallet/README.md) (cases 1, 3, 4-5, 6),
[event contract](../../events.md), [idempotency](../../idempotency.md). Shared conventions:
[README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

Wallet owns the money. It opens a wallet for every verified customer, credits top-ups through a card gateway, and
orchestrates the two sagas that move money out of a wallet: peer-to-peer transfers (screened by Screening) and
withdrawals (paid out by Payout).

Owns: `WalletAccount` (with its `Hold`s; `Money` in BDT minor units), `Transfer` and `Withdrawal` (saga state),
`LedgerEntry` (append-only double-entry ledger), `VerifiedCustomer` (the customers KYC verified), the database
`wallet` and the topics `wallet.events`, `screening.requests` and `payout.requests` (as producer).

Never:

- debits money up front for a transfer or withdrawal (it places a hold, then captures or releases it);
- lets a balance go negative, or a posting not sum to zero;
- calls another service over HTTP (Kafka only); decides screening or talks to a bank itself;
- opens a wallet over HTTP (only `kyc.customer-verified.v1` opens one);
- logs `bankAccountRef` or personal data.

## 2. Project structure

```text
src/
├── Core/Wallet.Domain                 Wallets/ (WalletAccount, Hold, Money, events), Transfers/, Withdrawals/,
│                                      Ledger/ (LedgerEntry, Posting, ILedger), Customers/VerifiedCustomer, SeedWork
├── Application/Wallet.Application     UseCases/{Wallets,Transfers,Withdrawals}, Idempotency/, Abstractions/
│                                      (ICardGateway, IIdempotencyStore, ICurrentCaller), IntegrationEvents/ (published,
│                                      Consumed/, WalletIntegrationEventMapper, WalletTopics), Behaviors/ValidationBehavior
├── Infrastructures/Wallet.Infrastructure   Persistence/ (WalletDbContext, configurations, repositories, UnitOfWork,
│                                      IdempotencyKeyCleanupService, migrations), Payments/FakeCardGateway,
│                                      Authentication/, Messaging/ConsumerSettings, Observability/
└── Presentation/
    ├── Wallet.API                     WalletsController, TransfersController, WithdrawalsController, /api/me, health
    └── Wallet.Worker                  Kafka consumers behind the inbox; /health/* only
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
- **`Transfer`** needs two different wallets and an amount above zero; `Request` places the hold on the sender.
  `Complete` captures the hold, credits the recipient and returns the posting; `Reject` releases the hold and stores
  Screening's reason code (normalised, at most 100 characters). Only a `Screening` transfer can finish.
- **`Withdrawal`** needs an amount above zero and a `bankAccountRef` of 1 to 64 characters; `Complete` captures and
  posts, `Fail` releases. Only a `PayoutPending` withdrawal can finish.
- A transfer changes two `WalletAccount` aggregates in one transaction: a deliberate decision, since both live in one
  database (wallet design, "Decisions").

```mermaid
stateDiagram-v2
    state "Transfer" as T {
        [*] --> Screening: Request (hold placed)
        Screening --> Completed: screening.transfer-cleared.v1 (capture, credit, post)
        Screening --> Rejected: screening.transfer-flagged.v1 (release)
    }
    state "Withdrawal" as W {
        [*] --> PayoutPending: Request (hold placed)
        PayoutPending --> WCompleted: payout.succeeded.v1 (capture, post)
        PayoutPending --> Failed: payout.failed.v1 (release)
        state "Completed" as WCompleted
    }
```

Domain events: `WalletOpenedDomainEvent`, `WalletToppedUpDomainEvent`, `HoldPlacedDomainEvent`,
`HoldCapturedDomainEvent`, `HoldReleasedDomainEvent`, `TransferRequested/Completed/RejectedDomainEvent`,
`WithdrawalRequested/Completed/FailedDomainEvent`. Hold events stay internal (not mapped).

## 4. Application layer

Pipeline: `LoggingBehavior` (Mehedi.Application.SharedKernel) → `ValidationBehavior` (local) → handler.

| Request | Handler | Validation | Result and errors |
|---|---|---|---|
| `TopUpWalletCommand(WalletId, Amount, IdempotencyKey)` | `TopUpWalletCommandHandler` | `TopUpWalletCommandValidator`: amount 1..`MaxTopUp`, key 1..200 | `Result<IdempotentResponse<TopUpResponse>>`; `NotFound`, `Forbidden` (`CanOperate`), `Conflict` (declined card, rule, concurrency, key in flight) |
| `RequestTransferCommand(FromWalletId, ToWalletId, Amount, IdempotencyKey)` | `RequestTransferCommandHandler` | different wallets, amount > 0, key | `Result<IdempotentResponse<TransferAcceptedResponse>>`; `NotFound` (either wallet), `Forbidden` (sender), `Conflict` |
| `RequestWithdrawalCommand(WalletId, Amount, BankAccountRef, IdempotencyKey)` | `RequestWithdrawalCommandHandler` | amount > 0, ref 1..64, key | `Result<IdempotentResponse<WithdrawalAcceptedResponse>>`; as above |
| `OpenWalletCommand(CustomerId, VerifiedOn, OwnerId)` | `OpenWalletCommandHandler` | `OpenWalletCommandValidator` | `Result<Guid>`: records the `VerifiedCustomer` if new, returns the existing wallet if there is one, `Conflict` on a racing open |
| `CompleteTransferCommand` / `RejectTransferCommand` | `TransferScreeningResultHandlers` | validators | `Result<Unit>`: `NotFound`, `Error` (wallet missing), `Conflict` (concurrency); a finished transfer is a logged no-op |
| `CompleteWithdrawalCommand` / `FailWithdrawalCommand` | `PayoutResultHandlers` | validators | as above, for withdrawals |
| `GetWalletQuery`, `GetMyWalletQuery`, `GetWalletByCustomerQuery`, `GetLedgerQuery` | `WalletQueryHandlers` | customer id not empty; ledger `limit` 1..500 | `WalletResponse`, `WalletLookup` (full or summary), `LedgerEntryResponse[]` newest first |
| `GetTransferQuery` | `GetTransferQueryHandler` | - | sender's or recipient's owner, or operator |
| `GetWithdrawalQuery` | `GetWithdrawalQueryHandler` | - | wallet owner or operator |

Ownership: `ICurrentCaller` with the extensions `CanRead(ownerId)` and `CanOperate(ownerId)`: the owner (token `sub`
= `ownerId`), `wallet:read` operators read any wallet, `wallet:operate` operators also move money; with auth off every
caller may. Ownership is checked before an idempotency replay.

Idempotency (`Wallet.Application/Idempotency`, `IIdempotencyStore`): the key is scoped as `top-up:{walletId}:{key}`,
`transfer:{fromWalletId}:{key}`, `withdrawal:{walletId}:{key}`; the request hash is SHA-256 of the meaningful fields.
Transfers and withdrawals store the key and response in the same transaction as the hold, the saga row and the outbox
row. Top-ups use three steps because the card call is outside the database (section 8).

## 5. API

Full contract: [microservices/Wallet/docs/api.md](../../../microservices/Wallet/docs/api.md).

| Method | Route | Who | Request | Success | Errors | Idempotency |
|---|---|---|---|---|---|---|
| `GET` | `/api/wallets/me` | signed-in user | - | `200` `WalletResponse` | `404` | - |
| `GET` | `/api/wallets?customerId=` | signed-in user | - | `200` full (owner, operator) or `{ walletId, customerId, currency }` | `400`, `404` | - |
| `GET` | `/api/wallets/{walletId}` | owner, `wallet:read` | - | `200` | `403`, `404` | - |
| `GET` | `/api/wallets/{walletId}/ledger?limit=50` | owner, `wallet:read` | - | `200` entries | `400`, `403`, `404` | - |
| `POST` | `/api/wallets/{walletId}/top-ups` | owner, `wallet:operate` | `{ amount }` | `201` `TopUpResponse` | `400`, `403`, `404`, `409`, `422` | `Idempotency-Key` required |
| `POST` | `/api/transfers` | owner of `fromWalletId`, `wallet:operate` | `{ fromWalletId, toWalletId, amount }` | `202` `{ transferId, status: "Screening" }` + `Location` | `400`, `403`, `404`, `409`, `422` | required |
| `GET` | `/api/transfers/{transferId}` | either side's owner, operator | - | `200` | `403`, `404` | - |
| `POST` | `/api/withdrawals` | owner, `wallet:operate` | `{ walletId, amount, bankAccountRef }` | `202` `{ withdrawalId, status: "PayoutPending" }` + `Location` | `400`, `403`, `404`, `409`, `422` | required |
| `GET` | `/api/withdrawals/{withdrawalId}` | owner, operator | - | `200` | `403`, `404` | - |
| `GET` | `/api/me` | signed-in user | - | `200` caller echo | `401` | - |

A `409` for a key still in flight carries `Retry-After`. Amounts are `long` minor units (1 BDT = 100).

## 6. Messaging

Published (outbox, relay in Wallet.API), mapped by `WalletIntegrationEventMapper`:

| Topic | Key | Events |
|---|---|---|
| `wallet.events` | walletId (transfers: the sender's) | `wallet.opened.v1`, `wallet.topped-up.v1`, `wallet.transfer-completed.v1`, `wallet.transfer-rejected.v1`, `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1` |
| `screening.requests` | transferId | `wallet.transfer-screening-requested.v1` (transfer, both wallets and customers, amount, currency) |
| `payout.requests` | withdrawalId | `wallet.payout-requested.v1` (`withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` = `bankAccountRef`) |

Consumed by Wallet.Worker, group `wallet`, behind the inbox, dead letters `wallet.dlq`
(`IntegrationEvents/Consumed/WalletConsumers.cs`):

| Topic | Event | Consumer → command |
|---|---|---|
| `kyc.customers` | `kyc.customer-verified.v1` | `CustomerVerifiedConsumer` → `OpenWalletCommand(customerId, occurredOnUtc, ownerId)` |
| `screening.results` | `screening.transfer-cleared.v1` / `-flagged.v1` | `TransferScreeningResultConsumer` → `CompleteTransferCommand` / `RejectTransferCommand(reasonCode)` |
| `payout.results` | `payout.succeeded.v1` / `payout.failed.v1` | `PayoutResultConsumer` → `CompleteWithdrawalCommand` / `FailWithdrawalCommand(reasonCode)` |

Consumers throw `ConsumerFailedException` on any non-`Ok` result, so a message is never marked handled without its
effect; other events on those topics are skipped.

## 7. Persistence

`WalletDbContext` on PostgreSQL (`ConnectionStrings:WalletConnection`, database `wallet`, through PgBouncer):

| Table | Key columns | Indexes and constraints |
|---|---|---|
| `verified_customers` | id, verified_on, owner_id | PK id |
| `wallets` | id, customer_id, owner_id, balance_minor, currency, opened_on, `version` | unique `customer_id` (FK to `verified_customers`), index `owner_id`; `version` is the concurrency token |
| `holds` | id, wallet_id, amount_minor, reason, reason_id, status, created_on, closed_on | index `(wallet_id, status)` |
| `ledger_entries` | id, posting_id, kind, account, wallet_id, amount_minor, currency, created_on | unique `(posting_id, wallet_id)`; index `(wallet_id, created_on)`; append only |
| `transfers` | id, from_wallet_id, to_wallet_id, sender_customer_id, recipient_customer_id, amount_minor, currency, hold_id, status, rejection_reason, created_on, updated_on | unique `hold_id`; FKs to wallets and holds |
| `withdrawals` | id, wallet_id, customer_id, amount_minor, currency, bank_account_ref, hold_id, status, failure_reason, created_on, updated_on | unique `hold_id` |
| `idempotency_keys` | key (scoped), request_hash, resource_id, response_status and response_body (null while in flight), created_on, `expires_on`, `locked_until`, `version` | PK key; index `expires_on`; `version` concurrency token |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

Migrations (`Persistence/Migrations`): `InitialCreate` (outbox, inbox), `WalletCore`, `WalletOwner`,
`IdempotencyExpiry` (key expiry and leases, unique ledger posting per wallet). `Database:MigrateOnStartup=true` makes
Wallet.API apply them.

Concurrency: every wallet change bumps `wallets.version`. `UnitOfWork` stages the mapped events with `IOutbox`, saves,
and turns `DbUpdateConcurrencyException` and PostgreSQL unique violations (`23505`: a racing idempotency key, a second
wallet for a customer, a second ledger posting to a wallet) into `ConcurrencyConflictException`.

## 8. Key sequences

### Top-up (three steps around the card call)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant H as TopUpWalletCommandHandler
    participant DB as wallet DB
    participant G as ICardGateway (FakeCardGateway)
    participant R as Outbox relay
    C->>H: POST /api/wallets/{id}/top-ups (Idempotency-Key)
    H->>DB: load wallet; CanOperate? (403)
    H->>DB: look up top-up:{walletId}:{key} (replay / 422 / 409 in flight)
    H->>DB: step 1: commit the key in flight with a new topUpId and a lease (or take over an expired lease, same topUpId)
    H->>G: step 2: ChargeAsync(topUpId, amount, BDT)
    alt declined
        H->>DB: remove the key
        H-->>C: 409 card declined
    else approved
        H->>DB: step 3: one transaction: credit, ledger posting, key completed with 201 body, wallet.topped-up.v1 in outbox
        H-->>C: 201 TopUpResponse
        R->>R: publish wallet.topped-up.v1 to wallet.events
    end
```

If step 3 loses a race (the wallet changed), the answer is `409` and the lease is released at once, so the retry
resumes with the same top-up id and the gateway (idempotent by top-up id) charges once.

### Transfer saga (orchestrated, with compensation)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as Wallet.API
    participant DB as wallet DB
    participant K as Kafka
    participant S as Screening
    participant W as Wallet.Worker
    C->>A: POST /api/transfers (Idempotency-Key)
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
    end
    C->>A: GET /api/transfers/{id}
```

### Withdrawal saga

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as Wallet.API
    participant DB as wallet DB
    participant K as Kafka
    participant P as Payout
    participant W as Wallet.Worker
    C->>A: POST /api/withdrawals (Idempotency-Key)
    A->>DB: one transaction: hold, withdrawal (PayoutPending), key, outbox wallet.payout-requested.v1
    A-->>C: 202 { withdrawalId, "PayoutPending" }
    A->>K: payout.requests (key withdrawalId)
    K->>P: pay out (retries, unknown outcomes)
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
| Kafka consumers | worker (`Messaging:Consumer:Enabled`) | group `wallet` on the three topics | 5 attempts, then `wallet.dlq` |

There is no scheduler and no timeout on the saga states: a transfer or withdrawal waits until its result arrives.

## 10. Configuration

| Key | Default | Notes |
|---|---|---|
| `ConnectionStrings:WalletConnection` | - | PostgreSQL `wallet` through PgBouncer |
| `ConnectionStrings:Kafka` / `Messaging:Kafka:BootstrapServers`, `Messaging:Kafka:ClientId` | - / `wallet-api`, `wallet-worker` | |
| `Messaging:Outbox:{RelayEnabled,BatchSize,MaxAttempts}` | `true` (API), 50, 10 | |
| `Messaging:Consumer:{Enabled,GroupId,DeadLetterTopic,MaxAttempts}` | `true`, `wallet`, `wallet.dlq`, 5 | `Enabled=false` in Testing |
| `Idempotency:{KeyLifetime,InFlightLease}` | 24 h, 30 s | |
| `Idempotency:Cleanup:{Enabled,Interval,BatchSize}` | `true`, 15 min, 1000 | |
| `Database:MigrateOnStartup` | `false` (`true` in Docker) | |
| `Auth:*`, `Observability:*` | auth on; off in Development, Docker, Testing | |

Compose: overlay `compose.wallet.yml` (`wallet-api` on `127.0.0.1:18081`, `wallet-worker`, `WALLET_DB_PASSWORD`).

## 11. Error handling and resilience

- **Optimistic concurrency** on `wallets.version`: two results or requests touching one wallet cannot both commit; the
  loser gets `409` (HTTP) or is retried (consumer).
- **Holds as compensation**: a flagged transfer or failed withdrawal releases its hold; nothing was debited.
- **Idempotency by state**: a finished transfer or withdrawal ignores any later result (a contradicting one is logged
  as a warning); a second verification opens no second wallet (unique `customer_id`); the ledger's unique
  `(posting_id, wallet_id)` stops a double posting even if code misbehaves. This keeps a redelivery safe after the
  inbox row has expired (`InboxRetention`).
- **Crash windows in a top-up**: after step 1 the key holds the top-up id; a retry after the lease resumes with it.
  After step 2, the gateway's idempotency by top-up id prevents a second charge. Step 3 is one transaction.
- **Outgoing events** keep their outbox id as `event-id` on every relay attempt; requests to Screening and Payout are
  keyed by, and carry, the transfer or withdrawal id so they can deduplicate.
- **Failures in consumers** (database down, a missing wallet) throw; retried with backoff, then `wallet.dlq`.

## 12. Observability

- **Traces**: OpenTelemetry over OTLP; sources `Wallet`, `Mehedi.EventBus` (relay sends and consumer handling) and
  `Npgsql`; the W3C context in the message headers links a request to Screening's or Payout's processing.
- **Metrics**: meters `Wallet` (registered; no own instruments yet), `Mehedi.EventBus.Outbox` (relay backlog, failures,
  dead letters, oldest pending age) and `Npgsql`, plus ASP.NET Core and runtime instruments.
- **Logs**: `LoggerMessage` source-generated, ids and amounts only.
- **Health**: `/health/live`; `/health/ready` checks the database (`db`). The overlay
  `compose.wallet.observability.yml` wires the exporter.
- **Alerts**: none specific to Wallet in `devops/observability/alerts`. A withdrawal stuck in `PayoutPending` shows up
  through Payout's `PayoutsStuckPending` alert.

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Wallet.Domain.UnitTests` | no | `WalletAccount`, `Money`, postings, `Transfer`, `Withdrawal`, seed work, `DomainDependencyTests` |
| `Wallet.Application.UnitTests` | no | top-up handler (resume, decline, races), transfer and withdrawal handlers, ownership, integration event mapper |
| `Wallet.Infrastructure.UnitTests` | no | migrations up to date, unit of work and outbox staging, concurrency, idempotency store, observability (SQLite) |
| `Wallet.Infrastructure.IntegrationTests` | yes | `WriteStoreTests` on Testcontainers PostgreSQL (`WALLET_TEST_POSTGRES_IMAGE`) |
| `Wallet.API.Tests` | no | HTTP contract, health, errors, `AuthTests`, `OwnershipApiTests`, `IdempotencyApiTests`, messaging wiring |
| `Wallet.Worker.Tests` | no | consumers through the dispatcher and inbox, host wiring |

The storyline suite (`tests/Storyline.EndToEndTests`) runs cases 1, 3, 4-5 and 6 across services, including the top-up
replay and `422`.

## 14. Known limitations and open issues

- The card gateway is a fake (`FakeCardGateway`: approves every charge, idempotent by top-up id). There is no real
  gateway and no reconciliation of top-ups left in flight longer than the gateway keeps its keys.
- No timeout on the `Screening` and `PayoutPending` states: a transfer whose screening request was dead-lettered, or a
  payout that never resolves, keeps its hold open until someone intervenes.
- Expired idempotency keys (after 24 h) can be reused and start a new operation.
- No Wallet-specific metrics or alerts yet (the `Wallet` meter has no instruments).
- Clients still call Wallet directly; the gateway exists but the clients do not use it yet.
