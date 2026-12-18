# 1. Overview and the wallet story

## 1.1 What this system is

The Digital Wallet System is a small but complete digital wallet, built to show how real money systems are put
together: Domain-Driven Design (DDD), Clean Architecture, CQRS, event sourcing, and event-driven microservices that
survive retries, crashes and redeliveries. A customer signs up, passes KYC and sanctions screening, tops up a wallet,
sends money to another customer and withdraws to a bank that deliberately fails one call in five.

It is a **showcase, not a compliance product**. Every service is kept to one or two aggregates, a few endpoints and its
core cases. Risk scoring, case management, multiple currencies, fees, chargebacks and real payment partners are out of
scope. Everything described in this manual is built, tested and in CI unless it is explicitly marked as *not built* or
*planned*.

| Fact | Value |
|---|---|
| Platform | .NET 10 / ASP.NET Core 10 / C# 14 for most services; Go for Audit, Analytics, Realtime, the message sandbox and Chabi |
| Integration | Apache Kafka only: **no service calls another over HTTP** |
| Data | One PostgreSQL database per service (through PgBouncer), plus MongoDB, EventStoreDB, Elasticsearch, ClickHouse, MinIO and a Redis-protocol cache where a service needs them |
| Clients | Next.js web app (`clients/web`) and Flutter mobile app (`clients/mobile`) |
| Identity | [Chabi](https://github.com/rabbicse/chabi), a Go identity provider issuing RS512 JWTs that every API verifies locally |
| Run it | `devops/scripts/up.sh all` (Docker Compose, layered overlays) |
| Money | Integer minor units (poisha; 1 BDT = 100), currency `BDT` only, never floating point |
| Licence | GNU GPL v3.0 |

## 1.2 The services at a glance

| Service | Language | Status | Responsibility |
|---|---|---|---|
| **KYC** | C# | Complete, in CI | Customer registration and verification; the reference implementation of every pattern (CQRS, event store, outbox, jobs, cache, search, documents) |
| **Screening** (AML) | C# | Core cases, in CI | Screens customers against a fictional sanctions list (Elasticsearch candidates kept in sync by Debezium CDC, a domain rule decides) and transfers against three rules |
| **Wallet** | C# | Core cases, in CI | Wallets for verified customers: top-up, transfer and withdrawal sagas over a double-entry ledger |
| **Payout** | C# | Core cases, in CI | Pays withdrawals out through a fake bank that fails one call in five, asked over Kafka: work queue with leases, retries, an answer deadline, idempotent partner requests |
| **Partners** | C# | Core cases, in CI | The external partners, faked: a card gateway and a bank that Wallet and Payout reach only through Kafka (request and result topics), each idempotent per key in its own database. Worker only |
| **Notification** | C# | Core cases, in CI | Emails customers about their onboarding and money (to the message sandbox) |
| **Accounting** | C# | Core cases, in CI | General ledger built from the integration events: chart of accounts, balanced append-only journal, trial balance, reconciliation |
| **Audit** | Go | Complete, in CI | Append-only trail of every event's envelope (never the payload) in ClickHouse, with a read API |
| **Analytics** | Go | Complete, in CI | Business analytics from the integration events: facts and daily aggregates in ClickHouse, an API and a Grafana dashboard |
| **Realtime** | Go | In CI | Live updates over WebSocket: pushes each user the ids and statuses of their own KYC and wallet events |
| **Gateway** | C# | In CI | YARP reverse proxy: one entry point with prefix routes, correlation ids, rate limits, CORS, health checks, optional edge token check |
| **Identity** (Chabi) | Go | Compose overlay `identity` | Users, sessions, roles; issues RS512 JWTs |
| **Message sandbox** | Go | Dev tool, in CI | Fake SMTP and SMS provider with an inbox page and JSON API |
| **Web client** | TypeScript | In CI | Next.js (App Router, Tailwind); its server-side proxy reaches the APIs through the gateway |
| **Mobile client** | Dart | Android in CI | Flutter (Riverpod) with camera uploads, through the gateway; iOS built only on manual CI runs |

## 1.3 The six core cases

The whole product is six flows. All six run end to end through Compose, can be driven from the web or mobile client,
and are executed by the storyline end-to-end test suite in CI (chapter 9).

| # | Case | What happens | Services | Pattern |
|---|---|---|---|---|
| 1 | **Onboarding, cleared** | Register with KYC → Screening clears the name → KYC verifies → Wallet opens a wallet → "welcome" email | KYC, Screening, Wallet, Notification | Choreography; outbox + inbox at every hop |
| 2 | **Onboarding, flagged** | Register as *Ivan Sanctioned* → Screening flags the name → KYC rejects → "we could not verify you" email | KYC, Screening, Notification | Choreography, failure branch |
| 3 | **Top-up** | `202 Pending` → the fake card gateway (Partners) approves over Kafka → the wallet is credited once, however often the client retries | Wallet, Partners, Notification | Request/result over Kafka, `Idempotency-Key`, one local transaction per step |
| 4 | **P2P transfer** | The sender's money is held → Screening checks the transfer → both wallets and two ledger entries post together | Wallet, Screening, Notification | Orchestrated saga |
| 5 | **Transfer flagged** | Over 50,000 BDT, or a sanctioned party → the hold is released, the transfer is rejected | Wallet, Screening, Notification | Saga compensation |
| 6 | **Withdrawal** | Money held → Payout asks a bank (Partners, over Kafka) that fails one request in five → retried → captured, or released when it fails | Wallet, Payout, Partners, Notification | Saga with retries and compensation |

![System architecture of the digital wallet: services, databases, topics and the message sandbox](../wallet/diagrams/system-architecture.svg)

### 1.3.1 Cases 1 and 2: onboarding (choreography)

No service is in charge; each reacts to the event before it.

1. `POST /api/customers` on KYC stores a `Pending` customer and publishes `kyc.customer-created.v1`.
2. Screening matches the name against its sanctions list (a table seeded with fictional names, searched fuzzily on
   Elasticsearch, which Debezium keeps in step with PostgreSQL) and publishes `screening.customer-cleared.v1` or
   `screening.customer-flagged.v1` (reason code `sanctions-match`, never the matched personal data). It re-screens on
   `kyc.customer-updated.v1`, because changing details sends a customer back to `Pending`.
3. KYC.Worker consumes the result and calls `Verify` or `Reject` on the aggregate, publishing
   `kyc.customer-verified.v1` or `kyc.customer-rejected.v1`. The manual `verify` / `reject` endpoints remain for
   operators, demos and tests.
4. Wallet consumes `kyc.customer-verified.v1`, keeps a local copy of the verified customer and opens a wallet with a
   zero balance (`wallet.opened.v1`), owned by the event's `ownerId`. Only verified customers ever have a wallet.
5. Notification sends "welcome" on `wallet.opened.v1` (so a customer gets one email, not two) or "rejected" on
   `kyc.customer-rejected.v1`.

![Onboarding sequence: KYC, Screening, KYC.Worker, Wallet and Notification](../wallet/diagrams/onboarding-sequence.svg)

Out of scope: a verified customer who changes their details goes back to `Pending` and is screened again, but their
wallet stays open meanwhile.

### 1.3.2 Case 3: top-up (request and result over Kafka)

1. `POST /api/wallets/{id}/top-ups` with an `Idempotency-Key` header: one transaction stores a `Pending` top-up, the
   key with its `202` answer and `wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, keyed by the
   top-up id, which is the card gateway's idempotency key). The API answers `202` with
   `Location: /api/top-ups/{topUpId}`.
2. The fake card gateway in Partners approves (or, with a decline rate set, declines) and answers on
   `partners.card-charge-results`; a repeated request for the same top-up id gets the stored answer again.
3. Wallet.Worker, on `partners.card-charge-approved.v1`, credits the wallet, writes the ledger posting, marks the
   top-up `Completed` and publishes `wallet.topped-up.v1` in one transaction; on a decline it marks it `Declined` and
   publishes `wallet.top-up-declined.v1`. The client polls `GET /api/top-ups/{id}` or follows Realtime.

The same key again replays the first `202` and changes nothing; keys expire after 24 hours. A top-up is never failed
on a timer (the card may have been charged): one pending longer than 5 minutes raises the `TopUpsStuckPending` alert.

### 1.3.3 Cases 4 and 5: P2P transfer (orchestrated saga)

Wallet owns the process; the `Transfer` aggregate is the saga state, so it survives restarts.

1. `POST /api/transfers` (with `Idempotency-Key`): one transaction places a **hold** on the sender's wallet (available
   balance drops, balance does not), creates the `Transfer` in `Screening` and stages
   `wallet.transfer-screening-requested.v1`; the API answers `202 Accepted`. Not enough available funds: `409`,
   nothing stored.
2. Screening applies three rules, in order: amount above 50,000 BDT (`amount-over-limit`), recipient flagged at
   onboarding (`recipient-flagged`), sender flagged (`sender-flagged`). It publishes `screening.transfer-cleared.v1`
   or `screening.transfer-flagged.v1`. A transfer is screened once.
3. **Cleared**: one transaction captures the hold, debits the sender, credits the recipient, writes two ledger entries
   that sum to zero, marks the transfer `Completed` and publishes `wallet.transfer-completed.v1`.
4. **Flagged (compensation)**: one transaction releases the hold, marks the transfer `Rejected` and publishes
   `wallet.transfer-rejected.v1` with Screening's reason code.
5. **No answer**: a transfer still in `Screening` after `Sagas:TransferTimeout` (10 minutes) is rejected the same way
   by Wallet.Worker's timeout sweep, with reason `screening-timeout`; a late result is then ignored.

### 1.3.4 Case 6: withdrawal (saga with an unreliable partner)

1. `POST /api/withdrawals` (with `Idempotency-Key`) places a hold, creates the `Withdrawal` in `PayoutPending` and
   publishes `wallet.payout-requested.v1` to `payout.requests`; `202 Accepted`.
2. Payout stores a `Payout` keyed by the withdrawal id (a duplicate request is ignored) and, for each attempt,
   publishes `payout.bank-payment-requested.v1` to `partners.bank-payment-requests` with the payout id as the bank's
   idempotency key; the fake bank in Partners answers on `partners.bank-payment-results`. A 503 is retried with
   exponential backoff and jitter (5 attempts by default); a decline is not retried; no answer within `BankTimeout`
   is an *unknown* outcome and is asked again with the same key, never failed.
3. It publishes `payout.succeeded.v1` or `payout.failed.v1`.
4. Wallet captures the hold (`Completed`) or releases it (`Failed`, the compensating action); Notification tells the
   customer.

Demo beneficiary references: `OK-…` is paid at once, `FAIL-…` is always declined (hold released), `FLAKY-…` fails
twice and is paid on the third attempt. Anything else fails at the configured `FailureRate` (0.2).

## 1.4 Demo data

| What | Value |
|---|---|
| Fictional sanctions list | *Ivan Sanctioned*, *Olga Embargo*, *Boris Blacklist*, *Mallory Watchlist*, *Victor Frozen-Assets* (alias *Viktor Frozenassets*) |
| A name that clears | Any other, for example *Rahim Uddin*; near misses such as *Ivana Sanctioned* or *Malory Watchlst* also clear |
| Transfer limit | 5,000,000 minor units (50,000 BDT); exactly 50,000 BDT is cleared, anything above is flagged |
| Top-up limit | 1 to 100,000,000 minor units (1,000,000 BDT) per top-up |
| Bank references | `OK-…`, `FAIL-…`, `FLAKY-…` (case-insensitive prefixes) |
| Customer email address | `customer-{customerId}@wallet.example` (synthetic, derived from the id; RFC 2606 example domain) |

## 1.5 Delivery guarantees in one table

| Step | Guarantee | On failure |
|---|---|---|
| Command → write DB | ACID, one transaction with the outbox | The request fails; nothing is announced |
| Outbox → Kafka | At least once, ordered per aggregate (key = aggregate id) | Retried with backoff; a broker outage only delays events |
| Kafka → consumer | At least once; inbox + business-state checks make the effect exactly once | Retried, then dead-lettered to `<service>.dlq`; the partition moves on |
| Partner call (card, bank, SMTP) | Fixed key, attempt committed first | Unknown outcomes are asked again, never compensated blindly |
| Cross-service flow | Eventually consistent; saga state lives in the orchestrator's database | Compensation (release the hold), never a distributed transaction |

## 1.6 How to read this manual

| If you want to | Read |
|---|---|
| Understand the design | Chapters 2 (architecture), 3 (services) and 4 (event contract) |
| Run it and walk the story | Chapter 5 (getting started) and 6 (clients) |
| Secure, observe and operate it | Chapters 7 (security), 8 (observability) and 11 (operations) |
| Test it and ship it | Chapters 9 (testing) and 10 (CI/CD) |
| Change it | Chapter 12 (extending) and the appendices |

The manual is distilled from the repository's own documentation (root `README.md`, `docs/`, `devops/README.md`, each
service's README and `docs/` folder). When the two disagree, the code and the service READMEs win; the appendix lists
the source documents.
