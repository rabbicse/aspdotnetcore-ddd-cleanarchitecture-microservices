# Designing a Digital Wallet That Survives Retries, Crashes and a Flaky Bank

*Sagas, the transactional outbox, idempotency at three layers, CDC into Elasticsearch and analytics on ClickHouse: a
system design walkthrough of an open-source wallet built with .NET 10, Go and Kafka.*

---

Most architecture samples stop at a to-do list with a repository pattern. The hard parts of a real system don't show
up there: a client retries after a timeout, Kafka hands a message over twice, and a bank call times out without saying
whether the money left. In a system that moves money, each of those is a way to charge twice, pay twice or lose a
transfer.

So I built a small but complete **digital wallet** to work through those problems in code. A customer signs up, passes
KYC and sanctions screening, tops up, sends money to another customer and withdraws to a bank that deliberately fails
some calls. It runs with one command, and every flow is checked end to end in CI.

This article walks through its design: what each piece does, the trade-off behind it, and two real bugs the design
caught. The code is on GitHub:
**[rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices)**.

## What the system does

Six cases make up the whole story:

1. **Onboarding.** A user signs in and registers as a customer. The name is screened against a sanctions list; the
   customer is verified or rejected.
2. **A wallet opens** automatically for every verified customer, owned by the user who registered.
3. **Top-up** from a card.
4. **Transfer** to another customer, screened before the money moves.
5. **A rejected transfer** (over the limit, or a flagged party) gives the money back.
6. **Withdrawal** to a bank account, through a bank that is slow and sometimes fails.

Behind them sit seven services:

| Service | Language | Responsibility |
|---|---|---|
| KYC | .NET 10 | Customer lifecycle, documents, search and its own read models |
| Screening | .NET 10 | Sanctions screening of customers and transfers |
| Wallet | .NET 10 | Balances, double-entry ledger, the transfer and withdrawal sagas |
| Payout | .NET 10 | Paying out to the bank, with retries |
| Notification | .NET 10 | Emails, driven entirely by events |
| Audit | Go | An immutable trail of every event's envelope in ClickHouse |
| Analytics | Go | Business facts and daily aggregates in ClickHouse |

Identity comes from [Chabi](https://github.com/rabbicse/chabi), a separate identity provider written in Go. It issues
RS512 JWTs, and every API verifies them locally against its JWKS. There's a Next.js web client and a Flutter mobile
client on top.

## The architecture at a glance

![System architecture](images/system-architecture.png)

Three decisions shape everything else.

**Kafka is the only link between services.** No service calls another over HTTP. When Wallet needs a screening
decision, it publishes a request and later consumes a result. That costs latency (a transfer completes in about half a
second rather than tens of milliseconds), and it buys independence: if Screening is down, transfers wait in a topic
instead of failing, and Screening catches up when it comes back.

**Each service owns its data.** There's one PostgreSQL database and role per service, all reached through PgBouncer in
transaction mode. No service reads another's tables. Data crosses a boundary only as an event in a versioned contract.

**Events carry ids, not personal data.** Integration events carry ids, statuses, amounts and times. The one deliberate
exception is the customer's name on the two KYC events Screening needs to screen it. Every other consumer, including
Audit and Analytics, never sees a name, a birth date or a bank account.

## Inside a service: Clean Architecture and DDD

![Clean Architecture inside a service](images/clean-architecture.png)

Every .NET service has the same shape: `API → Infrastructure → Application → Domain`, with dependencies pointing
inward. The Domain project has no package dependencies, and a unit test fails the build if it gains one.

- **The aggregate is the only authority on validity.** KYC's `Customer` runs the lifecycle (`Register → Pending →
  Verify / Reject`); Wallet's `Wallet` owns balances and holds; `Transfer` and `Withdrawal` are the saga state. A broken
  business rule throws a domain exception, which the API returns as `409`.
- **Every state change raises a domain event**, and the unit of work maps it to an integration event in the same commit
  (more on that below).
- **CQRS through a mediator pipeline** (`Logging → Validation → handler`). Commands write through EF Core; queries never
  touch the write database. In KYC, reads go cache → MongoDB, and workers keep MongoDB, Elasticsearch and ClickHouse
  projections up to date.
- **Each service has a Worker host** next to its API: same image, different entry point. Requests stay fast; consumers
  and background work scale separately, up to the partition count.

None of this is unusual. The interesting part is what happens between services.

## The event backbone: outbox and inbox

![Event-driven backbone](images/event-backbone.png)

The classic bug in event-driven systems is the **dual write**: save to the database, then publish to Kafka. If the
process dies between the two, the database says a transfer happened and nobody else ever hears about it. Publish first
and the opposite happens.

The fix is the **transactional outbox**. The command handler saves the aggregate and an `outbox_messages` row **in the
same transaction**. A relay running in the API host reads the outbox and publishes to Kafka, keyed by aggregate id, so
events for one customer or wallet stay in order. If Kafka is down, events wait in the table.

On the consuming side, the **inbox** records each message's `event-id` in the same transaction as the handler's
change, so a redelivered message is dropped. A message that keeps failing is retried with backoff and then sent to a
dead-letter topic (`<service>.dlq`), so one poison message never blocks a partition.

| Step | Guarantee | On failure |
|---|---|---|
| Command → database | ACID, one transaction with the outbox | The request fails; nothing is announced |
| Outbox → Kafka | At least once, ordered per aggregate | Retried with backoff; a broker outage only delays events |
| Kafka → consumer | At least once; inbox and business-state checks make the effect exactly once | Retried, then dead-lettered |
| Cross-service flow | Eventually consistent; saga state in the orchestrator's database | Compensation, never a distributed transaction |

"Exactly once" here means *exactly-once effect*, not exactly-once delivery. Delivery is at least once everywhere; each
handler makes repeats harmless. That's the subject of a whole section further down.

## The transfer saga: hold, don't debit

![P2P transfer saga](images/transfer-saga.png)

A transfer touches two services (Wallet and Screening) and must not leave money in limbo. A distributed transaction
across them isn't an option, so Wallet **orchestrates a saga**:

1. Wallet places a **hold** on the sender's balance, not a debit. The money is reserved but still the sender's.
2. Wallet publishes a screening request. Screening applies three rules: the amount is over the 50,000 BDT limit, the
   recipient is flagged, or the sender is flagged.
3. **Cleared:** Wallet captures the hold. Both balances and two ledger entries (a debit and a credit) are written in one
   transaction.
4. **Flagged:** Wallet compensates by releasing the hold. The sender's balance is as if nothing happened.

The `Transfer` aggregate *is* the saga state, stored in Wallet's database. If Wallet restarts mid-saga, nothing is lost:
the next screening result finds the transfer where it left it. Money is stored in minor units (poisha), and the
ledger's `(posting_id, wallet_id)` is unique, so the same posting can never be written twice.

Onboarding, in contrast, is **choreography**: no service is in charge. KYC publishes "customer created", Screening
answers with a result, KYC verifies or rejects, and Wallet opens a wallet when it sees "customer verified". That event
carries the owner's id (the token's `sub`), so only that user can ever reach that wallet.

## The withdrawal saga: "unknown" is not "failed"

![Withdrawal saga](images/withdrawal-saga.png)

Withdrawals go to a bank, and the bank is the least reliable thing in the system. The demo bank is built to misbehave:
beneficiaries starting with `FAIL-` are declined, `FLAKY-` ones succeed on the third attempt, and a configurable share
of the rest fail at random.

Payout's own table is its work queue. Workers claim due payouts with `SELECT … FOR UPDATE SKIP LOCKED` and a lease, so
several workers never pick the same payout. It deliberately doesn't use PostgreSQL `LISTEN/NOTIFY`, which doesn't work
through PgBouncer in transaction mode. Failed attempts retry with exponential backoff and jitter.

The key rule: **a timeout is an unknown outcome, not a failure.**

The first version got this wrong. A timeout or a crash mid-call counted as a failed attempt, and after enough failures
the payout was marked failed. Wallet then released the hold. But a timeout doesn't mean the bank didn't pay. It means
we don't know. If it did pay, the customer got the money **and** their balance back.

The fix has three parts:

- The bank is called with the **payout id as its idempotency key**, so asking again can never pay twice.
- The attempt is **committed before the call** and marked `outcome_unknown`. A crash between the call and the next
  commit leaves a visible "we asked, no answer yet".
- An unknown outcome is **asked again with the same key** until the bank answers definitively, even past the normal
  attempt limit.

A payout that never gets a definitive answer stays pending and keeps the hold open. For money, that's the safe side:
the next step is an alert on stuck payouts, not an automatic release.

## Idempotency at three layers

![Idempotency at three layers](images/idempotency-layers.png)

Everything above relies on repeats being safe. In this system every request, every message and every partner call can
arrive more than once, so every service follows the same three rules.

### 1. Requests: `Idempotency-Key`

Every `POST` that creates something or starts work accepts an `Idempotency-Key` header, scoped to the caller and the
operation:

- **New key:** the request runs. The key, a hash of the body and the response are stored **in the same transaction as
  the change**.
- **Same key, same body:** the stored response comes back with `Idempotency-Replayed: true`. Nothing changes.
- **Same key, different body:** `422`. The client reused a key by mistake.
- **Same key, first request still running:** `409`, retry later.
- Keys expire after 24 hours, and ownership is checked **before** a replay, so one user's key never returns another
  user's response.

Storing the key in the same transaction is what makes it work. A key stored after the commit leaves a window where the
change exists and the key doesn't; a retry in that window runs twice.

**The second bug.** Top-ups charge a card, which is outside the database transaction. The first version charged the
card, then committed the credit and the key together. That's fine until the key expires: a client retrying a day later
gets a fresh top-up, and the card is charged again. Now the key is committed *first*, "in flight", with a new top-up
id; the card is charged with that id as the gateway's key; then the credit commits. A retry at any point resumes the
same top-up.

### 2. Messages: the inbox isn't enough

The inbox drops a repeated `event-id`, but that alone isn't sufficient. Inbox rows are pruned eventually, and a producer
can publish the same fact under a new id after a crash. So every handler is also idempotent on **business state**:

- It finds the thing the message is about by its business key (customer, wallet, transfer, payout), backed by a unique
  index.
- A message for something already in the target state is a **no-op, never an exception**. An exception would retry
  and end up in the dead-letter topic for no reason.
- Out-of-order messages are detected by time or version. A screening result older than the customer's last details
  change is stale and ignored.
- Events that could be republished get **stable ids** derived from the business id, such as Screening's result id or
  Payout's ids derived from the payout id.

Notification is a good example. It deduplicates on a business key (template plus wallet, transfer or withdrawal id),
not the event id. Even if the same fact arrives under a new event id, the customer gets one email.

### 3. Partner calls: a fixed key

Card gateway, bank, SMTP: a call outside the transaction gets a fixed key, and the attempt is committed before the
call. That's the payout rule again, applied everywhere. The card gateway and the bank sit in their own service,
Partners, which Wallet and Payout reach only through Kafka request and result topics keyed by the top-up or payout id;
Partners remembers each key, so a request asked again gets the first answer back.

## Sanctions search: Elasticsearch, kept in sync by Debezium

Screening originally matched names against a list in code. To make it realistic, the list became a database table with
an admin API, and matching moved to Elasticsearch: fuzzy search finds up to 25 candidates, and a domain rule makes the
decision. Every listed word must appear in the name, longer words may contain one typo, and the score must be at least
0.9. "Ivan Sanctionned" is flagged; "Ivana Sanctioned" isn't.

That raises a question every search-backed system faces: **how does the index stay in sync with the table?**

The options are dual writes (the same bug as before), the outbox (an event per index change), or **change data capture
(CDC)**. I chose CDC with **Debezium**:

- Debezium runs on Kafka Connect and reads Screening's tables through PostgreSQL logical replication (`pgoutput`),
  with a dedicated replication role that can read only those two tables. It connects to PostgreSQL directly, because
  replication doesn't work through PgBouncer.
- Changes land on internal topics (`screening.cdc.*`). A CDC indexer in Screening's worker writes them to Elasticsearch
  with the **row id as the document id and the WAL position (LSN) as the external version**. A replayed or reordered
  change is refused by Elasticsearch, so an old version can never overwrite a newer one.
- A row is searchable about **one second** after its commit.

### Outbox or CDC?

Both stream changes to Kafka, so where does each belong? The rule in this system:

- **Integration events between services always go through the outbox.** They're a versioned public contract:
  "customer verified", not "a row in `customers` changed".
- **CDC is internal replication within one service.** Screening's CDC topics carry its own table rows to its own
  index. No other service reads them, so Screening can change its schema freely.

Using CDC as a public contract would expose every service's table layout to its consumers. That's the coupling
microservices are supposed to remove.

### Never "cleared" by accident

Eventual consistency has a sharp edge here. If a new sanctions entry isn't indexed yet, a customer with that name
could be cleared. So before screening a customer, the worker checks that the index has caught up with the table (row
count and version sum). If it's behind, or Elasticsearch is down, the message is retried and finally dead-lettered. A
late result or no result is acceptable. A wrong "cleared" isn't.

## Analytics in Go on ClickHouse

The last service answers business questions: how many customers were verified this week, how many transfers were
rejected and why, how long payouts take. It's written in Go and stores everything in ClickHouse.

Two choices are worth explaining.

**Events, not CDC.** Analytics consumes the same integration events every other service does. It never reads another
service's database, never decodes personal data (the payload types simply have no field for names or bank accounts),
and survives any service's schema change. The cost is that it can only count what the events carry, and that's the
right conversation to have when a new metric needs a new field.

**Count business ids, not events.** Facts are stored one row per event in `ReplacingMergeTree` tables keyed by event
id, so redeliveries collapse. But the same fact might arrive under a *new* event id. So the daily aggregates aren't
incremental materialized views, which fire on every insert and would double count. They're **refreshable views**,
recomputed from the facts every 30 seconds, counting distinct transfer, withdrawal, customer and payout ids. Durations
are kept as quantile states, so any date range merges exactly.

The integration test inserts the same batch twice, then again under new event ids, and checks that no number moves.

## How it's tested

- **Unit tests** for domain rules and handlers, **in-memory API tests** for every endpoint (including replays, `422`
  and `409`), and **Testcontainers** suites that run against real PostgreSQL, Kafka, Elasticsearch and ClickHouse.
- A **storyline end-to-end suite** runs the six cases against the full stack in CI: onboard, get flagged, top up,
  replay a top-up, transfer, get rejected, withdraw through the flaky bank.
- Each service has its own CI workflow, and the whole stack starts with one script and Docker Compose.

The two bugs in this article weren't found by those tests. They were found by asking, for each step, "what if the
process dies right here?" and then writing the test for the answer.

## Trade-offs I accepted

- **Latency for independence.** Asynchronous hops make a transfer take hundreds of milliseconds. A wallet can afford
  that; a trading system couldn't.
- **Eventual consistency.** Reads lag writes by a relay poll, a broker hop and a projection. The system is designed to
  never act on a stale read where money or a sanctions decision is involved.
- **At-least-once email.** A crash between sending an email and recording it sends it again. A duplicate email is
  better than a missing one, so that window stays.
- **Stuck payouts stay stuck.** Until the bank answers, the hold stays. Safe, but it needs an alert and a human.

## What's next

An alert on stuck payouts, an API gateway, live updates to the web and mobile clients over WebSockets, and a data
retention job for screened names.

## Try it

```bash
git clone https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices.git
cd aspdotnetcore-ddd-cleanarchitecture-microservices
cp devops/.env.example devops/.env      # then replace the CHANGE_ME values
./devops/scripts/up.sh all
```

Register as **Ivan Sanctioned** to watch the flagged path, or withdraw to a `FLAKY-` account and watch the retries in
Grafana.

The repository has the interactive versions of every diagram here, the event contract, the idempotency rules per
service and the architecture decision records. If it helps you design your next event-driven system, a ⭐ on
[GitHub](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices) helps others find it.
