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
- Integration events stay free of personal data, so the handler **reloads the customer's current state** from the write
  database and projects that, rather than the event's payload.
- A projection failure **fails the message**: the consumer retries it with backoff, then dead-letters it to
  `kyc.customers.dlq`.

**Consequences.**

- Every read-side update is retried until it succeeds or is parked for an operator; nothing is silently lost.
- Projecting current state makes the handlers idempotent and indifferent to duplicates and order, so at-least-once
  delivery is enough. The inbox mainly saves the repeated work.
- Reads lag writes a little more (relay poll plus a broker hop). Clients that need their own write back use the `201`
  response.
- The worker reads the write database (one indexed lookup per event). That is the price of keeping personal data off the
  topic. Replaying the topic rebuilds the read models.
- The analytics writer still buffers rows in memory after the message is acknowledged, so a crash there can lose rows
  (under-counting only); replaying the topic repairs it.
- The upgrade migration (`EventBusOutboxAndInbox`) copies unpublished rows of the old `OutboxMessages` table into
  `outbox_messages` before dropping it.
