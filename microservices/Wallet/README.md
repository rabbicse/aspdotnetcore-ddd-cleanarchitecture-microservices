# Wallet service

> **Status: core cases implemented** (1, 3, 4-5, 6 of the [wallet design](../../docs/wallet/README.md)). HTTP
> contract: [docs/api.md](docs/api.md). With auth on, a wallet is for its owner (the Chabi `sub` KYC recorded) and
> operators only ([ownership](docs/api.md#ownership)).

Owns the money. Opens a wallet for every verified customer, credits top-ups once the card gateway approves them and orchestrates the two sagas that move money out of a wallet: peer-to-peer transfers (screened by Screening) and withdrawals (paid out by Payout). Holds instead of up-front debits, a double-entry ledger, idempotency keys and optimistic concurrency on `wallets.version`.

Pattern it teaches: Invariants (no negative balance), holds, double-entry ledger, idempotency keys, optimistic concurrency, **orchestrated saga**.

Owns: `Wallet` (with `Hold`s, `Money` in BDT minor units), `TopUp`, `Transfer` and `Withdrawal` (saga state), `LedgerEntry` (append only).

## Core cases

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 1 Onboarding, cleared: Wallet.Worker consumes `kyc.customer-verified.v1`, records a `verified_customers` row and opens
  a wallet with a zero balance, owned by the event's `ownerId` (the Chabi `sub` that registered the customer) (both idempotent: a redelivery or a second verification opens nothing), publishing
  `wallet.opened.v1`.
- 3 Top-up (`TopUp`: Pending -> Completed | Declined): `POST /api/wallets/{id}/top-ups` with `Idempotency-Key`
  checks ownership, then the key, then stores in ONE transaction the pending top-up, the idempotency record (with its
  `202` answer) and `wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, key topUpId) in the
  outbox, and answers `202` with `Location: /api/top-ups/{topUpId}`. Wallet makes no HTTP call to the card gateway:
  the gateway answers on `partners.card-charge-results`. `partners.card-charge-approved.v1` credits the wallet, posts
  the ledger (wallet +, card gateway -) and publishes `wallet.topped-up.v1`; `partners.card-charge-declined.v1` marks
  the top-up Declined and publishes `wallet.top-up-declined.v1` (reason code only). `GET /api/top-ups/{id}`. A top-up
  is never failed on a timer (the card may still be charged): a long wait is an alert ([below](#saga-timeouts-and-stuck-sagas)).
- 4-5 P2P transfer saga (`Transfer`: Screening -> Completed | Rejected): `POST /api/transfers` places a hold on the
  sender, stores the transfer and stages `wallet.transfer-screening-requested.v1`, then answers `202`.
  `screening.transfer-cleared.v1` captures the hold, credits the recipient, posts the ledger (sender -, recipient +)
  and publishes `wallet.transfer-completed.v1`; `screening.transfer-flagged.v1` releases the hold (compensation) and
  publishes `wallet.transfer-rejected.v1` with Screening's reason code. A transfer still in screening after
  `Sagas:TransferTimeout` (10 min) is rejected the same way with reason `screening-timeout`. `GET /api/transfers/{id}`.
- 6 Withdrawal saga (`Withdrawal`: PayoutPending -> Completed | Failed): `POST /api/withdrawals` places a hold and stages
  `wallet.payout-requested.v1`. `payout.succeeded.v1` captures the hold and posts the ledger (wallet -, bank +),
  `wallet.withdrawal-completed.v1`; `payout.failed.v1` releases it, `wallet.withdrawal-failed.v1`.
  `GET /api/withdrawals/{id}`.

## Idempotency

Every path that changes money is idempotent, and the database backs each rule up:

| Entry point | Guard |
|---|---|
| `POST /api/wallets/{id}/top-ups`, `POST /api/transfers`, `POST /api/withdrawals` | `Idempotency-Key` per operation and wallet, stored in the same transaction as the change: replay (`Idempotency-Replayed: true`), `422` for another body, `409` for a racing second request with the same key; ownership checked first; keys expire after 24 h and Wallet.API deletes them ([docs/api.md](docs/api.md#idempotency)) |
| Card charge request (top-up) | `partners.card-charge-requests` is keyed by, and carries, the top-up id for the card gateway to dedupe on; one request per top-up (same transaction as the top-up and its key) |
| `partners.card-charge-approved/declined.v1` | inbox; a finished top-up ignores any later answer (a contradicting one is logged as a warning); an approval for another amount or currency fails (retried, then `wallet.dlq`) and credits nothing |
| `kyc.customer-verified.v1` | inbox; a known customer or an existing wallet is left as is (no error); unique `wallets.customer_id` makes a racing second wallet a retried conflict, never a second wallet |
| `screening.transfer-cleared/flagged.v1` | inbox; a finished transfer ignores any later result (a contradicting one is logged as a warning) |
| `payout.succeeded/failed.v1` | inbox; a finished withdrawal ignores any later result (likewise) |
| Hold capture or release | a hold closes once (`DomainException` otherwise); every change bumps `wallets.version`, so two results handled at once cannot both commit |
| Ledger | unique `(posting_id, wallet_id)`: a top-up, transfer or withdrawal posts to a wallet once, whatever the code does |
| Transfer timeout | `ExpireTransferCommand` re-checks the transfer under the wallet's version: a result that arrived meanwhile wins, and a timed-out transfer ignores a late result like any finished one |
| Outgoing events | the outbox row's id is the event id (`event-id` header) on every relay attempt; `screening.requests` and `payout.requests` are keyed by, and carry, the transfer and withdrawal id for Screening and Payout to dedupe on |

So a message redelivered after the inbox row is gone (`InboxRetention`) still changes nothing.

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `wallet.events` | walletId (the sender's for transfers) | `wallet.opened.v1`, `-topped-up.v1`, `-top-up-declined.v1`, `-transfer-completed.v1`, `-transfer-rejected.v1`, `-withdrawal-completed.v1`, `-withdrawal-failed.v1` |
| `partners.card-charge-requests` | topUpId | `wallet.card-charge-requested.v1` (`topUpId`, `walletId`, `amount`, `currency`) |
| `screening.requests` | transferId | `wallet.transfer-screening-requested.v1` |
| `payout.requests` | withdrawalId | `wallet.payout-requested.v1` |

Consumes:

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-verified.v1` |
| `screening.results` | `screening.transfer-cleared.v1`, `screening.transfer-flagged.v1` |
| `payout.results` | `payout.succeeded.v1`, `payout.failed.v1` |
| `partners.card-charge-results` | `partners.card-charge-approved.v1` (`topUpId`, `amount`, `currency`, `cardReference`), `partners.card-charge-declined.v1` (`topUpId`, `amount`, `currency`, `reasonCode`) |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`wallet`); no HTTP calls to
other services.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Wallet.API**: wallets, top-ups, transfers, withdrawals. Clients reach it through the gateway (`/wallet/...`, prefix
  stripped; see [Gateway](../Gateway/README.md)); its host port is for local debugging.
  Every endpoint but `/health/*` requires a Chabi access token (`Auth:*`, off in `Development`, `Docker` and `Testing`);
  `GET /api/me` echoes the caller. A wallet's history is `GET /api/wallets/{id}/transfers` (sent and received) and
  `GET /api/wallets/{id}/withdrawals`, newest first, paged with `limit` / `offset` like the ledger.
  A wallet, its ledger and its transfers and withdrawals are for the wallet's owner and
  operators (`wallet:read`; `wallet:operate` to also move money); `GET /api/wallets/me` is the caller's own. See
  [docs/api.md](docs/api.md#ownership) and [docs/identity.md](../../docs/identity.md).
- **Wallet.Worker**: runs the Kafka consumers, the transfer timeout sweep and the stuck-saga monitor. It is a web host
  only so it can answer `/health/live` and `/health/ready`.

## Saga timeouts and stuck sagas

Only a transfer is ended on a timer. Screening's answer moves no money outside Wallet, so giving up is safe; the card
gateway and the bank do move money outside, so failing a top-up or a withdrawal on a timer could lose or duplicate it.
Those are reported instead, and a person looks.

- **Transfer timeout**: `TransferTimeoutService` (Wallet.Worker, `Sagas:TimeoutSweep`: `Enabled`, `Interval` 30 s,
  `BatchSize` 100) finds transfers still in `Screening` since `Sagas:TransferTimeout` (10 min, `WALLET_TRANSFER_TIMEOUT`
  in compose; indexed `(status, created_on)`) and sends `ExpireTransferCommand` for each: the transfer is rejected with
  reason `screening-timeout`, the hold is released and `wallet.transfer-rejected.v1` is published. A full batch is
  followed at once by the next one.
- **Stuck top-ups and withdrawals**: `PendingSagaMonitor` (Wallet.Worker, `Sagas:Monitoring`: `Enabled`, `Interval`
  30 s, `TopUpStuckAfter` 5 min / `WALLET_TOPUP_STUCK_AFTER`, `WithdrawalStuckAfter` 30 min /
  `WALLET_WITHDRAWAL_STUCK_AFTER`) counts the waiting rows and reports, on meter `Wallet`:

  | Instrument | Prometheus | Meaning |
  |---|---|---|
  | `wallet.topups.pending.count` | `wallet_topups_pending_count` | top-ups `Pending` |
  | `wallet.topups.pending.stuck.count` | `wallet_topups_pending_stuck_count` | of those, older than `TopUpStuckAfter` |
  | `wallet.topups.pending.oldest.age` (s) | `wallet_topups_pending_oldest_age_seconds` | age of the oldest pending top-up |
  | `wallet.topups.pending.stuck.threshold` (s) | `wallet_topups_pending_stuck_threshold_seconds` | `TopUpStuckAfter` |
  | `wallet.withdrawals.pending.count` | `wallet_withdrawals_pending_count` | withdrawals `PayoutPending` |
  | `wallet.withdrawals.pending.stuck.count` | `wallet_withdrawals_pending_stuck_count` | of those, older than `WithdrawalStuckAfter` |
  | `wallet.withdrawals.pending.oldest.age` (s) | `wallet_withdrawals_pending_oldest_age_seconds` | age of the oldest |
  | `wallet.withdrawals.pending.stuck.threshold` (s) | `wallet_withdrawals_pending_stuck_threshold_seconds` | `WithdrawalStuckAfter` |

  A count older than five intervals is not reported (the series go stale rather than repeat an old value); a change
  to a non-zero stuck count is logged as a warning. The Prometheus alerts `TopUpsStuckPending` and
  `WithdrawalsStuckPending` (`devops/observability/alerts/wallet.rules.yml`, promtool tests in
  `wallet.rules.test.yml`) fire when a stuck count stays above zero for 2 minutes.

Both are off in `Testing`.

**Onboarding (case 1) has no gauge here, on purpose.** Wallet.Worker records the verified customer and opens the
wallet in one transaction, so `verified_customers` never holds a customer without a wallet: a verification that never
arrived (KYC's outbox, wallet-worker down or behind, `wallet.dlq`) leaves no row to count. The gap is computed by the
Analytics service, which reads both `kyc.customer-verified.v1` and `wallet.opened.v1` from the contract: alert
`VerifiedCustomersWithoutWallet` ([Analytics README](../Analytics/README.md#onboarding-check)). Its runbook starts
here: wallet-worker's consumer on `kyc.customers` (group `wallet`) and `wallet.dlq`.

## Persistence and messaging

Wired with the published Mehedi packages, like KYC: `Mehedi.EventBus.Abstractions` / `.Kafka` 3.2.0 and
`Mehedi.EventBus.Outbox` 1.0.0.

- **Write store**: `WalletDbContext` on PostgreSQL (`ConnectionStrings:WalletConnection`, database `wallet` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). `Database:MigrateOnStartup=true` makes Wallet.API apply
  the migrations at startup (`InitialCreate`: outbox and inbox; `WalletCore`: the tables below; `WalletOwner`;
  `IdempotencyExpiry`: key expiry, unique ledger posting per wallet; `AsyncTopUps`: `top_ups`, the
  `(status, created_on)` indexes of transfers and withdrawals, and drops `idempotency_keys.locked_until`, deleting the
  keys an older version left in flight; `WalletHistoryIndexes`: `(from_wallet_id, created_on)` and
  `(to_wallet_id, created_on)` on transfers, `(wallet_id, created_on)` on withdrawals, for the history lists).

  | Table | Holds |
  |---|---|
  | `verified_customers` | customers KYC verified (id, verified_on, owner_id); the wallet's foreign key |
  | `wallets` | `balance_minor`, `currency`, `version` (concurrency token), unique `customer_id`, indexed `owner_id` |
  | `holds` | per wallet: amount, reason (`Transfer`/`Withdrawal`) and its id, `Open`/`Captured`/`Released` |
  | `ledger_entries` | append only; one row per leg (`account` `Wallet`/`CardGateway`/`Bank`), each posting sums to zero |
  | `top_ups` | saga state: wallet, customer, amount, `Pending`/`Completed`/`Declined`, decline reason, card reference; indexed `(status, created_on)` |
  | `transfers`, `withdrawals` | saga state, with their hold (unique `hold_id`); indexed `(status, created_on)`, and per wallet and `created_on` for the history |
  | `idempotency_keys` | scoped key, request hash, resource id, stored status and body, `expires_on` (indexed), `version` |

- **Idempotency keys**: `Idempotency:KeyLifetime` (24 h) and
  `Idempotency:Cleanup` (`Enabled`, `Interval` 15 min, `BatchSize` 1000). `IdempotencyKeyCleanupService`, a
  `BackgroundService` in Wallet.API (`AddIdempotencyKeyCleanup`; off in Testing), deletes expired keys in batches.
- **Concurrency**: every change bumps `wallets.version`; `UnitOfWork` turns `DbUpdateConcurrencyException` and unique
  violations (a racing idempotency key, a second wallet for a customer, or a second ledger posting to a wallet) into `ConcurrencyConflictException`, which
  the API answers with `409` and the consumers retry.
- **Publishing**: `UnitOfWork` maps the changed aggregates' domain events through `IIntegrationEventMapper`
  (`WalletIntegrationEventMapper`; hold events stay internal) and stages them with `IOutbox` in the same `SaveChanges`.
  The outbox relay runs in Wallet.API (`Messaging:Outbox:RelayEnabled`, off in Wallet.Worker) and publishes to Kafka
  (`ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The published events are declared in
  `Wallet.Application/IntegrationEvents`.
- **Consuming**: Wallet.Worker runs consumer group `wallet` on the four topics above, behind the inbox (outermost
  filter, same database); failures are retried, then dead-lettered to `wallet.dlq` (`Messaging:Consumer`). The
  handlers (`WalletConsumers.cs`) send the matching command through the mediator and throw on any non-`Ok` result, so
  a message is never marked handled without its effect.
- **Testing**: `appsettings.Testing.json` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`);
  the test factories swap PostgreSQL for SQLite in memory.

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Wallet.API / Wallet.Worker → Wallet.Infrastructure → Wallet.Application → Wallet.Domain`.

```text
Wallet/
├── Wallet.slnx, global.json, Directory.*.props,
│   Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Wallet.Domain/                         # Mehedi.Core.SharedKernel only (+ local AggregateRoot, DomainException)
│   ├── Application/Wallet.Application/             # Mehedi.Mediator; logging (Application.SharedKernel) + validation pipeline
│   │                                               # IntegrationEvents: published events, consumed copies, mapper
│   ├── Infrastructures/Wallet.Infrastructure/      # AddWalletInfrastructureServices / AddWalletConsumers: EF Core,
│   │                                               # outbox, inbox, Kafka, migrations; OpenTelemetry
│   └── Presentation/
│       ├── Wallet.API/                             # OpenAPI, RFC 9457 errors, /health/*
│       └── Wallet.Worker/                          # Kafka consumers behind the inbox, transfer timeout, stuck-saga gauges; /health/* only
└── tests/
    ├── Wallet.Domain.UnitTests/                    # aggregates, money, postings, DomainDependencyTests
    ├── Wallet.Application.UnitTests/               # handlers (NSubstitute, FixedTimeProvider), idempotency, mapper
    ├── Wallet.Infrastructure.UnitTests/            # migrations up to date, outbox staging, concurrency (SQLite)
    ├── Wallet.Infrastructure.IntegrationTests/     # Testcontainers PostgreSQL (Category=Integration)
    ├── Wallet.API.Tests/                           # WebApplicationFactory: the HTTP contract, health, errors
    └── Wallet.Worker.Tests/                        # WebApplicationFactory: consumers through the dispatcher, inbox
```

Not here yet: a real card gateway (the gateway behind `partners.card-charge-*` is a fake), and an automatic
resolution of top-ups or withdrawals left waiting (they alert; a person resolves them).

## Build and test

Run from `microservices/Wallet`:

```bash
dotnet build Wallet.slnx
dotnet test  Wallet.slnx --filter "Category!=Integration&Category!=E2E"
dotnet test  tests/Wallet.Infrastructure.IntegrationTests   # Testcontainers: needs Docker (WALLET_TEST_POSTGRES_IMAGE)
dotnet run --project src/Presentation/Wallet.API      # http://localhost:5185/openapi/v1.json
dotnet run --project src/Presentation/Wallet.Worker   # http://localhost:5186/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Wallet.Infrastructure \
  --startup-project src/Presentation/Wallet.API --output-dir Persistence/Migrations
docker build -t wallet-api --target api .
docker build -t wallet-worker --target worker .
```

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/wallet-ci.yml`](../../.github/workflows/wallet-ci.yml).

Full stack: the compose overlay `devops/compose/compose.wallet.yml` (layered on `compose.yml` and
`compose.postgres.yml`) runs `wallet-api` on `127.0.0.1:18081` (`WALLET_API_PORT`) and `wallet-worker`, on database
`wallet` through PgBouncer (`WALLET_DB_PASSWORD`).
