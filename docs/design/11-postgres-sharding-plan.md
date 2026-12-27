# 11 PostgreSQL sharding plan (S0 to S3 built)

Status: December 2026. Phases **S0** (shard-ready), **S1** (two-leg transfer), **S2** (two shards, overlay `shard`) and **S3** (resharding, `wallet-reshard`)
are built; S4 is not. Where the build differs from the plan, [section 10](#10-what-was-built-s0-s3-and-where-it-differs)
says so and why. It builds on the `scale` and `ha` overlays (several replicas of every service, a PostgreSQL 19
standby per database, the PgBouncer pair, `WAIT FOR LSN` reads).

## 1. What to shard, and what not

PostgreSQL 19 has no built-in sharding. Replication, standbys and partitioning scale reads and table size; only
sharding scales **writes** past one primary. So the question per database is: can one primary carry its writes?

| Database | Write load | Plan |
|---|---|---|
| `wallet` | Every money movement: holds, ledger entries (2 per posting), sagas, idempotency keys, outbox, inbox. Grows with users × activity. | **Shard** (this document). |
| `accounting` | Journal lines per wallet event; append-only, read by period. | **Partition by month** (declarative partitioning) on one primary; detach old partitions instead of `DELETE`. Shard only if one primary is ever too small. |
| `screening`, `payout` | One row per transfer or withdrawal, small. | Partition by month when retention matters; no sharding. |
| `notification`, `partners`, `identity` | Small. | Nothing. |
| KYC | Not PostgreSQL: EventStoreDB (cluster, phase 3) and MongoDB (replica set). | Out of scope; MongoDB has native sharding when needed. |

Only Wallet is a sharding candidate. Wallet is also where the money invariant lives, so the design has to keep the
ledger provably balanced across shards.

## 2. Options for PostgreSQL 19

| Option | How it works | For | Against |
|---|---|---|---|
| **A. Application-level sharding in Wallet** (recommended) | Wallet routes each aggregate to a shard database by a shard key; every shard is an ordinary PostgreSQL 19 database with its own standby, PgBouncer entry, outbox and inbox. | No extension, no new SPOF; the aggregate stays the transaction boundary; works with EF Core, PgBouncer transaction mode, the outbox library and `WAIT FOR LSN` as they are; resharding with core PG 19 logical replication. Makes the cross-shard step explicit, which is what DDD asks for anyway. | Most code: a router, a two-leg transfer saga, per-shard relays and sweeps, scatter-gather for the few cross-wallet reads, a resharding tool. |
| **B. Citus 15** | Extension: a coordinator distributes tables by a column (`customer_id`), co-locates them, runs multi-shard transactions with 2PC. Citus 15 supports PostgreSQL 17–19 and was released mid-December 2026. | Least application change: the existing one-transaction transfer keeps working (2PC across workers); shard rebalancer built in. | A week-old major release on a brand-new PostgreSQL major; the coordinator and every worker need their own HA; `max_prepared_transactions` and 2PC recovery to operate; distributed-table limits (foreign keys, unique constraints must include the distribution column); hides the shard boundary inside the database. |
| **C. PgDog** | A pooler that replaces PgBouncer, parses SQL and routes by sharding key; 2PC for multi-shard writes; scatter-gather for keyless queries. | Transparent to the code if every query carries the key; one component instead of PgBouncer + router. | Every EF Core query must carry the key in a form it can parse; cross-shard joins/CTEs still open on its roadmap; automated resharding is in development and multi-node cutover is in its enterprise edition; replaces a component that works today. |
| D. `postgres_fdw` + partitioning | Partitions of one table live on other servers as foreign tables. | Core PostgreSQL. | No distributed transactions or failover story; the foreign-server hop is in every query. Not a real option for a ledger. |

**Decision:** A. It keeps the money rules in the domain where they can be tested, uses only core PostgreSQL 19
features, and leaves B as a spike to revisit once Citus 15 has a few minor releases. C is worth tracking as a PgBouncer
replacement, not as the sharding layer.

## 3. Shard key and routing

- **Shard key: the customer id.** A wallet belongs to one verified customer; the customer copy (`verified_customers`),
  the wallet, its holds, ledger entries, top-ups, withdrawals, the transfers it sends, and the idempotency keys of
  its owner all live on the customer's shard. Every `kyc.customers` message is keyed by `customerId`, so it routes
  without a lookup.
- **64 virtual shards** (`vshard = xxHash64(customerId bytes) mod 64`, a fixed function with golden-value tests),
  mapped to a few physical databases (`wallet_00`, `wallet_01`, …) by a **shard map**: a versioned config document
  (file or Consul/etcd later), read at start and on change. 64 is fixed forever; only the map changes. Two physical
  shards to start with.
- **Ids carry their shard.** New ids of every Wallet aggregate (wallet, top-up, transfer, withdrawal, hold) are
  UUIDv8 with the 6-bit vshard in fixed bits and random bits elsewhere. So a message keyed by `transferId`
  (`screening.results`), `topUpId` (`partners.card-charge-results`) or `withdrawalId` (`payout.results`) routes
  without a lookup, and so does `GET /api/transfers/{id}`. Ids created before the change (UUIDv7) are found by
  scatter-gather once and are all on the first shard until the first move (S0 below).
- **Every table gets a `vshard smallint` column** (part of the indexes that need it). It is what logical replication
  row filters and post-move cleanup select on.
- **Router (Infrastructure):** `IShardRouter` resolves vshard → physical shard → connection string (PgBouncer
  database `wallet_NN`, and `wallet_NN_ro` for its standby). One `WalletDbContext` per request scope, created for the
  shard of the aggregate the command loads; a command never opens two shard contexts in one unit of work.

## 4. The transfer across shards

Today step 3 of the transfer posts both wallets in one transaction (`docs/wallet/README.md`, decision "One
transaction for both wallets of a transfer"). With two shards the sender and recipient can be on different
databases, so the posting becomes two local transactions linked by an event, with a **clearing account per shard**
(an internal ledger account, like a bank's settlement account) so that every local posting still sums to zero:

1. Cleared by screening, on the **sender's shard**, one transaction: capture the hold, debit the sender, credit
   `clearing` on that shard, transfer → `Settling`, outbox `wallet.transfer-credit-requested.v1` (keyed by the
   **recipient** customer id, so it routes to the recipient's shard).
2. On the **recipient's shard**, Wallet.Worker, one transaction behind the inbox: debit `clearing` on that shard,
   credit the recipient (`ReceiveTransfer`), outbox `wallet.transfer-credited.v1` (keyed by the sender's customer id).
3. Back on the sender's shard: transfer → `Completed`, `wallet.transfer-completed.v1` as today (consumers unchanged).
4. **Credit refused** (recipient suspended or closed since the transfer was accepted): the recipient's shard answers
   `wallet.transfer-credit-refused.v1`; the sender's shard reverses (debit `clearing`, credit the sender),
   transfer → `Rejected` with reason `recipient-unavailable`, `wallet.transfer-rejected.v1`.
5. **Stuck in `Settling`** past a timeout raises an alert, never an automatic reversal: the credit may have happened
   and only the answer be late. The answer is idempotent (inbox + the transfer's state), so a resend is safe.

Same-shard transfers keep the single transaction (fast path). A config switch forces the two-leg path even on one
shard, so tests and the storyline exercise it without two databases.

**Invariants, checked continuously:** each shard's ledger sums to zero (as today); the sum of all shards' `clearing`
balances equals the amount of transfers in `Settling`; a reconciliation job (Wallet.Worker, per shard, then
summed) exports both as metrics and alerts on any difference.

The domain model changes accordingly: `Transfer` gains `Settling` and the two answers as transitions; the posting
service splits into a debit leg (sender's `Wallet` + `Transfer`) and a credit leg (recipient's `Wallet`), each a
single-aggregate-plus-ledger transaction. That removes the one exception to "one aggregate per transaction" the
current design documents.

## 5. Everything else that a shard touches

| Concern | With shards |
|---|---|
| Outbox | One outbox table per shard; the relay runs per shard (each API replica relays every shard; the library's claim lease already handles several relays per table). Kafka keys are unchanged and a customer lives on one shard, so per-key ordering holds. |
| Inbox and consumers | A consumer resolves the shard from the message key (customer id, or the vshard inside an id) and writes the inbox row and the change in that shard's transaction. |
| Idempotency keys | Per shard; every creating POST names the wallet (or the caller's own wallet), so the shard is known before the key is checked. |
| Reads from the standby | `X-Read-After` becomes `<shard>:<lsn>` (the old `<lsn>` form still accepted while one shard exists); `WAIT FOR LSN` runs on that shard's standby. |
| Transfers of a wallet (`GET /api/wallets/{id}/transfers`, sent **and** received) | Sent transfers are on the wallet's shard; received ones are on the sender's. The credit leg (section 4) writes a `transfer_receipts` row on the recipient's shard in the same transaction, so the list is a local query again (sent `transfers` + `transfer_receipts`, merged by time). Same-shard transfers write the receipt too, so there is one read path. |
| Wallet of the caller (`GET /api/wallets/me`) | Owner id (`sub`) → customer: scatter-gather over the physical shards (an indexed lookup each, at most a handful), cached briefly in Redis. |
| Operator and statistics reads | Scatter-gather with merge-sort and limit (`PendingSagaStatisticsReader` and the operator lists). Cross-wallet history and reporting come from the read models: the ScyllaDB activity feed, ClickHouse analytics, Accounting. |
| Timeout sweeps | Per shard, each with the same row claims as today. |
| Migrations | `wallet-migrate` loops over every physical shard of the map; a new shard is migrated before the map points at it. |
| PgBouncer | One database entry per shard and per standby (`wallet_00`, `wallet_00_ro`, …); pool sizes per shard, inside each server's `max_connections`. |
| HA | Each shard is a primary + standby pair with failover slots, exactly like today's single `wallet` database. |
| Observability | Every Wallet metric and log carries `shard`; alerts for clearing mismatch, transfers in `Settling` too long, shard skew (rows and writes per shard). |

## 6. Resharding (moving virtual shards)

Moving vshards between physical databases uses core PostgreSQL 19 only. The map in force is not configuration but a
catalog on the legacy shard: `shard_maps` (a version per change, the document of each shard's ranges and the frozen
vshards), seeded once by `wallet-migrate` from `Wallet:Sharding` and changed only by the tool. Every API and worker
replica reads it before it serves anything, polls it every second and records the version it uses in `shard_map_acks`,
so the tool knows when every live replica follows a change. A unit of work keeps the map it was routed with; its
contexts see only the vshards its shard holds in that map, and may change only those, none of them frozen.

`wallet-reshard` (the Wallet API image with `--reshard`, compose's one-shot) moves a set of vshards from one shard to
another in steps. A move is a row in `reshard_moves` (one active at a time, a lease the running tool renews); each step
checks what is already done and does the rest, so a run that stopped or crashed is resumed by running it again.

1. **Copy.** Register the moving rows' ids from before sharding (UUIDv7) in `legacy_ids`. Re-clear the fast-path
   transfers whose two wallets will end up apart: they get the clearing lines a two-leg transfer has, and they and
   their receipts count as through the clearing accounts, so each shard's ledger keeps summing to zero and its
   reconciliation holds. `REPLICA IDENTITY FULL` on the vshard tables (a row filter's column must be in the identity
   for updates and deletes), a publication with a row filter `WHERE vshard IN (…)` on every vshard table (the inbox
   included) and on a marker table, a logical slot, a subscription on the target (`copy_data`, binary); wait until
   every table is `ready`. Wallet keeps working; the target's copy is not visible and not writable.
2. **Freeze.** A map version with the vshards frozen, acknowledged by every live replica. Commands that would change
   them answer `503` with `Retry-After` (nothing is saved); a transfer that touches one takes the two-leg path; their
   consumers wait before handling a message; sweeps skip them. Then the **fence** on the source: lock the vshard tables
   (`SHARE ROW EXCLUSIVE`, for milliseconds: in-flight writers finish, new ones queue) and insert fence rows that a row
   trigger on every vshard table checks (`WR503`, also a `503`), so a writer that has not seen the map cannot change
   them either. Re-clear what came since the copy; drain the source outbox of everything from before the fence (the
   outbox is not moved: its messages leave from the source, in order, before the target's outbox has newer ones for
   the same keys); insert a marker row and wait until the target has it (then it has everything before it).
3. **Verify.** Per table and vshard: row counts and a checksum of every row, on both sides; the ledger sum (zero),
   the clearing sum, the wallets' balances and count. Any difference fails the step.
4. **Flip.** Drop the subscription, the slot and the publication; the source's fence becomes permanent (`moved`), the
   target's go; a map version that puts the vshards on the target, still frozen, acknowledged by every replica; then
   one that unfreezes them, acknowledged. (One version for both would let a replica still on the old map read the old
   copy while another writes the new.)
5. **Cleanup.** Delete the old copy on the source in batches (children first), `REPLICA IDENTITY DEFAULT`, `REPACK
   (CONCURRENTLY)` (`VACUUM` where it is missing).

A failure between the freeze and the flip unfreezes (the copy keeps following; run the move again, or roll it back);
only a crash leaves the vshards frozen, until a resume or a rollback. Before the flip a move can be rolled back (the
copy dropped, the target's rows deleted, the map as before); after it, a move back is a new move.

`wallet-reshard plan|move|copy|freeze|verify|flip|cleanup|status|rollback` (`--vshards`, `--to`, `--from`,
`--until <state>`, `--dry-run`, timeouts). Section 10 lists where this differs from the first plan.

## 7. Phases

| Phase | Delivers | Behaviour change |
|---|---|---|
| **S0 Shard-ready** (built) | `vshard` column and backfill; UUIDv8 ids with the vshard; `IShardRouter` with one physical shard (all 64 vshards → `wallet`); routing in commands, consumers, relays, sweeps; `<shard>:<lsn>` tokens accepted. | None: one database, same results. Fast tests, integration tests and the storyline must stay green. |
| **S1 Two-leg transfer** (built) | `Settling`, the credit leg and its refusal, clearing accounts, reconciliation metrics and alerts; config switch to force the two-leg path. | Transfers can take one more hop when forced; on one shard the fast path stays the default. |
| **S2 Two shards** (built) | Overlay `shard` (`postgres-shard-2`, its standby under `ha`, PgBouncer entries, shard map with 32+32 vshards); scatter-gather reads; `wallet-migrate` over all shards; storyline case "transfer between wallets on different shards". | Wallets are spread over two primaries. |
| **S3 Resharding** (built) | The shard map catalog followed by every replica; `wallet-reshard` (copy, freeze and fence, verify, flip, cleanup; resume and rollback); the drill `devops/drills/wallet-reshard` that moves vshards 32-63 under load (storyline running) with zero lost or doubled money. | None for users beyond seconds of `503` on the moving vshards. |
| **S4 Partitioning** | Monthly partitions for Accounting's journal and Wallet's `ledger_entries`; outbox/inbox retention by detaching partitions. | None. |

S0 and S1 are worth doing even if a second shard is never added: they remove the cross-aggregate transaction and
make every id routable.

## 8. Tests and drills

- Unit: the vshard function (golden values), UUIDv8 encoding, the shard map, the `Transfer` transitions including
  `Settling` and both answers.
- Integration (Testcontainers, two PostgreSQL 19 databases): a cross-shard transfer, a refused credit, a duplicate
  credit request, a relay per shard, scatter-gather reads, a vshard move with row-filtered logical replication.
- Storyline: the six cases with wallets forced onto different shards, and the ledger check summed over shards plus
  clearing.
- Drills: one shard's primary down (wallets on the other shard keep working; cross-shard transfers to it wait in
  `Settling` and complete after failover); a vshard move while the storyline runs; reconciliation mismatch alert
  fires when a clearing entry is deleted by hand.

## 9. Open questions

- One wallet per customer stays true? If a customer may hold several wallets, they still share the customer's shard;
  nothing changes. If wallets ever belong to organisations, the shard key needs revisiting.
- Where the shard map lives in production (config file per deployment is enough for the POC).
- Whether Citus 15 (option B) becomes attractive after a few minor releases; a spike can run the current Wallet
  schema distributed by `customer_id` and compare the transfer path.

## 10. What was built (S0-S3) and where it differs

Code in `microservices/Wallet` (README "Sharding and two-leg transfers"). Without the overlay `shard`, compose runs one
physical shard, `wallet`, with `WALLET_FORCE_TWO_LEG_TRANSFERS=true`, so every cleared transfer in the stack (and the
storyline) takes the two-leg path; with it (S2, below) there are two. The integration tests run two databases
(`wallet_01` with vshards 0–31, `wallet_02` with 32–63).

### S0 and S1

As planned: customer id as the shard key; 64 vshards by xxHash64 (of the UUID's big-endian bytes) mod 64, with a SQL
twin `wallet_vshard(uuid)` checked against the C# function; UUIDv8 ids with the vshard in the top 6 bits of `rand_a`;
a `vshard` column on every Wallet table, backfilled by migration `ShardReady`; the shard map (`Wallet:Sharding`);
routing of commands, queries, consumers, relays and sweeps; `<shard>:<lsn>` tokens; `Settling`, the credit leg and
its refusal, a clearing account per shard, `transfer_receipts`, reconciliation metrics and alerts, the switch that
forces two legs.

Differences:

| Plan | Built | Why |
|---|---|---|
| `IShardRouter` | `IShardRouted` on every command and query (Application) names the shard key; `ShardMap` and a scoped `ShardSession` (Infrastructure) open one connection per shard and refuse a unit of work that writes two | The route is decided where the request is known; the session is what enforces the one-shard rule |
| Physical names `wallet_00`, `wallet_01` | One shard named `wallet` (the existing database); tokens `wallet:<lsn>` | No rename of a running database in S0; S2 adds the second shard by name |
| Hold ids carry the vshard | Hold ids stay random | A hold is only ever reached through its wallet, never by a message key or URL |
| `vshard` on every table, "part of the indexes that need it" | On every table but the outbox and inbox; no vshard index yet | The outbox and inbox are per shard by construction and never moved row by row; the indexes come with S3, which is the first to select by vshard |
| Sum of clearing balances equals the amount in `Settling` | Per shard: clearing balance = Settling sent + completed two-leg transfers sent − two-leg credits received | A shard's clearing account holds the debits of its senders and gives up the credits of its recipients, so only the sum over all shards equals the Settling amount; per shard the exact identity needs both leg totals, read from partial indexes |
| Credit refused only on the two-leg path | Both paths refuse a recipient that is no longer `Active` (`recipient-unavailable`), the fast path by releasing the hold | One rule whatever the shards; before S1 a transfer in flight credited a recipient suspended meanwhile |
| Stuck `Settling` raises an alert | Also asked again (`TransferCreditResendService`, `Sagas:TransferCreditResendAfter`, at most `TransferCreditMaxResends`) | A lost request would otherwise wait for a person; the receipt makes a repeat harmless |
| Same posting id per leg | Both legs post under the transfer id (the clearing lines have no wallet id, so the unique `(posting_id, wallet_id)` holds); the refund under a derived id | The ledger keeps one posting per wallet and transfer |
| Recipient read | `IWalletDirectory`: a point read of a wallet on another shard, at request time only (to refuse an inactive recipient early) | The request needs to know the recipient exists; nothing is written there |
| `transfers.to_wallet_id` foreign key | Dropped | The recipient may live on another shard |

### S2: two shards

Overlay `shard` (devops/README.md, "Wallet shards"): `postgres-shard-2`, a second PostgreSQL 19 server with database
`wallet_02` (role `wallet`), created by `devops/postgres/shard/init.sh` on the first start and by the one-shot
`postgres-shard-2-init` on every start; a `wallet_02` route in both PgBouncers; the shard map on `wallet-migrate`,
`wallet-api` and `wallet-worker` (`wallet` 0-31, `wallet_02` 32-63, version 2). With `ha`, `postgres-shard-2-standby`
(slot `standby_1`, the first shard's standby scripts) and `wallet_02_ro`. It composes with `scale` (every replica gets
the map) and `scylla`. The storyline case "A transfer between wallets on different shards" (fixture customers placed
by the shard key, money sent both ways, both histories and ledgers checked) runs on it.

As planned: scatter-gather for `GET /api/wallets/me`; received transfers from `transfer_receipts`; `wallet-migrate`
over every shard (already in S0, now with a second database behind it); the readiness check on every shard.

| Plan | Built | Why |
|---|---|---|
| Physical names `wallet_00`, `wallet_01` | `wallet` (the existing database, 0-31 and every legacy id) and `wallet_02` | No rename of the first shard; tokens stay `wallet:<lsn>` |
| Second shard as a database | A second server, `postgres-shard-2`, reached through the same PgBouncers (`PGBOUNCER_REMOTE_DATABASES`, `alias=host:port/dbname`) | Two primaries is what spreads the writes; one bouncer config keeps the clients' connection strings alike |
| `/api/wallets/me` cached briefly in Redis | Not cached: every shard is asked at once (`IWalletOwnerLookup`, `ShardedWalletOwnerLookup`), each in a read scope of its own with the standby miss fallback | Two indexed lookups are cheaper than a cache to keep right (an owner whose wallet opens must see it at once) |
| Operator statistics by scatter-gather | Nothing to change: the stuck-saga gauges (`PendingSagaMonitor`) and the clearing reconciliation already went shard by shard in S0/S1 | Wallet has no cross-wallet operator list; reports come from the read models |
| Received transfers from receipts, merged by time | Merged by time, but a received transfer's time is the receipt's `decided_on` (when it reached the wallet), and one not credited or refused yet is not listed for the recipient | The transfer row is on the sender's shard; the receipt is what the recipient's shard knows. Migration `ReceivedTransfersFromReceipts` drops the `to_wallet_id` index |
| `X-Read-After: <shard>:<lsn>` | One position per shard, comma separated (at most 16, one shard once), each waited for on its shard's standby | A client that wrote to both shards has two positions that do not compare. The storyline's client kept none since S0 (it could not parse the shard prefix) and now keeps the newest per shard |
| Readiness | The `db` check opens every shard's primary (data: each shard `up`/`down`); one down makes Wallet not ready | Its customers' requests would fail |
| Same-shard fast path by default | `WALLET_FORCE_TWO_LEG_TRANSFERS` defaults to `false` with the overlay (`true` stays on one shard) | Both paths run in the stack: the storyline's Rahim and Karim share a shard, Rahim and Dana do not |
| Audit and Analytics on `wallet.transfer-legs` | Audit records it (envelopes only, `AUDIT_KAFKA_TOPICS`); Analytics does not | Analytics counts transfers from their outcome on `wallet.events`; the legs add nothing it reports |

Measured on the stack `all scale ha shard` (two replicas of every API and worker, both shards with a standby): the
storyline passed 23 of 23 through the gateway. Afterwards each shard held only its own virtual shards (`wallet`: 1 wallet,
virtual shard 5; `wallet_02`: 5 wallets, virtual shards 38-61; none misplaced); each had one two-leg transfer sent and
one received, every ledger summed to zero, and the clearing accounts held -100000 and +100000 (the net of 120000 sent
one way and 20000 back). The second shard's standby was streaming and held the same 5 wallets. No `ShardRoutingException`
appeared in the Wallet logs.

Open for S3 and later: turning `shard` on over a `wallet` database that already holds customers of virtual shards
32-63 needs those rows moved first (the resharding tool, S3); legacy (UUIDv7) ids are found on `LegacyShard` and need a
lookup after an S3 move; a PostgreSQL exporter and the replication alerts for the second shard's pair under
`observability ha`; the drill "one shard's primary down"; and S4.

### S3: resharding

`wallet-reshard` and the map catalog as in section 6 (code in `Infrastructure/Sharding`, `Sharding/Resharding`;
Wallet README "Resharding"; devops/README.md "Moving virtual shards"). The first plan for this section had a map
flag `frozen`, consumers that back off, relays that drain, a lag check, a verification of counts and sums, a flip, and
the cleanup. Built:

| Plan | Built | Why |
|---|---|---|
| The map is configuration ("a config file per deployment", section 9) | A catalog on the legacy shard (`shard_maps`, `shard_map_acks`), seeded by `wallet-migrate`, followed by a watcher in every replica (1 s); `Wallet:Sharding` only seeds it | A move changes the map four times in seconds, and the tool must know every replica follows before it goes on; a redeploy per step could not |
| Frozen in the map | Frozen in the map, and fenced in the database: a row trigger on every vshard table (`WR503`) behind a short `SHARE ROW EXCLUSIVE` lock | A unit of work routed just before the freeze, or a replica a poll behind, could still commit; the fence makes "nothing changes after this instant" a fact the copy can be checked against |
| Flip, then unfreeze | Two map versions, each acknowledged: on the target still frozen, then unfrozen | With one, a replica on the old map could read the old copy while another already writes the new one |
| — | Each scope sees only the vshards its shard holds (an EF query filter), and saving a foreign or frozen vshard throws | Between the flip and the cleanup both databases hold the rows; nothing may read or write the stale copy |
| — | Fast-path transfers that would straddle the new boundary are re-cleared (clearing lines, `via_clearing`) at the copy and again after the fence | A fast-path posting has its two wallet lines in one database; split, each shard's ledger would no longer sum to zero and the reconciliation would report a mismatch |
| Relays drain their outbox | The outbox is not moved; the tool waits until the source's relay has published everything from before the fence | No message published twice, and per key the old shard's messages go out before the new shard's |
| Consumers back off (offset not committed) | The routing filter waits while the message's vshard is frozen (200 ms polls, `Wallet:Sharding:Catalog:FrozenWait`, 1 min), then routes by the newest map | No redelivery storm; the partition waits for the seconds of the freeze |
| Outbox and inbox have no `vshard` (S0) | The inbox has one (nullable: the routed vshard, or that of the rows the message changed) and moves with its rows | A message redelivered after the move must still be skipped on the new shard |
| Old ids live on `LegacyShard` | Old ids of moved rows go to `legacy_ids` (catalog) at the copy; a scope routed by an old id looks there (cached) | The id carries no vshard; without the lookup a moved old wallet would answer 404 |
| Start `shard` on a fresh stack | `wallet-migrate` seeds the catalog where the rows are: a vshard with rows only on `wallet` stays there until a move | Turning the overlay on over existing data no longer hides customers |
| Verify counts and sums | Also a checksum of every row per table and vshard (`hashtextextended(row::text, 0)` summed) | Equal counts can hide a lost update |
| Each step idempotent | Also: one active move (unique index), a lease, an automatic unfreeze when a step between freeze and flip fails, `rollback` before the flip, `--until` to stop after any step | Resuming must never run two tools on one move, and a failure must not leave customers frozen |
| `vshard` indexes come with S3 | None added (only `inbox_messages.vshard`) | The tool's selects by vshard run once per move; an index on every table would cost every write. Open: index if moves of large shards get slow |

Needs: `wal_level=logical` on the source (`postgres` had it for Debezium; `postgres-shard-2` and its standby now
too), `REPLICATION` and `pg_create_subscription` for the role `wallet` on both servers, a direct connection string per
shard for the subscription (`ReplicationConnectionString`; replication cannot go through PgBouncer).

Tests: the integration fixture `ReshardingFixture` (one container with `wal_level=logical`, `wallet_01` with all 64
vshards, an empty `wallet_02`) moves 32-47 with money, a straddling fast-path transfer, a transfer in screening, a
pending withdrawal and a pre-sharding wallet in them: the run stops at the fence (`--until fenced`), crashes while
draining (cancelled), resumes; afterwards every row is on the target once, the source has none, the total balance is
unchanged, both ledgers sum to zero, both clearing reconciliations hold, an accepted top-up replayed with its key
answers as before, the transfer in screening settles in two legs, the withdrawal completes and the old wallet is found
by its old id. A second test rolls a move back after `synced`.

The drill (`devops/drills/wallet-reshard/drill.sh`), measured on the stack `all scale ha shard` (two replicas of every
API and worker, both shards with a standby), started with all 64 vshards on `wallet` (`WALLET_SHARD_1_VSHARDS=0-63`,
`WALLET_SHARD_2_VSHARDS=` empty): `load.py` registered 32 customers through KYC (19 of their wallets on vshards
32-63) and kept top-ups, transfers, withdrawals and reads going through the gateway (2 workers, about 4 operations a
second); the storyline ran; then `move --vshards 32-63 --to wallet_02`:

| | |
|---|---|
| Whole move (copy to done) | 10.6 s: copy 3.3 s (initial sync 2.7 s, 100 fast-path transfers re-cleared), freeze to flip 2.5 s, cleanup 3.9 s |
| Frozen | 18:47:23.127 to 18:47:25.649 (map versions 3 to 5; 4 live replicas acknowledged each in 0.6-1.1 s); fence 0.7 s after the freeze, outbox drained at once (the tool waited until the relay was 0.3 s behind), marker caught up in 0.11 s, verify 0.2 s |
| `503` seen by the load | 5 (2 wallets, all on moving vshards, retried with the same key and accepted), from 18:47:23.585 to 18:47:25.660: 2.1 s; none on the other vshards |
| Other errors | none (5 `409` concurrency conflicts, retried with the same key; 0 `429`, 0 `5xx` but the `503`s) |
| Operations | 446 accepted (164 top-ups, 228 transfers, 54 withdrawals), all with an outcome (all `Completed`) |
| Money (client side) | every one of the 32 wallets holds exactly what its accepted operations add up to: 64,335,409 expected and found |
| Verified at the freeze | 1,496 rows in 10 tables and 13-15 vshards (the inbox counted, the nine others equal row by row); ledger 0 and 0; clearing 69,970 and 69,970; balances 54,709,778 and 54,709,778 over 22 wallets |
| After (both ledgers) | each sums to 0; each wallet's balance equals its ledger lines; clearing reconciled on each shard (mismatch 0); clearing -88,814 on `wallet` and +88,814 on `wallet_02` (nothing `Settling`), after the storyline's cross-shard case -188,814 and +188,814 |
| Rows per shard after | `wallet`: 14 wallets in vshards 1-31 only, 514 ledger lines, 104 transfers, 102 receipts; `wallet_02`: 22 wallets in vshards 35-63 only, 678 ledger lines, 130 transfers, 131 receipts; the source's old rows all deleted (`status`: none outside a shard's vshards) |
| Storyline | 23 of 23 during the move and 23 of 23 after it |

A first run with ten times the load (8 workers, about 100 requests a second) also moved every row and lost nothing
the tool could see, but Screening and the card gateway fell minutes behind: the source relay was 30 s behind, so the
freeze (which waits for the drain) lasted 35 s, the storyline's top-ups timed out, and thousands of transfers had no
outcome when the load stopped, so the client-side money check could not run. Two changes came of it: the tool now
waits for the relay to catch up before it freezes, and the drill's load stays within what the stack absorbs.

The run above overlapped the storyline only for its last seconds, so the drill now starts the move when the
storyline's tests start and keeps the load a minute after the move. Two more runs that way (same stack, load and
vshards) gave the same picture: whole move 4.6 and 4.3 s from start to done (copy 0.5 s each; frozen
2.5 s and 2.2 s; each map version acknowledged by the 4 replicas in 0.8-1.0 s; relay 0.0 and 0.2 s behind, drain
0.0 s, catch-up 0.1 and 0.0 s); `503`s 5 and 6 (2 wallets each, all on moving vshards, windows 2.1 s and 2.2 s);
other errors 0; 739 and 747 operations all with an outcome; money 64,547,366 and 64,554,440 expected and found,
0 mismatched wallets; ledgers 0 and clearing mismatch 0 on both shards; storyline after the move 23 of 23. In both,
the storyline during the move failed 10 of its tests in its fixture, before any of its wallet steps: KYC's
`GET /customers/{id}` kept answering `Pending` for a customer KYC had verified (its worker logged the verification
and removed the cache key, the API kept serving `Pending` from the distributed cache). That is KYC's cache-aside race
(a read loads the old read model, the projection removes the key, the read then caches the old value; the sliding
expiration keeps it while the fixture polls), not the move: the wallets never saw the customer. Open in KYC.

Open: inbox rows from before S3 have no `vshard` and stay on the source (a message from before S3 redelivered after a
move would be handled again; its handler is idempotent by state); a consumer waiting on a frozen vshard holds its
partition for the freeze; the idempotency-key cleanup may fail one batch during a freeze (it runs again); the
logical slot of a move is not a failover slot, so a source failover during the copy needs a rollback and a new move;
`REPLICATION` stays granted to `wallet` (a stricter setup grants it for the move only); a resharding metric and alert
(a move frozen longer than a minute); vshard indexes; the S2 items not about moves (the exporter and replication
alerts for the second shard, the drill "one shard's primary down") and S4.
