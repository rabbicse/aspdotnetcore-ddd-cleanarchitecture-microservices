# Events and Messaging

The contract between services is [docs/events.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/events.md):
topics, keys, event names, payloads, headers, dead letters and versioning. This page explains the ideas; that page is
the reference.

## Domain events vs integration events

| | Domain events | Integration events |
|---|---|---|
| Audience | The same service | Other services |
| Transport | In-process, after the commit | Apache Kafka |
| Shape | Whatever the domain needs | A versioned, public contract |
| Personal data | May carry it | Carries only what consumers need |

- The unit of work maps domain events to integration events (`IIntegrationEventMapper`: topic, key, event); internal
  ones (for example Wallet's hold events) never leave the service.
- KYC also appends its domain events to **EventStoreDB** (`customer-{id}`) after the commit. Today that is a side log,
  not the source of truth; full event sourcing is in progress ([[Roadmap]]).

## Topics

| Topic | Key | Producer | Consumers |
|---|---|---|---|
| `kyc.customers` | customerId | KYC | KYC.Worker, Screening, Wallet, Notification, Audit, Analytics, Realtime |
| `screening.requests` | transferId | Wallet | Screening, Accounting, Audit, Analytics |
| `screening.results` | customerId or transferId | Screening | KYC.Worker, Wallet, Audit, Analytics |
| `wallet.events` | walletId (sender's for transfers) | Wallet | Notification, Accounting, Audit, Analytics, Realtime |
| `payout.requests` | withdrawalId | Wallet | Payout, Accounting, Audit, Analytics |
| `payout.results` | withdrawalId | Payout | Wallet, Accounting, Audit, Analytics |
| `partners.card-charge-requests` | topUpId | Wallet | Partners, Audit, Analytics |
| `partners.card-charge-results` | topUpId | Partners | Wallet, Audit, Analytics |
| `partners.bank-payment-requests` | payoutId | Payout | Partners, Audit, Analytics |
| `partners.bank-payment-results` | payoutId | Partners | Payout, Audit, Analytics |

The card gateway and the bank (the [[Partners Service]]) are reached only through these request and result topics,
keyed by the partner's idempotency key.

- **Key = the aggregate** the events are about, so one customer's, wallet's, transfer's or withdrawal's events are read
  in order.
- 3 partitions, 7 days retention; created up front by `kafka-init` from `devops/kafka/topics.txt`.
- Wire names are `<area>.<event>.v<n>` (`kyc.customer-verified.v1`). Additive changes keep the name; a breaking change
  is a new `v2`, published side by side.
- Not events: Screening's CDC topics `screening.cdc.*` and Realtime's compacted `realtime.owners` are private to their
  service.

## Headers

- `event-name`: consumers dispatch on it, never on a type name
- `event-id`: the idempotency key (UUID v7 from .NET)
- `occurred-on`: the business time, not the publish time
- `traceparent` / `tracestate`: one trace follows a request through every service

## Publishing: the transactional outbox

1. The integration event is written to `outbox_messages` **in the same transaction** as the aggregate
   ([Mehedi.EventBus.Outbox](https://github.com/rabbicse/mehedi.eventbus.outbox)).
2. A relay (hosted in the producing service's API) claims pending rows and publishes them to Kafka, in order per key, with leases.
3. Failures retry with exponential backoff.

- A rolled-back write is never announced; a committed one is never lost: a broker outage only delays events.
- Delivery is **at least once**
  ([ADR 0003](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0003-integration-event-publishing.md)).

## Consuming: the inbox, then business state

- Each consumer records the `event-id` in `inbox_messages` **in the same transaction** as its own change and skips a
  repeat.
- The inbox is not enough on its own (rows are pruned; a producer may republish a fact under a new id), so every
  handler is also idempotent on business state: a finished saga ignores a late result, Accounting posts one entry per
  `(kind, source id)`, Notification keys its log by a business key
  ([idempotency.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/idempotency.md)).
- KYC.Worker reloads the customer's current state and projects that, so a late or repeated event changes nothing
  ([ADR 0005](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0005-projections-from-the-outbox.md)).
- The Go services use idempotent stores instead of an inbox: `ReplacingMergeTree` by event id (Audit, Analytics).
- Realtime is a fan-out, not a processor: no inbox, no dead letters, best effort to the socket.

## Dead letters

- A message that keeps failing is retried with backoff, then parked on **one dead-letter topic per consuming service**:
  `kyc.customers.dlq`, `kyc.dlq`, `screening.dlq`, `wallet.dlq`, `payout.dlq`, `partners.dlq`, `notification.dlq`,
  `accounting.dlq`, `audit.dlq`, `analytics.dlq`.
- A dead letter keeps the key, payload and event headers and adds `dlq-error`, `dlq-source-topic`,
  `dlq-source-position`, `dlq-consumer` and `dlq-attempts`.
- Nothing replays them automatically: inspect, fix, replay.

## Personal data in events

- Events carry ids, statuses, reason codes, amounts and times only, with one deliberate exception:
  `kyc.customer-created.v1` and `kyc.customer-updated.v1` also carry `firstName` and `lastName`, because Screening
  screens the name and services never call each other.
- No other event may carry the name. Date of birth, address and rejection reason never leave KYC.
- `kyc.customer-verified.v1` alone carries `ownerId` (the Chabi `sub` that registered the customer, a pseudonymous id),
  so Wallet can tie the wallet to its user.
- Screening stores the name and owns its retention (erased 30 days after the check).
- Audit reads only the envelope; Analytics and Accounting never decode the personal or partner fields; Realtime sends
  clients ids and statuses only.

The rule and its reasons: [ADR 0005](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0005-projections-from-the-outbox.md)
and "Personal data" in docs/events.md.
