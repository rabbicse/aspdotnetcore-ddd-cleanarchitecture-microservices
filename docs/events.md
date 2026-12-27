# Event contract

The single contract between the services of the digital wallet ([design](wallet/README.md)). Services share no code
and no database, so this page is the agreement: topics, keys, event names, payload fields, headers and dead letters.
A service that follows it can be written in any language; the Go audit trail is the proof.

Status: **in use** means the code publishes or consumes it today. Every topic and event on this page is in use, so a
change follows the versioning rules below.

Every topic here is created up front by `kafka-init` (list: [`devops/kafka/topics.txt`](../devops/kafka/topics.txt));
see [devops/README.md](../devops/README.md#kafka-topics). Change this page and that file together.

## Topics

| Topic | Key | Partitions | Retention | Producer | Consumers | Status |
|---|---|---|---|---|---|---|
| `kyc.customers` | customerId | 3 | 7 days | KYC | KYC.Worker (`kyc-projections`, all), Screening (created, updated, deleted), Wallet (verified, updated, rejected, deleted), Notification (rejected), Audit (all), Analytics (all), Realtime (verified, rejected, deleted) | in use |
| `screening.requests` | transferId | 3 | 7 days | Wallet | Screening, Accounting, Audit, Analytics | in use |
| `screening.results` | customerId (customer events) or transferId (transfer events) | 3 | 7 days | Screening | KYC.Worker (`kyc-screening`, customer results), Wallet (transfer results), Audit, Analytics | in use |
| `wallet.events` | walletId (transfers: the sender's wallet) | 3 | 7 days | Wallet | Notification, Accounting, Audit, Analytics, Realtime; Wallet itself (activity feed, opt-in) | in use |
| `wallet.transfer-legs` | recipientCustomerId (credit requests) or senderCustomerId (their answers) | 3 | 7 days | Wallet | Wallet (Wallet.Worker, group `wallet`), Audit | in use |
| `payout.requests` | withdrawalId | 3 | 7 days | Wallet | Payout, Accounting, Audit, Analytics | in use |
| `payout.results` | withdrawalId | 3 | 7 days | Payout | Wallet, Accounting, Audit, Analytics | in use |
| `partners.card-charge-requests` | topUpId | 3 | 7 days | Wallet | Partners (fake card gateway), Audit, Analytics (subscribed, not decoded) | in use |
| `partners.card-charge-results` | topUpId | 3 | 7 days | Partners | Wallet, Audit, Analytics (subscribed, not decoded) | in use |
| `partners.bank-payment-requests` | payoutId | 3 | 7 days | Payout | Partners (fake bank), Audit, Analytics (subscribed, not decoded) | in use |
| `partners.bank-payment-results` | payoutId | 3 | 7 days | Partners | Payout, Audit, Analytics (subscribed, not decoded) | in use |

Dead-letter topics are listed under [Dead letters](#dead-letters).

**Every hop between components goes through Kafka**, the partners included: the card gateway and the bank are not
called over HTTP or in-process. They run in the Partners service ([microservices/Partners](../microservices/Partners/README.md)),
which Wallet and Payout reach only through the four `partners.*` topics, as request/result pairs keyed by the
partner's idempotency key (the top-up id, the payout id).

Why these numbers:

- **Key = the aggregate the events are about.** Kafka keeps order per partition, so all events of one customer, wallet,
  transfer or withdrawal are read in the order they were written. Keys are lower-case UUID strings (`Guid.ToString()`).
- **3 partitions** for every domain topic: enough to show consumer-group scaling (up to three instances share a topic),
  small enough for a laptop. It is also what `Messaging:Consumer:CreateMissingTopics` in Mehedi.EventBus creates, so
  a topic looks the same whichever created it. Adding partitions later moves keys to other partitions and breaks
  per-key ordering for in-flight events; `kafka-init` therefore never changes an existing topic.
- **7 days** retention (`retention.ms=604800000`): a consumer that was down for a few days catches up from its topic,
  and a new consumer group (for example Audit, which starts from the earliest offset) sees a week of history. The
  owning service's database and outbox remain the source of truth; Kafka is not an archive.
- **Replication factor 1**: the compose broker is a single node. A real cluster would use 3 with `min.insync.replicas=2`.

### Realtime: a fan-out, not a processor

Realtime ([microservices/Realtime](../microservices/Realtime/README.md)) pushes WebSocket notifications to the users the
events concern. It changes no business state, so it has **no inbox and no dead-letter topic**, and delivery to a socket
is **best effort**: its dispatcher reads `kyc.customers` and `wallet.events` from the end on every replica without a
consumer group and commits nothing; clients re-read their state on every (re)connect. Consumer group **`realtime`**
reads `kyc.customers` from the earliest offset to keep the private compacted topic **`realtime.owners`** (key
customerId, value `{"ownerId":…}`, a tombstone on `kyc.customer-deleted.v1`) in step. Like the CDC topics below,
`realtime.owners` is not part of this contract; no other service reads it. An event that breaks the contract is
logged and skipped.

### Wallet's activity feed: a projection of its own events

With the `scylla` overlay, Wallet.Worker also reads `wallet.events` in the consumer group **`wallet-activity`** and
upserts each event into a per-wallet feed on ScyllaDB (`GET /api/wallets/{id}/activity`). The rows are keyed by event
id, so it needs **no inbox**: a redelivery, or a replay after resetting the group to the earliest offset, rewrites the
same rows. While ScyllaDB is unreachable it waits and retries the same event rather than dead-lettering it; an event
it cannot handle for another reason goes to `wallet.dlq` after its attempts. It reads only the fields above; nothing
new is added to the payloads.

### Not events: change data capture topics

`kafka-init` also creates topics that are **not part of this contract**: Screening's change data capture
(`screening.cdc.sanctions_entries`, `screening.cdc.screening_checks`, written by Debezium from Screening's own tables),
Debezium's heartbeat topic and Kafka Connect's state (`screening-connect.{configs,offsets,status}`). They carry row
images (schema = table, no `event-*` headers, no versioning promise), are read only by Screening.Worker's indexer
(group `screening-indexer`) to keep its Elasticsearch read model in step, and may change with any Screening migration.
No other service may consume them, and the Audit and Analytics services do not: an audit trail of integration events
records facts other services rely on, a CDC topic is a service's private replication stream. Integration events still
leave through the outbox. See the Screening README, "Change data capture (CDC) and search".

## Headers

Every message on every topic carries the same headers (UTF-8 strings), written by Mehedi.EventBus in .NET. A service
in another language writes and reads exactly these.

| Header | Value | Example |
|---|---|---|
| `event-name` | the wire name, `<area>.<event>.v<n>` | `kyc.customer-created.v1` |
| `event-id` | UUID (version 7 from .NET: time-ordered), 36 characters | `0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77` |
| `occurred-on` | when the fact happened, ISO 8601 UTC (round-trip format) | `2026-12-16T09:30:00.1234567Z` |
| `traceparent` | W3C trace context of the operation that raised the event (optional) | `00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01` |
| `tracestate` | W3C trace state, when there is one (optional) | |

Rules:

- **Consumers dispatch on `event-name`**, never on a CLR type name or the payload's shape.
- **`event-id` is the idempotency key.** Delivery is at least once (transactional outbox), so every consumer records the
  ids it has processed (an inbox table in the same transaction as its own change, or an idempotent store such as
  Audit's `ReplacingMergeTree`) and skips a repeat. The inbox is not enough on its own (its rows are pruned, and a
  producer may publish the same fact under a new id), so every handler is also idempotent on business state; see
  [idempotency.md](idempotency.md).
- **`occurred-on` is the business time**, not the publish time. A replayed event keeps its original id and time.
- A consumer continues the trace from `traceparent`, so one trace follows a request through every service in Jaeger.

## Payload

UTF-8 JSON with camelCase property names (System.Text.Json web defaults), read case-insensitively. .NET events also
repeat `eventId` and `occurredOnUtc` in the body (base class `IntegrationEvent`); the headers are authoritative, and a
consumer in another language may ignore those two fields.

Types used below: `uuid` = lower-case UUID string; `string`; `int` = 32-bit integer; `long` = 64-bit integer;
`timestamp` = ISO 8601 UTC string. Money is always `amount` (`long`, **minor units**: poisha, so 1 BDT = 100) plus
`currency` (`string`, ISO 4217, `BDT` only). No floating point for money.

### Personal data

- Only **`kyc.customer-created.v1`** and **`kyc.customer-updated.v1`** carry personal data: the customer's
  `firstName` and `lastName`, because Screening matches the name against the sanctions list. Never the date of birth,
  the address, documents or a rejection reason.
- **Every other event carries ids, statuses, reason codes, amounts and times only.** A customer is referred to by
  `customerId`. The one other id that crosses services is the owner's: **`kyc.customer-verified.v1`** carries
  `ownerId`, the Chabi subject (`sub`) of the user who registered the customer, so Wallet can let that user, and only
  that user, use the wallet. It is a pseudonymous id, not personal data in itself; no other event carries it.
  Notification derives a fake address from the id, `customer-{customerId}@wallet.example` (`wallet.example` is
  reserved for examples, RFC 2606); it never receives a name or an email.
- **Screening stores the name and owns its retention:** the normalised name on its check, erased 30 days after the
  check (Screening README, "The name purge") or at once on `kyc.customer-deleted.v1`; its internal CDC topic `screening.cdc.screening_checks` keeps the name
  for 7 days only and the search index loses it with the purge.
- **Audit never reads payloads.** It stores the envelope (headers, key, topic, partition, offset) only, so the name in
  the two KYC events never reaches the audit trail.
- **Realtime reads ids only.** Its payload type has fields for ids and `ownerId` alone; `ownerId` goes into its private
  customer → owner index (`realtime.owners`) and is never sent to a client. Its WebSocket notifications carry the
  event type, ids, a status and `occurredOn`: no names, amounts or reason codes ([microservices/Realtime](../microservices/Realtime/README.md)).
- **Analytics reads payloads but drops what is personal.** Its payload types have no field for `firstName`,
  `lastName`, `ownerId`, `beneficiaryRef` or `bankReference`, so they are never decoded, and it refuses free text in
  reason codes and statuses ([microservices/Analytics](../microservices/Analytics/README.md#personal-data)).
- **Partners reads the beneficiary reference, and keeps none of it.** `payout.bank-payment-requested.v1` carries
  `beneficiaryRef` (as `wallet.payout-requested.v1` does) because the bank needs the destination; the fake bank looks
  only at its demo prefix and neither stores nor logs it. Its results carry ids, a code and the bank's reference.
- **Accounting reads money events only.** Its payload types have no field for `beneficiaryRef` or `bankReference`;
  it stores ids, amounts, currencies and times
  ([microservices/Accounting](../microservices/Accounting/README.md#posting-rules)).
- A new event that needs personal data is a design change: discuss it, document it here, and keep it to the minimum
  one consumer needs.

## Events

### `kyc.customers` (KYC, in use)

Source: `microservices/KYC/src/Application/KYC.Application/UseCases/Customers/IntegrationEvents/CustomerIntegrationEvents.cs`.

| Event | When | Payload | Status |
|---|---|---|---|
| `kyc.customer-created.v1` | a customer registered (`Pending`) | `customerId` uuid, `firstName` string, `lastName` string, `status` string (`Pending`) | in use |
| `kyc.customer-updated.v1` | a customer's details changed; the customer is `Pending` again and must be re-screened | `customerId` uuid, `firstName` string, `lastName` string, `status` string (`Pending`) | in use |
| `kyc.customer-verified.v1` | KYC passed | `customerId` uuid, `ownerId` string or null (the Chabi subject that registered the customer; null when it was registered with auth off; a pseudonymous id, not personal data) | in use |
| `kyc.customer-rejected.v1` | KYC failed (the reason stays in KYC) | `customerId` uuid | in use |
| `kyc.customer-document-uploaded.v1` | a customer document was uploaded and matched what was declared | `customerId` uuid, `documentId` uuid, `kind` string (`IdentityDocument`, `Selfie`, `ProofOfAddress`) | in use |
| `kyc.customer-deleted.v1` | a customer was deleted (soft delete); consumers should forget it | `customerId` uuid | in use |

`status` is the `KYCStatus` name (`Pending`, `Verified`, `Rejected`); today it is always `Pending` on these two events.

Wallet follows the customer's lifecycle: `kyc.customer-updated.v1` (back to `Pending`) and `kyc.customer-rejected.v1`
suspend the wallet (no new top-up, transfer out, withdrawal or transfer in; its own sagas in flight still settle,
but a transfer in flight to it is rejected with `recipient-unavailable` and the sender keeps the money),
`kyc.customer-verified.v1` reactivates it, and `kyc.customer-deleted.v1` closes it for good. Wallet reads only
`customerId` from these events: its consumed records declare no name field, so the name is never read or stored.
A `kyc.customer-updated.v1` that Wallet fails to handle is dead-lettered whole, name included, to `wallet.dlq` (as it
already was to `screening.dlq`): that topic's 30-day retention bounds it.
`ownerId` was added to `kyc.customer-verified.v1` as an optional field (additive, so the event stays v1): an event
published before it, or a customer registered with auth off, has no owner, and Wallet then opens a wallet that only
operators can use.
A document event says only that a document of a kind exists: never its content type, size, object key or a URL. The
file stays in KYC's private bucket, and only KYC hands out (short-lived) download URLs.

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

### `screening.results` (Screening, in use)

| Event | When | Payload |
|---|---|---|
| `screening.customer-cleared.v1` | a customer's name matched nothing | `screeningId` uuid, `customerId` uuid |
| `screening.customer-flagged.v1` | a customer's name matched the sanctions list | `screeningId` uuid, `customerId` uuid, `reasonCode` string (`sanctions-match`) |
| `screening.transfer-cleared.v1` | a transfer passed both rules | `screeningId` uuid, `transferId` uuid |
| `screening.transfer-flagged.v1` | a transfer broke a rule | `screeningId` uuid, `transferId` uuid, `reasonCode` string (`amount-over-limit`, `recipient-flagged` or `sender-flagged`) |

A flag carries a reason code, never the matched list entry or name (Screening records the entry id and score on its
own check). Customer events are keyed by `customerId`, transfer
events by `transferId`.

Source: `microservices/Screening/src/Application/Screening.Application/IntegrationEvents/ScreeningIntegrationEvents.cs`.
KYC.Worker (group `kyc-screening`) reads the customer events and verifies or rejects the customer; it ignores a result
whose `occurred-on` is before the customer's last details change (stale). Wallet reads the transfer events.

Transfer reason codes, checked in this order (the first rule that matches names the reason):

| `reasonCode` | Rule |
|---|---|
| `amount-over-limit` | `amount` above 5,000,000 minor units (50,000 BDT); exactly 50,000 BDT is cleared |
| `recipient-flagged` | the recipient's latest customer check is flagged |
| `sender-flagged` | the sender's latest customer check is flagged |

A customer Screening has never screened counts as not flagged. **A transfer is screened once**: when
`wallet.transfer-screening-requested.v1` arrives again for a transfer that already has a check (under a new event id),
the stored result is re-sent unchanged (same `event-id`, which is the `screeningId`, same outcome and time);
consumers drop it if they already have it. Screening also screens one customer details version (the `occurred-on` of
`kyc.customer-created/updated.v1`) once and skips an older version that arrives after a newer one.

### `screening.requests` (Wallet, in use)

| Event | When | Payload |
|---|---|---|
| `wallet.transfer-screening-requested.v1` | a transfer was accepted and the sender's funds are on hold | `transferId` uuid, `senderWalletId` uuid, `senderCustomerId` uuid, `recipientWalletId` uuid, `recipientCustomerId` uuid, `amount` long, `currency` string |

The event name keeps the producer's prefix (`wallet.`) although the topic is named after its consumer: the topic is
Screening's inbox for requests.

### `wallet.events` (Wallet, in use)

| Event | When | Payload |
|---|---|---|
| `wallet.opened.v1` | a wallet was opened for a verified customer, balance zero | `walletId` uuid, `customerId` uuid, `currency` string |
| `wallet.topped-up.v1` | a top-up was credited | `walletId` uuid, `customerId` uuid, `topUpId` uuid, `amount` long, `currency` string, `balance` long (after the credit) |
| `wallet.transfer-completed.v1` | a transfer was posted to both wallets | `transferId` uuid, `senderWalletId` uuid, `senderCustomerId` uuid, `recipientWalletId` uuid, `recipientCustomerId` uuid, `amount` long, `currency` string |
| `wallet.transfer-rejected.v1` | screening flagged a transfer, or the recipient's wallet could not receive it; the hold was released, or the sender refunded | `transferId` uuid, `senderWalletId` uuid, `senderCustomerId` uuid, `amount` long, `currency` string, `reasonCode` string (from screening, or Wallet's own) |
| `wallet.withdrawal-completed.v1` | the bank paid out; the hold was captured | `withdrawalId` uuid, `walletId` uuid, `customerId` uuid, `amount` long, `currency` string |
| `wallet.withdrawal-failed.v1` | the payout failed; the hold was released | `withdrawalId` uuid, `walletId` uuid, `customerId` uuid, `amount` long, `currency` string, `reasonCode` string (from payout) |
| `wallet.top-up-declined.v1` | the card gateway declined a top-up; nothing was credited | `walletId` uuid, `customerId` uuid, `topUpId` uuid, `amount` long, `currency` string, `reasonCode` string (from the card gateway) |

Key: `walletId`; for the transfer events, `senderWalletId`.

A top-up is asynchronous: `POST .../top-ups` answers `202` once the top-up is stored `Pending` and
`wallet.card-charge-requested.v1` is in the outbox; `wallet.topped-up.v1` (credited) or `wallet.top-up-declined.v1`
follows the card gateway's answer. `wallet.top-up-declined.v1` was added later (additive): consumers that do not know
it skip it. `wallet.transfer-rejected.v1`'s `reasonCode` is Screening's, or Wallet's own: `screening-timeout` when
Screening has not answered within `Sagas:TransferTimeout` (the hold is released; a late screening result is ignored),
or `recipient-unavailable` when the recipient's wallet was suspended or closed after the transfer was accepted (the
hold is released, or, after the debit leg of a two-leg transfer, the sender refunded; nothing reaches the recipient).
A transfer that settles in two legs (below) publishes the same `wallet.transfer-completed.v1` or
`wallet.transfer-rejected.v1` as one settled in one transaction, once its credit leg has answered.

Source: `microservices/Wallet/src/Application/Wallet.Application/IntegrationEvents/WalletIntegrationEvents.cs` (also
the two request events). Notification emails the customer on each of the first six events (sender and recipient on
`wallet.transfer-completed.v1`); it does not handle `wallet.top-up-declined.v1` yet. Accounting posts a journal entry for each money event (not `wallet.opened.v1`) and
compares the `balance` of `wallet.topped-up.v1` with its sub-ledger
([posting rules](../microservices/Accounting/README.md#posting-rules)).

### `wallet.transfer-legs` (Wallet to Wallet, in use)

The two legs of a transfer that settles across shards ([sharding plan](design/11-postgres-sharding-plan.md#4-the-transfer-across-shards)):
the sender's shard debits the sender into its clearing account and asks the recipient's shard for the credit; the
recipient's shard credits the recipient out of its own clearing account (or refuses) and answers. Wallet is producer
and consumer; each message is keyed by the customer whose shard acts on it, so it routes without a lookup. With one
shard the path runs only when `Wallet:Sharding:ForceTwoLegTransfers` is on (the compose stack turns it on); with the
overlay `shard` (two databases) it carries every transfer between them.

| Event | When | Key | Payload |
|---|---|---|---|
| `wallet.transfer-credit-requested.v1` | Screening cleared a transfer and the sender was debited into the clearing account (asked again, a new event id, while unanswered for `Sagas:TransferCreditResendAfter`) | recipientCustomerId | `transferId` uuid, `senderWalletId` uuid, `senderCustomerId` uuid, `recipientWalletId` uuid, `recipientCustomerId` uuid, `amount` long, `currency` string |
| `wallet.transfer-credited.v1` | the recipient's shard credited the recipient (answered again for every repeated request) | senderCustomerId | same as the request |
| `wallet.transfer-credit-refused.v1` | the recipient's wallet could not receive it (suspended, closed, or not on that shard); nothing was credited | senderCustomerId | same as the request, plus `reasonCode` string (`recipient-unavailable`) |

Ids, amounts and a reason code only, like every Wallet event. The credit leg is idempotent on `transferId` (the
recipient shard's `transfer_receipts` row), so a repeated request is answered again and never credited twice; the
answers are idempotent on the transfer's state. Other services need not read the topic: the outcome is on
`wallet.events`. The audit trail records its envelopes (it reads only the key and the `event-*` headers); Analytics
does not subscribe (the transfer's outcome on `wallet.events` is what it counts).

### `payout.requests` (Wallet, in use)

| Event | When | Payload |
|---|---|---|
| `wallet.payout-requested.v1` | a withdrawal was accepted and the funds are on hold | `withdrawalId` uuid, `walletId` uuid, `amount` long, `currency` string, `beneficiaryRef` string |

`beneficiaryRef` is an opaque reference to the destination the customer registered in Wallet, not an account number.
It is at most **128 characters**. A request Payout cannot carry out (an empty wallet id, an amount that is not
positive, a currency that is not an ISO 4217 code, a missing or too long `beneficiaryRef`) is not dead-lettered: Payout
fails it at once and publishes `payout.failed.v1` with `reasonCode` `invalid-request` and `attempts` 0, so Wallet
releases the hold. Only a request without a withdrawal id or payout id still goes to `payout.dlq`.
Payout never logs it, and its read API shows only the last four characters. Payout treats `withdrawalId` as its
idempotency key (a duplicate request is ignored).

`payout.results` event ids are stable, derived from the payout id and the event name, so a result is always the same
event. `attempts` can exceed Payout's `MaxAttempts`: a payout whose last attempt timed out is asked again until the bank
answers definitively; `attempts-exhausted` follows only a definitive "not processed" answer.

### `partners.card-charge-requests` (Wallet, in use)

| Event | When | Payload |
|---|---|---|
| `wallet.card-charge-requested.v1` | a top-up was accepted (`Pending`) and the card must be charged | `topUpId` uuid, `walletId` uuid, `amount` long, `currency` string |

`topUpId` is the card gateway's **idempotency key**: one top-up id is charged at most once, whatever the number of
requests. Wallet stages the request once, with the top-up, in one transaction; the outbox may relay it more than once
(same `event-id`), and Partners' inbox and its `fake_card.charges` table (primary key `top_up_id`) absorb the copies.
A top-up still `Pending` `Sagas:TopUpResendAfter` (5 min) after its charge was asked for is asked again, at most
`Sagas:TopUpMaxResends` (3) times: the same `wallet.card-charge-requested.v1` payload under a **new** `event-id`, so it
passes Partners' inbox and reaches `fake_card.charges`, which answers with the answer it kept (same result event id).
A consumer of this event must therefore stay idempotent on `topUpId`, never on `event-id` alone.
No card data: the showcase has none, and a real gateway would get a token, never a card number.

### `partners.card-charge-results` (Partners, in use)

| Event | When | Payload |
|---|---|---|
| `partners.card-charge-approved.v1` | the card was charged | `topUpId` uuid, `amount` long, `currency` string, `cardReference` string (the gateway's reference, `fake-card-{topUpId:N}`) |
| `partners.card-charge-declined.v1` | the charge was refused; nothing was taken | `topUpId` uuid, `amount` long, `currency` string, `reasonCode` string (`card-declined`, or `idempotency-key-mismatch` for a known top-up id sent with another amount or currency) |

Source: `microservices/Partners/src/Application/Partners.Application/IntegrationEvents/PartnersIntegrationEvents.cs`.
The answer for a top-up id is decided once and stored; a repeated request **re-sends the stored answer under the same
`event-id`** (derived from the event name and the top-up id), so Wallet's inbox drops the copy. The one exception is
`idempotency-key-mismatch`, which is not stored and gets a new id each time. Wallet credits the top-up on approval
(`wallet.topped-up.v1`) and marks it declined otherwise (`wallet.top-up-declined.v1`); a result for a finished top-up
is ignored.

### `partners.bank-payment-requests` (Payout, in use)

| Event | When | Payload |
|---|---|---|
| `payout.bank-payment-requested.v1` | an attempt of a payout starts | `payoutId` uuid, `attempt` int (1, 2, ...), `amount` long, `currency` string, `beneficiaryRef` string (at most 128 characters) |

`payoutId` is the bank's **idempotency key**, the same on every attempt: the bank pays one key at most once and
answers a repeated key with its first definitive answer. Each attempt is a new event (its `event-id` is derived from
the payout id and the attempt). Payout owns the retries: it waits `Payout:Processor:BankTimeout` for an answer; no
answer is an **unknown outcome** (the bank may have paid), so it asks again with the same key after its backoff, and
never fails a payout on an unknown outcome.

### `partners.bank-payment-results` (Partners, in use)

| Event | When | Payload |
|---|---|---|
| `partners.bank-payment-accepted.v1` | the bank paid | `payoutId` uuid, `attempt` int (the attempt the answer was first given for), `bankReference` string |
| `partners.bank-payment-declined.v1` | the bank refused for good | `payoutId` uuid, `attempt` int, `code` string (`account-closed`, or `idempotency-key-reused` for a known key sent with another amount or currency) |
| `partners.bank-payment-unavailable.v1` | the bank did not process the attempt (a 503): nothing was paid, try later | `payoutId` uuid, `attempt` int, `code` string (`unavailable`) |

Source: `microservices/Partners/src/Application/Partners.Application/IntegrationEvents/PartnersIntegrationEvents.cs`.
Accepted and declined are **definitive for the key**: stored in `fake_bank.payments` and re-sent for every later
attempt under the same `event-id` (derived from the event name and the payout id). Unavailable is not stored and holds
for its attempt only (`event-id` from the payout id and the attempt); Payout ignores one for an attempt that is not its
latest. To simulate a timeout the fake bank pays, stores the acceptance and sends **nothing**: only Payout's next
attempt with the same key learns of the payment. Payout maps the outcome to `payout.succeeded.v1` /
`payout.failed.v1`; the bank's code stays in Payout as the payout's `lastError`.

### `payout.results` (Payout, in use)

| Event | When | Payload |
|---|---|---|
| `payout.succeeded.v1` | the bank accepted the payout | `payoutId` uuid, `withdrawalId` uuid, `attempts` int, `bankReference` string |
| `payout.failed.v1` | the bank declined, or every attempt failed | `payoutId` uuid, `withdrawalId` uuid, `attempts` int, `reasonCode` string (`bank-declined`, `attempts-exhausted` or `invalid-request`) |

Source: `microservices/Payout/src/Application/Payout.Application/IntegrationEvents/PayoutIntegrationEvents.cs`. The
bank's own decline code (for example `account-closed`) stays in Payout as the payout's `lastError`; the event carries
only the reason code. They carry no `amount` or `currency`: Accounting settles a payout (Dr payout clearing, Cr bank
settlement) with the amount of the withdrawal's Wallet events, so an additive optional `amount` + `currency` here
would let it settle without waiting for them.

## Dead letters

A consumer retries a failing message with backoff; after the last attempt it publishes the message to a dead-letter
topic and moves on, so one bad message never blocks a partition. Nothing reads a dead-letter topic automatically:
inspect it by hand, fix the cause, and replay. An outage is not a bad message: Wallet.Worker waits, without counting
attempts, while the Wallet shard a message needs cannot be reached (`Messaging:ShardOutage`), and Wallet's activity
projection while ScyllaDB is down; the partition waits too (docs/design/11-postgres-sharding-plan.md, section 8).

The rule: **one dead-letter topic per consuming service, `<service>.dlq`**, set with
`Messaging:Consumer:DeadLetterTopic` in Mehedi.EventBus (its default is `{topic}.dlq`). The owner of the failing consumer
is the one who must act, and `dlq-source-topic` says where the message came from.

| Topic | Written by | Partitions | Retention | Status |
|---|---|---|---|---|
| `kyc.customers.dlq` | KYC.Worker (group `kyc-projections`), the EventBus default `{topic}.dlq` | 1 | 30 days | in use |
| `kyc.dlq` | KYC.Worker's screening-results consumer (group `kyc-screening`) | 1 | 30 days | in use |
| `screening.dlq` | Screening.Worker (group `screening`) | 1 | 30 days | in use |
| `wallet.dlq` | Wallet.Worker (group `wallet`) | 1 | 30 days | in use |
| `payout.dlq` | Payout.Worker (group `payout`) | 1 | 30 days | in use |
| `notification.dlq` | Notification.Worker (group `notification`) | 1 | 30 days | in use |
| `accounting.dlq` | Accounting.Worker (group `accounting`) | 1 | 30 days | in use |
| `partners.dlq` | Partners.Worker (group `partners`) | 1 | 30 days | in use |
| `audit.dlq` | Audit: only messages that can never be audited (no event id, unversioned name, bad time) | 1 | 30 days | in use |
| `analytics.dlq` | Analytics (group `analytics`): a bad envelope or a payload that breaks this contract; unknown event names are skipped, not dead-lettered | 1 | 30 days | in use |

One partition because order no longer matters there and one partition is easiest to read; 30 days
(`retention.ms=2592000000`) so a dead letter survives a long weekend.

A dead-lettered message keeps the original **key, payload and event headers** (`event-name`, `event-id`,
`occurred-on`, `traceparent`) and adds:

| Header | Value |
|---|---|
| `dlq-error` | the last error message (truncated to 1000 characters) |
| `dlq-error-type` | the exception type (for example `System.TimeoutException`), or the Go error kind |
| `dlq-source-topic` | the topic it was read from |
| `dlq-source-position` | where it was read, `<topic>[<partition>]@<offset>` (for example `kyc.customers[2]@41`) |
| `dlq-consumer` | the consumer group that gave up |
| `dlq-attempts` | how many attempts were made |

## Versioning

- **Wire names are `<area>.<event>.v<n>`**: lower case, kebab-case event, the producing service's area first
  (`kyc.`, `screening.`, `wallet.`, `payout.`, `partners.`). Audit rejects a name without a version suffix.
- **Additive changes keep the name.** Adding an optional field is not breaking: consumers ignore fields they don't know
  (the default for System.Text.Json and Go's `encoding/json`), and a consumer must not fail on an unknown field.
- **A breaking change is a new event**: removing or renaming a field, changing a type or a meaning, or making a field
  required. Publish `…v2` **side by side** with `…v1` on the same topic, move every consumer to v2, then stop publishing
  v1 and say so here. Never change what an existing name means.
- **Topics are never renamed or repartitioned in place.** A new layout is a new topic, migrated like a new version.
- Changing this contract means updating this page, `devops/kafka/topics.txt` (for a new topic), the producer's event
  classes and the consumers' handlers in the same change, and `AUDIT_KAFKA_TOPICS` in
  `devops/compose/compose.audit.yml` and `ANALYTICS_KAFKA_TOPICS` in `devops/compose/compose.analytics.yml` when a
  new domain topic goes live. A new event analytics should count also needs a decoder in
  `microservices/Analytics/internal/application/contract.go` (until then it is skipped).
