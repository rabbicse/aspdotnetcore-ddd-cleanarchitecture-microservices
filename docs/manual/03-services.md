# 3. The services one by one

Every .NET service has two hosts built from one Dockerfile: `<S>.API` (`--target api`, the default) and
`<S>.Worker` (`--target worker`). The API serves HTTP, applies migrations at startup when `Database:MigrateOnStartup`
is true (the `Docker` environment) and runs the outbox relay; the Worker runs the Kafka consumers behind the inbox and
is a web host only so it can answer `/health/live` and `/health/ready`. Every API exposes `/health/live`,
`/health/ready` and, outside Production, `/openapi/v1.json`. Errors are RFC 9457 problem details.

All service APIs verify Chabi tokens (`Auth:*`), but auth is **off** in the `Development`, `Docker` and `Testing`
environments; the compose `identity` overlay turns it on (chapter 7).

## 3.1 KYC

Customer registration and verification ("Know Your Customer"), and the reference implementation of every pattern in
the repository: rich aggregate, CQRS, event store, transactional outbox and inbox, background jobs, cache, search,
documents and its own analytics. Source: `microservices/KYC` (solution `KYC.slnx`; `KYC.sln` is legacy).

| | |
|---|---|
| Owns | `Customer` aggregate (with `CustomerDocument`s), event sourced: `Pending → Verified / Rejected`, soft delete |
| Hosts | `KYC.API` (HTTP, event publisher, outbox relay, job workers, idempotency cleanup) and `KYC.Worker` (projections and screening results) |
| Data | EventStoreDB (the customers' streams, source of truth), PostgreSQL `kyc` or SQL Server (idempotency index, publisher checkpoint, outbox, inbox), MongoDB read model, DistCache/Redis, Elasticsearch `kyc-customers`, ClickHouse `kyc`, MinIO `kyc-documents`, job store schema `jobs` |
| Produces | `kyc.customers` (`kyc.customer-created/updated/verified/rejected/deleted/document-uploaded.v1`) |
| Consumes | `kyc.customers` (group `kyc-projections`, dead letters `kyc.customers.dlq`); `screening.results` (group `kyc-screening`, dead letters `kyc.dlq`) |
| Ports | API `127.0.0.1:8080` in compose; `http://localhost:5085` from the IDE |

### 3.1.1 HTTP API

| Method | Path | Success | Access (auth on) |
|---|---|---|---|
| `POST` | `/api/customers` | `201` + `Location`, `{ "id" }`; optional `Idempotency-Key` | any signed-in user (one live customer per user, else `409`) |
| `POST` | `/api/customers/async` | `202` + `Location: /api/jobs/{id}`, `{ "jobId" }` | any signed-in user |
| `GET` | `/api/jobs/{id}` | `200` job state | the job's owner or an operator |
| `GET` | `/api/customers/me` | `200` the caller's own customer | any signed-in user |
| `GET` | `/api/customers/{id}` | `200` customer with `status`, `ownerId`, documents | owner or operator |
| `PUT` | `/api/customers/{id}` | `204`; a decided customer goes back to `Pending` | owner or operator |
| `POST` | `/api/customers/{id}/verify` | `204` | `kyc:review` |
| `POST` | `/api/customers/{id}/reject` | `204`, body `{ "reason" }` | `kyc:review` |
| `DELETE` | `/api/customers/{id}` | `204` (soft delete) | `kyc:review` |
| `POST` | `/api/customers/{id}/documents` | `201` presigned upload (`documentId`, `uploadUrl`, `headers`, `expiresAt`) | owner or operator |
| `POST` | `/api/customers/{id}/documents/{documentId}/complete` | `204` | owner or operator |
| `GET` | `/api/customers/{id}/documents/{documentId}/download-url` | `200` presigned download | owner or operator |
| `GET` | `/api/customers?page=&pageSize=` | `200` page (`pageSize` 1..100, default 20) | `kyc:read` |
| `GET` | `/api/customers/search?q=&status=&page=&pageSize=` | `200` hits from Elasticsearch; `503` if it is down | `kyc:read` |
| `GET` | `/api/analytics/funnel`, `/verification-time`, `/daily`, `/by-country`, `/by-age-band` | `200`; `503` unless `Analytics:Enabled` | `kyc:read` |

Registration body: `firstName`, `lastName` (required, at most 100 characters), `dob` (required, 1900-01-01 to today),
`customerAddress` (optional `street`, `city`, `state`, `country`, `zipCode`, at most 200 characters each).

**Documents.** Identity documents, selfies and proofs of address (`IdentityDocument`, `Selfie`, `ProofOfAddress`;
`image/jpeg`, `image/png`, `application/pdf`; 1 byte to 10 MiB; at most 20 per customer) go straight between the
client and MinIO with presigned URLs (upload 15 minutes, download 5 minutes). `complete` checks the stored object's
size and type (a mismatch is deleted) and publishes `kyc.customer-document-uploaded.v1` with ids and kind only. Object
keys contain ids only: `customers/{customerId}/documents/{documentId}`. Without `Documents:S3:ServiceUrl` (no `minio`
overlay) the document endpoints answer `503`.

![KYC document upload with presigned URLs](../diagrams/document-upload.svg)

**Background jobs.** `POST /api/customers/async` validates, stores a job in the PostgreSQL job store and returns
`202`. Job statuses: `Queued`, `Running`, `Succeeded` (`result.customerId`), `Failed`. Payloads are plain
System.Text.Json bound to the registered `[JobKind("customers.create.v1")]` type, never to a stored type name.
Delivery is at least once; `CreateCustomerJob` registers under the idempotency key `job:{jobId}`, so a rerun returns
the same customer.

### 3.1.2 Screening results

KYC.Worker's second consumer group `kyc-screening` reads `screening.results`: `screening.customer-cleared.v1` calls
`Verify`, `screening.customer-flagged.v1` calls `Reject("Failed sanctions screening")`. The decision is appended to the
customer's stream, then the inbox mark commits (there is no shared transaction with the event store; a redelivery is
absorbed because the customer is no longer pending), and the API's publisher announces it. A result
for an unknown or deleted customer, a customer no longer pending, or a **stale** result (its `occurred-on` is before
the customer's `DetailsChangedAt`) is acknowledged without change. Failures retry and then go to `kyc.dlq`.

### 3.1.3 Key configuration

| Key | Purpose |
|---|---|
| `Database:Provider` | `Postgres` (default) or `SqlServer` |
| `ConnectionStrings:EventStoreDbConnection` | The customers' streams (**required** by API and worker), e.g. `esdb://eventstore:2113?tls=false` |
| `ConnectionStrings:PostgresConnection` / `SqlConnection` | Idempotency index, publisher checkpoint, outbox and inbox (PgBouncer: `No Reset On Close=true;Max Auto Prepare=0`) |
| `EventSourcing:*` | `Publisher:Enabled`, `Publisher:LeaseDuration` (30 s), `OwnerReservationGrace` (30 s), `ImportLegacyCustomers` (`true` in `Docker`) |
| `ConnectionStrings:JobsConnection` | Job store, **directly** to PostgreSQL (`LISTEN` needs a session) |
| `ConnectionStrings:NoSqlConnection`, `CacheConnection`, `Kafka`, `Elasticsearch`, `ClickHouse` | The other stores |
| `Cache:Provider` | `DistCache` (default) or `Redis` |
| `BackgroundJobs:*` | `Enabled`, `Concurrency` (4), `PollInterval` (5 s), `LeaseDuration` (1 min), `MaxAttempts` (5), backoff, `RetentionPeriod` (7 days), `IdempotencyKeyLifetime` (24 h) |
| `Idempotency:KeyLifetime` / `CleanupInterval` / `CleanupEnabled` | 24 h / 1 h / on (off in `Testing`) |
| `Search:IndexAlias` / `IndexVersion` / `RequestTimeout` | `kyc-customers` / `1` / 10 s |
| `Analytics:Enabled`, `BatchSize`, `FlushInterval`, `BufferCapacity`, `MaxInsertAttempts` | KYC's ClickHouse feed (off by default) |
| `Documents:S3:ServiceUrl`, `PublicUrl`, `Bucket`, `AccessKey`, `SecretKey`, `Region`, `UploadUrlLifetime`, `DownloadUrlLifetime` | MinIO documents |
| `CacheOptions:AbsoluteExpirationInHours` / `SlidingExpirationInSeconds` | 2 / 60 |
| `Messaging:Outbox:*` | `RelayEnabled`, `BatchSize` (50), `PollInterval` (0.5 s), `LeaseDuration` (30 s), `MaxAttempts` (10), backoff, retentions |
| `Messaging:Consumer:*`, `Messaging:ScreeningConsumer:*` | Groups `kyc-projections` / `kyc-screening`, `MaxAttempts` (5), backoff, dead-letter topics |
| `Auth:*`, `Observability:*` | Chapters 7 and 8 |

### 3.1.4 Build and test

```bash
cd microservices/KYC
dotnet build KYC.slnx
dotnet test  KYC.slnx --filter "Category!=Integration&Category!=E2E"   # fast: unit + in-memory API tests
dotnet test  tests/KYC.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
```

## 3.2 Screening (AML)

Screens new and changed customers against a **fictional** sanctions list (a participant in the onboarding
choreography) and screens transfers on Wallet's request (request/reply over Kafka). Source: `microservices/Screening`.

| | |
|---|---|
| Owns | `ScreeningCheck`, `SanctionsEntry` |
| Hosts | `Screening.API` (HTTP, outbox relay, idempotency cleanup, name purge) and `Screening.Worker` (consumers and the CDC indexer) |
| Data | PostgreSQL `screening` (`screening_checks`, `sanctions_entries`, `idempotency_keys`, outbox, inbox); Elasticsearch `screening-sanctions`, `screening-checks` |
| Produces | `screening.results` (`screening.customer-cleared/flagged.v1`, `screening.transfer-cleared/flagged.v1`) |
| Consumes | `kyc.customers` (created, updated) and `screening.requests` (group `screening`, dead letters `screening.dlq`); internal CDC topics (group `screening-indexer`) |
| Ports | API `127.0.0.1:18082`; Kafka Connect REST `127.0.0.1:18084`; IDE `5385` (API) / `5386` (Worker) |

### 3.2.1 Rules

| Check | Rule | Reason code |
|---|---|---|
| Customer | The normalised name matches an active sanctions entry or alias | `sanctions-match` |
| Transfer | `amount` > 5,000,000 minor units (50,000 BDT) | `amount-over-limit` |
| Transfer | The recipient's latest customer check is flagged | `recipient-flagged` |
| Transfer | The sender's latest customer check is flagged | `sender-flagged` |

**Sanctions matching.** `ISanctionsMatcher` (Elasticsearch) finds up to 25 candidates (`Search:CandidateLimit`) with a
fuzzy `multi_match` plus an edge-n-gram prefix match; the domain's deterministic `SanctionsMatchRule` decides: every
word of the listed name must appear among the customer's words (any order, extra words allowed); a listed word of six
or more letters may differ by one typo, shorter words must be exact; the score (mean of `1 - distance/length`) must be
at least 0.9. Names are normalised (accents removed, lower case, non-alphanumerics to spaces).

**Never a false "cleared".** Before deciding, the handler checks that the index has caught up with the table
(`SanctionsIndexReadiness`); if it is behind it throws `SanctionsIndexNotReadyException`, if Elasticsearch is down
`SearchUnavailableException`. Nothing is committed and the consumer retries (10 attempts, 1 s doubling to 60 s), then
dead-letters. Worker readiness includes the `sanctions-index` check.

### 3.2.2 Change data capture

```text
screening DB (PostgreSQL)                    Kafka                                   Elasticsearch
 sanctions_entries ┐  publication +  Debezium  screening.cdc.sanctions_entries ┐  Screening.Worker   screening-sanctions
 screening_checks  ┘  slot screening_cdc ───►  screening.cdc.screening_checks   ┘  indexer ────────►  screening-checks
```

Debezium (Kafka Connect, connector `screening-cdc`, config `devops/debezium/screening-cdc.json`) reads the WAL through
`pgoutput` as the replication role `screening_cdc`, connecting to `postgres:5432` directly (replication does not work
through PgBouncer). The indexer (`CdcIndexerService`) writes each change with document id = row id and the **LSN as
external version**, so a replayed or reordered change is refused (`409`, logged as `Stale`). A row is searchable about
one second after its commit.

### 3.2.3 HTTP API

| Endpoint | Permission | Returns |
|---|---|---|
| `GET /api/screenings?customerId={id}` or `?transferId={id}` | `screening:read` | The customer's checks (newest first, at most 50) or the transfer's check |
| `GET /api/screenings/{id}` | `screening:read` | One check |
| `GET /api/screenings/search?q=&outcome=&from=&to=&page=&pageSize=` | `screening:read` | Checks from the index (never the name); `503` if Elasticsearch is down |
| `GET /api/sanctions[?includeRemoved=true]`, `GET /api/sanctions/{id}` | `screening:admin` | The list (from PostgreSQL) |
| `GET /api/sanctions/search?q=` | `screening:admin` | Fuzzy search of the list, with score |
| `POST /api/sanctions` | `screening:admin` | `201`; body `fullName`, `aliases`, `listSource`, `program`; `Idempotency-Key` **required** |
| `PUT /api/sanctions/{id}`, `DELETE /api/sanctions/{id}` | `screening:admin` | Update; soft delete (`204`) |
| `GET /api/me` | signed in | The caller's token claims |

### 3.2.4 Personal data and the name purge

Screening is the one consumer that stores a name, so it owns its retention: only the **normalised** name, on the
customer's check, never logged, never published, never returned by the API. `ScreenedNamePurgeService` (in
Screening.API) erases it (sets `screened_name` to `NULL`) **30 days** after the check, in batches, safe with several
replicas; the change flows through CDC so the index forgets it too. Settings: `NameRetention:Enabled` (true),
`Retention` (30 days), `Interval` (1 h), `BatchSize` (500). On `kyc.customer-deleted.v1` Screening.Worker erases the
customer's stored names at once (`ForgetCustomerNameCommand`), without waiting for the purge.

### 3.2.5 Build and test

```bash
cd microservices/Screening
dotnet test Screening.slnx --filter "Category!=Integration&Category!=E2E"
dotnet test tests/Screening.Infrastructure.IntegrationTests     # PostgreSQL + Elasticsearch via Testcontainers
curl -s localhost:18084/connectors/screening-cdc/status         # the CDC connector, in the stack
```

## 3.3 Wallet

Owns the money: opens a wallet for every verified customer, credits top-ups once the card gateway (Partners) approves
them over Kafka, and orchestrates the transfer and withdrawal sagas. HTTP contract: `microservices/Wallet/docs/api.md`. Source: `microservices/Wallet`.

| | |
|---|---|
| Owns | `Wallet` (with `Hold`s, `Money` in BDT minor units), `TopUp`, `Transfer` and `Withdrawal` (saga state), `LedgerEntry` (append only) |
| Hosts | `Wallet.API` (HTTP, outbox relay, `IdempotencyKeyCleanupService`) and `Wallet.Worker` (consumers, transfer timeout sweep, stuck-saga gauges) |
| Data | PostgreSQL `wallet`: `verified_customers`, `wallets` (`balance_minor`, `version`, unique `customer_id`, indexed `owner_id`), `holds`, `ledger_entries`, `top_ups`, `transfers`, `withdrawals`, `idempotency_keys`, outbox, inbox |
| Produces | `wallet.events` (seven events, `wallet.top-up-declined.v1` included), `partners.card-charge-requests`, `screening.requests`, `payout.requests` |
| Consumes | `kyc.customer-verified.v1`, `partners.card-charge-approved/declined.v1`, `screening.transfer-cleared/flagged.v1`, `payout.succeeded/failed.v1` (group `wallet`, dead letters `wallet.dlq`) |
| Ports | API `127.0.0.1:18081` (clients use the gateway's `/wallet`); IDE `5185` (API) / `5186` (Worker) |

![Wallet domain model](../wallet/diagrams/wallet-class.svg)

### 3.3.1 HTTP API

| Method and path | Success | Errors |
|---|---|---|
| `GET /api/wallets/me` | `200` the caller's own wallet | `404` no wallet yet, or auth off |
| `GET /api/wallets?customerId={id}` | `200` full wallet (owner, operator) or summary `{walletId, customerId, currency}` (anyone else) | `400`, `404` |
| `GET /api/wallets/{walletId}` | `200` `{walletId, customerId, balance, availableBalance, currency, version, openedOn}` | `403`, `404` |
| `GET /api/wallets/{walletId}/ledger?limit=50` | `200` signed entries, newest first (`limit` 1..500) | `400`, `403`, `404` |
| `POST /api/wallets/{walletId}/top-ups` | `202` `{topUpId, status: "Pending"}` + `Location: /api/top-ups/{topUpId}` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/top-ups/{topUpId}` | `200`; status `Pending`, `Completed`, `Declined` (`declineReason`) | `403`, `404` |
| `POST /api/transfers` | `202` `{transferId, status: "Screening"}` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/transfers/{transferId}` | `200`; status `Screening`, `Completed`, `Rejected` (`rejectionReason`, `screening-timeout` after 10 min without an answer) | `403`, `404` |
| `POST /api/withdrawals` | `202` `{withdrawalId, status: "PayoutPending"}` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/withdrawals/{withdrawalId}` | `200`; status `PayoutPending`, `Completed`, `Failed` (`failureReason`) | `403`, `404` |
| `GET /api/me` | the caller's token claims | `401` |

Bodies: top-up `{ "amount" }` (1 to 100,000,000); transfer `{ "fromWalletId", "toWalletId", "amount" }` (> 0,
different wallets); withdrawal `{ "walletId", "amount", "bankAccountRef" }` (`bankAccountRef` 1 to 64 characters, an
opaque reference, never logged). `Idempotency-Key` is **required** on the three `POST`s, scoped
`top-up:{walletId}:{key}`, `transfer:{fromWalletId}:{key}`, `withdrawal:{walletId}:{key}`. There is no endpoint to
open a wallet: Wallet.Worker opens it on `kyc.customer-verified.v1`.

`409` covers: not enough **available** balance (nothing stored), a concurrent change of the wallet (optimistic
concurrency on `wallets.version`), and a racing request with the same key. Retry with the same key. A declined card is
not an error: the top-up was accepted (`202`) and ends `Declined`.

The top-up is asynchronous: one transaction stores the `Pending` top-up, the key with its `202` answer and
`wallet.card-charge-requested.v1` (topic `partners.card-charge-requests`, key topUpId). Wallet.Worker credits the
wallet on `partners.card-charge-approved.v1` (ledger posting, `wallet.topped-up.v1`) or marks it `Declined` on
`partners.card-charge-declined.v1` (`wallet.top-up-declined.v1`). Only a transfer ends on a timer
(`Sagas:TransferTimeout`, 10 min: rejected with `screening-timeout`, hold released); a top-up or withdrawal waiting too
long raises `TopUpsStuckPending` (`Sagas:Monitoring:TopUpStuckAfter`, 5 min) or `WithdrawalsStuckPending`
(`WithdrawalStuckAfter`, 30 min) instead, because the card gateway or the bank may still move the money.

### 3.3.2 Idempotency guards

| Entry point | Guard |
|---|---|
| The three `POST`s | `Idempotency-Key` per operation and wallet: replay, `422`, `409` in flight; ownership checked first; keys expire after 24 h |
| Card charge | One request per top-up, keyed by and carrying the top-up id, in the same transaction as the top-up and its key; the answer passes the inbox and a finished top-up ignores a later one |
| `kyc.customer-verified.v1` | Inbox; unique `wallets.customer_id` (a racing second wallet is a retried conflict) |
| Screening and payout results | Inbox; a finished transfer or withdrawal ignores later results (contradictions logged) |
| Hold capture/release | A hold closes once; every change bumps `wallets.version` |
| Ledger | Unique `(posting_id, wallet_id)` |

### 3.3.3 Configuration

`ConnectionStrings:WalletConnection` (PgBouncer, transaction mode), `ConnectionStrings:Kafka` or
`Messaging:Kafka:BootstrapServers`, `Database:MigrateOnStartup`, `Idempotency:KeyLifetime` (24 h),
`Idempotency:Cleanup:Enabled` / `Interval` (15 min) / `BatchSize` (1000), `Sagas:TransferTimeout` (10 min),
`Sagas:TimeoutSweep:*`, `Sagas:Monitoring:*` (`TopUpStuckAfter`, `WithdrawalStuckAfter`), `Messaging:Outbox:*`,
`Messaging:Consumer:*`, `Auth:*`, `Observability:*`.

![Wallet database](../wallet/diagrams/wallet-erd.svg)

## 3.4 Payout

Pays withdrawals out to a bank: the unreliable partner. The bank is Partners' fake bank (3.5), reached only through
Kafka. Source: `microservices/Payout`.

| | |
|---|---|
| Owns | `Payout` |
| Hosts | `Payout.API` (read-only HTTP, outbox relay, migrations) and `Payout.Worker` (consumers, payout processor, pending monitor) |
| Data | PostgreSQL `payout`: `payouts` (unique `withdrawal_id`, lease columns, `outcome_unknown`, `answer_due_at`), outbox, inbox |
| Produces | `payout.results` (`payout.succeeded.v1`, `payout.failed.v1`), keyed by withdrawal id, with stable event ids; `partners.bank-payment-requests` (`payout.bank-payment-requested.v1`, one per attempt), keyed by payout id |
| Consumes | `payout.requests` (`wallet.payout-requested.v1`) and `partners.bank-payment-results` (accepted, declined, unavailable); group `payout`, dead letters `payout.dlq` |
| Ports | API `127.0.0.1:18083`; IDE `5485` / `5486` |

How a payout runs:

```text
payout.requests ──wallet.payout-requested.v1──► Payout.Worker consumer (inbox transaction)
                                                  └─ INSERT payouts (Pending, due now); duplicate withdrawalId → ignored
Payout.Worker processor, every PollInterval or at once after a full batch:
  1. claim    UPDATE payouts … WHERE id = ANY(ARRAY(SELECT … FOR UPDATE SKIP LOCKED LIMIT n)) → lease
  2a. attempt attempts += 1, outcome_unknown = true, answer_due_at = now + BankTimeout, and
              payout.bank-payment-requested.v1 {payoutId, attempt, …} in the outbox: one transaction
  2b. timeout no answer by answer_due_at → outcome stays unknown, next attempt after the backoff, same key,
              even past MaxAttempts: never failed
Payout.API outbox relay ──► partners.bank-payment-requests (key payoutId) ──► Partners (fake bank)
partners.bank-payment-results ──► Payout.Worker consumer (inbox transaction):
             accepted    → Succeeded + payout.succeeded.v1
             declined    → Failed (bank-declined) + payout.failed.v1
             unavailable → Pending, next_attempt_at = now + backoff (or Failed, attempts-exhausted, if last);
                           only for the latest attempt, else ignored
Payout.API outbox relay ──► payout.results (keyed by withdrawalId)
```

Backoff after `n` failed attempts: `min(MaxDelay, BaseDelay · 2^(n-1))` times a jitter factor in `[1 - Jitter, 1]`.

| `Payout:Processor` | Default |
|---|---|
| `Enabled` | `true` (`false` in Testing) |
| `MaxAttempts` | 5 |
| `BaseDelay` / `MaxDelay` | 2 s / 5 min |
| `Jitter` | 0.5 |
| `BankTimeout` | 30 s (`PAYOUT_BANK_TIMEOUT`): how long an attempt waits for the bank's answer |
| `Lease` | 30 s |
| `BatchSize` / `PollInterval` | 10 / 1 s |

The fake bank's own settings (`Partners:Bank:*`) and its memory (`fake_bank.payments`) live in Partners.

**HTTP API** (`payout:read`): `GET /api/payouts/{payoutId}`, `GET /api/payouts?withdrawalId={id}` (body: ids, amount,
currency, masked `beneficiaryRef`, `status` `Pending`/`Succeeded`/`Failed`, `attempts`, `nextAttemptAt`,
`bankReference`, `failureReason`, `lastError`, timestamps), `GET /api/me`.

**Stuck payouts.** `PendingPayoutMonitor` (settings `Payout:Monitoring:Enabled`, `StuckAfter` 15 min, `Interval` 30 s)
reports `payout.pending.count`, `payout.pending.stuck.count`, `payout.pending.outcome_unknown.count`,
`payout.pending.oldest.age` and `payout.pending.stuck.threshold`; the Prometheus alert `PayoutsStuckPending` fires on
them (chapter 8).

## 3.5 Partners

The outside world, faked: the card network Wallet charges for a top-up and the bank Payout pays withdrawals out to.
Wallet and Payout reach it **only through Kafka**, one request topic and one result topic per partner, keyed by the
partner's idempotency key. A worker only: no HTTP API. Source: `microservices/Partners`.

| | |
|---|---|
| Owns | `CardCharge` (`fake_card.charges`), `BankPayment` (`fake_bank.payments`) |
| Hosts | `Partners.Worker` (consumers, outbox relay, migrations; a web host only for `/health/live` and `/health/ready`) |
| Data | PostgreSQL `partners`: `fake_card.charges` (one row per top-up id), `fake_bank.payments` (one row per payout id), outbox, inbox |
| Consumes | `partners.card-charge-requests` (`wallet.card-charge-requested.v1`), `partners.bank-payment-requests` (`payout.bank-payment-requested.v1`); group `partners`, dead letters `partners.dlq` |
| Produces | `partners.card-charge-results` (`partners.card-charge-approved.v1`, `-declined.v1`), key topUpId; `partners.bank-payment-results` (`partners.bank-payment-accepted.v1`, `-declined.v1`, `-unavailable.v1`), key payoutId |
| Ports | none in compose (overlay `partners`, pulled in by `wallet` and `payout`); IDE `5885` (health only) |

- **Card gateway** (`Partners:CardGateway`): approves every charge unless `DeclineRate` is set
  (`PARTNERS_CARD_DECLINE_RATE`). The first request for a top-up id decides; the same id again re-sends the stored
  answer under the same event id; the same id with another amount or currency is declined `idempotency-key-mismatch`.
- **Bank** (`Partners:Bank`: `FailureRate` 0.2, `DeclineShare` 0.2, `Seed`): `FAIL-…` is always declined
  (`account-closed`), `FLAKY-…` is unavailable twice then accepted, `OK-…` always accepted; anything else fails at
  `FailureRate`, as a decline, a 503 (`unavailable`, nothing paid) or a **lost answer** (paid and stored, nothing
  sent: Payout's next attempt with the same key gets the stored acceptance). The first definitive answer for a key is
  re-sent for every later attempt; the beneficiary reference is read for its prefix only, never stored or logged.
- Answers have stable event ids (from the event name and the key), so a re-sent answer is the same event and the
  callers' inboxes drop the copy.

## 3.6 Notification

Tells customers what happened to their onboarding and their money. A **consumer only**: there is no Notification.API,
by decision. Source: `microservices/Notification`.

| Case | Event (topic) | Who | Template |
|---|---|---|---|
| 1 | `wallet.opened.v1` (`wallet.events`) | customer | `Welcome` |
| 2 | `kyc.customer-rejected.v1` (`kyc.customers`) | customer | `KycRejected` |
| 3 | `wallet.topped-up.v1` | customer | `ToppedUp` |
| 4 | `wallet.transfer-completed.v1` | sender **and** recipient | `TransferSent`, `TransferReceived` |
| 5 | `wallet.transfer-rejected.v1` | sender | `TransferRejected` |
| 6 | `wallet.withdrawal-completed.v1` / `-failed.v1` | customer | `WithdrawalCompleted` / `WithdrawalFailed` |

- Emails go over SMTP (MailKit) to `customer-{customerId}@wallet.example`; the service never receives a name or an
  email address. Each email has plain-text and HTML bodies; amounts are rendered as `BDT 1,234.50` by integer
  arithmetic.
- Consumer group `notification` on `wallet.events` and `kyc.customers`, behind the inbox; failed sends retry with
  backoff (2 s doubling, 5 attempts), then go to `notification.dlq`.
- The **notifications log commits on its own** (its own `NotificationDbContext`, outside the inbox transaction) and is
  keyed by a business key (`Welcome:{walletId}`, `ToppedUp:{topUpId}`, `TransferSent:{transferId}`, …), so a sent
  email is never re-sent, even under a new event id or a half-done fan-out.
- `Sending` is committed before the SMTP call; a crash between the send and `Sent` re-sends (at least once, by
  decision) with the same `Message-ID` (`notification-{notificationId}@wallet.example`).

![Notification pipeline: inbox, send, retry, dead-letter topic](../wallet/diagrams/notification-workflow.svg)

| Setting | Default |
|---|---|
| `ConnectionStrings:NotificationConnection` | required (PgBouncer) |
| `Messaging:Consumer:GroupId` / `MaxAttempts` / `InitialBackoff` / `MaxBackoff` / `DeadLetterTopic` | `notification` / 5 / 2 s / 30 s / `notification.dlq` |
| `Smtp:Host`, `Smtp:Port` | `localhost`, `1025` (Development `11025`; compose `message-sandbox:1025`) |
| `Smtp:Security` | `None` (`StartTlsWhenAvailable`, `StartTls`, `SslOnConnect`) |
| `Smtp:From` | `Wallet <no-reply@wallet.example>` |
| `Smtp:Username`, `Smtp:Password` | unset (password is a secret) |
| `Smtp:Timeout` | 15 s |

## 3.7 Accounting

The business's **general ledger**, built only from the published integration events (never another service's
database). Source: `microservices/Accounting`.

| | |
|---|---|
| Owns | `JournalEntry` (with `JournalLine`s), the chart of accounts, `PayoutOutcome`, `WalletBalanceReport` |
| Hosts | `Accounting.API` (read API, reversals, migrations; publishes nothing) and `Accounting.Worker` (group `accounting`, dead letters `accounting.dlq`) |
| Consumes | money events of `wallet.events`, `screening.requests`, `payout.requests`, `payout.results` |
| Data | PostgreSQL `accounting` |
| Ports | API `127.0.0.1:18087` (`accounting-api:8080`; gateway prefix `/accounting`) |

Chart of accounts (minor units, BDT):

| Number | Code | Type | Meaning |
|---|---|---|---|
| 1100 | `card-clearing` | Asset | Due from the card gateway for approved top-ups |
| 1200 | `bank-settlement` | Asset | Settlement account at the bank; confirmed payouts are paid from it |
| 2100 | `customer-wallets` | Liability | Owed to customers and spendable (per-wallet sub-ledger) |
| 2110 | `customer-holds` | Liability | Owed to customers but on hold |
| 2200 | `payout-clearing` | Liability | Clearing between Wallet's capture and Payout's confirmation; zero when they agree |

Posting rules (entry kind + source id is the business key; the entry id is derived from it):

| Event | Kind | Debit | Credit |
|---|---|---|---|
| `wallet.topped-up.v1` | `top-up` | `card-clearing` | `customer-wallets` |
| `wallet.transfer-screening-requested.v1` | `transfer-hold` | `customer-wallets` (sender) | `customer-holds` (sender) |
| `wallet.transfer-completed.v1` | `transfer-completed` | `customer-holds` (sender) | `customer-wallets` (recipient) |
| `wallet.transfer-rejected.v1` | `transfer-released` | `customer-holds` | `customer-wallets` |
| `wallet.payout-requested.v1` | `withdrawal-hold` | `customer-wallets` | `customer-holds` |
| `wallet.withdrawal-completed.v1` | `withdrawal-completed` | `customer-holds` | `payout-clearing` |
| `wallet.withdrawal-failed.v1` | `withdrawal-released` | `customer-holds` | `customer-wallets` |
| `payout.succeeded.v1` | `payout-settled` | `payout-clearing` | `bank-settlement` |
| operator reversal | `reversal` | the original's credits | the original's debits |

Invariants are enforced in the domain **and** the database: a deferred constraint trigger checks debits = credits
per entry at commit; `BEFORE UPDATE OR DELETE` and `BEFORE TRUNCATE` triggers make the journal append-only;
corrections are reversals, never edits. `payout.succeeded.v1` carries no amount, so the bank leg posts with the amount
from the withdrawal's Wallet events as soon as both are known.

| Endpoint | Permission | Answer |
|---|---|---|
| `GET /api/accounts`, `GET /api/accounts/{code}/balance?asOf=` | `accounting:read` | Chart, one account's balance |
| `GET /api/balances?asOf=`, `GET /api/trial-balance?asOf=` | `accounting:read` | Balances, trial balance with `balanced` |
| `GET /api/journal-entries?kind=&account=&walletId=&sourceId=&from=&to=&page=&pageSize=` | `accounting:read` | Entries with lines (`pageSize` at most 200) |
| `GET /api/journal-entries/{id}` | `accounting:read` | One entry and `reversedByEntryId` |
| `POST /api/journal-entries/{id}/reversal` `{"reason"}` | `accounting:adjust` | `201` new reversal, `200` the existing one, `404`, `409`, `400` |
| `GET /api/reconciliation` | `accounting:read` | Trial balance, wallet mismatches, payout clearing, unsettled payouts, contradictions, open holds; `clean` |

## 3.8 Audit (Go)

An append-only record of every integration event's **envelope** (never the payload), answering "what happened to
customer X, and when?" without holding personal data. Source: `microservices/Audit` (own `go.mod`).

| | |
|---|---|
| Processes | `audit-consumer` (Kafka → ClickHouse, group `audit-trail`, health on `:8081`) and `audit-api` (read-only HTTP, host port `8090`) |
| Reads | every domain topic (`AUDIT_KAFKA_TOPICS` in `compose.audit.yml`) |
| Writes | ClickHouse database `audit`, table `audit_events_v2` |
| Publishes | `audit.dlq`, only for messages that can never be audited (no event id, unversioned name, bad time) |

Each row holds `event_id`, `event_name`, `source`, `subject_id` (message key), `occurred_on`, `recorded_on`, topic,
partition, offset and `trace_id`. Idempotency comes from the table: a `ReplacingMergeTree` keyed by
`(source, occurred_on, event_id)` whose version makes the **first recording win**, and every read uses `FINAL`.
ClickHouse outages are retried forever (no hole in the trail); users `audit_writer` and `audit_reader` cannot
`ALTER`, `DELETE`, `UPDATE`, `TRUNCATE` or `DROP`.

API: `GET /api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=` (newest first, `limit` 1..500, cursor
paging), `GET /api/audit/{eventId}`, health endpoints. The audit API has no auth yet. Configuration is `AUDIT_*`
environment variables (brokers, topics, group, batch size, ClickHouse address and the two passwords, which are
required).

## 3.9 Analytics (Go)

Business analytics for the whole wallet from the integration events (deliberately not CDC: events are the published,
versioned contract, carry no personal data by construction and need nothing new on PostgreSQL). Source:
`microservices/Analytics`.

| | |
|---|---|
| Processes | `analytics-consumer` (group `analytics`, migrates the schema) and `analytics-api` (host port `18085`) |
| Reads | all six domain topics (`ANALYTICS_KAFKA_TOPICS`) |
| Writes | ClickHouse `analytics` (facts: `customer_events`, `wallet_operations`, `transfer_requests`, `payout_requests`, `payout_results`, `screening_results`) and `analytics_daily` (aggregates `daily_volumes`, `daily_transfers`, `daily_kyc`, `daily_payouts`, `daily_screenings`) |
| Publishes | `analytics.dlq` for messages that break the contract; unknown event names are skipped |

Personal data is dropped by construction: payload structs have no field for `firstName`, `lastName`, `ownerId`,
`beneficiaryRef` or `bankReference`. Facts are `ReplacingMergeTree` keyed by event id; daily aggregates are recomputed
by **refreshable materialized views** that count business ids from facts read with `FINAL`, so a redelivery or a
republish under a new event id never double counts. A recent refresh rewrites the last `ANALYTICS_RECENT_DAYS` (7)
days every `ANALYTICS_REFRESH_INTERVAL` (30 s); a full rebuild runs every `ANALYTICS_REBUILD_INTERVAL` (24 h) and on
every start.

| Endpoint | Answers |
|---|---|
| `GET /api/analytics/overview?from=&to=&currency=` | Customers, wallets opened, top-ups, transfers, withdrawals, payouts and success rate |
| `GET /api/analytics/volumes` | Daily count and amount per operation and currency |
| `GET /api/analytics/transfers/outcomes` | Transfers by outcome and reason, time to decision |
| `GET /api/analytics/kyc/funnel` | Registration cohorts, verified rate, time to decision |
| `GET /api/analytics/payouts` | Payouts by outcome and reason, attempts, latency |
| `GET /api/analytics/screenings` | Screenings by subject, outcome and reason |

`from`/`to` are UTC days (default the last 30, at most 366). With `ANALYTICS_AUTH_ENABLED=true` (set by the identity
overlay) every request needs `analytics:read`. With the `observability` overlay Grafana shows the dashboard
**Wallet business** from the datasource *Analytics*.

KYC's own `/api/analytics/*` (ClickHouse database `kyc`) is a separate, internal projection of KYC's state that may use
attributes no other service sees (country, age band); both stay.

## 3.10 Realtime (Go)

Pushes each signed-in user a WebSocket notification when something happens to **their own** customer or wallet, so
the clients re-read instead of polling. Polling stays as the fallback. Source: `microservices/Realtime`.

```text
kyc.customers ──┬─ group "realtime" (indexer) ──► realtime.owners (compacted: customerId → owner sub)
                │                                        │
                │                         loader (every replica, from the start)
                │                                        ▼
                └─ dispatcher (every replica, ──► owner index ──► hub ──► GET /ws (WebSocket) ──► browser, app
wallet.events ───  from the end, no group)
```

- Frames carry the type, event name, event id, `occurredOn`, a status and ids only: never names, amounts, balances,
  reason codes or owner ids. Types: `hello`, `kyc.customer-verified`, `kyc.customer-rejected`, `wallet.opened`,
  `wallet.topped-up`, `wallet.transfer-completed`, `wallet.transfer-rejected`, `wallet.withdrawal-completed`,
  `wallet.withdrawal-failed`.
- **Best effort**: no inbox, no dead letters, no replay; clients re-read their state on every (re)connect.
- The customer → owner index lives in the compacted topic `realtime.owners`, so the service needs no database.
- Endpoint `GET /ws`, subprotocol `realtime.v1`; host port `18086`; through the gateway `/realtime/ws`. With auth on,
  the token comes as `Authorization: Bearer`, as a second subprotocol `access_token.<jwt>` (browsers), or
  `?access_token=` as a last resort. A customer receives their own events; `realtime:read` receives everything (with
  optional `?customerId=` / `?walletId=` filters). Auth off: anyone may listen, optionally filtered.
- Limits: `REALTIME_MAX_CONNECTIONS` (10000 per replica), `REALTIME_MAX_CONNECTIONS_PER_USER` (10), send buffer 32,
  ping every 25 s; origin check against `REALTIME_ALLOWED_ORIGINS`.

## 3.11 Gateway (YARP)

The single public entry point on `http://localhost:18090` (overlay `gateway`, part of `all`). It has no database; its
rate-limit buckets live in a small Valkey (`gateway-limits`) that all its replicas share.

| Through the gateway | Reaches |
|---|---|
| `/kyc/**` | `api:8080` (KYC.API) |
| `/wallet/**` | `wallet-api:8080` |
| `/screening/**` | `screening-api:8080` |
| `/payout/**` | `payout-api:8080` |
| `/analytics/**` | `analytics-api:8080` |
| `/accounting/**` | `accounting-api:8080` |
| `/realtime/**` | `realtime:8080` (WebSockets: `/realtime/ws` → `/ws`) |

The prefix is stripped (`/wallet/api/wallets/me` → `GET /api/wallets/me`). A service that is not running answers
`502` with a problem body naming it (`503` once its readiness probe failed); a route timeout `504`; unmatched paths
`404`. `Location` headers are rewritten back through the gateway. Each destination name is resolved through Docker's
DNS every 10 s into one destination per replica (power of two choices, checks on `/health/ready`, passive health); a
failed `GET`/`HEAD`, or a `POST` with `Idempotency-Key`, is retried once on another replica. Edge concerns:

| Concern | Behaviour | Settings |
|---|---|---|
| Correlation id | `X-Correlation-Id` kept if valid, else the trace id; forwarded, returned, logged | — |
| Client address | `X-Forwarded-For` believed only from trusted proxies: the web app (it sends the browser's address) and, with `scale`, the HAProxy | `ForwardedHeaders:*` |
| Rate limits | In-memory flood guard per address; token bucket per verified `sub` (edge auth on) or client address, shared by all gateway replicas in Valkey (local `limit / ExpectedReplicas` while it is down, logged); concurrent requests per client; a `strict` bucket on top-ups, transfers and withdrawals; open WebSockets per client; `429` + `Retry-After` | `RateLimiting:TokenLimit` (100), `TokensPerPeriod` (50/s), `Strict:*` (20, 10/min), `Redis:Configuration` |
| Idempotency-Key | Required on the three wallet money movements: `400` without one, before forwarding | `Idempotency:RequiredOn` |
| Timeouts | `standard` 30 s, `reports` 60 s (analytics), none on `/realtime`; `504` | `RequestTimeouts:Policies` |
| Body size | `413` over 1 MiB | `Limits:MaxRequestBodySize` |
| Headers | `nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` unless set, no `Server`, HSTS only over TLS; `X-Read-After` passed both ways | `SecurityHeaders:*` |
| CORS | Listed browser origins; exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`, `X-Read-After` | `Cors:AllowedOrigins` |
| Health | `/health/ready` from YARP's active checks, per service | `Health:RequiredClusters` |
| Auth | Optional edge check of Chabi tokens (same `Auth:*`), the `operator` role on `/screening`, `/payout`, `/analytics`, `/accounting`; `/realtime` and `/health/*` anonymous | `Auth:Enabled` |

With `scale`, `compose.gateway.scale.yml` runs two gateway replicas behind HAProxy (`gateway-lb`, which keeps
`:18090`; `devops/gateway/haproxy.cfg`).

**Clients:** all client traffic goes through the gateway. The web client's server-side proxy sends `/backend/kyc` and
`/backend/wallet` to `http://gateway:8080/kyc` and `/wallet` (`GATEWAY_URL`) and turns a rewritten `Location` into its
own `/backend/...` path; its browser opens live updates at `ws://localhost:18090/realtime/ws`. The mobile app derives
`/kyc`, `/wallet` and `/realtime/ws` from one `GATEWAY_URL`. The message sandbox (a dev tool) and Chabi stay direct.
`WEB_KYC_API_URL` / `WEB_WALLET_API_URL` (or the app's `KYC_API_URL` / `WALLET_API_URL`) bypass the gateway for one
service. The web proxy sends the browser's address as `X-Forwarded-For`, so without edge auth each browser has its
own address bucket; with `identity` each signed-in user has their own.

## 3.12 Identity: Chabi

[Chabi](https://github.com/rabbicse/chabi) (Go) owns users, passwords, sessions, roles and permissions; it is not a
service in this repository. The compose overlay `identity` builds it from its repository at `CHABI_GIT_REF` (no
published image yet), stores data in database `identity` through PgBouncer, keeps signing keys in volume
`kyc-chabi-data`, writes emails to its log, and runs `identity-init` on every start to create tenant `wallet`, the
permissions, the `operator` role and the public application `wallet-app`. Token flow, roles and dev tokens are in
chapter 7.

## 3.13 Message sandbox (Go tool)

`tools/message-sandbox` is a fake email and SMS provider: SMTP on `:1025` (any `AUTH` accepted), `POST /sms/send`, an
inbox page at `/`, and a JSON API: `GET /api/messages?to=&channel=&limit=`, `GET /api/messages/{id}`,
`DELETE /api/messages`, `GET /healthz`. In compose (overlay `notification`) it is on `http://localhost:18099` with SMTP
on `localhost:11025`. Messages are kept in memory (bounded by `SANDBOX_MAX_MESSAGES`, 1000) or in PostgreSQL with
`SANDBOX_POSTGRES_DSN`. **Chaos settings** `SANDBOX_SMTP_DELAY` and `SANDBOX_SMTP_FAILURE_RATE` (compose:
`MESSAGE_SANDBOX_SMTP_DELAY`, `MESSAGE_SANDBOX_SMTP_FAILURE_RATE`) make SMTP slow or refuse a share of messages with a
transient `451`, to watch Notification retry and dead-letter.
