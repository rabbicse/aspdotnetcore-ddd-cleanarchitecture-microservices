# 01 Software requirements specification

## 1. Introduction

### 1.1 Purpose

This document states what the Digital Wallet System does and the qualities it must have. It is written from the
built system: every requirement below is implemented unless it is marked *not built*. Requirement ids are stable so
the [test plan](08-test-plan.md) and the design documents can refer to them.

### 1.2 Scope

The system is a showcase of Domain-Driven Design, Clean Architecture, CQRS, event sourcing and event-driven
microservices on .NET 10 and Go, built around one small product: a **digital wallet**. A customer signs up, passes KYC
and sanctions screening, tops up a wallet, sends money to another customer and withdraws to a bank account. It is not
a compliance product. Every service is kept to one or two aggregates, a few endpoints and the six core cases
([docs/wallet/README.md](../wallet/README.md)).

**In scope:** customer registration and verification (KYC), sanctions screening of customers and transfers, wallets
with top-up, peer-to-peer transfer and withdrawal, payouts through a fake bank (a top-up through a fake card gateway; both in the Partners service, reached over Kafka), email notifications, a general ledger,
an audit trail of every event, business analytics, live updates over WebSocket, an API gateway, and two clients (web
and mobile).

**Out of scope** (from [docs/wallet/README.md](../wallet/README.md)):

- Risk scoring and case management.
- Multiple currencies (only `BDT`), fees and chargebacks.
- Real payment partners: the card gateway, the bank and the SMTP target are fakes.
- Freezing a verified customer's wallet while they are screened again after changing their details (the wallet stays
  open).
- Identity management inside this repository: users, passwords and roles belong to Chabi, an external identity
  provider.

**Known gaps** (planned, not built): a
payout the bank never answers definitively has no manual review state; Prometheus alerts are not routed (no
Alertmanager); there is no k6 scenario for transfers; the Audit API has no authentication.

### 1.3 Definitions

| Term | Meaning |
|---|---|
| Customer | A person registered with KYC; also the end user of the clients |
| Operator | A user whose token carries operator permissions (Chabi role `operator`) |
| Owner | The Chabi user (`sub` claim) who registered a customer; owns the customer and its wallet |
| Minor units | Integer poisha; 1 BDT = 100 minor units. All amounts are integers |
| Hold | A reservation of wallet funds: lowers the available balance, not the balance |
| Saga | A multi-step business process across services, with compensation instead of a distributed transaction |
| Outbox / inbox | Tables that make publishing and consuming events atomic with the database change ([manual 2.6](../manual/02-architecture.md#26-transactional-outbox-and-idempotent-inbox)) |
| DLQ | Dead-letter topic `<service>.dlq` that receives a message after its last failed attempt |

### 1.4 References

[Event contract](../events.md), [Idempotency](../idempotency.md), [Identity](../identity.md),
[Manual](../manual/README.md), [KYC architecture](../../microservices/KYC/docs/architecture.md),
[KYC API](../../microservices/KYC/docs/api.md), [Wallet API](../../microservices/Wallet/docs/api.md), the service
READMEs, and [KYC ADRs](../../microservices/KYC/docs/adr/).

## 2. Overall description

### 2.1 Product perspective

Twelve deployable parts: seven .NET services (KYC, Screening, Wallet, Payout, Partners, Notification, Accounting),
the YARP gateway, three Go services (Audit, Analytics, Realtime) and the Go message sandbox (a development tool).
Services integrate only through Kafka, the simulated partners (Partners) included; clients call the service APIs over
HTTP through the gateway. Chabi issues the tokens the APIs verify. The
[high-level design](02-high-level-design.md) describes the structure.

### 2.2 Actors

| Actor | Kind | Description | Identified by |
|---|---|---|---|
| Customer | Human | Registers, uploads documents, owns one customer record and one wallet, tops up, transfers, withdraws, reads their own notifications | Chabi access token of application `wallet-app` without operator permissions; access decided by ownership (`sub`) |
| KYC reviewer | Human (operator) | Lists and searches customers, verifies, rejects, deletes | Permissions `kyc:read`, `kyc:review` |
| Wallet operator | Human (operator) | Reads any wallet, ledger, transfer or withdrawal; moves money on any wallet | `wallet:read`, `wallet:operate` |
| Compliance officer | Human (operator) | Reads screening checks, manages the sanctions list | `screening:read`, `screening:admin` (`screening:review` no longer granted: no endpoint used it) |
| Payments operator | Human (operator) | Reads payouts | `payout:read` |
| Accountant | Human (operator) | Reads the ledger, balances, trial balance, reconciliation; reverses entries | `accounting:read`, `accounting:adjust` |
| Analyst | Human (operator) | Reads business analytics, live event stream | `analytics:read`, `realtime:read` |
| Chabi | External system | Identity provider: users, sessions, roles; issues RS512 JWTs and publishes its JWKS | Overlay `identity` |
| Fake card gateway | External (simulated) | Approves every top-up (unless a decline rate is set); in the Partners service, reached only over Kafka (`partners.card-charge-requests/-results`), durable idempotency in `fake_card.charges` | Top-up id as idempotency key |
| Fake bank | External (simulated) | Pays withdrawals; fails about 1 request in 5 (declines, 503s, lost answers); in the Partners service, reached only over Kafka (`partners.bank-payment-requests/-results`), durable idempotency in `fake_bank.payments` | Payout id as idempotency key |
| SMTP server | External (simulated) | Receives emails; the message sandbox in compose | SMTP |
| Operator tooling | Human | Grafana, Jaeger, Kafka console for dead letters | Compose overlay `observability` |

The `operator` role created by `identity-init` carries every operator permission listed above.

### 2.3 Operating environment

- .NET 10 / ASP.NET Core 10 services and Go services, each shipped as a Docker image.
- PostgreSQL (one database per service, through PgBouncer in transaction mode), Kafka 3.9 (KRaft), EventStoreDB,
  MongoDB, Elasticsearch 8.15, ClickHouse 25.8, MinIO, DistCache or Redis, optional SQL Server 2022 for KYC.
- Docker Compose with layered overlays (`devops/compose`, `devops/scripts/up.sh` or `up.ps1`) as the reference
  deployment for development and CI.
- Clients: a Next.js web app and a Flutter app (Android in CI; iOS built on manual dispatch only).

### 2.4 Constraints

| Id | Constraint |
|---|---|
| C-01 | Services integrate only through Kafka; no service calls another over HTTP. |
| C-02 | Each service owns its own PostgreSQL database and role; no service reads another's database. |
| C-03 | Every published event leaves through a transactional outbox; every consumed event passes an idempotent inbox (Realtime, which changes no business state, excepted). |
| C-04 | Postgres is reached through PgBouncer in transaction mode: no session state on the write side, no `EnableRetryOnFailure`; session features (`LISTEN/NOTIFY`, logical replication) connect directly. |
| C-05 | The mediator is Mehedi.Mediator; MediatR and Hangfire must not be added. Shared kernels and the event bus come from the `Mehedi.*` NuGet packages. |
| C-06 | Package versions live only in each service's `Directory.Packages.props`; OpenTelemetry packages stay on 1.20.x. |
| C-07 | Secrets come from `devops/.env`, user secrets or environment variables, never from `appsettings*.json`. |
| C-08 | Money is integer minor units in one currency, `BDT`. |
| C-09 | Licence: GNU GPL v3.0. |

### 2.5 Assumptions and dependencies

- Partners are simulated (the Partners service); their behaviour (always-approve card, 20 % failing bank) is part of the specification.
- The compose stack runs one Kafka broker with replication factor 1; production-grade replication is assumed, not
  provided.
- Authentication is off in the `Development`, `Docker` and `Testing` environments; the `identity` overlay turns it on.
  E2E and load tests run without it.
- Chabi is built from its repository at a pinned ref; its `client_id` is generated on first start.
- Clients poll, or listen to Realtime, for the results of asynchronous work.

## 3. Use cases

The six core cases are the product. All run end to end through compose (`up.sh all`), can be driven from either
client and are executed by [`tests/Storyline.EndToEndTests`](../../tests/Storyline.EndToEndTests/README.md).

### UC-01 Onboarding, cleared

| | |
|---|---|
| Actor | Customer |
| Services | KYC, Screening, Wallet, Notification |
| Precondition | Signed in (with auth on); no live customer for this user |
| Postcondition | Customer `Verified`; a zero-balance wallet owned by the user; one "welcome" email |
| Pattern | Choreography; outbox and inbox at every hop |

Main flow:

1. The customer submits name, date of birth and optional address (`POST /api/customers`).
2. KYC stores a `Pending` customer owned by the token's `sub`, answers `201` with `Location`, and publishes
   `kyc.customer-created.v1` (ids, status, name).
3. Screening normalises the name, matches it against the sanctions list and records one check for this details
   version; no match, so it publishes `screening.customer-cleared.v1`.
4. KYC.Worker applies the result: `Verify`; KYC publishes `kyc.customer-verified.v1` with the `ownerId`.
5. Wallet.Worker stores the verified customer, opens a wallet with zero balance owned by `ownerId` and publishes
   `wallet.opened.v1`.
6. Notification sends the `Welcome` email to `customer-{customerId}@wallet.example`.
7. The client polls `GET /api/customers/me` and `GET /api/wallets/me` (or receives Realtime pushes) until the wallet
   appears.

Alternate flows:

- 1a. Invalid input (missing name part, name over 100 characters, birth date outside 1900-01-01..today): `400`
  problem details; nothing stored.
- 1b. The user already has a live customer: `409`.
- 1c. Registration through `POST /api/customers/async`: `202` with a job id; a job worker registers the customer;
  `GET /api/jobs/{id}` reports `Queued`, `Running`, `Succeeded` (with `customerId`) or `Failed`.
- 1d. Same `Idempotency-Key` and body repeated: the first answer is replayed with `Idempotency-Replayed: true`;
  different body: `422`; first request still running: `409`.
- 3a. The sanctions index is behind the table or Elasticsearch is down: Screening does not decide; the message is
  retried and finally dead-lettered to `screening.dlq`. A customer is never cleared by mistake.
- 4a. The result is stale (its `occurred-on` is before the customer's last details change) or the customer is no
  longer pending: acknowledged without change.
- 4b. The customer changes their details later (`PUT /api/customers/{id}`): status returns to `Pending`,
  `kyc.customer-updated.v1` is published and Screening screens again. The wallet stays open.
- 4c. An operator verifies manually (`POST /api/customers/{id}/verify`, `kyc:review`); the flow continues at step 5.

### UC-02 Onboarding, flagged

| | |
|---|---|
| Actor | Customer |
| Services | KYC, Screening, Notification |
| Postcondition | Customer `Rejected`; no wallet; one "rejected" email |
| Pattern | Choreography, failure branch |

Main flow:

1. As UC-01 steps 1-2, with a name on the fictional sanctions list (for example *Ivan Sanctioned*).
2. Screening finds a match (`SanctionsMatchRule`: every listed word present, one typo allowed in words of six or more
   letters, score at least 0.9) and publishes `screening.customer-flagged.v1` with reason code `sanctions-match`,
   never the matched data.
3. KYC.Worker calls `Reject("Failed sanctions screening")`; KYC publishes `kyc.customer-rejected.v1` (no reason in
   the event).
4. Notification sends the `KycRejected` email.

Alternate flows:

- 2a. A near miss (*Ivana Sanctioned*, *Malory Watchlst*) clears: continue as UC-01.
- 3a. An operator rejects manually (`POST /api/customers/{id}/reject`, `kyc:review`); continue at step 4.

### UC-03 Top-up

| | |
|---|---|
| Actor | Customer (owner) or wallet operator (`wallet:operate`) |
| Services | Wallet, Partners, Notification |
| Precondition | The wallet exists |
| Postcondition | Wallet credited once (top-up `Completed`) or nothing credited (`Declined`); ledger posting; `ToppedUp` email |
| Pattern | Request/result over Kafka with the partner; `Idempotency-Key`; one local transaction per step |

Main flow:

1. The client sends `POST /api/wallets/{walletId}/top-ups` with `{ "amount" }` and a required `Idempotency-Key`.
2. Wallet checks ownership, then, in one transaction, stores a `Pending` top-up, the key with its `202` answer and
   `wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, key and idempotency key: the top-up id).
   The API answers `202` with `Location: /api/top-ups/{topUpId}`.
3. Partners' fake card gateway approves and publishes `partners.card-charge-approved.v1` on
   `partners.card-charge-results`.
4. Wallet.Worker, in one transaction, credits the wallet, writes the ledger posting, marks the top-up `Completed` and
   stages `wallet.topped-up.v1`.
5. Notification sends `ToppedUp`; Accounting posts `card-clearing` to `customer-wallets`.
6. The client polls `GET /api/top-ups/{id}` (or receives a Realtime push).

Alternate flows:

- 1a. Amount outside 1..100,000,000 minor units, or no key: `400`.
- 1b. Same key and body: replay of the original `202`; different body: `422`; a racing request with the same key: `409`.
- 2a. Caller is neither owner nor `wallet:operate`: `403`; unknown wallet: `404`.
- 3a. The gateway declines (`partners.card-charge-declined.v1`): the top-up is marked `Declined` and
  `wallet.top-up-declined.v1` is published; nothing is credited (no email).
- 3b. A repeated request for the same top-up id: Partners re-sends its stored answer under the same event id; a
  finished top-up ignores any later answer.
- 3c. No answer: the top-up stays `Pending` (never failed on a timer); after 5 minutes the `TopUpsStuckPending` alert
  fires.

### UC-04 Peer-to-peer transfer

| | |
|---|---|
| Actor | Customer (sender's owner) or wallet operator |
| Services | Wallet, Screening, Notification |
| Postcondition | Sender debited, recipient credited, two ledger entries summing to zero; transfer `Completed`; emails to both |
| Pattern | Orchestrated saga (Wallet owns it; `Transfer` is the saga state) |

Main flow:

1. The client looks up the recipient's wallet (`GET /api/wallets?customerId=`, summary only for non-owners) and sends
   `POST /api/transfers` with `fromWalletId`, `toWalletId`, `amount` and an `Idempotency-Key`.
2. One transaction places a hold on the sender's wallet, creates the `Transfer` in `Screening` and stages
   `wallet.transfer-screening-requested.v1` on `screening.requests`. The API answers `202` with the transfer id.
3. Screening applies the rules in order (amount above 5,000,000 minor units, recipient flagged, sender flagged); none
   applies, so it publishes `screening.transfer-cleared.v1`.
4. One transaction captures the hold, debits the sender, credits the recipient, writes both ledger entries, marks the
   transfer `Completed` and publishes `wallet.transfer-completed.v1`.
5. Notification sends `TransferSent` and `TransferReceived`; Accounting posts the hold and the completion.
6. The client polls `GET /api/transfers/{id}` (or receives a Realtime push).

Alternate flows:

- 1a. Same wallet on both sides, non-positive amount: `400`. Not enough available balance: `409`, nothing stored.
- 3a. A repeated screening request for the same transfer: Screening re-sends the stored result under the same event id.
- 4a. A result arrives for a transfer that is already finished: ignored; a contradicting result is logged.

### UC-05 Transfer flagged (compensation)

| | |
|---|---|
| Services | Wallet, Screening, Notification |
| Postcondition | Hold released; transfer `Rejected` with a reason; `TransferRejected` email to the sender |

Main flow:

1. As UC-04 steps 1-2.
2. Screening flags the transfer: `amount-over-limit` (above 50,000 BDT; exactly 50,000 BDT clears),
   `recipient-flagged` or `sender-flagged`, and publishes `screening.transfer-flagged.v1`.
3. One transaction releases the hold, marks the transfer `Rejected` and publishes `wallet.transfer-rejected.v1`
   with the reason code.
4. Notification sends `TransferRejected`; Accounting posts the release.

Alternate flow:

- 2a. Screening does not answer within `Sagas:TransferTimeout` (10 minutes): Wallet.Worker's timeout sweep
  (`ExpireTransferCommand`) releases the hold and rejects the transfer with `screening-timeout`; a late result is
  ignored.

### UC-06 Withdrawal

| | |
|---|---|
| Actor | Customer (owner) or wallet operator |
| Services | Wallet, Payout, Partners, Notification |
| Postcondition | Hold captured (`Completed`) or released (`Failed`); email; ledger entries |
| Pattern | Orchestrated saga with an unreliable partner; retry with backoff; compensation |

Main flow:

1. The client sends `POST /api/withdrawals` with `walletId`, `amount`, `bankAccountRef` (1-64 characters, opaque,
   never logged) and an `Idempotency-Key`.
2. One transaction places a hold, creates the `Withdrawal` in `PayoutPending` and stages `wallet.payout-requested.v1`
   on `payout.requests`. `202`.
3. Payout.Worker stores one `Payout` per withdrawal id; its processor claims it (`SKIP LOCKED` with a lease) and, in
   one transaction, records the attempt and stages `payout.bank-payment-requested.v1` on
   `partners.bank-payment-requests` with the payout id as the bank's idempotency key.
4. Partners' fake bank accepts (`partners.bank-payment-accepted.v1` on `partners.bank-payment-results`); Payout marks
   the payout `Succeeded` and publishes `payout.succeeded.v1`.
5. Wallet captures the hold, marks the withdrawal `Completed` and publishes `wallet.withdrawal-completed.v1`.
6. Notification sends `WithdrawalCompleted`; Accounting posts the hold, the completion and the settlement.

Alternate flows:

- 3a. Transient failure (`partners.bank-payment-unavailable.v1`, a 503): retried with exponential backoff and jitter, up to 5 attempts; exhausted:
  `payout.failed.v1` (`attempts-exhausted`).
- 3b. Decline: not retried; `payout.failed.v1` (`bank-declined`).
- 3d. A request Payout cannot carry out (amount, currency, wallet id or beneficiary reference invalid): failed at once,
  `payout.failed.v1` (`invalid-request`, 0 attempts), never dead-lettered, so the withdrawal saga releases the hold.
- 3c. No answer within `BankTimeout` (30 s; the fake bank sometimes pays and sends nothing): unknown outcome; asked
  again with the same key, never failed. A payout pending longer
  than 15 minutes raises the `PayoutsStuckPending` alert.
- 3d. A duplicate request for the same withdrawal: ignored.
- 4a. On `payout.failed.v1`, Wallet releases the hold, marks the withdrawal `Failed` and publishes
  `wallet.withdrawal-failed.v1`; Notification sends `WithdrawalFailed`.
- Demo references: `OK-…` paid at once, `FAIL-…` always declined, `FLAKY-…` fails twice then pays; other references
  fail at the configured `FailureRate` (0.2).

### Supporting use cases

| Id | Use case | Actor | Requirements |
|---|---|---|---|
| UC-07 | Review customers: list, search, verify, reject, delete | KYC reviewer | FR-KYC-05, -06, -09, -10 |
| UC-08 | Upload and download identity documents | Customer | FR-KYC-08 |
| UC-09 | Manage the sanctions list | Compliance officer | FR-SCR-06 |
| UC-10 | Inspect payouts | Payments operator | FR-PAY-05 |
| UC-11 | Read the general ledger, reconcile, reverse an entry | Accountant | FR-ACC-03 to FR-ACC-05 |
| UC-12 | Read the audit trail of a customer or wallet | Operator | FR-AUD-02 |
| UC-13 | Read business analytics | Analyst | FR-ANA-03 |
| UC-14 | Receive live updates | Customer, analyst | FR-RT-01 to FR-RT-03 |

## 4. Functional requirements

"Operator" means a caller with the named permission. With auth off every caller has full access.

### 4.1 KYC

| Id | Requirement |
|---|---|
| FR-KYC-01 | `POST /api/customers` registers a customer: `firstName`, `lastName` (required, at most 100 characters), `dob` (1900-01-01..today), optional `customerAddress` parts (at most 200 characters each). It answers `201` with `Location` and `{ "id" }`; status `Pending`; owner = the token's `sub`. |
| FR-KYC-02 | A user has at most one live customer; a second registration is `409` (enforced by the reservation stream `customerowner-{ownerId}`). |
| FR-KYC-03 | `POST /api/customers/async` queues a `CreateCustomerJob` (`202`, `Location: /api/jobs/{id}`); `GET /api/jobs/{id}` returns the job state to its owner or an operator. Delivery is at least once and a rerun returns the same customer. |
| FR-KYC-04 | `GET /api/customers/me` returns the caller's customer; `GET /api/customers/{id}` returns status, owner and documents to the owner or an operator (`403` otherwise, `404` when unknown). |
| FR-KYC-05 | `PUT /api/customers/{id}` updates details (`204`); a decided customer returns to `Pending`; unchanged details raise no event. |
| FR-KYC-06 | `POST /api/customers/{id}/verify`, `/reject` (`{ "reason" }`) and `DELETE /api/customers/{id}` (soft delete) require `kyc:review`. Transitions are idempotent by state; a different decision on a decided customer is `409`. |
| FR-KYC-07 | KYC.Worker (group `kyc-screening`) applies `screening.customer-cleared.v1` as `Verify` and `screening.customer-flagged.v1` as `Reject`; results for unknown, deleted, non-pending customers and stale results are acknowledged without change. |
| FR-KYC-08 | Documents (`IdentityDocument`, `Selfie`, `ProofOfAddress`; JPEG, PNG, PDF; 1 byte to 10 MiB; at most 20 per customer) move between client and object storage by presigned URLs (upload 15 minutes, download 5 minutes). `complete` checks the stored size and type and publishes `kyc.customer-document-uploaded.v1`. Without storage configured the endpoints answer `503`. |
| FR-KYC-09 | `GET /api/customers?page=&pageSize=` (`kyc:read`) pages the read model; `pageSize` 1..100, default 20. |
| FR-KYC-10 | `GET /api/customers/search` (`kyc:read`) searches Elasticsearch by text and status; `503` when it is unreachable. |
| FR-KYC-11 | `GET /api/analytics/funnel`, `/verification-time`, `/daily`, `/by-country`, `/by-age-band` (`kyc:read`) answer from ClickHouse database `kyc`; `503` unless `Analytics:Enabled`. |
| FR-KYC-12 | Every state change is appended to the stream `customer-{id}` in EventStoreDB and published to `kyc.customers` as `kyc.customer-created/updated/verified/rejected/deleted/document-uploaded.v1`, keyed by customer id. |
| FR-KYC-13 | KYC.Worker (group `kyc-projections`) rebuilds the customer's current state from its stream and updates MongoDB, Elasticsearch and ClickHouse, then invalidates the cache. |

### 4.2 Screening

| Id | Requirement |
|---|---|
| FR-SCR-01 | On `kyc.customer-created.v1` and `kyc.customer-updated.v1`, Screening records one check per customer details version (keyed by the event's `occurred-on`) and publishes `screening.customer-cleared.v1` or `screening.customer-flagged.v1` (`sanctions-match`) on `screening.results`, keyed by customer id, with `event-id` = `screeningId`. |
| FR-SCR-02 | A name matches an active entry or alias when every word of the listed name appears among the customer's normalised words, words of six or more letters may differ by one typo, shorter words must be exact, and the score is at least 0.9. Elasticsearch supplies up to 25 candidates; the domain rule decides. |
| FR-SCR-03 | On `wallet.transfer-screening-requested.v1`, Screening flags a transfer for `amount-over-limit` (amount above 5,000,000 minor units), `recipient-flagged` or `sender-flagged`, in that order, else clears it. A transfer is screened once; a repeated request re-sends the stored result. |
| FR-SCR-04 | Customer screening does not decide while the sanctions index is behind the table or Elasticsearch is down; it throws so the consumer retries (10 attempts), then dead-letters. |
| FR-SCR-05 | `GET /api/screenings?customerId=` or `?transferId=`, `GET /api/screenings/{id}` and `GET /api/screenings/search` (`screening:read`) return checks without the name. |
| FR-SCR-06 | `/api/sanctions` (`screening:admin`) lists, reads, searches, creates (`POST`, `Idempotency-Key` required), updates and soft-deletes sanctions entries. |
| FR-SCR-07 | The normalised name is erased (`NULL`) 30 days after the check (`ScreenedNamePurgeService`), and at once on `kyc.customer-deleted.v1` (`ForgetCustomerNameCommand`, behind the inbox). |
| FR-SCR-08 | Debezium streams `sanctions_entries` and `screening_checks` to internal `screening.cdc.*` topics; Screening.Worker indexes them with the LSN as external version, so stale changes are refused. |

### 4.3 Wallet

| Id | Requirement |
|---|---|
| FR-WAL-01 | On `kyc.customer-verified.v1`, Wallet stores the verified customer and opens one wallet per customer (unique `customer_id`) with zero balance, owned by the event's `ownerId`, and publishes `wallet.opened.v1`. There is no endpoint to open a wallet. |
| FR-WAL-02 | `GET /api/wallets/me`, `GET /api/wallets/{walletId}` and `GET /api/wallets/{walletId}/ledger?limit=` (1..500, default 50, newest first) return the wallet and its signed ledger to the owner or `wallet:read`. |
| FR-WAL-03 | `GET /api/wallets?customerId=` returns the full wallet to the owner or an operator and only `{walletId, customerId, currency}` to any other signed-in caller. |
| FR-WAL-04 | `POST /api/wallets/{walletId}/top-ups` (1..100,000,000 minor units) stores a `Pending` top-up, the idempotency key and `wallet.card-charge-requested.v1` in one transaction and answers `202`; on `partners.card-charge-approved.v1` Wallet.Worker credits the wallet with the ledger posting and `wallet.topped-up.v1`, on `-declined.v1` it marks the top-up `Declined` (`wallet.top-up-declined.v1`). `GET /api/top-ups/{id}` returns `Pending`, `Completed` or `Declined` (UC-03). |
| FR-WAL-05 | `POST /api/transfers` places a hold on the sender and requests screening (`202`, status `Screening`); `409` when the available balance is insufficient. `GET /api/transfers/{id}` returns `Screening`, `Completed` or `Rejected` with `rejectionReason`. |
| FR-WAL-06 | On `screening.transfer-cleared.v1` the transfer is posted to both wallets (`wallet.transfer-completed.v1`); on `screening.transfer-flagged.v1` the hold is released (`wallet.transfer-rejected.v1`). A transfer still in `Screening` after `Sagas:TransferTimeout` (10 min) is rejected with `screening-timeout` and its hold released. A finished transfer ignores later results. |
| FR-WAL-07 | `POST /api/withdrawals` places a hold and requests a payout (`202`, status `PayoutPending`). `GET /api/withdrawals/{id}` returns `PayoutPending`, `Completed` or `Failed` with `failureReason`. |
| FR-WAL-08 | On `payout.succeeded.v1` the hold is captured (`wallet.withdrawal-completed.v1`); on `payout.failed.v1` it is released (`wallet.withdrawal-failed.v1`). |
| FR-WAL-09 | Every posting writes ledger entries that sum to zero; the ledger is append only and `(posting_id, wallet_id)` is unique. |
| FR-WAL-10 | Money movements require the owner or `wallet:operate`; reads require the owner or `wallet:read`; otherwise `403`. Ownership is checked before an idempotency replay. |
| FR-WAL-11 | `Idempotency-Key` is required on the three `POST`s, scoped `top-up:{walletId}`, `transfer:{fromWalletId}` and `withdrawal:{walletId}`; keys expire after 24 hours and are deleted by `IdempotencyKeyCleanupService`. |
| FR-WAL-12 | Top-ups and withdrawals are never ended on a timer; Wallet.Worker reports pending and stuck counts, and the alerts `TopUpsStuckPending` (5 min) and `WithdrawalsStuckPending` (30 min) fire. |

### 4.4 Payout and Partners

| Id | Requirement |
|---|---|
| FR-PAY-01 | On `wallet.payout-requested.v1`, Payout stores one `Payout` per withdrawal id (`Pending`); a duplicate request is ignored. Malformed requests (non-positive amount, other currency, empty or over-long `beneficiaryRef`) are dead-lettered. |
| FR-PAY-02 | The processor claims due payouts with `FOR UPDATE SKIP LOCKED` and a lease and, in one transaction, saves the attempt (`outcome_unknown = true`, `answer_due_at`) and stages `payout.bank-payment-requested.v1` on `partners.bank-payment-requests` with the payout id as idempotency key; it waits `BankTimeout` (30 s) for the answer on `partners.bank-payment-results`. |
| FR-PAY-03 | Transient failures are retried after `min(MaxDelay, BaseDelay · 2^(n-1))` times a jitter factor, up to `MaxAttempts` (5); a decline is final; no answer by the deadline is an unknown outcome, asked again with the same key, and never fails the payout. |
| FR-PAY-04 | Payout publishes `payout.succeeded.v1` or `payout.failed.v1` (`bank-declined`, `attempts-exhausted`, `invalid-request`) on `payout.results`, keyed by withdrawal id, with event ids derived from the payout id. |
| FR-PAY-05 | `GET /api/payouts/{payoutId}` and `GET /api/payouts?withdrawalId=` (`payout:read`) return the payout with a masked `beneficiaryRef`. |
| FR-PAY-06 | Payout.Worker reports `payout.pending.*` gauges; the Prometheus alert `PayoutsStuckPending` fires when a payout is pending longer than `StuckAfter` (15 minutes). |
| FR-PAR-01 | Partners (worker only, database `partners`) consumes `partners.card-charge-requests` and `partners.bank-payment-requests` (group `partners`, behind the inbox, dead letters `partners.dlq`) and answers on `partners.card-charge-results` and `partners.bank-payment-results` through its outbox. |
| FR-PAR-02 | The card gateway decides once per top-up id (`fake_card.charges`) and re-sends the stored answer for a repeated id under the same event id; another amount or currency for a known id is declined `idempotency-key-mismatch`. |
| FR-PAR-03 | The bank stores the first definitive answer per payout id (`fake_bank.payments`) and re-sends it for every later attempt; `FAIL-`, `FLAKY-`, `OK-` prefixes force an outcome, anything else fails at `FailureRate` (declines, 503s, lost answers). The beneficiary reference is never stored or logged. |

### 4.5 Notification

| Id | Requirement |
|---|---|
| FR-NOT-01 | Notification sends `Welcome` (`wallet.opened.v1`), `KycRejected` (`kyc.customer-rejected.v1`), `ToppedUp`, `TransferSent` and `TransferReceived`, `TransferRejected`, `WithdrawalCompleted`, `WithdrawalFailed` from the corresponding events. |
| FR-NOT-02 | Emails go over SMTP to `customer-{customerId}@wallet.example`, with plain-text and HTML bodies; the service receives no name or address. |
| FR-NOT-03 | Each email is recorded under a business key (template + wallet, top-up, transfer or withdrawal id) committed outside the inbox transaction; a sent email is never re-sent, even under a new event id. `Sending` is committed before the SMTP call; a crash in between re-sends with the same `Message-ID`. |
| FR-NOT-04 | A failed send is retried with backoff (2 s doubling, 5 attempts), then dead-lettered to `notification.dlq`. Notification has no HTTP API. |

### 4.6 Accounting

| Id | Requirement |
|---|---|
| FR-ACC-01 | Accounting posts one balanced journal entry per `(kind, source id)` with a stable id from the money events of `wallet.events`, `screening.requests`, `payout.requests` and `payout.results`, following the posting rules in [manual 3.7](../manual/03-services.md#37-accounting). Any arrival order posts the same ledger. |
| FR-ACC-02 | The database enforces debits = credits per entry (deferred trigger) and an append-only journal (update, delete and truncate triggers). Corrections are reversals. |
| FR-ACC-03 | `GET /api/accounts`, `/api/accounts/{code}/balance`, `/api/balances`, `/api/trial-balance` (all with `asOf`), `/api/journal-entries` (filters, `pageSize` at most 200) and `/api/journal-entries/{id}` require `accounting:read`. |
| FR-ACC-04 | `POST /api/journal-entries/{id}/reversal` (`accounting:adjust`) creates a reversal (`201`) or returns the existing one (`200`). |
| FR-ACC-05 | `GET /api/reconciliation` reports the trial balance, wallet mismatches, payout clearing, unsettled payouts, contradictions and open holds, with `clean`. |

### 4.7 Gateway

| Id | Requirement |
|---|---|
| FR-GW-01 | The gateway routes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting` and `/realtime` (WebSockets) to the services, strips the prefix and rewrites `Location` back. A missing service is `502` with a problem body, a timeout `504`, an unmatched path `404`. |
| FR-GW-02 | It keeps a valid `X-Correlation-Id` or sets it from the trace id, forwards W3C trace context and returns the correlation id. |
| FR-GW-03 | It limits requests with a token bucket per verified `sub` or client address (`429` with `Retry-After`) and rejects bodies over `Limits:MaxRequestBodySize` (`413`). |
| FR-GW-04 | It allows the configured CORS origins and exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`. |
| FR-GW-05 | `/health/ready` reflects YARP's active health checks of the required clusters. |
| FR-GW-06 | With `Auth:Enabled` it verifies Chabi tokens at the edge; `/realtime` and `/health/*` stay anonymous; `Authorization` and `Idempotency-*` headers are forwarded unchanged. |

### 4.8 Audit

| Id | Requirement |
|---|---|
| FR-AUD-01 | Audit records one row per integration event from every domain topic, from the envelope only (event id, name, source, subject = key, times, topic position, trace id); the first recording wins. |
| FR-AUD-02 | `GET /api/audit` filters by subject, source, event name and time with cursor paging (`limit` 1..500); `GET /api/audit/{eventId}` returns one row. |
| FR-AUD-03 | A message without a valid event id, versioned name or time goes to `audit.dlq`; ClickHouse outages are retried without limit. |

### 4.9 Analytics

| Id | Requirement |
|---|---|
| FR-ANA-01 | Analytics (group `analytics`) stores facts (ids, statuses, amounts, times) from every domain topic in ClickHouse `analytics`, without `firstName`, `lastName`, `ownerId`, `beneficiaryRef` or `bankReference`. |
| FR-ANA-02 | Refreshable materialized views recompute daily aggregates in `analytics_daily` by counting business ids: the last 7 days every 30 s, a full rebuild every 24 h and on start. |
| FR-ANA-03 | `GET /api/analytics/overview`, `/volumes`, `/transfers/outcomes`, `/kyc/funnel`, `/payouts`, `/screenings` answer for UTC days `from`..`to` (default the last 30, at most 366); with auth on they require `analytics:read`. |
| FR-ANA-04 | A message that breaks the contract goes to `analytics.dlq`; unknown event names are skipped. |

### 4.10 Realtime

| Id | Requirement |
|---|---|
| FR-RT-01 | `GET /ws` (subprotocol `realtime.v1`) pushes frames for `kyc.customer-verified`, `kyc.customer-rejected` and the six wallet events, carrying type, event name, event id, `occurredOn`, status and ids only. |
| FR-RT-02 | A customer receives only their own events, resolved through a customer → owner index kept in the compacted topic `realtime.owners`; `realtime:read` receives everything, optionally filtered by customer or wallet. |
| FR-RT-03 | The token is accepted as `Authorization: Bearer`, subprotocol `access_token.<jwt>` or `?access_token=`. Delivery is best effort: no replay; clients re-read on (re)connect. |

### 4.11 Clients

| Id | Requirement |
|---|---|
| FR-CLI-01 | The web client (Next.js) drives the six cases through server-side proxy routes `/backend/{kyc,wallet,sandbox}` (KYC and Wallet through the gateway, `GATEWAY_URL`; the sandbox direct), signs in through Chabi with `AUTH_MODE=chabi` (tokens in httpOnly cookies) or runs without sign-in (`AUTH_MODE=none`), and offers a demo operator page. |
| FR-CLI-02 | The mobile client (Flutter) drives the six cases through the gateway (`GATEWAY_URL`: `/kyc`, `/wallet`, `/realtime/ws`), with `AUTH_MODE` set by `--dart-define`; Chabi and the sandbox are reached directly. |
| FR-CLI-03 | Both clients send a fresh `Idempotency-Key` per money operation and resend it while the outcome is unknown, poll for asynchronous results and re-read on Realtime pushes. |

## 5. Non-functional requirements

Targets are the values the code, configuration and tests use today. No availability SLA is defined: the compose
stack is single-node.

### 5.1 Performance

| Id | Requirement | Target | Source |
|---|---|---|---|
| NFR-PERF-01 | KYC request error rate under load | `http_req_failed` rate < 1 %; `checks` rate > 99 % | `microservices/KYC/tests/load/k6/customers.js` |
| NFR-PERF-02 | KYC write latency (`POST /api/customers`) | p95 < 800 ms | same |
| NFR-PERF-03 | KYC cached read latency (`GET /api/customers/{id}`) | p95 < 300 ms | same |
| NFR-PERF-04 | KYC list latency (one page of 20) | p95 < 500 ms | same |
| NFR-PERF-05 | Write-to-readable lag (relay + Kafka + projection) | p95 < 5 s; an iteration gives up after 10 s | same (`projection_lag_ms`) |

Scenarios: `smoke` (1 VU, 30 s, run in CI), `load` (ramp to 20 VUs, hold 3 minutes), `stress` (up to 200 VUs),
`spike` (10 → 150 VUs). Only KYC has a k6 scenario; one for transfers is not built.

### 5.2 Consistency and data integrity

| Id | Requirement |
|---|---|
| NFR-CON-01 | Read models are eventually consistent with the write side (KYC ADR 0005): a read lags a write by the outbox poll (0.5 s), the broker hop and the projection, plus about 1 s Elasticsearch refresh for search. Projection must not happen inside the request. |
| NFR-CON-02 | Cross-service processes are sagas with compensation; there is no distributed transaction. Saga state (`Transfer`, `Withdrawal`, `Payout`) is persisted and survives restarts. |
| NFR-INT-01 | Money is integer minor units in `BDT`; never floating point, in services or clients. |
| NFR-INT-02 | The available balance never goes below zero; concurrent updates are serialised by optimistic concurrency (`wallets.version`; KYC: expected stream revision), the loser gets `409`. |
| NFR-INT-03 | Wallet's ledger sums to zero per posting; Accounting's journal balances per entry and is append only, both enforced in the database. |
| NFR-INT-04 | Events of one aggregate are delivered in order: the message key is the aggregate id; every domain topic has 3 partitions that are never changed in place. |

### 5.3 Reliability and recovery

| Id | Requirement |
|---|---|
| NFR-REL-01 | No dual writes: every event is staged in the outbox in the same transaction as the change (KYC: with the publisher checkpoint). A broker outage delays events, never loses them. |
| NFR-REL-02 | The relay retries failed publishes with backoff; after 10 attempts (`Messaging:Outbox:MaxAttempts`) a row is marked dead-lettered and counted by `outbox.messages.dead_lettered.current`. Published rows are kept 7 days. |
| NFR-REL-03 | Delivery is at least once and the effect exactly once: the inbox records `event-id` in the same transaction as the change (rows kept 30 days), and every handler is also idempotent on business state. |
| NFR-REL-04 | A message that keeps failing is retried with backoff (`Messaging:Consumer:MaxAttempts`, typically 5; Screening 10), then sent to `<service>.dlq` with `dlq-*` headers; the partition moves on. Replay to the source topic is safe. |
| NFR-REL-05 | A consumer that was down catches up from its topic: Kafka keeps 7 days. |
| NFR-REL-06 | Calls to partners outside a transaction use a fixed idempotency key with the attempt committed first; an unknown outcome is asked again, never compensated blindly. |
| NFR-REL-07 | Work claimed by a crashed process is taken over when its lease ends (Payout 30 s; KYC jobs 1 minute; outbox relay 30 s). |
| NFR-REL-08 | Every service exposes `/health/live` and `/health/ready`; readiness covers its dependencies. Compose starts dependants only when they are healthy. |

### 5.4 Idempotency

| Id | Requirement |
|---|---|
| NFR-IDEM-01 | Every creating `POST` accepts an `Idempotency-Key` of 1-200 characters, per caller and operation (required for Wallet's three money operations and `POST /api/sanctions`). Same key and body: stored answer with `Idempotency-Replayed: true`; different body: `422`; in flight: `409`. |
| NFR-IDEM-02 | Keys expire after 24 hours (`Idempotency:KeyLifetime`) and are deleted by a cleanup service. |
| NFR-IDEM-03 | `PUT`, `DELETE` and state transitions are idempotent by state. |
| NFR-IDEM-04 | Events a service may publish again carry stable ids (Screening's `screeningId`, Payout's ids from the payout id, Accounting's entry ids from `(kind, source id)`). |

### 5.5 Security

| Id | Requirement |
|---|---|
| NFR-SEC-01 | APIs verify Chabi access tokens locally: RS512 only, signature from the cached JWKS (re-read on an unknown `kid`, at most every 30 s), `iss`, `aud` = the `wallet-app` client id, `exp`/`nbf` with 5 s clock skew, `token_use = access`. Failure is `401`. |
| NFR-SEC-02 | Authorization is by permission claim and by ownership in the Application layer (`ICurrentCaller`); an existing resource of another user is `403`, an unknown one `404`. |
| NFR-SEC-03 | Startup fails when auth is on and the authority or audiences are missing. |
| NFR-SEC-04 | Each service's database role can connect only to its own database; `CONNECT` is revoked from `PUBLIC`; ClickHouse users are split into writer and reader and cannot alter or delete. |
| NFR-SEC-05 | No secret is committed; configuration files carry `CHANGE_ME` placeholders. |
| NFR-SEC-06 | At the gateway: token bucket of 100 tokens refilled at 50 per second per client; request bodies up to 1 MiB. |
| NFR-SEC-07 | Host ports in compose are bound to `127.0.0.1`. |

### 5.6 Privacy

| Id | Requirement |
|---|---|
| NFR-PRIV-01 | Integration events carry ids, statuses, amounts and times only. Exceptions: `kyc.customer-created.v1` and `-updated.v1` carry `firstName` and `lastName` for Screening; `kyc.customer-verified.v1` carries the pseudonymous `ownerId` for Wallet. No event carries birth date, address or rejection reason. |
| NFR-PRIV-02 | Screening stores only the normalised name and erases it 30 days after the check; it never logs, publishes or returns it. |
| NFR-PRIV-03 | Logs contain no personal data. |
| NFR-PRIV-04 | Audit stores only the envelope; Analytics drops names, owner id and bank references when decoding; Realtime frames carry no names, amounts or owner ids; Notification uses a synthetic address derived from the customer id. |
| NFR-PRIV-05 | Documents are stored in a private bucket under id-only keys and reached through short-lived presigned URLs. The KYC search index holds names, status, city and country only. |
| NFR-PRIV-06 | The web client keeps tokens in httpOnly cookies. |

### 5.7 Scalability

| Id | Requirement |
|---|---|
| NFR-SCAL-01 | Workers scale by replicas up to the partition count (3 per domain topic) without losing per-key order. |
| NFR-SCAL-02 | Payout processors and KYC job workers scale freely (`SKIP LOCKED` claims, leases); cleanup services are safe on several replicas. |
| NFR-SCAL-03 | Realtime: up to 10,000 connections per replica and 10 per user; every replica reads every event, so no sticky sessions. |
| NFR-SCAL-04 | PgBouncer pools: 20 server connections per service database (60 for `kyc`) under PostgreSQL `max_connections` = 200. |

### 5.8 Observability

| Id | Requirement |
|---|---|
| NFR-OBS-01 | Every service emits traces, metrics and logs with OpenTelemetry over OTLP (Go services: traces). |
| NFR-OBS-02 | One trace follows a request across services: the outbox stores the W3C context, the relay's producer span and each consumer's span are its children through the `traceparent` header. |
| NFR-OBS-03 | Dashboards (*KYC API overview*, *Wallet services*, *Wallet business*) and Prometheus alert rules are provisioned from `devops/observability`. |

### 5.9 Maintainability and portability

| Id | Requirement |
|---|---|
| NFR-MNT-01 | Clean Architecture: dependencies point inward; KYC's Domain has no package dependency and the wallet services' Domains depend only on `Mehedi.Core.SharedKernel`, each checked by `DomainDependencyTests`. |
| NFR-MNT-02 | A unit test fails when an EF model changes without a migration (KYC: one per write provider). |
| NFR-MNT-03 | The event contract is versioned (`<area>.<event>.v<n>`); additive changes keep the name, breaking changes add a new version side by side. |
| NFR-MNT-04 | Each service builds and tests on its own (own solution or `go.mod`, own CI workflow with path filters). |
| NFR-DEP-01 | Each deployable ships as a Docker image (non-root; distroless for Go) and runs in the compose stack; one-shot init containers are idempotent and run on every start. |

## 6. Traceability

Each requirement id above is stable. The [test plan](08-test-plan.md) maps FR and NFR ids to the tests that verify
them: unit and API tests per service, Testcontainers integration tests, the KYC and Audit E2E suites, the storyline
E2E (`UC-01` to `UC-06`) and the k6 thresholds (`NFR-PERF-*`). The [low-level design](03-low-level-design/README.md)
documents describe how each requirement is implemented.
