# Idempotency

Every request and every message in the wallet can arrive more than once: clients retry after a timeout, the outbox
relays publish at least once, Kafka redelivers after a rebalance or a crash before the offset commit, and partner calls
time out without telling us whether they worked. This page is the rule every service follows so that a retry is
always safe, and where each service applies it. Each service's README has the details.

## The three rules

### 1. Requests: `Idempotency-Key`

Every `POST` that creates something or starts work accepts an `Idempotency-Key` header (1 to 200 characters), scoped
to the caller and the operation.

| Situation | Answer |
|---|---|
| New key | The request runs; the key, the request's hash and the response are stored in the **same transaction** as the change |
| Same key, same body | The stored status and body again, with header `Idempotency-Replayed: true`; nothing changes |
| Same key, different body | `422` problem |
| Same key, first request still running | `409` (with `Retry-After` where the service knows the lease) |
| Key older than 24 h | Expired: it no longer answers, and a cleanup deletes it |

Ownership and authorization are checked **before** a replay, so another user's key never returns someone else's
response. `PUT`, `DELETE` and state transitions are safe to repeat by design (see KYC below).

### 2. Messages: inbox plus business state

Delivery is at least once. Each consumer runs behind Mehedi.EventBus.Outbox's inbox, which drops a repeated
`event-id` in the same transaction as the handler's change. The inbox is not enough on its own: its rows are pruned,
and a producer can publish the same fact under a new id. So every handler is also idempotent on **business state**:

- it finds the thing the message is about by its business key (customer, wallet, transfer, withdrawal, payout id),
  backed by a unique index;
- a message for something already in the target state is a no-op, never an exception (an exception would end in the
  dead-letter topic);
- a late or contradicting message for something already finished is logged as a warning and ignored;
- out-of-order messages are recognised by time or version (KYC's `DetailsChangedAt`, Screening's details version).

Events a service publishes have **stable ids** where a re-run could publish them again (Screening's `screeningId`,
Payout's ids derived from the payout id), and the outbox row's primary key is the event id, so a second, contradicting
event can never be staged.

### 3. Partner calls: a fixed key, and "unknown" is not "failed"

A call to something outside the service's transaction (a card gateway, a bank, an SMTP server) is made with a fixed
key, so a retry cannot charge, pay or send twice. The key and the attempt are committed **before** the call. The card
gateway and the bank live in the Partners service and are "called" through Kafka: the request is an outbox row
committed with the attempt, and the answer is an event on a result topic, so there is no crash window between the two. A timeout
or a crash mid-call means the outcome is unknown: the call is repeated with the same key until the partner answers
definitively. It is never treated as a failure, because compensating (releasing a hold) after a payment that did
happen would pay twice.

## Where each service applies them

| Service | Requests | Messages | Partner calls |
|---|---|---|---|
| **KYC** | Optional `Idempotency-Key` on every creating `POST` (register, `/async`, document upload URL, complete), stored atomically with the change in the metadata of the customer stream's event and indexed in `idempotency_keys` (write DB, both providers); a keyed registration derives the customer id from the key, so a concurrent repeat collides on the stream; `/async` keeps the key and a payload hash on the job row. Transitions are idempotent by state: verify on verified, reject with the same reason, delete on deleted and an unchanged update give `204` and publish nothing; a contradicting decision is still `409` | Projections write the current snapshot, so a late or repeated event is harmless; a screening result for a customer no longer pending, or older than `DetailsChangedAt`, is ignored; `CreateCustomerJob` registers under `job:{jobId}`, so a rerun replays the same customer | none (documents go straight to MinIO by presigned URL) |
| **Wallet** | `Idempotency-Key` on top-up, transfer and withdrawal, scoped per wallet and operation; expiry 24 h (`Idempotency:KeyLifetime`) with `IdempotencyKeyCleanupService` | One wallet per customer on `kyc.customer-verified.v1`; the wallet's status follows KYC's lifecycle in `occurred-on` order (`StatusAsOf`: an older updated/rejected/verified changes nothing); a finished transfer or withdrawal ignores later or contradicting screening and payout results; ledger `(posting_id, wallet_id)` is unique, so nothing is posted twice | Top-up: one transaction stores the key (`202` response), the Pending top-up and `wallet.card-charge-requested.v1`; the top-up id is the card gateway's key; the charge result credits the top-up once (a finished top-up ignores a later result) |
| **Screening** | `Idempotency-Key` required on `POST /api/sanctions` (per caller), in `idempotency_keys` with the entry, 24 h with `IdempotencyKeyCleanupService`; `PUT`/`DELETE` idempotent by state. The CDC indexer writes with the row's LSN as external version, so a replayed or reordered change never overwrites a newer one | One check per customer details version (KYC's `occurred-on`); an older version after a newer one is skipped; a transfer is screened once (unique transfer id) and a repeated request re-sends the stored result under the same event id | none |
| **Payout** | Read only | One payout per withdrawal (unique withdrawal id) | Each attempt is `payout.bank-payment-requested.v1` with the payout id as the bank's key, committed with the attempt (`outcome_unknown`); no answer within `BankTimeout` is asked again with the same key, even past `MaxAttempts`; an `unavailable` answer for an older attempt is ignored |
| **Partners** | No API | Inbox by event id, then the partner's key: one `fake_card.charges` row per top-up id and one `fake_bank.payments` row per payout id (primary keys); the first definitive answer is stored and a repeated request re-sends it under the same stable event id (outbox row re-armed); a known key with another amount is refused (`idempotency-key-mismatch` / `idempotency-key-reused`) | It is the partner: it answers each key once, definitively (a 503 is not remembered) |
| **Notification** | No API | Emails are deduplicated by a business key (template + wallet, top-up, transfer or withdrawal id), not only the event id | `Sending` is committed before SMTP and each email has a stable `Message-ID`; a crash between the send and the commit re-sends (at least once, by decision) |
| **Audit** | Read only | `audit_events_v2` is a `ReplacingMergeTree` keyed by event id whose version is the first recording, read with `FINAL`; a message without a valid `event-id` goes to `audit.dlq` | none |
| **Accounting** | Read only, except `POST /api/journal-entries/{id}/reversal` (`accounting:adjust`), idempotent by state: an entry has at most one reversal, so a repeat returns the existing one (`200`), even under concurrency (unique `(kind, source_id)`) | Inbox by event id, then a business key: one entry per `(kind, source id)` (unique index) with a stable id derived from them, so a redelivery or the same fact under a new event id posts nothing; results that arrive before their hold, or contradict a finished saga, are posted or flagged without double counting; append-only tables (triggers) | none |
| **Analytics** | Read only | Facts are `ReplacingMergeTree` keyed by event id, read with `FINAL`; the daily aggregates are recomputed from them by refreshable views that count business ids (transfer, withdrawal, customer, screening, top-up), so a redelivery or the same fact under a new event id never double counts; a message that breaks the contract goes to `analytics.dlq` | none |

## Known limits

- A top-up whose card charge result never arrives stays `Pending`, and a withdrawal whose payout never ends keeps its
  hold. Wallet never fails either on a timeout (the gateway may have charged, the bank may still pay); it reports them:
  gauges for pending top-ups and withdrawals and the alerts `TopUpsStuckPending` and `WithdrawalsStuckPending`
  (Wallet README). A transfer Screening never answers is different: nothing has left the wallet, so after
  `Sagas:TransferTimeout` it is rejected (`screening-timeout`) and its hold released; a late result is ignored.
- A payout whose bank never answers definitively stays `Pending` and keeps Wallet's hold open. That is the safe side
  for money, and it is watched: Payout.Worker reports `payout.pending.stuck.count` (pending longer than
  `Payout:Monitoring:StuckAfter`, 15 minutes in Docker) and the Prometheus alert `PayoutsStuckPending` fires when it
  stays above 0 for 2 minutes (Payout README, *Stuck payouts*). Resolving one is manual: nothing moves it to a
  review state yet, and without an Alertmanager the alert is only shown, not sent.
- Notification's crash window is at least once: the message sandbox does not deduplicate by `Message-ID`, so a crash
  between the SMTP send and the commit shows two emails there.
- Expired keys can be reused: after 24 h the same `Idempotency-Key` starts a new operation.

## Tests

Each service tests its own rules (replay, `422`, `409` in flight, duplicate and out-of-order messages, crash windows)
in its unit, API and Testcontainers suites. The storyline suite
([`tests/Storyline.EndToEndTests`](../tests/Storyline.EndToEndTests/README.md)) checks the top-up replay and `422`
end to end against the running stack.
