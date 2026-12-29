# Code review findings

Review of the original .NET 8 code, with what was done about each item. Nothing here was compiled in the authoring
environment; CI is the first real build (see [upgrade guide](upgrading-to-net10.md#verification-status)).

## Fixed {#fixed}

| Area | Finding | Change |
|---|---|---|
| Security | Passwords committed in `appsettings*.json` and compose files | Replaced by placeholders / `.env`. **History still contains them — rotate.** |
| Correctness | No input validation pipeline; invalid input reached the domain | `ValidationBehavior` + FluentValidation; `400` problem-details |
| Correctness | `Customer` accepted empty names and impossible birth dates | Invariants enforced in the aggregate; `Update` validates before mutating |
| Correctness | Handler ignored a failed save and still published an event | Returns an error result; event published only after a successful commit |
| Correctness | Broker outage failed an already-committed write | Logged; request still succeeds |
| Correctness | Read-model cache invalidation was commented out | Re-enabled |
| Correctness | Three separate `NoSqlDbContext` instances | One singleton exposed through both interfaces |
| Correctness | Unique Mongo index on a non-unique field | Index kept, no longer unique |
| Correctness | EventStore repository mixed aggregates in one stream | One stream per aggregate (`customer-{id}`) |
| Privacy | Personal data written to logs | Removed |
| Reliability | `EnableRetryOnFailure` conflicts with user-initiated transactions | Not used; reason documented in code |
| Reliability | `CacheOptions` unvalidated | Validated (> 0) |
| Correctness | A read in flight during an invalidation put the old customer back into the cache, and the sliding expiry kept it there while it was polled (a verified customer stayed `Pending`) | Values are cached under a per-customer generation; absolute expiry only (see [read flow](architecture.md#read-flow)) |
| Operability | No health checks | `/health/live`, `/health/ready` |
| Operability | Raw exceptions leaked to clients | `IExceptionHandler` + problem-details |
| Dependencies | AutoMapper, Newtonsoft.Json, Swashbuckle | Removed (manual mapping, System.Text.Json, built-in OpenAPI) |
| Build | Versions scattered across 7 csproj files | Central Package Management |
| Build | Solution referenced a non-existent project | New `KYC.slnx`, every path verified |
| Build | Docker/compose files scattered and inconsistent | Single `Dockerfile` (non-root); compose split into layered files under `devops/compose` |
| Quality | Duplicate EF `ApplyConfiguration` | Removed |
| Quality | Time read from `DateTime.Now` | `TimeProvider` injected |
| Quality | No tests | Unit, API, integration, E2E and load tests |
| Security | Hangfire job payloads serialized with `TypeNameHandling.All` (open item 4) | Hangfire and `Mehedi.Hangfire.Extensions` replaced by a purpose-built PostgreSQL job store: payloads are plain System.Text.Json bound to the type registered for the stored job kind, never to a stored type name |
| Reliability | Retries were not safe: `POST /api/customers` and the document upload request had no `Idempotency-Key`; `/async` returned the first job for a reused key with another body; a re-run `CreateCustomerJob` registered a second customer (auth off) or failed on "already have one" (auth on); repeating `verify` or `DELETE` answered `409`/`404` | `Idempotency-Key` on every creating `POST` (stored with the change in `idempotency_keys`, replay with `Idempotency-Replayed`, `422` for another body, `409` in flight, 24 h expiry); job keys carry a payload hash and expire; jobs register under `job:{jobId}`; transitions idempotent by state ([idempotency](architecture.md#idempotency)) |
| Correctness | One customer per user was a query, not a constraint: two registrations by one user with different `Idempotency-Key`s (or none, or the sync and `/async` paths) could both pass the check and both commit (open item 11) | Unique filtered index `UX_Customer_OwnerId_Live` on `OwnerId` for customers with an owner that are not deleted, in both providers' `OneCustomerPerOwner` migrations (PostgreSQL partial index, SQL Server filtered index; a deleted customer still frees the user). The unit of work maps the violation (PostgreSQL `23505`, SQL Server `2601`/`2627`, on that index, through the provider's `IUniqueViolationDetector`) to `OwnerAlreadyHasCustomerException`: the existing `409` on `POST /api/customers`, a permanent `Failed` for `CreateCustomerJob`. The migration refuses, changing nothing, if an owner already has two live customers ([ownership](architecture.md#ownership)) |
| Security | Hangfire dashboard reachable without authorization filter (open item 8) | Dashboard removed with Hangfire; job state is read through `GET /api/jobs/{id}` |

## Open {#open}

These were deliberately **not** changed because they need product or infrastructure decisions.

| # | Finding | Suggested action |
|---|---|---|
| 1 | ~~**No authentication/authorization.** Anyone who can reach the API can create and read customers (PII).~~ | **Resolved:** the API verifies [Chabi](../../../docs/identity.md) access tokens (`KYC.Identity.Infrastructure`, `Auth:*`); every endpoint but `/health/*` and `/openapi` needs one, list, search and analytics need `kyc:read`, verify/reject/delete `kyc:review` ([API](api.md#authentication)). A customer's token is limited to their own record: `Customer.OwnerId` is the registering token's `sub`, and reading or updating a customer, its documents and its background jobs is for the owner or an operator only, `403` otherwise; `GET /api/customers/me` ([ownership](api.md#ownership)). |
| 2 | ~~**No outbox.** A failed read-model projection or Kafka publish is only logged.~~ | **Resolved:** integration events go through a transactional outbox (Mehedi.EventBus.Outbox), and KYC.Worker drives every projection from them through an inbox, with retries and a dead-letter topic ([ADR 0005](adr/0005-projections-from-the-outbox.md)). |
| 3 | ~~`GET /api/customers` is unpaged.~~ | **Resolved:** skip/take paging, `page` 1..100,000 (default 1) and `pageSize` 1..100 (default 20), validated (`400`); returns `{ total, page, pageSize, items }` in a stable order (by `_id`); see [API](api.md#list). |
| 4 | ~~Hangfire serializes with `TypeNameHandling.All` (inside the `Mehedi.Hangfire.Extensions` package).~~ | **Resolved:** Hangfire removed; see [background jobs](architecture.md#background-jobs). |
| 5 | Only create and read endpoints existed. | Done: update, verify, reject and soft delete are exposed (see `docs/api.md`). |
| 6 | ~~Namespaces inconsistent in the Mongo project (`KYC.Read.Infrastructure.*` vs `KYC.Read.Mongo.Infrastructure.*`).~~ | **Resolved:** every file in the project is under `KYC.Read.Mongo.Infrastructure.*`, and nothing in the solution refers to the old namespace. |
| 7 | ~~Mongo collection creation helper is never called (Mongo creates collections lazily).~~ | **Resolved:** removed. Collections are created by the first write; the only index the queries need is the built-in `_id` (lookups and page order). The `firstName` index it would have created is gone, as no query used it. |
| 8 | ~~The Hangfire dashboard is local-only.~~ | **Resolved:** no dashboard any more; `GET /api/jobs/{id}`, which needs `kyc:read` (item 1). |
| 9 | ~~The `Mehedi.*` packages are pinned at 1.0.0, the API they were written against.~~ | **Resolved:** shared kernels 2.0, Mehedi.Mediator 1.0 (MediatR removed), Mehedi.EventBus 3.0 with Kafka 3.0 and Outbox 1.0. |
| 10 | **Stale screening results are recognised by time only.** A result says neither which KYC event nor which details it screened. KYC ignores a result whose `occurred-on` is before the customer's `DetailsChangedAt` ([architecture](architecture.md#screening-results)), which compares two services' clocks, and cannot recognise a Screening that lags behind and screens the old name *after* the update (it would verify or reject on the old name until the re-screening result arrives, which is then ignored because the customer is decided). | Add an optional field to the two customer results, for example `sourceEventId` (the `event-id` of the `kyc.customer-created/updated.v1` screened) or the screened details' version; an additive change under the [contract's](../../../docs/events.md#versioning) rules. KYC would then ignore a result whose source is not the latest details change. |
| 11 | ~~**One customer per user is checked, not constrained.** Two concurrent registrations by one user with different keys, or none, could both pass the query.~~ | **Resolved:** unique filtered index `UX_Customer_OwnerId_Live` on the live owner in both providers, its violation mapped to the existing `409` (and a permanent failure for `CreateCustomerJob`); see [Fixed](#fixed) and [ownership](architecture.md#ownership). Since [ADR 0006](adr/0006-event-sourced-customer.md) the guarantee is a reservation stream per owner (`customerowner-{ownerId}`) instead of the index. |
| 12 | **The consumed event's id comes from the payload.** Mehedi.EventBus 3.2 sets `ConsumeContext.EventId` (the inbox key) from the payload's `eventId`, not the `event-id` header the [contract](../../../docs/events.md#headers) calls authoritative. A producer that omits `eventId` in the body (allowed for non-.NET services) gets a fresh id on every delivery, so the inbox would not deduplicate. Screening is .NET and fills both today. | Mehedi.EventBus.Abstractions: prefer the `event-id` and `occurred-on` headers when present. KYC already reads `occurred-on` from the header for the staleness check. |
| 13 | **The search document's `updatedOn` is the triggering event's time.** The Elasticsearch projection writes the current state (so the status, name and address converge), but stamps it with the time of the event that triggered it; an older event redelivered after a newer one moves `updatedOn` back. Nothing reads it for decisions. | Stamp the snapshot with the write model's last change time (a `LastChangedAt` column), or keep the larger of the two. |
| 14 | **A soft delete leaves the personal data in the event stream (known limitation).** `DELETE /api/customers/{id}` appends `CustomerDeleted` and releases the owner reservation; KYC.Worker then removes the MongoDB and Elasticsearch documents, and Screening erases its stored name on `kyc.customer-deleted.v1`. But the stream `customer-{id}` ([ADR 0006](adr/0006-event-sourced-customer.md)) is append-only and keeps every `CustomerCreatedDomainEvent` / `CustomerImportedDomainEvent` / `CustomerUpdatedDomainEvent` / `CustomerRejectedDomainEvent` / document event, and the `CustomerDeletedDomainEvent` itself stores the details too: name, date of birth, address, rejection reason, document metadata and the owner id, for ever, in EventStoreDB and in its backups. (The renamed `legacy_customers` tables of the one-off import hold the same fields for imported customers, and `kyc.customers` carries the name for its 7-day retention.) A right-to-erasure request therefore cannot be honoured today. | Decide per legal requirement; none is built. **(a) Crypto-shredding:** a data key per customer (a key table in the write database, or a KMS / Vault), the personal fields of each event encrypted with it by `CustomerEventSerializer`, and erasure = deleting the key; the history stays readable minus the personal data (the snapshot reader and projections must handle a "forgotten" customer). Needs an upcasting step or a one-off rewrite of the existing streams, and the key store's own backups to rotate. **(b) Stream deletion or truncation, then scavenge:** hard-delete (tombstone) `customer-{id}`, or append an anonymised `CustomerErased` snapshot event and set the stream's `$tb` (truncate-before) metadata past the personal events; an EventStoreDB **scavenge** then removes them physically. Simpler, but it loses the audit history of that customer, needs a scavenge schedule, and old backups keep the data until they expire. Either way: the publisher (it follows `$all`) must skip the removed events, and the legacy tables need their own erasure. |

## Corrections to earlier notes

Two statements made during the first pass of this review were wrong and are retracted:

- *"MediatR handlers are registered twice."* Not confirmed in the code; no change was needed.
- *"The authentication middleware is misordered."* There was no authentication middleware at all — the real finding is open item 1.
