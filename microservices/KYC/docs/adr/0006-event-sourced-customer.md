# ADR 0006 — The customer is event sourced: its EventStoreDB stream is the source of truth

**Status:** accepted. Changes the write path of [ADR 0005](0005-projections-from-the-outbox.md) (the read side,
KYC.Worker and the integration event contract stay as they are).

**Context.** EventStoreDB was a write-only side log. `Customer` lived in PostgreSQL or SQL Server through EF Core; the
unit of work staged the integration events in the outbox in the same transaction, and only *after* the commit appended
the domain events to `customer-{id}`, best effort (`StreamState.Any`): a crash or an EventStoreDB outage in that window
lost them from the stream, and nothing ever read the stream back. The README called this event sourcing; it was not.

**Decision.** The stream `customer-{id}` is the customer's only record. The aggregate is rebuilt from it, and every
change is an append with the expected revision. Integration events are derived from the stream, not from the request.

## Client library

**KurrentDB.Client 1.6.1** (the maintained client of KurrentDB, formerly EventStoreDB), not
`EventStore.Client.Grpc.Streams` 23.3.9, which is the legacy line and no longer gets releases. 1.6.1 targets
`net10.0`; its dependencies are lifted to the 10.0.x and OpenTelemetry 1.20.x versions this solution pins, so nothing
of .NET 11 comes in. It speaks the same gRPC protocol, so the server stays **EventStoreDB 24.10** (no data migration);
moving the server to KurrentDB 25 is possible later and independent. Connection strings keep the `esdb://` form.

## Streams and events

- `customer-{id}`: the customer's events, under their existing type names (`CustomerCreatedDomainEvent`, ...), as
  JSON with the property names the side log already used, so the old streams stay readable. The seven events carry all
  state; `CustomerCreatedDomainEvent` gains `OwnerId` (state needs it). The stored owner id is internal: the integration
  event mapper still puts it only into `kyc.customer-verified.v1`.
- `CustomerImportedDomainEvent` (internal, never published): the full state of a customer copied from the old tables by
  the one-off import (below).
- `customerowner-{ownerId}`: the owner reservation (below). Its name has no hyphen before the owner id on purpose: the
  category of `customer-owner-x` would be `customer`, and it must not mix with the customer streams.
- Event metadata (JSON): the W3C `traceparent` of the request, and the idempotency records staged with the change.
- `Customer.Version` is the revision of its last stored event (-1 for a new customer). The repository appends with
  `NoStream` for a new customer and the loaded revision otherwise; a `WrongExpectedVersion` is
  `ConcurrencyConflictException`, which the use cases answer with `409` and the consumers retry.

## Publishing: a catch-up subscription into the existing outbox

The relational outbox can no longer share a transaction with the change (EventStoreDB has no transaction with
PostgreSQL), so the use cases no longer write it. Instead **`CustomerEventPublisher`**, a hosted service in **KYC.API**,
runs a catch-up subscription to `$all` filtered on the stream prefix `customer-` and, for each event, in **one
relational transaction**:

1. maps it with the same `IIntegrationEventMapper` (unchanged), keeping the domain event's id as `event-id` (the stored
   event id, so every redelivery has the same id and every consumer's inbox dedupes it) and its time as `occurred-on`;
2. stages the integration event with `IOutbox` (skipping an id already in `outbox_messages`);
3. advances its checkpoint row in `event_subscription_checkpoints` (the `$all` commit/prepare position).

The Mehedi.EventBus.Outbox relay, unchanged, then publishes to `kyc.customers` with its keys, headers, ordering, leases
and backoff. Topic, keys, headers and payloads are therefore byte-for-byte what they were (`docs/events.md`), and the
trace context is carried over (the stored `traceparent` is the parent while staging).

- **Why the outbox stays:** it already is the tested path to Kafka (ordering per key, backoff, dead-lettering, metrics,
  identical serialization). Staging into it and moving the checkpoint in one transaction makes the hop from the stream
  to the outbox exactly once per checkpoint; the relay keeps its at-least-once delivery.
- **Why `$all` with a server-side prefix filter and not `$ce-customer`:** no dependency on the system projections being
  enabled, no link-event resolution, and one global position to checkpoint.
- **Host and leases:** the API, next to the relay (the API was already the process that publishes; the worker only
  consumes). Several API replicas share one lease on the checkpoint row (`lease_owner`, `lease_until`,
  `EventSourcing:Publisher:LeaseDuration`): one replica subscribes, the others wait and take over when the lease
  expires. Every checkpoint update is fenced by the lease owner, so a replica that lost its lease stages nothing.
- **Where it starts:** before a host serves requests or consumes messages it makes sure the checkpoint row exists; a
  new row starts at the current end of `$all`. Events appended by the previous version were already published by its
  outbox and are not published again; every event the new version appends comes after the checkpoint.
- **Latency:** one more hop (subscription, then relay poll). Reads were already eventually consistent (ADR 0005).

## Idempotency keys

`docs/idempotency.md` is unchanged for callers: replay with `Idempotency-Replayed: true`, `422` for another body, `409`
while a request with the same key is in flight, expiry after 24 h.

- The record (`idempotency_keys`, both providers) is now an index. The authoritative copy is written **in the metadata
  of the change's events**, so it is atomic with the change.
- A keyed registration gets a customer id **derived from the scoped key** (SHA-256, a version 8 UUID): a second request
  with the key appends to the same stream with `NoStream` and fails. The unit of work then waits until the event that
  made it fail can be read (EventStoreDB refuses the append some milliseconds before), finds the key in that
  stream's metadata, repairs the index and throws `IdempotencyKeyInUseException` (`409`); a retry replays. A key that
  has expired (older than `Idempotency:KeyLifetime`) no longer derives the id: the registration gets a new one.
- Crash window: when the append succeeded but the index insert did not, the next lookup with the key reads the stream's
  metadata (`IIdempotencyStore.FindAsync(key, aggregateId)`), repairs the index and replays.
- `CreateCustomerJob` keeps `job:{jobId}` as its key, so a re-run derives the same customer id.

## One live customer per owner

The unique filtered index `UX_Customer_OwnerId_Live` is replaced by the stream `customerowner-{ownerId}`. A
registration first appends `CustomerOwnerReserved(customerId)` with the expected revision, then the customer. The
reservation is taken over only when the customer it names is deleted, or its stream still does not exist after
`EventSourcing:OwnerReservationGrace` (a registration that died between the two appends). A delete appends
`CustomerOwnerReleased`. A lost race is `OwnerAlreadyHasCustomerException`: `409` for the API, a permanent failure
for `CreateCustomerJob`, as before.

Residual risk, accepted: a registration paused for longer than the grace period between its two appends could find its
reservation taken over. EventStoreDB 24.10 has no multi-stream append; KurrentDB 25.1's would close this.

## Screening results without a shared transaction

The inbox filter still opens its transaction, but the aggregate append is not part of it. The order is: load, decide,
append (expected revision), then the inbox mark commits. A crash between the append and the mark redelivers the result:
the customer is no longer pending, so the handler acknowledges it without a change (idempotent by state), and the
already appended event is published once, under its stored id. A concurrent change (an operator's decision) makes the
append fail with a conflict; the consumer retries, reloads and finds the customer decided.

## The relational write database

It keeps the idempotency index, the outbox, the inbox and the checkpoint (both providers, so the `mssql` overlay stays
meaningful: SQL Server can still hold everything relational except the job store). The EF model no longer maps the
customer. The migration `EventSourcedCustomers` (both providers) renames `Customer` and `CustomerDocument` to
`legacy_customers` and `legacy_customer_documents` instead of dropping them: the import reads them, and they are the way
back. A later migration drops them once every deployment has imported (development to-do).

## One-off import

`LegacyCustomerImport` reads the legacy tables and, per customer, compares the state its stream rehydrates to (if the
stream exists) with the row. If they differ, or the stream is missing, it appends one `CustomerImportedDomainEvent`
with the row's full state (documents included) at the stream's current revision; it then reserves the owner of a live
customer. Running it again changes nothing. It runs before the host serves (`EventSourcing:ImportLegacyCustomers`,
on in `Docker`) and is cheap when there is nothing to do. Imported events map to no integration event.

**Consequences.**

- The stream is complete by construction: no change exists that is not in it.
- Writes need EventStoreDB (and the relational database for the idempotency index); KYC.Worker needs it too, to load
  customers for screening results and projections.
- The snapshot reader rehydrates from the stream; lists and searches still come from MongoDB and Elasticsearch, never
  from the event store.
- The relay is now fed by the publisher, so its backlog also reflects the subscription; a stopped publisher shows as
  no new outbox rows and a stale checkpoint (`event_subscription_checkpoints.updated_on`).
- Domain events in EventStoreDB now carry the owner id in `CustomerCreatedDomainEvent` as well as in the verification.
