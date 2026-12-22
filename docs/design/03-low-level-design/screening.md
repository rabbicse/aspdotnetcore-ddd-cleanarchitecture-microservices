# Screening: low-level design

Source: `microservices/Screening`. Detailed reference: [README](../../../microservices/Screening/README.md) (rules,
matching, CDC, retention, API); [event contract](../../events.md#screeningresults-screening-in-use);
[idempotency](../../idempotency.md); [wallet design](../../wallet/README.md) (cases 1-2 and 4-5). Shared conventions:
[README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

The AML check. Screens new and changed customers against a fictional sanctions list (a choreography participant in
onboarding) and screens transfers on Wallet's request (request and reply over Kafka). Results go to
`screening.results`; KYC verifies or rejects the customer, Wallet completes or rejects the transfer.

Owns: `ScreeningCheck` (one per customer details version or per transfer), `SanctionsEntry` (the list), the database
`screening`, the Elasticsearch indexes `screening-sanctions` and `screening-checks`, the Debezium connector
`screening-cdc` and its internal topics `screening.cdc.*`, and the topic `screening.results` (as producer).

Never:

- publishes or logs a name, or the matched entry: a flag carries only a reason code;
- answers "cleared" without a real search (an index behind the table or unreachable makes the handler throw);
- lets another service read its CDC topics (they are a private replication stream, not events);
- calls another service over HTTP; changes a customer or a transfer itself;
- keeps a screened name longer than 30 days after the check.

## 2. Project structure

```text
src/
├── Core/Screening.Domain                ScreeningChecks/ (ScreeningCheck, ScreenedName, Money, TransferScreeningPolicy,
│                                        NameRetentionPolicy, enums, ReasonCodes, events, IScreeningCheckRepository),
│                                        Sanctions/ (SanctionsEntry, SanctionsMatchRule, ISanctionsEntryRepository),
│                                        SeedWork (incl. ConcurrencyConflictException)
├── Application/Screening.Application    UseCases/Screenings (ScreenCustomer/ScreenTransfer, queries, read ports, Retention),
│                                        UseCases/Sanctions (commands, queries, SanctionsIndexReadiness, read ports),
│                                        Idempotency/, IntegrationEvents/ (contract, Consumed/, mapper, topics)
├── Infrastructures/
│   ├── Screening.Infrastructure         EF Core (ScreeningDbContext, configurations, repositories, UnitOfWork),
│   │                                    IdempotencyKeyCleanupService, ScreenedNamePurgeService, Kafka, auth, OpenTelemetry
│   └── Screening.Search.Elasticsearch.Infrastructure   ElasticsearchSanctionsMatcher, ElasticsearchScreeningCheckSearch,
│                                        Cdc/ (CdcIndexerService, CdcIndexer), SearchIndexInitializer, SanctionsIndexHealthCheck
└── Presentation/
    ├── Screening.API                    minimal APIs: /api/screenings, /api/sanctions, /api/me, /health/*; relay; purges
    └── Screening.Worker                 Kafka consumers behind the inbox, CDC indexer; /health/*
```

`Screening.API / Screening.Worker → Screening.Infrastructure, Screening.Search.Elasticsearch.Infrastructure →
Screening.Application → Screening.Domain`. The Domain depends only on `Mehedi.Core.SharedKernel`
(`DomainDependencyTests`).

## 3. Domain model

```mermaid
classDiagram
    class ScreeningCheck {
        <<aggregate root>>
        Guid Id
        ScreeningKind Kind
        ScreeningStatus Status
        string? ReasonCode
        Guid? CustomerId
        string? ScreenedName
        Guid? MatchedSanctionsEntryId
        double? MatchScore
        Guid? TransferId
        Guid? SenderCustomerId
        Guid? RecipientCustomerId
        long? Amount
        Guid SourceEventId
        DateTime RequestedOnUtc
        DateTime ScreenedOnUtc
        DateTime? NameErasedOnUtc
        ScreenCustomer(...)$ ScreeningCheck
        ScreenTransfer(...)$ ScreeningCheck
        CoversDetailsOf(requestedOnUtc) bool
        ResendResult()
        ForgetName(now)
    }
    class SanctionsEntry {
        <<aggregate root>>
        Guid Id
        string FullName
        string NormalisedName
        IReadOnlyList~string~ Aliases
        string ListSource
        string? Program
        bool IsActive
        long Version
        Create(...)$
        Update(...) bool
        Remove(now) bool
        ToCandidate() SanctionsCandidate
    }
    class ScreenedName { <<value object>> }
    class SanctionsMatchRule { <<domain service>> }
    class TransferScreeningPolicy { <<domain service>> }
    ScreeningCheck ..> ScreenedName : stores its normalised value
    ScreeningCheck ..> SanctionsMatchRule : customer checks
    ScreeningCheck ..> TransferScreeningPolicy : transfer checks
    SanctionsMatchRule ..> SanctionsEntry : candidates
```

- **`ScreenedName`**: accents removed, lower case, every non-letter-or-digit becomes a space, spaces collapsed
  (`"  José O'Brien-Smith "` → `"jose o brien smith"`); `ToString` never shows the name.
- **`SanctionsMatchRule`** (deterministic decision over the candidates): every listed word must be among the
  customer's words (any order, each once, extra words allowed); words of 6 letters or more (`FuzzyMinLength`) may differ
  by one edit (`MaxEditsPerWord`), shorter ones must be exact; the mean score must reach `MinimumScore` 0.9; aliases
  count like the full name; ties go to the highest score, then the lowest entry id. Result: `SanctionsMatch(EntryId,
  Score)` or none.
- **`TransferScreeningPolicy.Evaluate(Money amount, latestSenderCheck, latestRecipientCheck)`**, first match wins:
  `amount-over-limit` (above `SingleTransferLimit` = 5,000,000 minor units), `recipient-flagged`, `sender-flagged`.
  A party is flagged when its latest customer check is `Flagged` (`IsFlaggedParty`). `Money.Create` accepts only `BDT`
  and positive amounts. `ScreeningCheck.ScreenTransfer` takes the two latest checks and applies the policy itself, so
  no caller can hand it a reason code.
- **`ScreeningCheck`**: `ScreeningKind` `Customer` | `Transfer`, `ScreeningStatus` `Cleared` | `Flagged`, reason
  codes in `ReasonCodes` (`sanctions-match`, `amount-over-limit`, `recipient-flagged`, `sender-flagged`). A check is
  final when created: it has exactly one result. `CoversDetailsOf` compares details versions (`RequestedOnUtc`, the
  KYC event's `occurred-on`, kept to the microsecond). `ResendResult` raises the stored result again under the same
  event id. `ForgetName` erases the name (`NULL`) and records `NameErasedOnUtc`.
- **`SanctionsEntry`**: full name and aliases need at least two words, at most 200 characters, at most 20 aliases;
  list source and program at most 64 characters; `Remove` is a soft delete (`removed_on_utc`, inactive); a removed entry
  cannot be changed; `Update` and `Remove` return `false` when nothing changes. `Version` is the concurrency token and
  part of the index readiness fingerprint.
- **`NameRetentionPolicy`**: names are erased 30 days after the check.
- **Domain events**: `CustomerScreenedDomainEvent`, `TransferScreenedDomainEvent`; the mapper turns them into the four
  result events with the check id as event id.

## 4. Application layer

Pipeline: `LoggingBehavior` (Mehedi.Application.SharedKernel) → `ValidationBehavior` (local) → handler.

| Request | Handler | Validation | Result |
|---|---|---|---|
| `ScreenCustomerCommand(CustomerId, FirstName, LastName, SourceEventId, RequestedOnUtc)` | `ScreenCustomerCommandHandler` | `ScreenCustomerCommandValidator` (no values in messages) | `ScreeningOutcome`; throws `SanctionsIndexNotReadyException` / `SearchUnavailableException` so the consumer retries |
| `ScreenTransferCommand(...)` | `ScreenTransferCommandHandler` | `ScreenTransferCommandValidator` (BDT, amount > 0) | `ScreeningOutcome`; a known transfer re-sends its stored result |
| `CreateSanctionsEntryCommand` (scope `sanctions-create` + caller) | `CreateSanctionsEntryCommandHandler` | `CreateSanctionsEntryCommandValidator` + `SanctionsEntryValuesValidator` | `Result<IdempotentResponse<SanctionsEntryDto>>`, `201` |
| `UpdateSanctionsEntryCommand` | `UpdateSanctionsEntryCommandHandler` | `UpdateSanctionsEntryCommandValidator` | `Result<SanctionsEntryDto>`; `NotFound`, `Conflict` (removed entry, concurrent write) |
| `RemoveSanctionsEntryCommand` | `RemoveSanctionsEntryCommandHandler` | none | `Result<SanctionsEntryDto>`; a second remove is a no-op |
| `ListSanctionsEntriesQuery`, `GetSanctionsEntryQuery` | `ListSanctionsEntriesQueryHandler`, `GetSanctionsEntryQueryHandler` | none | from PostgreSQL |
| `SearchSanctionsQuery` | `SearchSanctionsQueryHandler` | `SearchSanctionsQueryValidator` | from `screening-sanctions`, `Unavailable` if Elasticsearch is down |
| `GetScreeningCheckQuery`, `ListScreeningChecksQuery` | `GetScreeningCheckQueryHandler`, `ListScreeningChecksQueryHandler` | `ListScreeningChecksQueryValidator` (exactly one of customer or transfer id) | `IScreeningCheckReader`, at most 50 checks, newest version first |
| `SearchScreeningChecksQuery` | `SearchScreeningChecksQueryHandler` | `SearchScreeningChecksQueryValidator` | `IScreeningCheckSearch` on `screening-checks` |

`SanctionsIndexReadiness.CheckAsync` compares the table with the index (row count and sum of row versions, index read
first) and returns a `SanctionsIndexSync`. Write ports live in the Domain next to their aggregate: `IScreeningCheckRepository` (`FindBySourceEventAsync`,
`FindLatestForCustomerAsync`, `FindByTransferAsync`, `ListHoldingNameScreenedBeforeAsync`, `Add`) and
`ISanctionsEntryRepository` (`Add`, `FindAsync`). Read ports stay in the Application: `ISanctionsEntryReader`,
`ISanctionsMatcher` (`FindCandidatesAsync`, at most `Search:CandidateLimit` 25), `IScreeningCheckReader`,
`IScreeningCheckSearch`.

## 5. API

Minimal APIs (`Http/ScreeningEndpoints.cs`, `Http/SanctionsEndpoints.cs`). No service calls Screening.API; it is for
operators, demos and E2E checks. Reference: [README, HTTP API](../../../microservices/Screening/README.md#http-api).

| Method | Route | Permission | Success | Errors | Idempotency |
|---|---|---|---|---|---|
| `GET` | `/api/screenings?customerId=` or `?transferId=` | `screening:read` | `200` checks | `400` (not exactly one id) | - |
| `GET` | `/api/screenings/{id}` | `screening:read` | `200` | `404` | - |
| `GET` | `/api/screenings/search?q=&outcome=&from=&to=&page=&pageSize=` | `screening:read` | `200` page | `400`, `503` | - |
| `GET` | `/api/sanctions[?includeRemoved=true]` | `screening:admin` | `200` list | - | - |
| `GET` | `/api/sanctions/{id}` | `screening:admin` | `200` | `404` | - |
| `GET` | `/api/sanctions/search?q=` | `screening:admin` | `200` hits with score | `400`, `503` | - |
| `POST` | `/api/sanctions` | `screening:admin` | `201` + `Location` | `400` (no key), `409` (in flight, `Retry-After: 1`), `422` (other body) | `Idempotency-Key` required |
| `PUT` | `/api/sanctions/{id}` | `screening:admin` | `200` entry | `404`, `409` (removed, concurrent write) | by state |
| `DELETE` | `/api/sanctions/{id}` | `screening:admin` | `204` (soft delete) | `404` | by state |
| `GET` | `/api/me` | signed in | `200` caller echo | `401` | - |

A check in a response never contains the name.

## 6. Messaging

Published (outbox, relay in Screening.API), topic `screening.results`:

| Event | Key | Payload |
|---|---|---|
| `screening.customer-cleared.v1` | customerId | `screeningId`, `customerId` |
| `screening.customer-flagged.v1` | customerId | `screeningId`, `customerId`, `reasonCode` (`sanctions-match`) |
| `screening.transfer-cleared.v1` | transferId | `screeningId`, `transferId` |
| `screening.transfer-flagged.v1` | transferId | `screeningId`, `transferId`, `reasonCode` |

`event-id` = `screeningId` (stable). Consumed by Screening.Worker, group `screening`, behind the inbox, dead letters
`screening.dlq` (10 attempts, backoff 1 s to 60 s):

| Topic | Event | Consumer → command |
|---|---|---|
| `kyc.customers` | `kyc.customer-created.v1`, `kyc.customer-updated.v1` (others skipped) | `CustomerScreeningConsumer` → `ScreenCustomerCommand` (source event id = `ConsumeContext.EventId`, version = `occurred-on`) |
| `kyc.customers` | `kyc.customer-deleted.v1` | `CustomerErasureConsumer` → `ForgetCustomerNameCommand`: `ForgetName` on every customer check of the customer still holding a name (idempotent by state, no event) |
| `screening.requests` | `wallet.transfer-screening-requested.v1` | `TransferScreeningConsumer` → `ScreenTransferCommand` |

Internal CDC (not events): Debezium writes `screening.cdc.sanctions_entries` (1 partition, compacted) and
`screening.cdc.screening_checks` (3 partitions, 7 days); `CdcIndexerService` reads them in group `screening-indexer`.

## 7. Persistence

`ScreeningDbContext` on PostgreSQL (`ConnectionStrings:ScreeningConnection`, database `screening`, through PgBouncer):

| Table | Key columns | Indexes and constraints |
|---|---|---|
| `screening_checks` | id, kind, status, reason_code, customer_id, screened_name, name_erased_on_utc, matched_sanctions_entry_id, match_score, transfer_id, sender_customer_id, recipient_customer_id, amount, currency, source_event_id, requested_on_utc, screened_on_utc | unique `ux_screening_checks_source_event_id`; unique `ux_screening_checks_transfer_id` (where `transfer_id IS NOT NULL`); unique `ux_screening_checks_customer_id_requested_on_utc` (where `customer_id IS NOT NULL`); partial `ix_screening_checks_name_retention` on `screened_on_utc` where `screened_name IS NOT NULL` |
| `sanctions_entries` | id, full_name, normalised_name, aliases (`text[]`), list_source, program, is_active, added_on_utc, updated_on_utc, removed_on_utc, `version` | index `ix_sanctions_entries_normalised_name`; `version` concurrency token |
| `idempotency_keys` | key, request_hash, resource_id, status_code, response_body, created_on_utc, expires_on_utc | index `ix_idempotency_keys_expires_on_utc` |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

Migrations (`Persistence/Migrations`): `InitialCreate`, `AddScreeningChecks`, `OneCheckPerCustomerDetailsVersion`,
`SanctionsListAndIdempotencyKeys` (list, demo seed of five fictional entries, keys, match columns, publication
`screening_cdc`), `ScreenedNameRetentionIndex`.

Elasticsearch: `screening-sanctions-v1` and `screening-checks-v1` behind the aliases `screening-sanctions` and
`screening-checks` (strict mappings; the checks index keeps the normalised name searchable but excluded from
`_source`). Documents are written by the CDC indexer with document id = row id and external version = LSN.

## 8. Key sequences

### Customer screening

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka kyc.customers
    participant I as Inbox (transaction)
    participant H as ScreenCustomerCommandHandler
    participant DB as screening DB
    participant ES as Elasticsearch screening-sanctions
    participant R as Outbox relay (API)
    K->>I: kyc.customer-created.v1 / -updated.v1 (group screening)
    I->>I: event id seen? skip
    I->>H: ScreenCustomerCommand
    H->>DB: check for this source event? return it
    H->>DB: latest check covers this details version (same or newer)? return it
    H->>DB: SanctionsIndexReadiness: table count + version sum
    H->>ES: index count + version sum
    alt index behind or unreachable
        H-->>I: throw (nothing stored; consumer retries, then screening.dlq)
    else in sync
        H->>ES: FindCandidatesAsync(name) (fuzzy, at most 25)
        H->>H: SanctionsMatchRule decides; ScreeningCheck.ScreenCustomer
        H->>DB: check + outbox row (event id = screeningId) + inbox row, COMMIT
        R->>R: publish screening.customer-cleared/flagged.v1 (key customerId)
    end
```

### Transfer screening (request and reply)

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka screening.requests
    participant H as ScreenTransferCommandHandler
    participant DB as screening DB
    participant O as screening.results
    K->>H: wallet.transfer-screening-requested.v1 (inbox)
    H->>DB: check for this transfer?
    alt already screened
        H->>DB: ResendResult: re-arm the outbox row with the same event id
    else new
        H->>DB: latest check of sender and of recipient
        H->>H: ScreeningCheck.ScreenTransfer(..., senderCheck, recipientCheck) → TransferScreeningPolicy.Evaluate
        H->>DB: check + outbox row + inbox row, COMMIT
    end
    DB-->>O: relay publishes screening.transfer-cleared/flagged.v1 (key transferId)
```

### CDC indexing

```mermaid
sequenceDiagram
    autonumber
    participant PG as PostgreSQL (WAL, publication screening_cdc)
    participant D as Debezium (Kafka Connect, role screening_cdc)
    participant K as screening.cdc.*
    participant X as CdcIndexerService (group screening-indexer)
    participant ES as Elasticsearch
    PG->>D: logical replication (pgoutput, direct to postgres:5432)
    D->>K: flattened row (__op, __lsn, __source_ts_ms), key = row id; delete = __deleted + tombstone
    K->>X: consume
    X->>ES: index document id = row id, version_type external, version = LSN
    alt older or repeated LSN
        ES-->>X: 409, logged as Stale
    else ES error
        X->>X: retry in place (1 s to 30 s), partition waits
    end
    X->>K: commit offset after the write
```

## 9. Background processing

| Hosted service | Host | What | Schedule |
|---|---|---|---|
| Outbox relay | API (`Messaging:Outbox:RelayEnabled`) | publishes results | batch 50, 10 attempts |
| `IdempotencyKeyCleanupService` | API | deletes expired `POST /api/sanctions` keys | `Idempotency:Cleanup` (15 min, batch 1000) |
| `ScreenedNamePurgeService` | API (`NameRetention:Enabled`) | `UPDATE ... SET screened_name = NULL, name_erased_on_utc = now` for checks older than `Retention`, in batches | at startup, then every `Interval` (1 h), `BatchSize` 500; no leader needed: row locks serialise replicas |
| `SearchIndexInitializer` | API and worker | creates the indexes and aliases if missing | startup |
| Kafka consumers | worker | group `screening` | 10 attempts, then `screening.dlq` |
| `CdcIndexerService` | worker (`Search:Cdc:Enabled`) | applies CDC changes to Elasticsearch | continuous |
| Debezium connector `screening-cdc` | Kafka Connect (compose, `debezium-init` registers it) | streams the two tables | continuous |

## 10. Configuration

| Key | Default |
|---|---|
| `ConnectionStrings:ScreeningConnection`, `ConnectionStrings:Kafka`, `ConnectionStrings:Elasticsearch` | - |
| `Messaging:Consumer:{Enabled,GroupId,DeadLetterTopic,MaxAttempts,InitialBackoff,MaxBackoff}` | `true`, `screening`, `screening.dlq`, 10, 1 s, 1 min |
| `Messaging:Outbox:{RelayEnabled,BatchSize,MaxAttempts}` | `true` in the API, 50, 10 |
| `Search:{SanctionsAlias,ChecksAlias,IndexVersion,RequestTimeout,CandidateLimit}` | `screening-sanctions`, `screening-checks`, 1, 10 s, 25 |
| `Search:Cdc:{Enabled,GroupId,SanctionsTopic,ChecksTopic,InitialBackoff,MaxBackoff}` | `true`, `screening-indexer`, `screening.cdc.sanctions_entries`, `screening.cdc.screening_checks`, 1 s, 30 s |
| `Idempotency:KeyLifetime`, `Idempotency:Cleanup:{Enabled,Interval,BatchSize}` | 24 h, `true`, 15 min, 1000 |
| `NameRetention:{Enabled,Retention,Interval,BatchSize}` | `true`, 30 days, 1 h, 500 |
| `Database:MigrateOnStartup`, `Auth:*`, `Observability:*` | |

Compose: `compose.screening.yml` (`screening-api` on `127.0.0.1:18082`, `screening-worker`, `kafka-connect` REST on
`18084`, `debezium-init`), with `SCREENING_DB_PASSWORD` and `SCREENING_CDC_PASSWORD`; the connector config is
`devops/debezium/screening-cdc.json`.

## 11. Error handling and resilience

- **Never a false "cleared"**: an index behind the table (`SanctionsIndexNotReadyException`) or Elasticsearch down
  (`SearchUnavailableException`) throws; nothing is committed and the consumer retries; after 10 attempts the event is
  dead-lettered and no result is published. Transfer screening needs no index.
- **Idempotency** (four layers): the inbox by event id; unique `source_event_id`; one check per customer details
  version (unique `(customer_id, requested_on_utc)`, an older version after a newer one is skipped); one check per
  transfer (unique `transfer_id`), and a repeat re-sends the stored result with the same event id. Two racing deliveries:
  one commits, the other hits the unique index, rolls back with the inbox transaction and finds the first check on
  retry.
- **Re-armed outbox rows**: re-staging an existing event id leaves a pending row alone, re-queues a published or
  dead-lettered one with a fresh attempt count, and stages anew if the row was cleaned up.
- **CDC**: external versioning on the LSN makes replays and reordering harmless; offsets are committed only after the
  write; an unreadable message is logged and skipped.
- **Sanctions admin**: concurrent writes to one entry: the loser gets `409` (row version).
- **Purge** failures are logged and retried at the next interval.

## 12. Observability

- **Traces**: OpenTelemetry over OTLP, the `Mehedi.EventBus` source for relay and consumer spans, continued from the
  message's `traceparent`.
- **Metrics**: the outbox relay's `outbox.*` instruments (meter `Mehedi.EventBus.Outbox`) and the standard ASP.NET Core,
  Npgsql and runtime instruments; no Screening-specific instruments.
- **Logs**: ids, statuses, reason codes, matched entry id and score only; never the name (`ScreenCustomerCommand` and
  `ScreenedName` override `ToString`; validation messages do not repeat values). The CDC indexer logs the lag per
  change; a stale change is logged as `Stale`.
- **Health**: `/health/ready` checks the database (`db`) and, in the worker, `sanctions-index`
  (`SanctionsIndexHealthCheck`: red while the index is behind or down).
- **Alerts**: none specific to Screening. The connector status is at `localhost:18084/connectors/screening-cdc/status`.

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Screening.Domain.UnitTests` | no | normalisation, `SanctionsMatchRule` (typos, near misses, score floor), transfer rules, aggregate, dependency rule |
| `Screening.Application.UnitTests` | no | handlers (NSubstitute, `FixedTimeProvider`), readiness, consumers, mapper |
| `Screening.Infrastructure.UnitTests` | no | model and migrations, repository and outbox on SQLite |
| `Screening.Infrastructure.IntegrationTests` | yes | PostgreSQL (migrations, publication, inbox and outbox, concurrent purges in `ScreenedNamePurgeTests`) and Elasticsearch (matching, near misses, versioned indexing, purged names in `ElasticsearchSearchTests`) |
| `Screening.API.Tests` | no | read and admin API, auth, idempotency, health |
| `Screening.Worker.Tests` | no | consume → screen → outbox pipeline |

## 14. Known limitations and open issues

From the [README](../../../microservices/Screening/README.md#not-done-yet) and the development to-do:

- Fixed: `kyc.customer-deleted.v1` is consumed (`CustomerErasureConsumer` → `ForgetCustomerNameCommand`), so a deleted
  customer's name is erased at once, not only by the 30-day purge.
- No operator override of a flag, hence no `screening:review` (fixed: no longer granted by `identity-init`).
- The list is a fictional demo seed; no real list import (OFAC, UN, EU) and no transliteration or phonetic matching.
- Customer results carry no reference to the KYC event they screened, so KYC recognises stale results by time only
  (KYC finding 10).
- A customer event that keeps failing (index never in sync) ends in `screening.dlq` with its payload (the name) for 30
  days, and the customer stays `Pending` in KYC.
- A stopped Debezium connector keeps its replication slot, and PostgreSQL keeps the WAL for it.
