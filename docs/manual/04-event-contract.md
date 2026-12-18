# 4. The event contract

Services share no code and no database, so the event contract is the agreement between them: topics, keys, event
names, payload fields, headers and dead letters. A service that follows it can be written in any language; the Go
Audit, Analytics and Realtime services are the proof. The authoritative page is `docs/events.md`; every topic is
created up front by `kafka-init` from `devops/kafka/topics.txt`. Change the two together.

![Events and topics: who produces and who consumes each topic](../wallet/diagrams/events-dataflow.svg)

## 4.1 Topics

| Topic | Key | Partitions | Retention | Producer | Consumers |
|---|---|---|---|---|---|
| `kyc.customers` | customerId | 3 | 7 days | KYC | KYC.Worker (`kyc-projections`, all), Screening (created, updated, deleted), Wallet (verified), Notification (rejected), Audit, Analytics, Realtime (verified, rejected, deleted) |
| `screening.requests` | transferId | 3 | 7 days | Wallet | Screening, Accounting, Audit, Analytics |
| `screening.results` | customerId or transferId | 3 | 7 days | Screening | KYC.Worker (`kyc-screening`, customer results), Wallet (transfer results), Audit, Analytics |
| `wallet.events` | walletId (transfers: the sender's) | 3 | 7 days | Wallet | Notification, Accounting, Audit, Analytics, Realtime |
| `payout.requests` | withdrawalId | 3 | 7 days | Wallet | Payout, Accounting, Audit, Analytics |
| `payout.results` | withdrawalId | 3 | 7 days | Payout | Wallet, Accounting, Audit, Analytics |
| `partners.card-charge-requests` | topUpId | 3 | 7 days | Wallet | Partners (fake card gateway), Audit, Analytics |
| `partners.card-charge-results` | topUpId | 3 | 7 days | Partners | Wallet, Audit, Analytics |
| `partners.bank-payment-requests` | payoutId | 3 | 7 days | Payout | Partners (fake bank), Audit, Analytics |
| `partners.bank-payment-results` | payoutId | 3 | 7 days | Partners | Payout, Audit, Analytics |

Every hop between components goes through Kafka, the partners included: the card gateway and the bank run in the
Partners service, which Wallet and Payout reach only through the four `partners.*` topics, as request/result pairs
keyed by the partner's idempotency key (the top-up id, the payout id).

Why these numbers:

- **Key = the aggregate the events are about.** Kafka keeps order per partition, so all events of one customer,
  wallet, transfer or withdrawal are read in the order they were written. Keys are lower-case UUID strings.
- **3 partitions** for every domain topic: enough to show consumer-group scaling (up to three instances share a
  topic), small enough for a laptop. Adding partitions later moves keys and breaks per-key ordering, so `kafka-init`
  never changes an existing topic.
- **7 days retention**: a consumer down for a few days catches up, and a new consumer group (Audit, Analytics) sees a
  week of history. The owning service's database remains the source of truth; Kafka is not an archive.
- **Replication factor 1**: the compose broker is a single node. A real cluster would use 3 with
  `min.insync.replicas=2`.

### 4.1.1 Topics that are not part of the contract

| Topic | Owner | What it is |
|---|---|---|
| `screening.cdc.sanctions_entries` (compacted), `screening.cdc.screening_checks` (7 days) | Screening | Debezium row images of Screening's own tables, read only by its indexer (group `screening-indexer`) |
| `__debezium-heartbeat.screening.cdc`, `screening-connect.{configs,offsets,status}` | Screening | Debezium heartbeats and Kafka Connect's own state |
| `realtime.owners` (compacted, kept forever) | Realtime | Private customer → owner index; a tombstone on `kyc.customer-deleted.v1` |

They carry no `event-*` headers and make no versioning promise; no other service may consume them, and Audit and
Analytics deliberately do not.

## 4.2 Headers

Every message on every topic carries the same headers (UTF-8 strings), written by Mehedi.EventBus in .NET; a service
in another language writes and reads exactly these.

| Header | Value | Example |
|---|---|---|
| `event-name` | Wire name `<area>.<event>.v<n>` | `kyc.customer-created.v1` |
| `event-id` | UUID (version 7 from .NET: time-ordered) | `0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77` |
| `occurred-on` | When the fact happened, ISO 8601 UTC | `2026-12-16T09:30:00.1234567Z` |
| `traceparent` | W3C trace context (optional) | `00-4bf92f35…-00f067aa…-01` |
| `tracestate` | W3C trace state, when there is one (optional) | |

Rules:

- **Consumers dispatch on `event-name`**, never on a CLR type name or the payload's shape.
- **`event-id` is the idempotency key.** Every consumer records the ids it has processed (an inbox table in the same
  transaction, or an idempotent store such as a `ReplacingMergeTree`) and is also idempotent on business state.
- **`occurred-on` is the business time**, not the publish time. A replayed event keeps its original id and time.
- A consumer continues the trace from `traceparent`, so one trace follows a request through every service in Jaeger.

## 4.3 Payload conventions

UTF-8 JSON, camelCase property names, read case-insensitively. .NET events also repeat `eventId` and `occurredOnUtc`
in the body; the headers are authoritative. Types: `uuid` (lower-case string), `string`, `int`, `long`, `timestamp`
(ISO 8601 UTC). **Money is always `amount` (`long`, minor units) plus `currency` (ISO 4217, `BDT` only).** No
floating point for money.

### 4.3.1 Personal data

- Only `kyc.customer-created.v1` and `kyc.customer-updated.v1` carry personal data: `firstName` and `lastName`,
  because Screening matches the name. Never the date of birth, address, documents or a rejection reason.
- Every other event carries ids, statuses, reason codes, amounts and times only. The one other id that crosses
  services is `ownerId` (the Chabi `sub`) on `kyc.customer-verified.v1`: pseudonymous, carried by no other event.
- Screening stores the normalised name and erases it after 30 days. Audit never reads payloads. Realtime reads ids
  only. Analytics never decodes the name, `ownerId`, `beneficiaryRef` or `bankReference`. Accounting reads money
  events only.
- A new event that needs personal data is a design change: discuss it, document it in `docs/events.md`, keep it to
  the minimum one consumer needs.

## 4.4 Events

### 4.4.1 `kyc.customers` (KYC)

| Event | When | Payload |
|---|---|---|
| `kyc.customer-created.v1` | A customer registered (`Pending`) | `customerId`, `firstName`, `lastName`, `status` (`Pending`) |
| `kyc.customer-updated.v1` | Details changed; the customer is `Pending` again and must be re-screened | `customerId`, `firstName`, `lastName`, `status` (`Pending`) |
| `kyc.customer-verified.v1` | KYC passed | `customerId`, `ownerId` (string or null) |
| `kyc.customer-rejected.v1` | KYC failed (the reason stays in KYC) | `customerId` |
| `kyc.customer-document-uploaded.v1` | A document was uploaded and matched what was declared | `customerId`, `documentId`, `kind` (`IdentityDocument`, `Selfie`, `ProofOfAddress`) |
| `kyc.customer-deleted.v1` | A customer was soft deleted; consumers should forget it | `customerId` |

```json
{
  "customerId": "6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44",
  "firstName": "Rahim",
  "lastName": "Uddin",
  "status": "Pending",
  "eventId": "0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77",
  "occurredOnUtc": "2026-12-16T09:30:00.1234567Z"
}
```

`ownerId` was added to `kyc.customer-verified.v1` as an optional field (an additive change, so the event stays v1). A
customer registered with auth off has no owner; Wallet then opens a wallet only operators can use.

### 4.4.2 `screening.results` (Screening)

| Event | When | Payload |
|---|---|---|
| `screening.customer-cleared.v1` | A customer's name matched nothing | `screeningId`, `customerId` |
| `screening.customer-flagged.v1` | A customer's name matched the list | `screeningId`, `customerId`, `reasonCode` (`sanctions-match`) |
| `screening.transfer-cleared.v1` | A transfer passed every rule | `screeningId`, `transferId` |
| `screening.transfer-flagged.v1` | A transfer broke a rule | `screeningId`, `transferId`, `reasonCode` (`amount-over-limit`, `recipient-flagged`, `sender-flagged`) |

A result's `event-id` is its `screeningId`, so a re-sent result is the same message. A transfer is screened once; a
repeated request gets the stored result unchanged.

### 4.4.3 `screening.requests` (Wallet)

| Event | When | Payload |
|---|---|---|
| `wallet.transfer-screening-requested.v1` | A transfer was accepted and the sender's funds are on hold | `transferId`, `senderWalletId`, `senderCustomerId`, `recipientWalletId`, `recipientCustomerId`, `amount`, `currency` |

The event name keeps the producer's prefix (`wallet.`) although the topic is named after its consumer: the topic is
Screening's inbox for requests.

### 4.4.4 `wallet.events` (Wallet)

| Event | When | Payload |
|---|---|---|
| `wallet.opened.v1` | A wallet opened for a verified customer, balance zero | `walletId`, `customerId`, `currency` |
| `wallet.topped-up.v1` | A top-up was credited | `walletId`, `customerId`, `topUpId`, `amount`, `currency`, `balance` (after the credit) |
| `wallet.transfer-completed.v1` | A transfer posted to both wallets | `transferId`, `senderWalletId`, `senderCustomerId`, `recipientWalletId`, `recipientCustomerId`, `amount`, `currency` |
| `wallet.transfer-rejected.v1` | Screening flagged a transfer, or did not answer within `Sagas:TransferTimeout` (`screening-timeout`); the hold was released | `transferId`, `senderWalletId`, `senderCustomerId`, `amount`, `currency`, `reasonCode` |
| `wallet.withdrawal-completed.v1` | The bank paid out; the hold was captured | `withdrawalId`, `walletId`, `customerId`, `amount`, `currency` |
| `wallet.withdrawal-failed.v1` | The payout failed; the hold was released | `withdrawalId`, `walletId`, `customerId`, `amount`, `currency`, `reasonCode` |
| `wallet.top-up-declined.v1` | The card gateway declined a top-up; nothing was credited (added later, additive) | `walletId`, `customerId`, `topUpId`, `amount`, `currency`, `reasonCode` |

A top-up is asynchronous: `POST .../top-ups` answers `202` once the `Pending` top-up and
`wallet.card-charge-requested.v1` are stored; `wallet.topped-up.v1` or `wallet.top-up-declined.v1` follows the card
gateway's answer.

### 4.4.5 `payout.requests` (Wallet)

| Event | When | Payload |
|---|---|---|
| `wallet.payout-requested.v1` | A withdrawal was accepted and the funds are on hold | `withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` (at most 128 characters; opaque; never logged) |

### 4.4.6 `payout.results` (Payout)

| Event | When | Payload |
|---|---|---|
| `payout.succeeded.v1` | The bank accepted the payout | `payoutId`, `withdrawalId`, `attempts`, `bankReference` |
| `payout.failed.v1` | The bank declined, or every attempt failed | `payoutId`, `withdrawalId`, `attempts`, `reasonCode` (`bank-declined`, `attempts-exhausted`) |

Event ids are stable, derived from the payout id and the event name. `attempts` can exceed `MaxAttempts`, because a
payout whose last attempt timed out is asked again until the bank answers definitively.

### 4.4.7 The partners topics (Wallet, Payout, Partners)

| Topic | Event | Payload |
|---|---|---|
| `partners.card-charge-requests` | `wallet.card-charge-requested.v1` | `topUpId`, `walletId`, `amount`, `currency` |
| `partners.card-charge-results` | `partners.card-charge-approved.v1` | `topUpId`, `amount`, `currency`, `cardReference` |
| | `partners.card-charge-declined.v1` | `topUpId`, `amount`, `currency`, `reasonCode` (`card-declined`, `idempotency-key-mismatch`) |
| `partners.bank-payment-requests` | `payout.bank-payment-requested.v1` (one per attempt) | `payoutId`, `attempt`, `amount`, `currency`, `beneficiaryRef` |
| `partners.bank-payment-results` | `partners.bank-payment-accepted.v1` | `payoutId`, `attempt`, `bankReference` |
| | `partners.bank-payment-declined.v1` | `payoutId`, `attempt`, `code` (`account-closed`, `idempotency-key-reused`) |
| | `partners.bank-payment-unavailable.v1` | `payoutId`, `attempt`, `code` (`unavailable`) |

The top-up id and the payout id are the partners' idempotency keys. A definitive answer is stored by Partners and
re-sent for a repeated key under the same `event-id` (derived from the event name and the key), so the caller's inbox
drops the copy. Payout waits `BankTimeout` for an answer; no answer is an unknown outcome, asked again with the same
key, never failed.

## 4.5 Dead letters

A consumer retries a failing message with backoff; after the last attempt it publishes it to a dead-letter topic and
moves on, so one bad message never blocks a partition. **Nothing reads a dead-letter topic automatically**: inspect
it, fix the cause, replay (chapter 11). The rule is one dead-letter topic per consuming service, `<service>.dlq`, set
with `Messaging:Consumer:DeadLetterTopic`.

| Topic | Written by |
|---|---|
| `kyc.customers.dlq` | KYC.Worker, group `kyc-projections` (the EventBus default `{topic}.dlq`) |
| `kyc.dlq` | KYC.Worker's screening-results consumer, group `kyc-screening` |
| `screening.dlq` | Screening.Worker, group `screening` |
| `wallet.dlq` | Wallet.Worker, group `wallet` |
| `payout.dlq` | Payout.Worker, group `payout` |
| `notification.dlq` | Notification.Worker, group `notification` |
| `accounting.dlq` | Accounting.Worker, group `accounting` |
| `partners.dlq` | Partners.Worker, group `partners` |
| `audit.dlq` | Audit: messages that can never be audited |
| `analytics.dlq` | Analytics: a bad envelope or a payload that breaks the contract |

Dead-letter topics have 1 partition and 30 days retention. A dead-lettered message keeps the original key, payload and
event headers and adds:

| Header | Value |
|---|---|
| `dlq-error` | The last error message (truncated to 1000 characters) |
| `dlq-error-type` | The exception type, or the Go error kind |
| `dlq-source-topic` | The topic it was read from |
| `dlq-source-position` | `<topic>[<partition>]@<offset>`, for example `kyc.customers[2]@41` |
| `dlq-consumer` | The consumer group that gave up |
| `dlq-attempts` | How many attempts were made |

## 4.6 Versioning

- **Wire names are `<area>.<event>.v<n>`**: lower case, kebab-case event, the producing service's area first. Audit
  rejects a name without a version suffix.
- **Additive changes keep the name.** Adding an optional field is not breaking; consumers ignore unknown fields and
  must never fail on one.
- **A breaking change is a new event**: publish `…v2` side by side with `…v1` on the same topic, move every consumer
  to v2, then stop publishing v1 and say so in the contract. Never change what an existing name means.
- **Topics are never renamed or repartitioned in place.** A new layout is a new topic, migrated like a new version.
- A contract change updates, in the same change: `docs/events.md`, `devops/kafka/topics.txt` (new topic), the
  producer's event classes, the consumers' handlers, `AUDIT_KAFKA_TOPICS` (`compose.audit.yml`) and
  `ANALYTICS_KAFKA_TOPICS` (`compose.analytics.yml`) for a new domain topic, and a decoder in
  `microservices/Analytics/internal/application/contract.go` for an event analytics should count.
