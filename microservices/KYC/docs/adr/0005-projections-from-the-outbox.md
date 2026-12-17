# ADR 0005 — Drive the read models from the outbox through a worker with an inbox

**Status:** accepted. Supersedes the in-process projections of [ADR 0004](0004-read-model-consistency.md) and
completes [ADR 0003](0003-integration-event-publishing.md).

**Context.** Integration events already left KYC through a transactional outbox, but the MongoDB, Elasticsearch and
ClickHouse projections still ran in the API process right after the commit, and their failures were logged and
swallowed. A failed projection left a read model wrong until the customer changed again. KYC also had its own outbox,
relay and Kafka code, which the shared `Mehedi.EventBus.*` packages now provide.

**Decision.**

- The write side uses `Mehedi.EventBus.Outbox`: the unit of work stages integration events with `IOutbox` in the same
  transaction as the customer, and the package's relay publishes them to topic `kyc.customers` through
  `Mehedi.EventBus.Kafka` (keyed by customer id, so per-customer order holds).
- A new host, **KYC.Worker**, consumes `kyc.customers` (group `kyc-projections`) and updates every read model and the
  cache. It wraps each message in the package's **inbox** filter, which records the event id in `inbox_messages` in the
  same transaction as the handler's database work and skips an event already handled.
- Integration events carry as little personal data as possible (see *Personal data in integration events* below), so
  the handler **reloads the customer's current state** from the write database and projects that, rather than the
  event's payload.
- A projection failure **fails the message**: the consumer retries it with backoff, then dead-letters it to
  `kyc.customers.dlq`.

**Personal data in integration events.** Events carry ids, statuses and times only, with one deliberate exception:

| Event | Payload (camelCase JSON) | Personal data |
|---|---|---|
| `kyc.customer-created.v1` | `customerId`, `firstName`, `lastName`, `status`, `eventId`, `occurredOnUtc` | the name |
| `kyc.customer-updated.v1` | `customerId`, `firstName`, `lastName`, `status`, `eventId`, `occurredOnUtc` | the name |
| `kyc.customer-verified.v1` | `customerId`, `ownerId` (nullable Chabi `sub`, pseudonymous; added later for Wallet's ownership checks), `eventId`, `occurredOnUtc` | none |
| `kyc.customer-rejected.v1`, `-deleted.v1` | `customerId`, `eventId`, `occurredOnUtc` | none |

- Only these two events may carry the name, because the Screening service screens it against sanctions lists and has
  no other way to get it (services never call each other). No other event may carry it.
- No event carries any other personal data: no date of birth, no address, no rejection reason.
- A consumer that stores the name (Screening) owns its retention and erasure, and must act on `kyc.customer-deleted.v1`.
- The Audit service reads only the envelope (message key and `event-*` headers), never the payload, so the audit trail
  holds no personal data.
- KYC's own worker ignores the name in the payload and reloads current state, so a stale name in an old event never
  reaches a read model.

**Consequences.**

- Every read-side update is retried until it succeeds or is parked for an operator; nothing is silently lost.
- Projecting current state makes the handlers idempotent and indifferent to duplicates and order, so at-least-once
  delivery is enough. The inbox mainly saves the repeated work.
- Reads lag writes a little more (relay poll plus a broker hop). Clients that need their own write back use the `201`
  response.
- The worker reads the write database (one indexed lookup per event). That is the price of keeping personal data (all
  but the name in two events) off the topic. Replaying the topic rebuilds the read models.
- The analytics writer still buffers rows in memory after the message is acknowledged, so a crash there can lose rows
  (under-counting only); replaying the topic repairs it.
- The upgrade migration (`EventBusOutboxAndInbox`) copies unpublished rows of the old `OutboxMessages` table into
  `outbox_messages` before dropping it.
