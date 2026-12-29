# Digital wallet: the showcase storyline

This repository shows how microservices fit together with Clean Architecture, DDD, event-driven integration and
asynchronous processing. The services build one small product: a **digital wallet**. A customer signs up, passes KYC and
AML screening, tops up their wallet, sends money to another customer and withdraws to a bank account.

A wallet is a regulated business: it must know its customers (KYC), screen people and payments against sanctions lists (AML)
and tell customers what happened to their money (notifications). Each service therefore has a real reason to exist.

This is a showcase, not a compliance product. Every service is kept to **one aggregate, a few endpoints and the core cases
below**. Risk scoring, case management, multiple currencies, fees, chargebacks and real payment partners are out of scope.

> Diagrams are interactive HTML made with [Archify](https://github.com/tt-a1i/archify). Their JSON sources sit beside them
> in [`diagrams/`](diagrams); each has a static SVG for reading on GitHub. The whole-system view (architecture, event
> backbone, both sagas, idempotency layers) is in [`docs/system-design`](../system-design/README.md).

## Services

![System architecture](diagrams/system-architecture.svg)

[Open the interactive diagram](diagrams/system-architecture.html)

| Service | Status | Owns | Pattern it teaches |
|---|---|---|---|
| **KYC** | ✅ Done | `Customer` (Pending → Verified / Rejected) | Rich aggregate, CQRS, event store, transactional outbox, jobs, cache, search. Consumes screening results (group `kyc-screening`) |
| **Screening** (AML) | ✅ Done ([README](../../microservices/Screening/README.md)) | `ScreeningCheck`, `SanctionsEntry` | Choreography participant; request/reply over Kafka; a tiny rules engine; fuzzy matching on Elasticsearch fed by CDC (Debezium) |
| **Wallet** | ✅ Done ([README](../../microservices/Wallet/README.md)), including ownership by token `sub` | `Wallet`, `Transfer`, `Withdrawal` | Invariants (no negative balance), holds, double-entry ledger, idempotency keys, optimistic concurrency, **orchestrated saga** |
| **Payout** | ✅ Done ([README](../../microservices/Payout/README.md)) | `Payout` | Calling an unreliable partner: timeout, retry with backoff, idempotent partner call, failure reported back for compensation |
| **Notification** | ✅ Done ([README](../../microservices/Notification/README.md)) | `Notification` | Consumer only: fan-out, idempotent inbox, retries, dead-letter topic |
| **Audit** | ✅ Done | `AuditEntry` (append only) | Written in **Go**, stores to **ClickHouse**. Consumes every topic and keeps one row per event from the envelope only (id, name, subject, time, trace), never the payload. Idempotent by event id, append-only grants. See [`microservices/Audit`](../../microservices/Audit/README.md) |
| **Analytics** | ✅ Done ([README](../../microservices/Analytics/README.md)) | facts and daily aggregates (read model only) | Written in **Go**, stores to **ClickHouse**. Consumes every domain topic and keeps ids, statuses, amounts and times (never the name), then refreshable materialized views roll them up per day: volumes, transfer outcomes, KYC funnel, payout success and latency. Built from the event contract, not CDC; counts business ids, so a redelivery never double counts. Grafana dashboard *Wallet business* |
| **Partners** | ✅ Done ([README](../../microservices/Partners/README.md)) | `CardCharge`, `BankPayment` (the partners' memory) | The external partners, faked: a card gateway and a bank, reached **only through Kafka** (request and result topics keyed by the partner's idempotency key). Worker only. The fake bank fails about 1 request in 5 (declines, 503s, lost answers); both are idempotent per key in database `partners` |
| **Accounting** | ✅ Done ([README](../../microservices/Accounting/README.md)) | `JournalEntry` (append only), chart of accounts | General ledger from the integration events: balanced entries checked by the database, reversals instead of edits, stable entry ids per business id (any arrival order posts the same ledger), trial balance and reconciliation with Wallet and Payout |
| **Identity + gateway** | 🔌 Identity: compose overlay; ✅ gateway: `microservices/Gateway` | — | [Chabi](../identity.md) tokens verified by each API, YARP gateway |

Rules every service follows, the same as KYC:

- Clean Architecture layers (`Domain → Application → Infrastructure → API`) and a Domain with no package dependencies.
- Its **own PostgreSQL database**. One Postgres server in compose, one database per service; no service reads another's.
- **Kafka is the only link** between services, the partners included (Partners). No service calls another over HTTP.
- Every event leaves through a **transactional outbox** and arrives through an **idempotent inbox** (the event id is
  stored in the same transaction as the change it causes), so at-least-once delivery is safe.
- No personal data in events, with one deliberate exception: `kyc.customer-created.v1` and `-updated.v1` carry the
  name, because Screening needs it. Everything else refers to customers by `customerId`.
- Clients call KYC and Wallet over HTTP through the API gateway (`/kyc`, `/wallet`); services never call each other.

## Core cases

These are the only flows the showcase implements. All six run end to end through compose (`up.sh all`) and can be
driven from the web or mobile client. The storyline E2E test
[`tests/Storyline.EndToEndTests`](../../tests/Storyline.EndToEndTests/README.md) runs them all against the stack
(CI: `storyline-e2e.yml`).

| # | Case | Services | Transaction pattern |
|---|---|---|---|
| 1 | **Onboarding, cleared**: register → screened → verified → wallet opened → "welcome" notification | KYC, Screening, Wallet, Notification | Choreography; outbox + inbox at every hop |
| 2 | **Onboarding, flagged**: name matches the sanctions list → KYC rejects → "rejected" notification | KYC, Screening, Notification | Choreography, failure branch |
| 3 | **Top-up**: `202 Pending` → the fake card gateway (Partners) approves over Kafka → wallet credited | Wallet, Partners, Notification | Request/result over Kafka, `Idempotency-Key`, one local transaction per step |
| 4 | **P2P transfer**: sender's funds held → transfer screened → both wallets posted | Wallet, Screening, Notification | Orchestrated saga; two wallets + ledger in one local transaction |
| 5 | **Transfer flagged**: over the limit or recipient sanctioned → hold released, transfer rejected | Wallet, Screening, Notification | Saga compensation |
| 6 | **Withdrawal**: funds held → bank payout → hold captured; **the fake bank (Partners) fails 1 in 5** → hold released | Wallet, Payout, Partners, Notification | Orchestrated saga with compensation; retry with backoff |

### 1–2. Onboarding (choreography)

No service is in charge. Each reacts to the event before it.

![Onboarding sequence](diagrams/onboarding-sequence.svg)

[Open the interactive diagram](diagrams/onboarding-sequence.html) ·
[Customer lifecycle](diagrams/customer-lifecycle.html)

1. `POST /api/customers` on KYC stores a `Pending` customer and publishes `kyc.customer-created.v1`.
2. Screening matches the name against its sanctions list (a table seeded with fictional names, managed through an
   admin API, searched fuzzily on Elasticsearch, which Debezium keeps in step with PostgreSQL) and publishes `screening.customer-cleared.v1` or
   `screening.customer-flagged.v1`. A flag carries a reason code (`sanctions-match`), never the matched personal data,
   because `Reject` needs a reason. Screening also re-screens on `kyc.customer-updated.v1`, since changing details
   sends a customer back to `Pending`.
3. KYC consumes the result and calls `Verify` or `Reject` on the aggregate, publishing `kyc.customer-verified.v1` or
   `kyc.customer-rejected.v1`. The manual `verify`/`reject` endpoints stay for demos and tests.
4. Wallet consumes `kyc.customer-verified.v1`, keeps a local copy of the verified customer and opens a wallet with a zero
   balance (`wallet.opened.v1`). Only verified customers ever have a wallet.
5. Notification sends "welcome" on `wallet.opened.v1` (not on `kyc.customer-verified.v1`, so a customer gets one
   email) or "rejected" on `kyc.customer-rejected.v1`.

Nothing in onboarding is ended on a timer; a stalled one is reported instead: `CustomersStuckPending` (kyc-worker: a
customer Pending longer than 15 minutes) and `VerifiedCustomersWithoutWallet` (analytics-api, which reads both
`kyc.customer-verified.v1` and `wallet.opened.v1`: verified 15 minutes ago, no wallet yet).

The wallet follows the customer. When a verified customer changes their details (`kyc.customer-updated.v1`, back to
`Pending`) or is rejected (`kyc.customer-rejected.v1`), Wallet suspends the wallet: no new top-up, transfer out,
withdrawal or transfer in (`409`), while sagas already in flight settle normally, except that a transfer whose
recipient is no longer active when it clears is rejected (`recipient-unavailable`). The next `kyc.customer-verified.v1`
reactivates it. `kyc.customer-deleted.v1` closes it for good; `GET /api/wallets/me` returns the owner's active wallet
first, then the oldest, and never a closed one. `WalletResponse` shows `status` and `statusReason`. Lifecycle
events apply in KYC's `occurred-on` order: an older one replayed from `wallet.dlq` after a newer one changes nothing.
A transfer to a recipient (or a top-up of a wallet) that is suspended or closed while the request is saved fails
with a conflict instead of being accepted. The suspended, reactivated and closed
events stay inside Wallet for now.

### 3. Top-up (request and result over Kafka)

`POST /api/wallets/{id}/top-ups` with an `Idempotency-Key` header. One transaction stores the key with its `202`
answer, a `TopUp` in `Pending` and `wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, the top-up
id is the gateway's idempotency key) in the outbox. The fake card gateway in Partners approves (or declines) and
answers on `partners.card-charge-results`; Wallet.Worker then credits the wallet, writes the ledger and publishes
`wallet.topped-up.v1` in one transaction, or marks the top-up `Declined` (`wallet.top-up-declined.v1`).
`GET /api/top-ups/{id}` shows where it stands. Sending the same key again returns the same `202` and changes nothing.
Keys expire after 24 h. A top-up whose answer never comes is not failed (the card may have been charged): Wallet.Worker
asks the gateway again after `Sagas:TopUpResendAfter` (5 min), at most `Sagas:TopUpMaxResends` (3) times, with the same
top-up id (the gateway answers with the answer it kept), and a top-up still pending after that is reported
(`TopUpsStuckPending`).

![Top-up sequence](diagrams/topup-sequence.svg)

[Open the interactive diagram](diagrams/topup-sequence.html)

### 4–5. P2P transfer (orchestrated saga)

Wallet owns the process. The `Transfer` aggregate is the saga's state, so it survives restarts.

![Transfer sequence](diagrams/transfer-sequence.svg)

[Open the interactive diagram](diagrams/transfer-sequence.html) · [Transfer lifecycle](diagrams/transfer-lifecycle.html)

1. `POST /api/transfers` (with `Idempotency-Key`). One transaction places a **hold** on the sender's wallet (available
   balance drops, balance does not), creates the `Transfer` in `Screening` and adds
   `wallet.transfer-screening-requested.v1` to the outbox, then answers `202 Accepted` with the transfer id;
   `GET /api/transfers/{id}` shows where it stands. Not enough funds → `409`, nothing is stored.
2. Screening applies three rules: the amount is above the single-transfer limit (50,000 BDT), the recipient was
   flagged at onboarding, or the sender was. It publishes `screening.transfer-cleared.v1` or
   `screening.transfer-flagged.v1` (reason `amount-over-limit`, `recipient-flagged` or `sender-flagged`). A transfer is
   screened once; a repeated request gets the stored result again (same event id).
3. **Cleared, both wallets on one shard:** one transaction captures the hold, debits the sender, credits the
   recipient, writes two ledger entries (they sum to zero), marks the transfer `Completed` and publishes
   `wallet.transfer-completed.v1`. A recipient that is no longer active by then is refused: the hold is released and
   the transfer `Rejected` with reason `recipient-unavailable`.
3b. **Cleared, wallets on different shards** (overlay `shard`; or `Wallet:Sharding:ForceTwoLegTransfers`, on in
   compose with one shard): two local
   transactions linked by `wallet.transfer-legs`. The sender's shard captures the hold, debits the sender into its
   `Clearing` account and marks the transfer `Settling` (`wallet.transfer-credit-requested.v1`, keyed by the
   recipient's customer id); the recipient's shard writes a `transfer_receipts` row and credits the recipient out of
   its `Clearing` account (`wallet.transfer-credited.v1`) or refuses (`wallet.transfer-credit-refused.v1`); the
   sender's shard then completes the transfer, or refunds the sender and rejects it (`recipient-unavailable`). A
   transfer stuck in `Settling` is asked for again, reported (`TransfersStuckSettling`) and never reversed on a timer;
   a reconciliation per shard checks the clearing balance (`WalletClearingMismatch`)
   ([Wallet README](../../microservices/Wallet/README.md#sharding-and-two-leg-transfers),
   [sharding plan](../design/11-postgres-sharding-plan.md)).
4. **Flagged (compensation):** one transaction releases the hold, marks the transfer `Rejected` and publishes
   `wallet.transfer-rejected.v1`.
5. **No answer:** a transfer still in `Screening` after `Sagas:TransferTimeout` (10 minutes) is rejected the same way
   by Wallet.Worker's timeout sweep, with reason `screening-timeout`; a late screening result is then ignored.

On one shard posting a transfer is an ordinary ACID transaction; across shards each leg is one. Optimistic concurrency
(an integer `version` column on `wallets`, checked and incremented on every update) stops two transfers from spending the same money.

### 6. Withdrawal (saga with an unreliable partner)

![Withdrawal sequence](diagrams/withdrawal-sequence.svg)

[Open the interactive diagram](diagrams/withdrawal-sequence.html) · [Withdrawal lifecycle](diagrams/withdrawal-lifecycle.html)

1. `POST /api/withdrawals` (with `Idempotency-Key`) places a hold, creates the `Withdrawal` in `PayoutPending` and
   publishes `wallet.payout-requested.v1` to `payout.requests`. It answers `202 Accepted`; `GET /api/withdrawals/{id}`
   shows where it stands.
2. Payout stores a `Payout` keyed by the withdrawal id (a duplicate request is ignored) and asks the fake bank in
   Partners through Kafka (`payout.bank-payment-requested.v1` on `partners.bank-payment-requests`, answers on
   `partners.bank-payment-results`), with the payout id as its idempotency key on every attempt; no answer within the
   timeout is an unknown outcome and is asked again with the same key. The bank loses its answer or fails about 1
   request in 5. Transient failures are retried with exponential backoff and jitter, up to 5
   attempts by default; a decline is not retried. The payouts table is the work queue (`SKIP LOCKED` claims with
   leases), so a restart loses nothing.
3. It publishes `payout.succeeded.v1` or, when attempts run out or the bank declines, `payout.failed.v1`.
4. Wallet captures the hold (`Completed`) or **releases it** (`Failed`, the compensating action), and Notification tells
   the customer.

### Notifications

Notification consumes the events customers care about and sends an email (to the
[message sandbox](../../tools/message-sandbox/README.md) in compose, so you can read it at <http://localhost:18099>) to a
fake address derived from the `customerId`, `customer-{customerId}@wallet.example`. It never receives personal data.

![Notification workflow](diagrams/notification-workflow.svg)

[Open the interactive diagram](diagrams/notification-workflow.html)

A message whose id is already in the inbox is skipped. A failed send is retried with backoff; after the last attempt the
message goes to `notification.dlq` and the consumer moves on. The notifications log commits outside the inbox
transaction, so an email already sent is not sent again on a retry.

## Events and topics

The full contract (payload fields, headers, dead-letter topics, partitions, versioning rules) is [`docs/events.md`](../events.md).

![Events and topics](diagrams/events-dataflow.svg)

[Open the interactive diagram](diagrams/events-dataflow.html)

| Topic | Key | Producer | Events | Consumers |
|---|---|---|---|---|
| `kyc.customers` | customerId | KYC | `kyc.customer-created.v1`, `-verified.v1`, `-rejected.v1`, `-updated.v1`, `-deleted.v1` | Screening (created, updated), Wallet (verified, updated, rejected, deleted), Notification (rejected), Audit (all), Analytics (all) |
| `screening.requests` | transferId | Wallet | `wallet.transfer-screening-requested.v1` | Screening, Accounting, Audit, Analytics |
| `screening.results` | customerId or transferId | Screening | `screening.customer-cleared.v1`, `-customer-flagged.v1`, `-transfer-cleared.v1`, `-transfer-flagged.v1` | KYC (group `kyc-screening`, customer results), Wallet (transfer results), Audit, Analytics |
| `wallet.events` | walletId | Wallet | `wallet.opened.v1`, `-topped-up.v1`, `-top-up-declined.v1`, `-transfer-completed.v1`, `-transfer-rejected.v1`, `-withdrawal-completed.v1`, `-withdrawal-failed.v1` | Notification, Accounting, Audit, Analytics, Realtime |
| `payout.requests` | withdrawalId | Wallet | `wallet.payout-requested.v1` | Payout, Accounting, Audit, Analytics |
| `wallet.transfer-legs` | customerId (recipient's for the request, sender's for the answers) | Wallet | `wallet.transfer-credit-requested.v1`, `-transfer-credited.v1`, `-transfer-credit-refused.v1` | Wallet (the other shard) |
| `payout.results` | withdrawalId | Payout | `payout.succeeded.v1`, `payout.failed.v1` | Wallet, Accounting, Audit, Analytics |
| `partners.card-charge-requests` | topUpId | Wallet | `wallet.card-charge-requested.v1` | Partners, Audit, Analytics |
| `partners.card-charge-results` | topUpId | Partners | `partners.card-charge-approved.v1`, `-declined.v1` | Wallet, Audit, Analytics |
| `partners.bank-payment-requests` | payoutId | Payout | `payout.bank-payment-requested.v1` | Partners, Audit, Analytics |
| `partners.bank-payment-results` | payoutId | Partners | `partners.bank-payment-accepted.v1`, `-declined.v1`, `-unavailable.v1` | Payout, Audit, Analytics |
| `audit.dlq` | original key | Audit | a message the audit trail can never store (no event id, bad name), plus the error | (inspect by hand) |
| `notification.dlq` | original key | Notification | the original message plus the last error | (inspect by hand) |
| `accounting.dlq` | original key | Accounting | the original message plus the last error | (inspect by hand) |
| `analytics.dlq` | original key | Analytics | a message that breaks the contract (bad envelope or payload), plus the error | (inspect by hand) |

Audit and Analytics consume every domain topic above (`AUDIT_KAFKA_TOPICS` in `devops/compose/compose.audit.yml`,
`ANALYTICS_KAFKA_TOPICS` in `devops/compose/compose.analytics.yml`; add a new topic there). Every service has its own dead-letter topic (`kyc.dlq`, `screening.dlq`, `wallet.dlq`, `payout.dlq`, …); see
the [event contract](../events.md#dead-letters).

Every message carries the headers KYC already uses: `event-name`, `event-id`, `occurred-on` and the W3C trace context,
so one trace follows a transfer through every service in Jaeger.

## Wallet model

![Wallet domain model](diagrams/wallet-class.svg)

[Open the interactive diagram](diagrams/wallet-class.html) · [Wallet database](diagrams/wallet-erd.html)

- `Wallet` (aggregate): `Balance`, `AvailableBalance` (balance minus open holds), its `Hold`s, a `Status` (`Active`,
  `Suspended`, `Closed`) and a `Version`. Invariants: available balance never goes below zero; money moves only on an
  `Active` wallet. Methods: `PlaceHold`, `CaptureHold`, `ReleaseHold`, `Suspend`, `Reactivate`, `Close`; credits
  happen only through `TopUp.Complete`, `ReceiveTransfer` and a transfer's refund (each raises an event), never
  through a public `Credit`.
- Every aggregate (`Wallet`, `TopUp`, `Transfer`, `Withdrawal`, the verified-customer copy) has a `version`
  optimistic-concurrency column, and a repeated or contradicting result changes nothing (the transition returns an
  outcome instead of throwing).
- `Transfer` and `Withdrawal` (aggregates, saga state): they hold ids and amounts only and move through their
  lifecycle. `TransferReceipt` (aggregate, on the recipient's shard) is the credit leg's decision for one transfer.
- `LedgerEntry`: append only. Every posting writes entries that sum to zero, so the ledger always balances; a
  two-leg transfer posts through the shard's `Clearing` account.
- `Money`: a value object in minor units (whole poisha) with one currency, `BDT`.

## Reads from the standby

Wallet.API runs as several instances; with the `ha` overlay its `GET`s read a PostgreSQL 19 streaming standby
(`ConnectionStrings:WalletReadConnection`, PgBouncer database `wallet_ro`) and only the commands touch the primary.
There is still one model: the query handlers read the same tables through `IWalletReadStore` (Application port), on a
read-only `WalletDbContext` (untracked, `SaveChanges` throws) registered under a key next to the write one.

Read-your-writes, without sticky sessions:

1. A successful write answers `X-Read-After: <lsn>`: `pg_current_wal_insert_lsn()` read on the write connection after
   the commit, so it is at or past the commit record (port `IReadConsistency`, `PostgresReadConsistency`; the API's
   `ReadAfterMiddleware` adds it, the gateway and the web proxy pass it on).
2. A `GET` that sends it back runs `WAIT FOR LSN '<lsn>' WITH (MODE 'standby_replay', TIMEOUT '<ms>ms', NO_THROW)` on
   the read connection first, as its own autocommit statement (WAIT must be top level, outside a transaction that
   holds a snapshot, and a standby wait while holding locks could deadlock recovery). `success` or `not in recovery`
   (the read connection is a primary, or was promoted) → read the standby; `timeout` (`Wallet:ReadConsistency:WaitTimeout`,
   2 s) or a failed wait → read the primary for this request, logged and counted (`wallet.read_consistency.fallbacks`,
   `reason` = `timeout` or `error`; `wallet.read_consistency.wait.duration` by outcome).
3. A `GET` without the header reads the standby as it is: possibly a few milliseconds behind.
4. A single-row read the standby does not have (a wallet, top-up, transfer or withdrawal by id, a wallet by customer
   or owner) is asked again on the primary, and the rest of that request reads the primary (`StandbyMissFallback`),
   with or without the header. Ids are made by the server, so a client holding one got it from a write, and a miss
   on the standby is far more often lag than a real `404`; clients (web, mobile, the storyline) take a `404` as final,
   so the `GET` of a top-up right after its `POST` must not answer one. Counted as
   `wallet.read_consistency.standby_misses` by `found` (`true`: the standby was behind; `false`: a real `404`). Lists
   stay on the standby: one that lacks the newest row is stale, not wrong, and the header covers it.

With shards the token is `<shard>:<lsn>` (the shard map's name, `wallet` today); a bare `<lsn>` still means the first
shard, and the wait runs on that shard's standby.

Why it is safe through PgBouncer in transaction mode: the WAIT and the query may land on different server connections,
but both are connections to the same standby, and replay is per server, so once one connection has seen the position
every later query on that server sees it too. `WAIT` takes no bind parameters (`WAIT FOR LSN $1` is a syntax error, an
integration test pins it), so the position goes into the statement as a literal; that is safe because `ReadPosition`
accepts only `hex/hex` (1 to 8 hex digits each side, `\A...\z`), never a quote, space or newline, and anything else
is a `400` before any SQL runs. The timeout is whole milliseconds, at least 1 (0 would wait forever).

What it does not cover: results written by Wallet.Worker (saga outcomes from Kafka) carry no position to the client,
so a read right after a Realtime push may, rarely, still show the older status on the standby; clients poll anyway. A standby
that is down fails the `GET`s that read it without the header (only a waiting `GET` falls back); point `wallet_ro` at
the primary while it is rebuilt. `WAIT` compares positions, not timelines: after a failover a token from the old
primary is compared on the new timeline, and at worst the read waits and falls back to the (new) primary, which is
the truth after the failover.

## Activity feed

`GET /api/wallets/{walletId}/activity` lists everything that happened to a wallet, newest first, in one feed (opened,
top-ups credited or declined, transfers sent, received or rejected, withdrawals paid out or failed). It is a CQRS
read model with its own store, ScyllaDB (compose overlay `scylla`, opt-in), because its shape is a wide, append-only,
time-ordered list per wallet that grows forever and is read newest first: a partition per wallet and month, rows
clustered by time, scaled out by adding nodes. PostgreSQL stays the source of truth: the ledger, the sagas and the
ownership check the endpoint makes before reading the feed.

```text
wallet-api (outbox relay) → wallet.events → wallet-worker, group wallet-activity → ProjectWalletActivityCommand
  → IWalletActivityStore (ScyllaDB: activity_months + activity_by_wallet) ← GetWalletActivityQuery ← wallet-api GET
```

- **Write side.** Wallet.Worker runs a second consumer group, `wallet-activity`, on `wallet.events` (its own offsets,
  independent of the `wallet` group, Notification and Accounting). Its dispatcher is not the service's: it runs no
  inbox and never touches PostgreSQL. `WalletActivityProjection` turns each event into rows (one, or two for a
  completed transfer: the sender's `transfer-sent` and the recipient's `transfer-received`); the rows' key is the
  event's id and `occurred-on`, so a redelivered event, or the whole topic replayed, upserts the same rows: no
  duplicates without an inbox. Events carry ids, amounts, reason codes and times only, and so does the feed.
- **Store unavailable.** The projection never dead-letters an event because ScyllaDB is down: it waits (1 s doubling
  to 30 s) and tries again, holding that partition; lag grows and `ConsumerGroupStalled` fires, nothing is lost. A
  missing keyspace (scylla-init not run) counts as unavailable too. Any other failure is retried by the transport and
  dead-lettered to `wallet.dlq` (`dlq-consumer: wallet-activity`). The API answers `503`.
- **Model.** `activity_by_wallet`: partition `(wallet_id, month)` (`yyyyMM` of the event's UTC time), clustering
  `occurred_at DESC, event_id ASC`. The month bucket bounds a partition: a merchant wallet with a thousand events a
  day still writes only a month of rows into one partition (about 3 MB), where a partition per wallet would grow
  without end. `activity_months` (partition `wallet_id`, clustering `month DESC`) lists the months that have rows, so
  a page crossing a month goes straight to the next one; it is written before the row, so it never misses one. No
  TTL: the feed mirrors the ledger, which keeps its history; a TTL would make old pages disagree with it. Nulls are
  bound as unset (no tombstones).
- **Paging.** The driver's manual paging per month; the API's `pageState` is base64url of (version, wallet id, month,
  the driver's paging state), refused for another wallet. Scylla may end a page early with a paging state; the store
  keeps reading that month until the page is full.
- **Driver.** ScyllaDB's C# driver (`ScyllaDBCSharpDriver` 3.22.0.5, the maintained shard-aware fork of the DataStax
  driver; netstandard2.0, runs on .NET 10): one session per process, connected on first use (and again after a
  failure), prepared statements marked idempotent, token-aware over DC-aware round robin (requests go to a replica, and
  to the connection of the shard owning the token), idempotence-aware default retries, constant speculative execution
  (250 ms, one extra), exponential reconnection.
- **Replication.** Keyspace `wallet_activity`, `NetworkTopologyStrategy`, `datacenter1`: RF 1 on the single node,
  RF 3 with `scylla ha` (three nodes, one rack each). Reads and writes at `LOCAL_QUORUM`: with RF 3 one node can be
  down and every read still sees every acknowledged write; with RF 1 quorum is the one node.
- **Off by default.** `WalletActivity:Enabled=false` (tests, a stack without the overlay): no projection, `503` "The
  activity feed is turned off." Turning it on later backfills from `wallet.events` within its retention (7 days):
  the new group starts at the earliest offset. Older history would need a backfill from the ledger (not built).
- **Consistency with the ledger.** The money entries (`balanceChange` not 0) are the wallet's ledger lines one for
  one: same reference ids, same signed amounts; the sum of `balanceChange` is the balance. The feed trails the ledger
  by the projection's lag (`wallet.activity.projection.lag`).

## Decisions

- **Orchestration for money, choreography for onboarding.** Onboarding is a chain where each step only reacts, so
  choreography stays readable. Moving money needs one owner who knows the state and the compensation, so Wallet
  orchestrates transfers and withdrawals.
- **One transaction for both wallets of a transfer, only on one shard.** The fast path touches two `Wallet`
  aggregates in one transaction, which DDD normally avoids; it is allowed because both live in one database. Across
  shards (sharding phase S1) the posting is two legs through a clearing account, each one aggregate plus the ledger,
  and the clearing reconciliation proves money is never created or lost in between.
- **Moving wallets between databases freezes them for seconds, never loses them.** `wallet-reshard` (sharding phase
  S3) copies a set of virtual shards to another database by logical replication while they keep working, then
  freezes them (commands on them answer `503` with `Retry-After`, nothing is half-done), checks both copies are
  equal row by row and in money, points the shard map at the new database and unfreezes. A fast-path transfer whose
  two wallets end up apart gets the clearing lines a two-leg transfer has, so each database's ledger keeps summing
  to zero ([sharding plan](../design/11-postgres-sharding-plan.md), section 6).
- **Holds instead of debits up front.** A hold is easy to compensate (release it) and keeps the balance honest while
  the saga waits for screening or the bank.
- **One model, two connections, instead of a separate read model.** Reads go to a standby of the same database
  (and wait for a write's `X-Read-After` when the client sends it), so there is no projection to rebuild and no
  eventual consistency to explain beyond replication lag, which `WAIT FOR LSN` closes on demand.
- **One separate read model, for the activity feed only.** A feed of everything a wallet ever did, newest first, is a
  different shape from the tables the sagas need (a time-ordered list per wallet that only grows), so it lives in
  ScyllaDB, projected from `wallet.events`. It is opt-in, idempotent by key (no inbox), may trail the ledger by
  seconds, and the API says so; every other read stays on the one model.
- **Kafka only, no HTTP between services.** Every flow keeps working when one service is down for a while; it catches up
  from its topic.

## Build order

1. ✅ `docs/events.md` contract (this page's table), and fix the `Mehedi.EventBus.Kafka` consumer to read the
   `event-name` header and string keys that KYC publishes. Add an inbox to KYC.
2. ✅ **Wallet**: wallet, top-up, the read model of verified customers (cases 1 and 3, using KYC's manual verify).
3. ✅ **Notification**: inbox, retries, DLQ, the message sandbox.
4. ✅ **Screening**: onboarding screening (cases 1–2), then transfer screening; P2P transfer saga in Wallet (cases 4–5).
5. ✅ **Payout** and the withdrawal saga (case 6).
6. ✅ A storyline E2E test through compose that runs all six cases
   ([`tests/Storyline.EndToEndTests`](../../tests/Storyline.EndToEndTests/README.md)); a k6 scenario for transfers is still open.
7. Identity: Chabi is [done](../identity.md) for every API, and KYC and Wallet limit a customer to their own
   customer and wallet. Then the YARP gateway.

Still open besides 6 and 7: Screening's erasure of the name on `kyc.customer-deleted.v1`, an alert on stuck payouts, live updates over WebSocket
for the clients, and observability for the new services. Idempotency across services is described in
[idempotency.md](../idempotency.md). See the
[to-do list](../development-todo.md).

The **Audit** trail is already built (it needs only the event envelope, so it was done first) and records every
service's events as soon as its topic is added to the audit consumer.

## All diagrams

| Diagram | Kind | Shows |
|---|---|---|
| [System architecture](diagrams/system-architecture.html) | Architecture | Clients through the gateway, services, their databases, Kafka topics, Partners, the message sandbox |
| [Events and topics](diagrams/events-dataflow.html) | Data flow | Who produces and who consumes each topic |
| [Onboarding](diagrams/onboarding-sequence.html) | Sequence | Cases 1–2: choreography from registration to wallet |
| [Top-up](diagrams/topup-sequence.html) | Sequence | Case 3: `202 Pending`, the card charge request and result over Kafka (Partners), credit or decline |
| [P2P transfer](diagrams/transfer-sequence.html) | Sequence | Cases 4–5: hold, screening, posting or compensation, screening timeout |
| [Withdrawal](diagrams/withdrawal-sequence.html) | Sequence | Case 6: hold, payout with retries (the bank in Partners, over Kafka), capture or release |
| [Customer lifecycle](diagrams/customer-lifecycle.html) | Lifecycle | KYC states driven by screening |
| [Transfer lifecycle](diagrams/transfer-lifecycle.html) | Lifecycle | Transfer saga states |
| [Withdrawal lifecycle](diagrams/withdrawal-lifecycle.html) | Lifecycle | Withdrawal saga states |
| [Wallet domain model](diagrams/wallet-class.html) | Class | Aggregates, value objects and their methods |
| [Wallet database](diagrams/wallet-erd.html) | ERD | Wallets, holds, ledger, top-ups, sagas, inbox, outbox, idempotency keys |
| [Notification pipeline](diagrams/notification-workflow.html) | Workflow | Inbox, send, retry, dead-letter topic |
