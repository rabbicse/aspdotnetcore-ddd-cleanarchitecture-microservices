# CLAUDE.md: Wallet

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Wallet** (cases 1, 3, 4–5, 6): opens a wallet on `kyc.customer-verified.v1` (a suspended one is reactivated);
`kyc.customer-updated.v1` / `-rejected.v1` suspend it (`kyc-pending` / `kyc-rejected`), `-deleted.v1` closes it for
good (balance and ledger kept); only an `Active` wallet can be topped up, send, withdraw or receive a new transfer
(`409`); sagas already in flight settle whatever the sender's status, but a transfer whose recipient is no longer
`Active` when it clears is rejected (`recipient-unavailable`, hold released or refunded); `GET /api/wallets/me` is the owner's live wallet (never
a closed one). Wallet reads only the customer id from KYC events, never the name. Top-ups are asynchronous (`POST
.../top-ups` → `202` Pending + `wallet.card-charge-requested.v1`; the card gateway in Partners answers over Kafka and
Wallet.Worker credits it or marks it Declined, `wallet.top-up-declined.v1`; `GET /api/top-ups/{id}`);
a pending top-up is asked for again (`TopUpResendService`: the same `wallet.card-charge-requested.v1`, new event id)
after `Sagas:TopUpResendAfter` (5 min), at most `Sagas:TopUpMaxResends` (3) times, and never failed;
transfer saga (hold → Screening) and withdrawal saga (hold → Payout) with compensation; a transfer Screening has not
answered within `Sagas:TransferTimeout` is rejected (`screening-timeout`, hold released); stuck top-ups and
withdrawals are never failed on a timeout but reported (gauges, alerts `TopUpsStuckPending` /
`WithdrawalsStuckPending`); double-entry ledger,
a `version` concurrency token on every aggregate's table (in `SeedWork/AggregateRoot`, bumped by every change), idempotency keys per operation and wallet (expire after 24 h, `Idempotency:KeyLifetime`,
deleted by Wallet.API's `IdempotencyKeyCleanupService`; a top-up commits its key, the Pending top-up and the charge
request in one transaction, and the top-up id is the gateway's idempotency key; ledger `(posting_id, wallet_id)` is
unique). HTTP contract `microservices/Wallet/docs/api.md`.
Sharding (docs/design/11-postgres-sharding-plan.md, phases S0-S3): the shard key is the customer id, hashed to one of
64 virtual shards (`Application/Sharding/VirtualShard.cs`, xxHash64 mod 64, SQL twin `wallet_vshard(uuid)`); new ids are
UUIDv8 carrying the vshard (`ShardedId`), every Wallet table has a `vshard` column, and `Wallet:Sharding:Shards` maps vshard
ranges to databases (`Infrastructure/Sharding`: one `ShardSession` per request, one shard per unit of work, relays,
sweeps and monitors per shard; read-after tokens are `<shard>:<lsn>`). A cleared transfer whose wallets share a shard
settles in one transaction (`Transfer.Complete`); otherwise it is two-leg (`Wallet:Sharding:ForceTwoLegTransfers`
forces it, on in compose): `StartSettlement` debits the sender into the shard's `Clearing` account (`Settling`,
`wallet.transfer-credit-requested.v1` on `wallet.transfer-legs`, key recipient customer id), the recipient's shard
writes a `TransferReceipt` and credits (`-credited.v1`) or refuses (`-credit-refused.v1`, keyed by sender customer id),
and the sender's shard completes or refunds (`Transfer.ConfirmCredit` / `Refund`). A Settling transfer is never
reversed on a timer: `TransferCreditResendService` asks again (`Sagas:TransferCreditResendAfter`, at most
`Sagas:TransferCreditMaxResends`), and `ClearingReconciliationMonitor` reports per shard the clearing balance against
the Settling and leg totals (alerts `WalletClearingMismatch`, `TransfersStuckSettling`).
S2 (overlay `shard`: `wallet` holds 0-31, `wallet_02` on `postgres-shard-2` 32-63): a read that is not about one
customer's shard asks every shard in its own scope (`Sharding/ShardedReads.cs`: `GET /api/wallets/me` through
`IWalletOwnerLookup`, the `db` readiness check per shard); a wallet's history is its sent `transfers` plus its
`transfer_receipts` (received ones, written by the credit on the recipient's shard), never `transfers.to_wallet_id`;
`X-Read-After` may carry one position per shard, comma separated. Never open a second shard inside a request's unit of
work: fan out in new scopes (`CreateShardScope`).
S3 (resharding, README "Resharding"): the map in force is the catalog's (`shard_maps` on the legacy shard, seeded by
`wallet-migrate`, changed only by `wallet-reshard`, followed by `ShardMapWatcher` in every replica, acknowledged in
`shard_map_acks`); `Wallet:Sharding` only seeds it. A scope keeps one map snapshot; its contexts see only the vshards its
shard holds (query filter) and refuse to save a frozen or foreign vshard (`ShardFrozenException` -> 503 `Retry-After`,
`ShardRoutingException`). Every vshard table has the fence trigger `wallet_reshard_fence` (SQLSTATE `WR503`): a new
vshard table needs `ShardCatalogSchema.FenceTrigger` in its migration. The tool (`Sharding/Resharding`, `--reshard`)
is idempotent by the move's state in `reshard_moves`; never change a move's tables by hand.
One shard down (plan section 8, "When a shard is down"): `ShardOutage.IsUnavailable` tells an unreachable database from
any other failure; the API answers `503` with `Retry-After: 5`, a transfer's recipient is read on the standby, the
consumer waits and retries (`ShardOutageRetryDispatcher`, also for a vshard still frozen) instead of dead-lettering,
and readiness stays up while one shard answers (`/health/shards` reports each). A waiting consumer holds its partition.
Ownership: the wallet's owner is the `ownerId` (token `sub`) from `kyc.customer-verified.v1`; `ICurrentCaller` checks
it (owner, or `wallet:read` to read / `wallet:operate` to move money on any wallet; 403 otherwise); `GET /api/wallets/me`;
history `GET /api/wallets/{id}/transfers` (sent, and received once credited or refused, at the receipt's time) and
`.../withdrawals` (newest first, `limit`/`offset`).
Queries read only through `IWalletReadStore` (a read-only context on `ConnectionStrings:WalletReadConnection`, a
PostgreSQL 19 standby, when set); writes answer `X-Read-After: <lsn>` and a `GET` sending it back waits with `WAIT FOR
LSN` or reads the primary (`Persistence/Reads`, `Http/ReadAfterMiddleware.cs`; docs/wallet/README.md "Reads from the
standby"); a single-row read the standby lacks is asked again on the primary (`StandbyMissFallback`: no false 404).
Never put list or DTO reads back on the domain repositories.
Activity feed (opt-in, overlay `scylla`, `WalletActivity:Enabled`; docs/wallet/README.md "Activity feed"): a read model
on ScyllaDB, `GET /api/wallets/{id}/activity?limit=&pageState=` (`503` "turned off" when disabled). Wallet.Worker
projects `wallet.events` in its own group `wallet-activity` with its own dispatcher (`Activity/WalletActivityConsumer`
→ `ProjectWalletActivityCommand` → `IWalletActivityStore`), no inbox: rows are upserts keyed by event id, so a replay
writes no duplicates. PostgreSQL stays the source of truth; nothing in the ledger or the sagas may read the feed. The
CQL schema lives twice (`WalletActivitySchema` and `devops/scylla/wallet-activity.cql`); a unit test keeps them equal.

Domain rules (`.claude/skills/kyc-ddd-patterns`): the aggregate decides, handlers orchestrate. A saga answer for a
finished top-up, transfer or withdrawal is absorbed by the aggregate (`TransitionOutcome.AlreadyDone` / `Contradicted`,
`Settlement` without a posting) and the handler returns success, so consumers never fail on duplicates; the approved
amount must match the top-up (`TopUp.Complete`, else nothing is credited and the message is dead-lettered).
`WalletAccount.TopUp` and `ReceiveTransfer` are internal (the domain tests see them through `InternalsVisibleTo`): money
comes in only through `TopUp.Complete`, `Transfer.Complete`, `TransferReceipt.Credit` and `Transfer.Refund`. Lifecycle (`WalletSuspended`/`Reactivated`/`Closed`)
and `TransferReceived` domain events stay internal (no integration event). Lifecycle facts are ordered by KYC's
`occurred-on`: `WalletAccount.StatusAsOf` is the newest fact applied, an older one (a dead letter replayed late) is
`TransitionOutcome.Outdated`, and a deletion closes whenever it happened. A request that relies on a wallet it does not
change (a transfer's recipient, a top-up's wallet) calls `IWalletRepository.ConfirmUnchanged`, so a suspension or
closure committing meanwhile fails its save instead of letting money into a closed wallet.
