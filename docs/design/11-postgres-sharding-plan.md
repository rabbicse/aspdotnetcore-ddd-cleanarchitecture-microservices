# 11 PostgreSQL sharding plan (S0, S1 and S2 built)

Status: December 2026. Phases **S0** (shard-ready), **S1** (two-leg transfer) and **S2** (two shards, overlay `shard`)
are built; S3 and S4 are not. Where the build differs from the plan, [section 10](#10-what-was-built-s0-s2-and-where-it-differs)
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

Moving vshards between physical databases uses core PostgreSQL 19 only:

1. Create the target shard (migrated, empty) and a publication on the source with a row filter
   `WHERE vshard IN (…)` for every Wallet table (row filters exist since PostgreSQL 15; PostgreSQL 19 also
   replicates sequences, so nothing sequence-based is left behind); subscribe on the target and wait for the initial
   copy and catch-up.
2. Mark the moving vshards `frozen` in the shard map: commands for them answer `503` with `Retry-After`, their
   consumers back off and retry (the offset is not committed), relays drain their outbox rows.
3. Wait until the subscription's lag is zero, verify per vshard (row counts, ledger sums, clearing balance), then
   flip the map to the target and unfreeze. The freeze lasts seconds for one vshard.
4. Drop the subscription; delete the moved rows on the source in batches (`vshard IN (…)`), then `REPACK
   (CONCURRENTLY)` the source tables.

A command-line tool (`wallet-reshard plan|copy|freeze|verify|flip|cleanup`) drives the steps, so each one can be run,
checked and repeated; every step is idempotent.

## 7. Phases

| Phase | Delivers | Behaviour change |
|---|---|---|
| **S0 Shard-ready** (built) | `vshard` column and backfill; UUIDv8 ids with the vshard; `IShardRouter` with one physical shard (all 64 vshards → `wallet`); routing in commands, consumers, relays, sweeps; `<shard>:<lsn>` tokens accepted. | None: one database, same results. Fast tests, integration tests and the storyline must stay green. |
| **S1 Two-leg transfer** (built) | `Settling`, the credit leg and its refusal, clearing accounts, reconciliation metrics and alerts; config switch to force the two-leg path. | Transfers can take one more hop when forced; on one shard the fast path stays the default. |
| **S2 Two shards** (built) | Overlay `shard` (`postgres-shard-2`, its standby under `ha`, PgBouncer entries, shard map with 32+32 vshards); scatter-gather reads; `wallet-migrate` over all shards; storyline case "transfer between wallets on different shards". | Wallets are spread over two primaries. |
| **S3 Resharding** | `wallet-reshard` and a drill that moves vshards under load (storyline running) with zero lost or doubled money. | None for users beyond seconds of `503` on the moving vshards. |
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
  `Settling` and complete after failover; built and measured below); a vshard move while the storyline runs;
  reconciliation mismatch alert fires when a clearing entry is deleted by hand.

### One shard's primary down (measured)

`devops/drills/shard-primary-down.sh` on `all scale ha shard` (two replicas of every API and worker, a standby per
shard, observability). Two wallets on each shard; per shard a top-up every second, a transfer inside the shard every
2 s and a read every second, straight to the wallet-api replicas; a transfer each way between the shards every 3 s;
every second each replica's `/health/ready` and one read per shard through the gateway; Prometheus' alerts every 5 s.
After 30 s `postgres-shard-2` is stopped for 120 s (longer than `PostgresDown`'s minute) and started again; 90 s more
traffic, then the checks. The standby is not promoted: promotion is manual and kept for a primary lost for good
(docs/manual/11-operations.md, 11.10.2). Two runs on the test server; the table is the second (after the gateway fix
below), the first where it differed. A third run, after the fixes of the four findings left open here, is in
"When a shard is down" below.

| Measured | Shard `wallet` (virtual shards 0-31) | Shard `wallet_02` (32-63), primary down |
|---|---|---|
| Writes while down | top-ups 120 `202` (8 `409`), transfers inside the shard 62 `202` (2 `409`) | top-ups 121 `500`, transfers 61 `500`, in about 20 ms each (PgBouncer: "server login has been failing") |
| Reads while down | 128 of 128 `200` direct and 128 of 128 through the gateway | 128 of 128 `200` both ways, from `postgres-shard-2-standby` |
| Transfers between the shards while down | from `wallet` to `wallet_02`: 40 `500` | from `wallet_02` to `wallet`: 40 `500` |
| Readiness | every wallet-api replica `503` ("Shard(s) wallet_02 do not answer") from the stop until 15 s after the start | |
| Through the gateway, first run | `503` for 104 of 125 reads while down, 19 more after the start | `503` for 108 of 125 |
| Back after the start | unaffected | the server healthy after 6 s; first top-up accepted after 16 s, first transfer after 17 s |
| Alerts | none | `PostgresDown` pending 24-29 s after the stop, firing at 84-89 s, cleared 16 s after the start; first run also `MessagesDeadLettered` (`wallet.dlq`) at 74 s |

The `409`s are optimistic-concurrency conflicts between loops that touch the same wallet at once, as before the stop.

Correctness, both runs: every accepted operation reached a final state (second run 369 top-ups and 246 transfers, all
`Completed`), and each wallet's balance equals the operations accepted for it (4 of 4). On both shards every wallet's
ledger lines sum to its balance, every posting and each shard's whole ledger sum to zero, no ledger line or receipt is
doubled, no transfer is still open and no wallet is misplaced; the clearing accounts held +100200 and -100200 (net 0),
and each of the 70 two-leg transfers is `Completed` on the sender's shard and `Credited` on the recipient's. The
storyline passed 23 of 23 before and after the drill.

What the drill found:

- Through the gateway the first shard did not keep working: Wallet's readiness checks every shard, so both replicas
  were not ready and YARP (`HealthyAndUnknown`) had no destination left. Fixed: the gateway's `wallet` cluster uses
  `HealthyOrPanic` (all replicas when none is ready; test `NoReadyReplicaTests`); the second run had no `503`.
- Nothing alerted on a stopped PostgreSQL: postgres_exporter keeps answering (`up` 1) with `pg_up` 0, so
  `PostgresExporterDown` never fires. Added `PostgresDown` (`pg_up == 0` for 1 minute, both pairs).
- A transfer to a wallet on the stopped shard is refused at the request (`500`) instead of waiting in `Settling`: the
  request reads the recipient on its own shard's primary (`IWalletDirectory`). Transfers already accepted completed
  after the start. Fixed (below): accepted, the recipient read on the shard's standby; `503` where it cannot be.
- First run: the card gateway's approval of a top-up on the stopped shard failed five times
  (`Messaging:Consumer:MaxAttempts`) and went to `wallet.dlq` (critical `MessagesDeadLettered`); `TopUpResendService`
  asked again after `Sagas:TopUpResendAfter` (5 min) and the top-up completed. Nothing lost, but a person is paged.
  Fixed (below): the consumer waits for the shard.
- Shard 2 took 16-17 s to take writes again although PostgreSQL was healthy after 6 s: after failed logins PgBouncer
  waits `server_login_retry` (15 s by default) before it tries the server again. Fixed (below): 2 s.
- The gateway fix works around Wallet's readiness, which fails when any one shard is down: another balancer
  (Kubernetes) would still take every replica out. Fixed (below): readiness fails only when no shard answers.

### When a shard is down (the drill's findings, fixed)

What Wallet now does while one physical shard cannot be reached. One classification decides it
(`Sharding/ShardOutage.cs`): a failure whose chain holds a PostgreSQL error of class `08` (connection; PgBouncer sends
all its own errors, "server login has been failing" and `query_wait_timeout` among them, as `08P01`), `57P01`-`57P03`
(shutting down, starting up) or `53300`, or a transient Npgsql I/O error, is the shard's, not the request's or the
message's. Any other error is handled as before.

1. **A transfer to a wallet on the down shard is accepted.** The request needs the recipient only to look at it: that
   it exists, that it is active, and its customer id (the key of `wallet.transfer-credit-requested.v1`, and in the
   screening request). When that shard's primary cannot be reached, `StandbyFallbackWalletDirectory` reads the
   recipient on the shard's standby instead, and the transfer is accepted with its hold on the sender's shard. Section
   4's guarantees hold, because the recipient was never part of the sender's unit of work: a remote recipient is only
   looked at (`RemoteWallet.IsLocal` false, no `ConfirmUnchanged`), so a standby a little behind is no weaker than the
   primary read was; a wallet suspended or closed after the look is refused by the credit leg on its own shard
   (`-credit-refused.v1`, refund, `recipient-unavailable`); the debit leg and the clearing posting touch only the
   sender's shard; the credit request waits (item 2, and `TransferCreditResendService`), and a `Settling` transfer is
   still never reversed on a timer. Nothing is guessed: a recipient the standby does not have, a shard without a
   standby, or a standby down too keeps the outage, and the API answers `503` with `Retry-After`, never a false
   `404`. Accepting without any copy of the recipient is not possible (its customer id is only on its shard) and would
   turn a mistyped wallet id from a `404` into a refund minutes later, so `503` is the answer then.
2. **Everything else that needs the down shard answers `503` with `Retry-After: 5`**, not `500`
   (`ShardUnavailableExceptionHandler`, before the global handler): top-ups and transfers of its customers, a read that
   falls back to its primary. The request was fine; a write sent again with the same `Idempotency-Key` is applied at
   most once, also if the commit's answer was lost.
3. **The consumer waits for the shard instead of dead-lettering.** `ShardOutageRetryDispatcher` wraps the library's
   dispatcher in Wallet.Worker: a message that fails because its shard cannot be reached is dispatched again, in a new
   scope, after 0.5 s doubling to 5 s (`Messaging:ShardOutage:InitialBackoff`, `MaxBackoff`), for as long as the shard
   is down; it is not counted against `Messaging:Consumer:MaxAttempts`. Any other failure goes to the transport as
   before (retried, then `wallet.dlq`), so a poison message is still dead-lettered (tests in `ShardOutageTests`, one
   of them through the library's own consumer loop). The price is head-of-line blocking: the partition waits, and
   since one consumer loop serves all of a replica's partitions, the other shard's asynchronous work on that replica
   (top-up credits, screening results, credit legs) waits too until the shard is back (measured below: transfers inside
   the healthy shard took up to 131 s instead of 3). Per-key order is kept and nothing is lost or
   paged for; `PostgresDown` fires after a minute, `ConsumerGroupStalled` after 15 (promote the standby, 11.10.2, for a
   primary lost for good). A wait longer than Kafka's `max.poll.interval.ms` (5 min) makes the replica rejoin its
   group and the message is handled again behind the inbox. Letting the other shard's messages pass a waiting one
   needs a per-shard parking place that keeps per-key order (a retry topic and a per-key guard): open.
4. **PgBouncer tries a returning server after 2 s.** `server_login_retry=2` (PgBouncer's default 15 s),
   `dns_nxdomain_ttl=2` and `dns_max_ttl=5` (15 s each): after a failed login PgBouncer refuses every client until the
   retry, and a stopped container's name stays unresolved in its cache; both made the shard wait 10 s longer than
   PostgreSQL needed. The cost is one login attempt and one DNS lookup per pool every 2-5 s while a server is down.
   Both bouncers, every database (`PGBOUNCER_SERVER_LOGIN_RETRY`, `PGBOUNCER_DNS_NXDOMAIN_TTL`, `PGBOUNCER_DNS_MAX_TTL`).
5. **Readiness says whether this replica can serve.** The check `db` (tag `ready`) is healthy when every shard answers,
   degraded (still `200`) when some do, and unhealthy (`503`) only when none does: every replica sees the same shards,
   so failing on one would take them all out of any balancer. Each shard's state stays visible on `/health/shards`
   (check `shards`, tag `shards`, not readiness: `503` while any shard is down, JSON naming each `up` or `down`), in the
   readiness body (`Degraded`), and in `PostgresDown`. The gateway's `HealthyOrPanic` stays as the second line of
   defence.

The third run of the drill, with these fixes (same stack, same traffic; the drill now also probes `/health/shards` on
each replica and notes when every accepted operation became final). Times are from the stop, or from the start where
it says so:

| Measured | Second run (before the fixes) | Third run (with the fixes) |
|---|---|---|
| Top-ups and transfers of the down shard's customers | `500` (121 top-ups, 61 transfers) | `503` with `Retry-After` (121 top-ups, 61 transfers; 3 and 1 accepted in the 4 s the stop took) |
| Transfers from `wallet` to `wallet_02` while down | 40 `500` | 31 `202` and 10 `409` (concurrent requests on the same sender, as in the other loops); all 31 `Completed` after the start |
| Transfers from `wallet_02` to `wallet` while down | 40 `500` | 40 `503`, 1 `202` |
| Shard `wallet` while down | top-ups and transfers `202`, reads `200` | the same: top-ups 124 `202`, transfers 62 `202`, every read `200` |
| Readiness of each wallet-api replica | `503` from the stop until 15 s after the start | `200` throughout (257 of 257 on both); `/health/shards` `503` ("wallet_02": "down") from 3.5 s after the stop until 4.4 s after the start |
| Through the gateway | no `503` (with `HealthyOrPanic`) | no `503`, every read `200` |
| Back after the start | first top-up after 16 s, first transfer after 17 s | first transfer after 5.4 s, first top-up after 6.4 s, first transfer to `wallet` after 7.4 s; a few `503` before (PostgreSQL's own health check said healthy at 11 s) |
| Dead letters and alerts | first run `MessagesDeadLettered` (`wallet.dlq`) at 74 s; `PostgresDown` | no dead letter; `PostgresDown` only (pending at 19.5 s, firing at 79.5 s, cleared after the start); the worker waited 28 times for shard 2 and then handled the message |
| Time to final of shard `wallet`'s operations accepted while down | not measured | top-ups p50 2.2 s, max 3.3 s (as before the stop); transfers inside the shard p50 71 s, max 131 s; transfers to `wallet_02` p50 78 s, max 135 s |
| `500` answers of wallet-api | 262 (every write that needed shard 2) | 0 (231 answered `503`; 42 transfers read their recipient on the standby) |

The slow transfers inside the healthy shard are the price of item 3: one worker replica waited on a credit request for
shard 2, and its partitions of `screening.results` waited behind it until the shard was back; the other replica's kept
going (top-ups were not delayed). Correctness as before: all 373 top-ups and 296 transfers accepted reached
`Completed` within 3 s of the end of the traffic, every wallet's balance equals the operations accepted for it (4 of
4), the ledgers sum to the balances and to zero per posting and per shard, no line or receipt is doubled, the clearing
accounts held +103100 and -103100 (net 0), each of the 109 two-leg transfers is `Completed` on the sender's shard and
`Credited` on the recipient's, and the storyline passed 23 of 23 before and after.

## 9. Open questions

- One wallet per customer stays true? If a customer may hold several wallets, they still share the customer's shard;
  nothing changes. If wallets ever belong to organisations, the shard key needs revisiting.
- Where the shard map lives in production (config file per deployment is enough for the POC).
- Whether Citus 15 (option B) becomes attractive after a few minor releases; a spike can run the current Wallet
  schema distributed by `customer_id` and compare the transfer path.

## 10. What was built (S0-S2) and where it differs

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
lookup after an S3 move; from the drill "one shard's primary down" (section 8): a transfer to a wallet on a shard
whose primary is down is refused at the request rather than left `Settling` (the recipient check reads that shard's
primary), a saga answer for that shard can reach `wallet.dlq` after `Messaging:Consumer:MaxAttempts` while it is
down (the resend services recover it, after 5 minutes for a top-up), and PgBouncer's `server_login_retry` (15 s)
delays the shard's return; and S4.
