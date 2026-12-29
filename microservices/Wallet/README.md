# Wallet service

> **Status: core cases implemented** (1, 3, 4-5, 6 of the [wallet design](../../docs/wallet/README.md)). HTTP
> contract: [docs/api.md](docs/api.md). With auth on, a wallet is for its owner (the Chabi `sub` KYC recorded) and
> operators only ([ownership](docs/api.md#ownership)).

Owns the money. Opens a wallet for every verified customer, credits top-ups once the card gateway approves them and orchestrates the two sagas that move money out of a wallet: peer-to-peer transfers (screened by Screening) and withdrawals (paid out by Payout). Holds instead of up-front debits, a double-entry ledger, idempotency keys and optimistic concurrency on every aggregate's `version`.

Pattern it teaches: Invariants (no negative balance), holds, double-entry ledger, idempotency keys, optimistic concurrency, **orchestrated saga**.

Owns: `Wallet` (with `Hold`s, `Money` in BDT minor units, and a status: `Active` / `Suspended` / `Closed`), `TopUp`, `Transfer` and `Withdrawal` (saga state), `LedgerEntry` (append only).

## Core cases

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- 1 Onboarding, cleared: Wallet.Worker consumes `kyc.customer-verified.v1`, records a `verified_customers` row and opens
  a wallet with a zero balance, owned by the event's `ownerId` (the Chabi `sub` that registered the customer) (both idempotent: a redelivery or a second verification opens nothing), publishing
  `wallet.opened.v1`.
- 1b Customer lifecycle: KYC's later events on `kyc.customers` change the wallet's status (Wallet reads only the
  customer id from them, never the name). `kyc.customer-updated.v1` (the customer is Pending again) suspends it with
  reason `kyc-pending`, `kyc.customer-rejected.v1` with `kyc-rejected`; the next `kyc.customer-verified.v1` reactivates
  it. `kyc.customer-deleted.v1` closes it for good (reason `customer-deleted`; the balance and the ledger stay, and a
  later verification does not reopen it). Only an `Active` wallet can be topped up, send a transfer, withdraw, or be
  the recipient of a new transfer (else `409`); a top-up, transfer or withdrawal already in flight settles normally
  whatever the sender's status, but a transfer whose recipient is no longer `Active` when it clears is rejected
  (`recipient-unavailable`; the hold is released, or the debit refunded on the two-leg path). Each change is idempotent (the same suspension again changes nothing), and a customer without
  a wallet is skipped. `GET /api/wallets/me` is the owner's live wallet: an active one first, never a closed one. The
  status changes stay internal (no integration event yet).
- 3 Top-up (`TopUp`: Pending -> Completed | Declined): `POST /api/wallets/{id}/top-ups` with `Idempotency-Key`
  checks ownership, then the key, then stores in ONE transaction the pending top-up, the idempotency record (with its
  `202` answer) and `wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, key topUpId) in the
  outbox, and answers `202` with `Location: /api/top-ups/{topUpId}`. Wallet makes no HTTP call to the card gateway:
  the gateway answers on `partners.card-charge-results`. `partners.card-charge-approved.v1` credits the wallet, posts
  the ledger (wallet +, card gateway -) and publishes `wallet.topped-up.v1`; `partners.card-charge-declined.v1` marks
  the top-up Declined and publishes `wallet.top-up-declined.v1` (reason code only). `GET /api/top-ups/{id}`. A top-up
  is never failed on a timer (the card may still be charged): its charge is asked for again after
  `Sagas:TopUpResendAfter`, and a long wait is an alert ([below](#saga-timeouts-and-stuck-sagas)). The approved
  amount and currency must be the top-up's (`TopUp.Complete`), else nothing is credited.
- 4-5 P2P transfer saga (`Transfer`: Screening -> [Settling ->] Completed | Rejected): `POST /api/transfers` places
  a hold on the sender, stores the transfer and stages `wallet.transfer-screening-requested.v1`, then answers `202`.
  `screening.transfer-cleared.v1` captures the hold, credits the recipient, posts the ledger (sender -, recipient +)
  and publishes `wallet.transfer-completed.v1` when both wallets are on one shard; otherwise (or with
  `Wallet:Sharding:ForceTwoLegTransfers`) it settles in two legs through the clearing account
  ([below](#sharding-and-two-leg-transfers)); `screening.transfer-flagged.v1` releases the hold (compensation) and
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
| Card charge request (top-up) | `partners.card-charge-requests` is keyed by, and carries, the top-up id for the card gateway to dedupe on; the first request is in the same transaction as the top-up and its key; a repeat (`TopUpResendService`) is the same payload under a new event id, recorded on the top-up (`charge_resends`, `top_ups.version`) |
| `partners.card-charge-approved/declined.v1` | inbox; a finished top-up absorbs any later answer (`AlreadyDone`, or `Contradicted`, logged as a warning; the consumer succeeds); an approval for another amount or currency fails (retried, then `wallet.dlq`) and credits nothing |
| `kyc.customer-verified.v1` | inbox; a known customer or an existing wallet is left as is (no error), except a suspended wallet, which is reactivated; unique `wallets.customer_id` makes a racing second wallet a retried conflict, never a second wallet |
| `kyc.customer-updated/rejected/deleted.v1` | inbox; the wallet's status transition is idempotent (`AlreadyDone`), a closed wallet ignores a suspension, and a customer without a wallet is skipped |
| `screening.transfer-cleared/flagged.v1` | inbox; a finished transfer ignores any later result (a contradicting one is logged as a warning) |
| `payout.succeeded/failed.v1` | inbox; a finished withdrawal ignores any later result (likewise) |
| `wallet.transfer-credit-requested.v1` | inbox on the recipient's shard; the `transfer_receipts` row (key: transfer id) is the leg's memory: a repeated request gets the decision it kept (credited or refused) again, and the ledger's unique `(posting_id, wallet_id)` credits the recipient once |
| `wallet.transfer-credited/credit-refused.v1` | inbox on the sender's shard; only a `Settling` transfer moves (`Completed`, or refunded and `Rejected`); a finished one absorbs the answer (`AlreadyDone`, a contradicting one is logged); the refund posts under its own id derived from the transfer's |
| Hold capture or release | a hold closes once (`DomainException` otherwise); every change bumps the aggregate's `version` (wallets, top-ups, transfers, withdrawals, verified customers), so two results handled at once cannot both commit |
| Ledger | unique `(posting_id, wallet_id)`: a top-up, transfer or withdrawal posts to a wallet once, whatever the code does |
| Transfer timeout | `ExpireTransferCommand` asks the transfer (`Transfer.Expire`: `NotDue`, or a finished transfer's answer) under its and the wallet's version: a result that arrived meanwhile wins, and a timed-out transfer ignores a late result like any finished one |
| Outgoing events | the outbox row's id is the event id (`event-id` header) on every relay attempt; `screening.requests` and `payout.requests` are keyed by, and carry, the transfer and withdrawal id for Screening and Payout to dedupe on |

So a message redelivered after the inbox row is gone (`InboxRetention`) still changes nothing.

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `wallet.events` | walletId (the sender's for transfers) | `wallet.opened.v1`, `-topped-up.v1`, `-top-up-declined.v1`, `-transfer-completed.v1`, `-transfer-rejected.v1`, `-withdrawal-completed.v1`, `-withdrawal-failed.v1` |
| `partners.card-charge-requests` | topUpId | `wallet.card-charge-requested.v1` (`topUpId`, `walletId`, `amount`, `currency`); may be repeated for a top-up left unanswered, under a new event id |
| `screening.requests` | transferId | `wallet.transfer-screening-requested.v1` |
| `payout.requests` | withdrawalId | `wallet.payout-requested.v1` |
| `wallet.transfer-legs` | customerId of the shard that acts (recipient for the request, sender for the answers) | `wallet.transfer-credit-requested.v1`, `wallet.transfer-credited.v1`, `wallet.transfer-credit-refused.v1` (Wallet to Wallet, [docs/events.md](../../docs/events.md)) |

Consumes:

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-verified.v1`, `kyc.customer-updated.v1`, `kyc.customer-rejected.v1`, `kyc.customer-deleted.v1` (Wallet reads `customerId` only) |
| `screening.results` | `screening.transfer-cleared.v1`, `screening.transfer-flagged.v1` |
| `payout.results` | `payout.succeeded.v1`, `payout.failed.v1` |
| `wallet.transfer-legs` | its own two-leg transfer events (above) |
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
- **Wallet.Worker**: runs the Kafka consumers, the transfer timeout sweep, the top-up re-ask sweep and the stuck-saga monitor. It is a web host
  only so it can answer `/health/live` and `/health/ready`.

## Saga timeouts and stuck sagas

Only a transfer is ended on a timer. Screening's answer moves no money outside Wallet, so giving up is safe; the card
gateway and the bank do move money outside, so failing a top-up or a withdrawal on a timer could lose or duplicate it.
A top-up's charge is asked for again instead (the gateway is idempotent on the top-up id), and both are reported, so a
person looks.

- **Transfer timeout**: `TransferTimeoutService` (Wallet.Worker, `Sagas:TimeoutSweep`: `Enabled`, `Interval` 30 s,
  `BatchSize` 100) finds transfers still in `Screening` since `Sagas:TransferTimeout` (10 min, `WALLET_TRANSFER_TIMEOUT`
  in compose; indexed `(status, created_on)`) and sends `ExpireTransferCommand` for each: the transfer is rejected with
  reason `screening-timeout`, the hold is released and `wallet.transfer-rejected.v1` is published. A full batch is
  followed at once by the next one.
- **Top-up re-ask**: `TopUpResendService` (Wallet.Worker, `Sagas:TopUpResendSweep`: `Enabled`, `Interval` 30 s,
  `BatchSize` 100) finds top-ups still `Pending` `Sagas:TopUpResendAfter` (5 min) after their charge was last asked
  for, asked again fewer than `Sagas:TopUpMaxResends` (3) times, and sends `ResendCardChargeCommand` for each:
  `TopUp.RequestChargeAgain` counts the repeat (`charge_resends`, `charge_resent_on`) and stages
  `wallet.card-charge-requested.v1` again (same top-up id and amount, a new event id). The card gateway answers a
  known top-up id with the answer it kept, so the card is charged at most once. After the last repeat the top-up stays
  `Pending` and alerts; it is never failed.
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

- **Transfers stuck in `Settling`**: see [Sharding and two-leg transfers](#sharding-and-two-leg-transfers).

All of them are off in `Testing`.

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
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Compose's one-shot `wallet-migrate` (Wallet.API with `--migrate`;
  `Database:MigrateOnStartup=true` for a single instance by hand) applies the migrations (`InitialCreate`: outbox and inbox; `WalletCore`: the tables below; `WalletOwner`;
  `IdempotencyExpiry`: key expiry, unique ledger posting per wallet; `AsyncTopUps`: `top_ups`, the
  `(status, created_on)` indexes of transfers and withdrawals, and drops `idempotency_keys.locked_until`, deleting the
  keys an older version left in flight; `WalletHistoryIndexes`: `(from_wallet_id, created_on)` and
  `(to_wallet_id, created_on)` on transfers, `(wallet_id, created_on)` on withdrawals, for the history lists;
  `ShardReady`: the `vshard` column on every Wallet table, backfilled with the SQL twin `wallet_vshard(uuid)`;
  `TwoLegTransfers`: `transfer_receipts` (backfilled for completed transfers), the transfer's clearing columns, the
  partial indexes of the reconciliation, and drops the foreign key from `transfers.to_wallet_id`;
  `ReceivedTransfersFromReceipts`: drops the `(to_wallet_id, created_on)` index, the history reads received transfers
  from `transfer_receipts`). With several shards `wallet-migrate` applies them to every shard of the map, in order.

  | Table | Holds |
  |---|---|
  | `verified_customers` | customers KYC verified (id, verified_on, owner_id, `version`); the wallet's foreign key |
  | `wallets` | `balance_minor`, `currency`, `status` (`Active`/`Suspended`/`Closed`), `status_reason`, `status_changed_on`, `version` (concurrency token), unique `customer_id`, indexed `owner_id` |
  | `holds` | per wallet: amount, reason (`Transfer`/`Withdrawal`) and its id, `Open`/`Captured`/`Released` |
  | `ledger_entries` | append only; one row per leg (`account` `Wallet`/`CardGateway`/`Bank`/`Clearing`), each posting sums to zero |
  | `top_ups` | saga state: wallet, customer, amount, `Pending`/`Completed`/`Declined`, decline reason, card reference, `charge_resends`, `charge_resent_on`, `version`; indexed `(status, created_on)` |
  | `transfers`, `withdrawals` | saga state, with their hold (unique `hold_id`) and `version`; indexed `(status, created_on)`, and per wallet and `created_on` for the history; a transfer also has `via_clearing`, `credit_requested_on`, `credit_resends` |
| `transfer_receipts` | on the recipient's shard: the credit leg's decision per transfer (`Credited`/`Refused`, reason, `via_clearing`, `decided_on`); written on both paths |
  | `idempotency_keys` | scoped key, request hash, resource id, stored status and body, `expires_on` (indexed), `version` |

  Every table but the outbox and inbox has a `vshard smallint` (the virtual shard of its customer).

- **Read side**: the queries read through `IWalletReadStore` (`Persistence/Reads`), on a read-only `WalletDbContext`
  over `ConnectionStrings:WalletReadConnection` (a streaming standby) when it is set, else on the write database.
  Writes answer `X-Read-After: <lsn>`; a `GET` that sends it back waits for the standby (`WAIT FOR LSN`, up to
  `Wallet:ReadConsistency:WaitTimeout`, 2 s) or reads the primary; a single-row read the standby does not have yet
  is asked again on the primary, so it is never a false `404` (docs/wallet/README.md, "Reads from the standby").
- **Idempotency keys**: `Idempotency:KeyLifetime` (24 h) and
  `Idempotency:Cleanup` (`Enabled`, `Interval` 15 min, `BatchSize` 1000). `IdempotencyKeyCleanupService`, a
  `BackgroundService` in Wallet.API (`AddIdempotencyKeyCleanup`; off in Testing), deletes expired keys in batches.
- **Concurrency**: every aggregate (`SeedWork/AggregateRoot`) carries a `version` mapped as the concurrency token, and
  every change bumps it; `UnitOfWork` turns `DbUpdateConcurrencyException` and unique
  violations (a racing idempotency key, a second wallet for a customer, or a second ledger posting to a wallet) into `ConcurrencyConflictException`, which
  the API answers with `409` and the consumers retry.
- **Publishing**: `UnitOfWork` maps the changed aggregates' domain events through `IIntegrationEventMapper`
  (`WalletIntegrationEventMapper`; hold, transfer-received and wallet status events stay internal) and stages them with `IOutbox` in the same `SaveChanges`.
  The outbox relay runs in Wallet.API (`Messaging:Outbox:RelayEnabled`, off in Wallet.Worker) and publishes to Kafka
  (`ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers`). The published events are declared in
  `Wallet.Application/IntegrationEvents`.
- **Consuming**: Wallet.Worker runs consumer group `wallet` on the five topics above, behind the inbox (outermost
  filter, same database); failures are retried, then dead-lettered to `wallet.dlq` (`Messaging:Consumer`). The
  handlers (`WalletConsumers.cs`) send the matching command through the mediator and throw on any non-`Ok` result, so
  a message is never marked handled without its effect.
- **Testing**: `appsettings.Testing.json` turns the relay and the consumer off (`Messaging:Consumer:Enabled=false`);
  the test factories swap PostgreSQL for SQLite in memory.

## Sharding and two-leg transfers

Phases S0-S3 of the [sharding plan](../../docs/design/11-postgres-sharding-plan.md). Compose runs one physical
shard, `wallet`, unless the overlay `shard` adds the second, `wallet_02` on `postgres-shard-2` (virtual shards 32-63;
devops/README.md "Wallet shards"); `wallet-reshard` moves virtual shards between them (below, *Resharding*).

- **Shard key and ids**: the customer id, hashed to one of 64 virtual shards (`Application/Sharding/VirtualShard.cs`:
  xxHash64 of the id's big-endian bytes, mod 64; golden-value tests; SQL twin `wallet_vshard(uuid)`). New wallet,
  top-up, transfer and withdrawal ids are UUIDv8 with the vshard in fixed bits (`ShardedId`), so a message keyed by
  any of them, and `GET /api/{resource}/{id}`, routes without a lookup. Ids from before (UUIDv7, no shard inside)
  belong to the legacy shard (`LegacyShard`, else the first).
- **Shard map** (`Wallet:Sharding`): `Shards` lists the physical shards (`Name`, `VShards` like `0-31`,
  `ConnectionString[Name]`, `ReadConnectionString[Name]`), `Version`, `LegacyShard`. Without `Shards` there is one
  shard, `wallet`, on `ConnectionStrings:WalletConnection` (and `WalletReadConnection`). Every command and query
  names its shard (`IShardRouted`); `ShardSession` opens one connection per shard per request scope and refuses a
  unit of work that would write two shards (`ShardRoutingException`). Consumers route by the message key, relays,
  sweeps and monitors run per shard, and `X-Read-After` is `<shard>:<lsn>` (a bare `<lsn>` means the first shard).
- **Two-leg transfer**: a cleared transfer whose wallets share a physical shard settles in one transaction as before.
  Otherwise, and always when `Wallet:Sharding:ForceTwoLegTransfers` is true (compose sets
  `WALLET_FORCE_TWO_LEG_TRANSFERS=true` on one shard, so the storyline exercises it, and `false` with the overlay
  `shard`, where transfers between the shards take it anyway; the code default is false):
  1. sender's shard: capture the hold, debit the sender, credit the shard's `Clearing` account, transfer `Settling`,
     `wallet.transfer-credit-requested.v1` (key: the recipient's customer id);
  2. recipient's shard: a `transfer_receipts` row and either the credit (debit `Clearing`, credit the recipient,
     `wallet.transfer-credited.v1`) or a refusal when the recipient is missing or not `Active`
     (`wallet.transfer-credit-refused.v1`, `recipient-unavailable`); both answers keyed by the sender's customer id;
  3. sender's shard: `Completed` and `wallet.transfer-completed.v1`, or the refund (debit `Clearing`, credit the
     sender), `Rejected` and `wallet.transfer-rejected.v1`.
  Every local posting sums to zero. The fast path writes the receipt too, and refuses a recipient that is no longer
  `Active` the same way (rejected, hold released).
- **Never reversed on a timer**: the credit may have happened and only the answer be late. `TransferCreditResendService`
  (Wallet.Worker, `Sagas:TransferCreditResendSweep`: `Enabled`, `Interval` 30 s, `BatchSize` 100) asks again for a
  transfer `Settling` longer than `Sagas:TransferCreditResendAfter` (2 min, `WALLET_TRANSFER_CREDIT_RESEND_AFTER`), at
  most `Sagas:TransferCreditMaxResends` (5) times; the receipt makes a repeat harmless.
- **Reads across shards** (S2, `Infrastructure/Sharding/ShardedReads.cs`): a request works on one shard, so a read
  that is not about one customer fans out in scopes of its own: `GET /api/wallets/me` asks every shard at once
  (`IWalletOwnerLookup`, an indexed lookup on `owner_id` each; an active wallet first, then the oldest), and the `db`
  readiness check opens every shard (its data names each `up` or `down`). The stuck-saga gauges, the sweeps, the
  relays and the migrations already went shard by shard. A wallet's history is local to its shard: sent `transfers`
  and the `transfer_receipts` of what it received, merged by time (migration `ReceivedTransfersFromReceipts` dropped
  the `to_wallet_id` index). `X-Read-After` takes one position per shard, comma separated.
- **Reconciliation**: `ClearingReconciliationMonitor` (Wallet.Worker, with `Sagas:Monitoring`) checks per shard that
  the `Clearing` balance equals the transfers in `Settling` plus the completed two-leg transfers sent minus the
  two-leg credits received, and counts transfers `Settling` longer than `Sagas:Monitoring:TransferSettlingStuckAfter`
  (10 min, `WALLET_TRANSFER_SETTLING_STUCK_AFTER`). Gauges, tagged `shard`:

  | Instrument | Prometheus | Meaning |
  |---|---|---|
  | `wallet.clearing.balance` | `wallet_clearing_balance` | the `Clearing` account's balance (minor units) |
  | `wallet.clearing.expected` | `wallet_clearing_expected` | what it should be, from the transfers and receipts |
  | `wallet.clearing.mismatch` | `wallet_clearing_mismatch` | balance minus expected: 0 unless money was lost or doubled |
  | `wallet.transfers.settling.count` | `wallet_transfers_settling_count` | transfers `Settling` |
  | `wallet.transfers.settling.stuck.count` | `wallet_transfers_settling_stuck_count` | of those, older than the threshold |
  | `wallet.transfers.settling.oldest.age` (s) | `wallet_transfers_settling_oldest_age_seconds` | age of the oldest |
  | `wallet.transfers.settling.stuck.threshold` (s) | `wallet_transfers_settling_stuck_threshold_seconds` | `TransferSettlingStuckAfter` |

  Alerts (`devops/observability/alerts/wallet-sharding.rules.yml`, promtool tests beside it): `WalletClearingMismatch`
  (critical, a non-zero mismatch for 2 minutes) and `TransfersStuckSettling` (warning, a stuck count above zero for 2
  minutes). Runbook: the recipient shard's consumer on `wallet.transfer-legs` and `wallet.dlq`; never fix a mismatch
  by hand before finding the transfer that caused it.

### Resharding (S3)

Virtual shards move between physical shards under load with `wallet-reshard` (sharding plan, section 6; compose's
one-shot, devops/README.md "Moving virtual shards").

- **The map in force is in a catalog**, not in the configuration: table `shard_maps` (version, JSON document: each
  shard's ranges and the frozen ones) on the legacy shard. `wallet-migrate` seeds it from `Wallet:Sharding` once,
  keeping a virtual shard on the shard that already holds its rows (so `shard` can be turned on over an existing
  database); after that only `wallet-reshard` changes it. `ShardMapWatcher` (API and Worker) reads it before the host
  serves anything and every `Wallet:Sharding:Catalog:PollInterval` (1 s), puts a newer version in force
  (`ShardMapSource`) and records the version it uses in `shard_map_acks` (instance, service, version, time).
  `Wallet:Sharding:Catalog:Enabled=false` (Testing) keeps the configured map.
- **One map per unit of work**: a `ShardSession` takes the newest map when it is routed and keeps it. Its contexts see
  only the rows of the virtual shards its shard holds in that map (an EF query filter on `vshard`: a moved copy stays
  on the source until the cleanup), and its unit of work may change only those, none of them frozen.
- **Frozen**: a command that would change a frozen virtual shard throws `ShardFrozenException` before anything is
  saved, answered `503` with `Retry-After: 1`. A transfer that touches one takes the two-leg path (`IShardTopology`),
  and the wallet directory reads a frozen recipient as remote. A consumed message of a frozen virtual shard waits
  (every 200 ms, up to `Wallet:Sharding:Catalog:FrozenWait`, 1 min) before it is handled; the sweeps skip it.
- **The fence**: a row trigger on every table with `vshard` (migration `Resharding`) refuses a change of a virtual
  shard listed in `reshard_fences` with SQLSTATE `WR503` (also a `503`), unless the transaction is the tool's
  (`SET LOCAL wallet.reshard = 'on'`). Logical replication's apply does not fire it.
- **The inbox moves too**: `inbox_messages.vshard` (nullable) is the routed virtual shard, or the one of the rows the
  message changed, so a message redelivered after a move is still skipped on the new shard. Rows from before S3 have
  none and stay where they are. The outbox does not move: the tool drains it before the flip.
- **Old ids**: ids from before sharding (UUIDv7) of moved rows are registered in the catalog's `legacy_ids`; a scope
  routed by such an id looks it up there (`CatalogLegacyIdLocator`, cached) and else uses the legacy shard.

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
│       └── Wallet.Worker/                          # Kafka consumers behind the inbox, transfer timeout, top-up re-ask, stuck-saga gauges; /health/* only
└── tests/
    ├── Wallet.Domain.UnitTests/                    # aggregates, money, postings, DomainDependencyTests
    ├── Wallet.Application.UnitTests/               # handlers (NSubstitute, FixedTimeProvider), idempotency, mapper
    ├── Wallet.Infrastructure.UnitTests/            # migrations up to date, outbox staging, concurrency (SQLite)
    ├── Wallet.Infrastructure.IntegrationTests/     # Testcontainers PostgreSQL (Category=Integration)
    ├── Wallet.API.Tests/                           # WebApplicationFactory: the HTTP contract, health, errors
    └── Wallet.Worker.Tests/                        # WebApplicationFactory: consumers through the dispatcher, inbox
```

Not here yet: a real card gateway (the gateway behind `partners.card-charge-*` is a fake), an automatic resolution of
top-ups (after the last re-ask) or withdrawals left waiting (they alert; a person resolves them), and published wallet
status events (`wallet.suspended.v1` / `-closed.v1` for Realtime and the clients).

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
