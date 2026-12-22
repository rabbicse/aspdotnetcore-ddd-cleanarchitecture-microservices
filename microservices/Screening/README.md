# Screening service

> **Status: implemented** (cases 1–2 and 4–5 of the [wallet design](../../docs/wallet/README.md#core-cases)). KYC.Worker
> consumes the customer results (verify or reject) and Wallet requests transfer screening, so the whole loop runs in
> the compose stack (`up.sh all`). Open items are listed under
> [Not done yet](#not-done-yet).

The AML check. Screens new and changed customers against a **fictional** sanctions list (choreography participant in
onboarding) and screens transfers on Wallet's request (request/reply over Kafka): an amount above the single-transfer
limit (50,000 BDT) or a party flagged at onboarding is flagged. A flag carries a reason code, never the matched personal
data. The sanctions list is a table managed through an admin API; names are matched with fuzzy search on
Elasticsearch, which **change data capture** (Debezium) keeps in step with PostgreSQL.

Pattern it teaches: Choreography participant; request/reply over Kafka; a tiny rules engine; **CDC (Debezium) into a
search index, next to the transactional outbox for events**.

Owns: `ScreeningCheck`, `SanctionsEntry`.

## Core cases

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- **1–2 Onboarding.** `kyc.customer-created.v1` and `kyc.customer-updated.v1` (on `kyc.customers`) → the customer's
  normalised full name is matched against the sanctions list → `screening.customer-cleared.v1` or
  `screening.customer-flagged.v1` (`reasonCode` `sanctions-match`) on `screening.results`, keyed by `customerId`. An
  update is a new check (the name may have changed); the newest check is the customer's current result.
- **Erasure on deletion.** `kyc.customer-deleted.v1` (on `kyc.customers`, ids only) → `ForgetCustomerNameCommand`
  erases (NULL) the screened name of every check of that customer at once (`ScreeningCheck.ForgetName`), behind the
  inbox; the outcome stays. See [retention](#personal-data-and-retention).
- **4–5 Transfer screening.** `wallet.transfer-screening-requested.v1` (on `screening.requests`) → the rules below →
  `screening.transfer-cleared.v1` or `screening.transfer-flagged.v1` on `screening.results`, keyed by `transferId`.

### The rules

| Check | Rule | Reason code |
|---|---|---|
| Customer | The customer's name matches an active sanctions-list entry or one of its aliases (see [Sanctions matching](#sanctions-matching)) | `sanctions-match` |
| Transfer | `amount` > 5,000,000 minor units (50,000 BDT); exactly 50,000 BDT is cleared | `amount-over-limit` |
| Transfer | The recipient's latest customer check is flagged | `recipient-flagged` |
| Transfer | The sender's latest customer check is flagged | `sender-flagged` |

The first rule that matches, in this order, names the reason. A customer Screening has never screened counts as not
flagged. Only `BDT` and positive amounts are accepted; anything else fails validation and, after the consumer's
retries, lands in `screening.dlq`.

Name normalisation (`ScreenedName`): Unicode accents removed, lower case, every character that is not a letter or digit
becomes a space, spaces collapsed. `"  José O'Brien-Smith "` → `"jose o brien smith"`.

### Demo: trigger a flag

The list is the table `sanctions_entries`, seeded by the migration `SanctionsListAndIdempotencyKeys` with five invented,
obviously fake entries (source `DEMO`, program `DEMO-FICTIONAL`); `GET /api/sanctions` lists them:

| Entry | Register in KYC as (first name / last name) |
|---|---|
| Ivan Sanctioned | `Ivan` / `Sanctioned` |
| Olga Embargo | `Olga` / `Embargo` |
| Boris Blacklist | `Boris` / `Blacklist` |
| Mallory Watchlist | `Mallory` / `Watchlist` |
| Victor Frozen-Assets (alias Viktor Frozenassets) | `Victor` / `Frozen-Assets` (or `Frozen Assets`, or `Viktor` / `Frozenassets`) |

Case, accents, word order and extra middle names don't matter (`"SANCTIONED"` / `"Ivan Petrov"` matches too), and one
typo in a long word is tolerated (`Ivan` / `Sanctionned`). Any other name, for example `Rahim` / `Uddin`, is cleared, and
so are near misses such as `Ivana Sanctioned`, `Ivan Sanction`, `Doris Blacklist` or `Malory Watchlst`. A transfer of
more than 50,000 BDT (`amount` > `5000000`), or to or from a flagged customer, is flagged.

```bash
# with the screening overlay running (API on :18082)
curl -s -X POST http://localhost:8080/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ivan","lastName":"Sanctioned", ...}'          # KYC; note the customer id
curl -s "http://localhost:18082/api/screenings?customerId=<id>"   # Status "Flagged", ReasonCode "sanctions-match"
```

## Sanctions matching

The decision is the domain's, the search engine only finds candidates:

1. **Candidates (recall).** `ISanctionsMatcher` (`ElasticsearchSanctionsMatcher`) asks the `screening-sanctions` index
   for at most 25 active entries (`Search:CandidateLimit`) whose full name or aliases come close to the customer's name:
   a `multi_match` with `fuzziness: AUTO` plus an edge-n-gram prefix match, on an analyzer that folds case and accents
   (`asciifolding`, `lowercase`; no plugins). AUTO allows more edits than the rule below, so the index never hides a
   name the rule would match.
2. **Decision (precision).** `SanctionsMatchRule` (Domain) is deterministic and documented in code:
   - every word of the listed name must be found among the customer's words (each used once, any order; extra words,
     such as a middle name, are fine);
   - a listed word of **6 letters or more may differ by one typo** (insertion, deletion, substitution or swap of two
     neighbouring letters); shorter words must be exact, so `Ivana` is not `Ivan` and `Doris` is not `Boris`;
   - the score, the mean of `1 - distance / length` over the listed words, must reach **0.9**;
   - aliases count like the full name; among several matches the highest score wins, then the lowest entry id.
3. **Record.** A flagged check stores `matched_sanctions_entry_id` and `match_score` (an operator can see which entry and
   how close); the published result still carries only the reason code.

**Typos are a deliberate change.** The old hard-coded list matched exact words only. A sanctions screen that misses
`Sanctionned` is a worse failure than one extra review, so one typo in a long word now flags; the 0.9 floor keeps two
typos in a short name (`Malory Watchlst`, 0.87) cleared. Every demo case of the old list gives the same answer.

**Never a false "cleared".** Before deciding, the handler compares the table with the index (`SanctionsIndexReadiness`:
row count and the sum of row versions, index read first). If the index is behind (an entry added a moment ago, or the
indexer still replaying after a start) it throws `SanctionsIndexNotReadyException`; if Elasticsearch cannot be reached
it throws `SearchUnavailableException`. Either way nothing is committed, and the Kafka consumer retries the message
(Worker: 10 attempts, backoff 1 s doubling to 60 s), so a customer is screened once the index has caught up, or ends in
`screening.dlq` (no result at all) if it never does. Screening.Worker's `/health/ready` includes the same comparison
(`sanctions-index`), so readiness is red while the index is behind or down. Transfer screening needs no index.

## Change data capture (CDC) and search

```text
screening DB (PostgreSQL)                    Kafka                                   Elasticsearch
 sanctions_entries ┐  publication +  Debezium  screening.cdc.sanctions_entries ┐  Screening.Worker   screening-sanctions
 screening_checks  ┘  slot screening_cdc ───►  screening.cdc.screening_checks   ┘  indexer ────────►  screening-checks
```

- **Debezium** (Kafka Connect `quay.io/debezium/connect`, connector `screening-cdc`, config
  [`devops/debezium/screening-cdc.json`](../../devops/debezium/screening-cdc.json)) reads the WAL through the
  `pgoutput` plugin as the replication role `screening_cdc` (REPLICATION, `SELECT` on the two tables, nothing else),
  connecting to `postgres:5432` directly: logical replication needs a session, PgBouncer's transaction mode can't carry
  it. The publication `screening_cdc` lists the two tables and is created by the EF migration (Debezium's
  auto-creation is off). Records are flattened (`ExtractNewRecordState`, with `__op`, `__lsn`, `__source_ts_ms`), keyed
  by the row id; a delete becomes a `__deleted: "true"` record plus a tombstone. The password reaches the connector
  through Connect's `EnvVarConfigProvider`, so it is never stored in Kafka.
- **The indexer** (`CdcIndexerService` in Screening.Worker, group `screening-indexer`, `Search:Cdc:*`) writes each change
  to its alias with the document id = row id and **external versioning on the LSN**: a redelivered or older change is
  rejected by Elasticsearch (`409`, logged as `Stale`), so replays and reordering never overwrite a newer row. Offsets
  are committed only after the write; an Elasticsearch error is retried in place with backoff (1 s to 30 s), so the
  partition waits rather than skipping. An unreadable message is logged and skipped. Each applied change logs how many
  milliseconds after the commit it arrived (the CDC lag).
- **Indexes**: `screening-sanctions-v1` / `screening-checks-v1` behind the aliases `screening-sanctions` and
  `screening-checks`, created at startup (`SearchIndexInitializer`) with strict mappings. The checks index keeps the
  normalised name searchable but excluded from `_source`: no API returns it.

**CDC or outbox?** Integration events (`screening.results`) still go through the **transactional outbox**: they are a
published contract, chosen and shaped by the domain, versioned, consumed by other services. The **CDC topics** are a
copy of Screening's own rows for its own read model: internal, schema = table, read only by Screening.Worker, not in
[docs/events.md](../../docs/events.md)'s contract and not consumed by Audit or anyone else. CDC suits a read model
because it sees every committed row change (including ones made by migrations or by hand), in commit order, without the
application having to remember to publish.

**Personal data.** `screening.cdc.screening_checks` carries the normalised name (as `screening_checks` does), so the
topic keeps 7 days only; when the name is erased (the [purge](#the-name-purge), 30 days after the check) the update flows through
CDC and the index forgets it too. `screening.cdc.sanctions_entries` is compacted (latest row per entry).

## Idempotency

Kafka delivers at least once. The inbox drops a redelivered `event-id`, but a handler must also stay right when the
*same fact* arrives under another event id (a producer staging it twice, a requester asking again) or out of order.

| Case | What happens | Backed by |
|---|---|---|
| Same `event-id` again | The **inbox** (`inbox_messages`, consumer `screening`) skips it; the check, its outbox row and the inbox mark commit in one transaction. Past the inbox (after its retention), the check that event produced is found and nothing is done. | inbox primary key; `source_event_id` unique |
| Same customer details version, new `event-id` | One check per **version of the customer's details**: the `occurred-on` of `kyc.customer-created/updated.v1`, which is the moment KYC changed the details (`requested_on_utc`, kept to the microsecond). The second event is acknowledged; nothing is screened or published. | unique `(customer_id, requested_on_utc)` |
| Older customer version after a newer one (out of order) | Skipped: the newer check stands. Screening it would publish a result about an old name *after* the current one, and KYC could not tell it is stale (a result's time is when Screening decided). | handler compares with the latest check's version |
| Transfer asked about again (new `event-id`) | **A transfer is screened once.** No new decision and no error: the stored result is **re-sent unchanged** (same screening id, outcome, reason code and time), so a requester that lost the first answer gets it, and one that has it drops the copy in its inbox. A second request with other parties or amount gets the first decision too (logged as a warning). | unique `transfer_id` (where not null) |

**Stable event ids.** A result's `event-id` is its check's id (`screeningId`), not a fresh one. A check has exactly one
result, so a re-sent result is the same message. Re-sending it stages that event id again; the outbox's primary key is
the event id, so the unit of work re-arms the existing `outbox_messages` row instead (still pending: left alone;
published or dead-lettered: queued again with a fresh attempt count; already cleaned up: staged anew).

Two deliveries racing on one version or one transfer: one commits, the other hits the unique index, rolls back with the
inbox transaction, and on the consumer's retry finds the first check.

Migration `OneCheckPerCustomerDetailsVersion` replaces the index `(customer_id, screened_on_utc)` with the unique
`(customer_id, requested_on_utc)`; before creating it, it deletes later duplicate checks of one version (keeping the
first). The customer's "latest" check is now the newest *version*, not the last screened.

`POST /api/sanctions` follows [docs/idempotency.md](../../docs/idempotency.md): it requires an `Idempotency-Key` (1–200
characters, scoped per caller; `400` without one, as Wallet's money operations), stored in `idempotency_keys` with the new entry; the same key and body again replays the first
answer with `Idempotency-Replayed: true`, another body under the key is `422`, a request still in flight is `409`
(`Retry-After: 1`). Keys expire after 24 h (`Idempotency:KeyLifetime`); `IdempotencyKeyCleanupService` in the API
deletes them. `PUT` and `DELETE` are idempotent by state (the same values again change nothing, a second delete is
`204`); of two concurrent writes to one entry, the loser gets `409` (row version as concurrency token).

## Personal data and retention

`kyc.customer-created.v1` and `-updated.v1` are the only events that carry personal data (the name). Screening is the
consumer that stores it, so it owns its retention:

- **Stored:** only the *normalised* full name, on the customer's check (`screening_checks.screened_name`), so an operator
  can tell why a check was flagged. Never the raw event, never the date of birth or address (KYC doesn't send them).
- **Never logged, never published.** Logs carry ids, statuses and reason codes only; `ScreenCustomerCommand` and
  `ScreenedName` override `ToString` so a name cannot reach a log line by accident; validation messages don't repeat
  values, so a dead letter's `dlq-error` carries no name. The API never returns the name. Results carry ids and a
  reason code.
- **Policy:** keep the name for **30 days** after the check (`screened_on_utc`), then erase it
  (`NameRetentionPolicy`, `ScreeningCheck.ForgetName`). Erase it at once when the customer is deleted:
  `CustomerErasureConsumer` turns `kyc.customer-deleted.v1` into `ForgetCustomerNameCommand`, which applies
  `ForgetName` to every customer check of that customer that still holds a name, in the inbox transaction (the erasure
  and the inbox mark commit together). Idempotent by state: a redelivery, or the same deletion under another event
  id, finds no name left and writes nothing; a customer Screening never screened is no error. The outcome, reason code
  and ids stay, so a transfer involving the customer is still screened against the past result. Like the purge, each
  erased row reaches the `screening-checks` index through CDC. Not covered: a `created`/`updated` event replayed by
  hand from `screening.dlq` after the deletion would store the name again (until the 30-day purge).

### The name purge

`ScreenedNamePurgeService` (a `BackgroundService` in **Screening.API**, beside the idempotency-key cleanup; no Hangfire)
runs at startup and then every `NameRetention:Interval`:

| Setting | Default | |
|---|---|---|
| `NameRetention:Enabled` | `true` | `false` in `Testing` |
| `NameRetention:Retention` | `30.00:00:00` | must be positive (checked at startup) |
| `NameRetention:Interval` | `01:00:00` | a name outlives its 30 days by at most about this |
| `NameRetention:BatchSize` | `500` | checks per batch (one transaction) |

- **Erase means `NULL`.** `screened_name` becomes `NULL` and `name_erased_on_utc` records when: the purge calls the
  aggregate (`ScreeningCheck.ForgetNameIfDue`, which asks `NameRetentionPolicy.IsDue` and then `ForgetName`), so the
  rule and the erasure have one implementation. No marker value: a marker would still be a searchable string, and `NULL` is what
  a transfer check already holds. Everything else stays: status, reason code, ids (check, customer, source event),
  requested and screened times, `matched_sanctions_entry_id` and `match_score`. No event is published (nothing outside
  Screening ever received the name from it).
- **Batches.** Each batch loads the oldest `BatchSize` candidates (`screened_name IS NOT NULL AND screened_on_utc <
  cutoff`, the same filter as `IsDue`, which `ScreenedNamePurgeTests` checks on the same rows), erases them through the
  aggregate and saves them in one short transaction (one unit of work), repeated until a batch comes back short. The partial index `ix_screening_checks_name_retention`
  (`screened_on_utc WHERE screened_name IS NOT NULL`, migration `ScreenedNameRetentionIndex`) only holds checks that
  still have a name, so it shrinks as the purge works and the query stays cheap.
- **Several replicas.** No leader, no `SKIP LOCKED` needed: `screened_name` is the check's concurrency token (erasing it
  is the only change a check ever gets), so each UPDATE is `... WHERE id = @id AND screened_name = <as loaded>`. Two
  replicas that load the same rows serialise on the row locks, PostgreSQL re-checks the token on the committed row, the
  second one's batch matches nothing and rolls back (`ConcurrencyConflictException`), and it loads the next candidates.
  The same holds for the purge racing a customer deletion (the consumer retries). Each name is erased once (one CDC change per check, `name_erased_on_utc` = the first erasure); covered on PostgreSQL by two
  concurrent purges in `ScreenedNamePurgeTests` (integration). A run that fails (database away) is logged and retried at the next interval. Logs carry counts
  only.
- **What still needs the name: nothing.** A later version of the customer's details is screened with the name of its
  own `kyc.customer-updated.v1`; the "same or older version" check compares `requested_on_utc`, not the name; transfer
  screening only asks whether the latest customer check is flagged; the read API never returned the name. The one
  visible effect: **`GET /api/screenings/search?q=<name>` no longer finds a purged check** (by id, customer id, reason
  code, outcome and time it still does).

### When the name is gone, everywhere

| Copy | Holds the name | Gone |
|---|---|---|
| `screening_checks` row | until the purge | day 30, within `Interval` (1 h); the old row version stays on disk until autovacuum, the WAL until it is recycled |
| `screening.cdc.screening_checks` (Kafka) | the insert's change record only | **7 to 14 days after the check**, long before the purge: `retention.ms` is 7 days, but Kafka deletes whole segments, and a segment rolls after 7 days (`segment.ms` broker default) or 1 GiB. The purge's own change carries the row *after* the update (`ExtractNewRecordState`, default replica identity), so `screened_name: null`: it adds no name to Kafka |
| `screening-checks` index (Elasticsearch) | indexed (searchable), never in `_source` | about a second after the purge (CDC lag): the indexer **replaces** the document with the row (an index request, not a partial update), so the name is no longer in it; covered with a real Elasticsearch in `ElasticsearchSearchTests` (search by name and an `exists` query find nothing, and a replayed older change is refused by the LSN version). The superseded version is physically dropped at the next segment merge |
| Logs, events, `outbox_messages`, `inbox_messages`, the read API | never | - |

Outside Screening's control: `kyc.customers` (KYC's topic, 7 days) carries the name in the two KYC events, and a
customer event that Screening dead-letters keeps its payload in `screening.dlq` for 30 days.

## HTTP API

No service calls Screening.API (Kafka is the only link). For operators, demos and E2E assertions.

| Endpoint | Permission | Returns |
|---|---|---|
| `GET /api/screenings?customerId={id}` | `screening:read` | The customer's checks, newest details version first (at most 50) |
| `GET /api/screenings?transferId={id}` | `screening:read` | The transfer's check |
| `GET /api/screenings/{id}` | `screening:read` | One check, or `404` |
| `GET /api/screenings/search?q=&outcome=&from=&to=&page=&pageSize=` | `screening:read` | Checks from the `screening-checks` index: `q` is an id (any of the check's ids) or text matched fuzzily against the screened name (until it is [purged](#the-name-purge)) and reason code; `outcome` `Cleared`/`Flagged`; `from`/`to` screening time (UTC). `503` if Elasticsearch is down. Never returns the name |
| `GET /api/sanctions[?includeRemoved=true]` | `screening:admin` | The list (from PostgreSQL) |
| `GET /api/sanctions/{id}` | `screening:admin` | One entry, or `404` |
| `GET /api/sanctions/search?q=` | `screening:admin` | Entries from the `screening-sanctions` index, fuzzy, best first, with score |
| `POST /api/sanctions` | `screening:admin` | `201` + `Location`; body `fullName`, `aliases`, `listSource`, `program` (idempotent, see above) |
| `PUT /api/sanctions/{id}` | `screening:admin` | `200` + the entry; `409` for a removed entry |
| `DELETE /api/sanctions/{id}` | `screening:admin` | `204`: soft delete (`removed_on_utc`), so the index drops it from matching |

A listed name needs at least two words; aliases at most 20. Search results reach the index within the CDC lag (about a
second): a new entry is matched as soon as it is indexed, and customer screening waits until it is (see above).

Exactly one of `customerId` and `transferId` (else `400`). A check: `id`, `kind` (`Customer`, `Transfer`), `status`
(`Cleared`, `Flagged`), `reasonCode`, `customerId`, `transferId`, `senderCustomerId`, `recipientCustomerId`, `amount`,
`currency`, `requestedOnUtc` (the requesting event's time), `screenedOnUtc`. Never the name.

Auth: Chabi access tokens with the permission in the table (`403` without it, `401` without a token); the `operator`
role of `devops/identity/identity-init.sh` has both `screening:read` and `screening:admin`. `GET
/api/me` echoes the caller. `Auth:Enabled` is off in `Development`, `Testing` and `Docker`. See
[docs/identity.md](../../docs/identity.md).

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `screening.results` | customerId or transferId | `screening.customer-cleared.v1`, `-customer-flagged.v1`, `-transfer-cleared.v1`, `-transfer-flagged.v1` |

Consumes (group `screening`, dead letters to `screening.dlq`):

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-created.v1`, `kyc.customer-updated.v1` (these two carry the name, on purpose), `kyc.customer-deleted.v1` (ids only: erase the stored name); the others are skipped |
| `screening.requests` | `wallet.transfer-screening-requested.v1` |

Headers as KYC's (`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database
(`screening`); no HTTP calls to other services.

Internal CDC topics (not events, see [above](#change-data-capture-cdc-and-search)): `screening.cdc.sanctions_entries`
(1 partition, compacted) and `screening.cdc.screening_checks` (3 partitions, 7 days), written by Debezium and read by
the indexer (group `screening-indexer`); Kafka Connect keeps its state in `screening-connect.{configs,offsets,status}`.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Screening.API**: the HTTP API above, `/health/*`, the **outbox relay** (`Messaging:Outbox:RelayEnabled`) that
  publishes the results, the idempotency-key cleanup and the [name purge](#the-name-purge). With `--migrate` (compose's one-shot
  `screening-migrate`) it applies the migrations and exits; `Database:MigrateOnStartup` does it on start (off in compose).
- **Screening.Worker**: runs the Kafka consumers (`CustomerScreeningConsumer`, `CustomerErasureConsumer`, `TransferScreeningConsumer`) and the CDC
  indexer; the handlers stage results into the same outbox table. A web host only so it can answer `/health/live` and
  `/health/ready` (database and `sanctions-index`).

Both create the indexes at startup if missing (`ConnectionStrings:Elasticsearch`, `Search:*`).

## Persistence

`ScreeningDbContext` on PostgreSQL (`ConnectionStrings:ScreeningConnection`, database `screening` through PgBouncer in
transaction mode; no `EnableRetryOnFailure`):

| Table | What |
|---|---|
| `screening_checks` | One row per check: kind, status, reason code, customer id and normalised name (customer checks), `matched_sanctions_entry_id` and `match_score` (flagged by a match), transfer, sender, recipient, amount, currency (transfer checks), source event id, requested/screened times, `name_erased_on_utc` |
| `sanctions_entries` | The sanctions list: full name, normalised name, aliases (`text[]`), list source, program, active flag, added/updated/removed times, `version` (concurrency token, also the readiness fingerprint) |
| `idempotency_keys` | `POST /api/sanctions` keys (24 h) |
| `outbox_messages` | Results waiting for the relay (Mehedi.EventBus.Outbox) |
| `inbox_messages` | Events the worker has handled |

Migrations: `InitialCreate` (outbox, inbox), `AddScreeningChecks`, `OneCheckPerCustomerDetailsVersion`,
`SanctionsListAndIdempotencyKeys` (sanctions list + demo seed, idempotency keys, match columns, and the publication
`screening_cdc` with `SELECT` granted to the role `screening_cdc` when it exists), `ScreenedNameRetentionIndex` (the
purge's partial index).

## Layout

`Screening.API / Screening.Worker → Screening.Infrastructure, Screening.Search.Elasticsearch.Infrastructure →
Screening.Application → Screening.Domain`.

```text
Screening/
├── src/
│   ├── Core/Screening.Domain/                      # ScreeningCheck, ScreenedName, SanctionsEntry, SanctionsMatchRule, TransferScreeningPolicy, Money, repository ports
│   ├── Application/Screening.Application/          # UseCases/Screenings: ScreenCustomer/ScreenTransfer commands,
│   │                                               # queries, read ports; IntegrationEvents: contract, consumers, mapper
│   ├── Infrastructures/Screening.Infrastructure/   # EF Core (checks, sanctions, keys, outbox, inbox), repositories, Kafka, auth, OTel
│   ├── Infrastructures/Screening.Search.Elasticsearch.Infrastructure/  # matcher, check search, CDC indexer, index health
│   └── Presentation/
│       ├── Screening.API/                          # /api/screenings, /api/sanctions, /api/me, /health/*, OpenAPI
│       └── Screening.Worker/                       # Kafka consumers behind the inbox, CDC indexer; /health/* only
└── tests/
    ├── Screening.Domain.UnitTests/                 # normalisation, matching, rules, aggregate, dependency rule
    ├── Screening.Application.UnitTests/            # handlers (NSubstitute, FixedTimeProvider), consumers, mapper
    ├── Screening.Infrastructure.UnitTests/         # model + migrations, repository and outbox on SQLite
    ├── Screening.Infrastructure.IntegrationTests/  # Testcontainers: PostgreSQL (migrations, publication, inbox + outbox)
    │                                               # and Elasticsearch (matching, near misses, versioned indexing)
    ├── Screening.API.Tests/                        # WebApplicationFactory: read API, auth, health
    └── Screening.Worker.Tests/                     # WebApplicationFactory: the consume → screen → outbox pipeline
```

## Build and test

Run from `microservices/Screening`:

```bash
dotnet build Screening.slnx
dotnet test  Screening.slnx --filter "Category!=Integration&Category!=E2E"   # no Docker
dotnet test  tests/Screening.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet run --project src/Presentation/Screening.API      # http://localhost:5385/openapi/v1.json
dotnet run --project src/Presentation/Screening.Worker   # http://localhost:5386/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Screening.Infrastructure \
  --startup-project src/Presentation/Screening.API --output-dir Persistence/Migrations
docker build -t screening-api --target api .
docker build -t screening-worker --target worker .
```

Compose: overlay `devops/compose/compose.screening.yml` (`screening-api` on `127.0.0.1:${SCREENING_API_PORT:-18082}`,
`screening-worker`, `kafka-connect` with REST on `127.0.0.1:${SCREENING_CONNECT_PORT:-18084}`, one-shot
`debezium-init`); the helper scripts add `search` (Elasticsearch) with it. Needs `SCREENING_DB_PASSWORD` and
`SCREENING_CDC_PASSWORD` in `devops/.env`. Locally, `dotnet run` expects Elasticsearch on `localhost:19200`
(`appsettings.Development.json`). Check the connector with `curl -s localhost:18084/connectors/screening-cdc/status`.

A stopped connector keeps its replication slot, and PostgreSQL keeps the WAL for it: on a long-lived machine, drop the
slot (`SELECT pg_drop_replication_slot('screening_cdc')`) if you remove the screening overlay for good.

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/screening-ci.yml`](../../.github/workflows/screening-ci.yml).

## Not done yet

- An operator overriding a flag is out of scope. There is therefore no `screening:review` permission: `identity-init`
  no longer grants it (it did, but no endpoint checked it); add it back together with such an endpoint. The API's
  permissions are `screening:read` and `screening:admin` only.
- Real sanctions lists (OFAC, UN, EU) and their import; transliteration and phonetic matching.
