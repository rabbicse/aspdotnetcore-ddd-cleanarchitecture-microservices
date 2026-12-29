# 05 Data design

How the Digital Wallet System stores data: who owns each store, the logical and physical models, KYC's event store,
the read models, the topics as data, retention, personal data, consistency, backup and schema migration. Every table,
column and setting below is taken from the EF Core model snapshots, migrations, SQL files, compose files and options
classes at the commit this page was written against; the files are linked so a reader can check them.

Related: [event contract](../events.md), [idempotency](../idempotency.md), [wallet design](../wallet/README.md),
[KYC architecture](../../microservices/KYC/docs/architecture.md), [ADR 0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md),
[API design](06-api-design.md).

## Data ownership

**One database per service, and no service reads another's.** Services share data only through the Kafka topics in
[docs/events.md](../events.md) and through their HTTP APIs.

| Service | Store(s) it owns | Role / user | Reached through |
|---|---|---|---|
| KYC | EventStoreDB (streams `customer-*`, `customerowner-*`); PostgreSQL database `kyc` (or SQL Server, `mssql` overlay); MongoDB database `KYC`; Elasticsearch alias `kyc-customers`; ClickHouse database `kyc`; cache (DistCache or Redis); MinIO bucket `kyc-documents` | `kyc` (PostgreSQL), `kyc-documents` (MinIO) | Write DB through PgBouncer; job store (`jobs` schema) directly on `postgres:5432` |
| Wallet | PostgreSQL `wallet` | `wallet` | PgBouncer |
| Screening | PostgreSQL `screening`; Elasticsearch aliases `screening-sanctions`, `screening-checks` | `screening`; `screening_cdc` (replication, read only) | PgBouncer; Debezium directly on `postgres:5432` |
| Payout | PostgreSQL `payout` | `payout` | PgBouncer |
| Partners | PostgreSQL `partners` (schemas `public`, `fake_card`, `fake_bank`) | `partners` | PgBouncer |
| Notification | PostgreSQL `notification` | `notification` | PgBouncer |
| Accounting | PostgreSQL `accounting` | `accounting` | PgBouncer |
| Audit (Go) | ClickHouse database `audit` | `audit_writer`, `audit_reader` | ClickHouse native protocol |
| Analytics (Go) | ClickHouse databases `analytics` (facts) and `analytics_daily` (aggregates) | `analytics_writer`, `analytics_reader` | ClickHouse native protocol |
| Realtime (Go) | No database; the compacted topic `realtime.owners` | — | Kafka |
| Chabi (identity provider, not in this repo) | PostgreSQL `identity` | `identity` | — |

How isolation is enforced ([02-services.sh](../../devops/postgres/init/02-services.sh), [01-kyc.sh](../../devops/postgres/init/01-kyc.sh)):

- Each service database has an owner role with the same name; passwords come from `<SERVICE>_DB_PASSWORD` in
  `devops/.env`, never from files. The script only adds roles and databases; it never drops one.
- `REVOKE CONNECT, TEMPORARY ... FROM PUBLIC` on every service database and on `kyc`, so a role can connect only to its
  own database. The owner also owns schema `public`.
- `screening_cdc` is a `LOGIN REPLICATION` role that may connect only to `screening` and `SELECT` the two captured tables.
- ClickHouse users are granted per database: writers `CREATE TABLE, INSERT, SELECT` (Analytics' writer also manages
  views in `analytics_daily`), readers `SELECT` only ([analytics-init.sh](../../devops/clickhouse/analytics-init.sh),
  [audit-init.sh](../../devops/clickhouse/audit-init.sh)).

**PgBouncer in transaction mode** ([pgbouncer.ini.template](../../devops/postgres/pgbouncer/pgbouncer.ini.template)):
`pool_mode = transaction`, `max_prepared_statements = 200`, SCRAM authentication. Service connection strings add
`No Reset On Close=true;Max Auto Prepare=0`. Consequences for the code:

- No session state on the write side: no `LISTEN`, no session-level settings, no `EnableRetryOnFailure` (the publisher,
  index and inbox run their own transactions).
- Payout claims work with `SKIP LOCKED` and leases instead of `LISTEN`, so it works through PgBouncer.
- Two connections bypass PgBouncer on purpose: KYC's job store (`ConnectionStrings:JobsConnection`, it uses
  `LISTEN/NOTIFY`) and Debezium (logical replication cannot go through a pooler).

## Logical data model

| Service | Aggregates and entities | Business keys (unique) | References to other services (by id only, no foreign key) |
|---|---|---|---|
| KYC | `Customer` (event sourced) with `CustomerDocument`s; value objects `PersonName`, `DateOfBirth`, `Address`; owner reservation per Chabi `sub`; background job | customer id; one live customer per owner (`customerowner-{ownerId}`); job `(kind, owner, idempotency_key)` | owner id = Chabi `sub` |
| Wallet | `WalletAccount` with `Hold`s; `TopUp`; `Transfer`; `Withdrawal`; ledger postings (`LedgerEntry`); `VerifiedCustomer` (local copy of `kyc.customer-verified.v1`) | one wallet per customer; one hold per transfer or withdrawal; `(posting_id, wallet_id)` | `customer_id` (KYC), `owner_id` (Chabi) |
| Screening | `SanctionsEntry` (the list); `ScreeningCheck` (customer or transfer) | `source_event_id`; `transfer_id`; `(customer_id, requested_on_utc)` | `customer_id` (KYC), `transfer_id`, sender and recipient customer ids (Wallet) |
| Payout | `Payout` | one payout per `withdrawal_id` | `withdrawal_id`, `wallet_id` (Wallet) |
| Partners | `CardCharge` (fake card gateway), `BankPayment` (fake bank) | one charge per `top_up_id`; one payment per idempotency key (payout id) | `top_up_id`, `wallet_id` (Wallet), payout id (Payout) |
| Notification | `CustomerNotification` | `DeduplicationKey` (template + business id) | `CustomerId` (KYC), source event id |
| Accounting | `Account` (chart of accounts, seeded); `JournalEntry` with `JournalLine`s; settlement facts `PayoutOutcome`, `WalletBalanceReport` | `(kind, source_id)` per entry; account `number` | `source_id`, `wallet_id`, `payout_id`, `withdrawal_id`, `top_up_id` |

Money is always an integer amount in minor units (`bigint`, poisha) plus a three-letter currency; there is no floating
point for money anywhere. Every service stores times in UTC (`timestamp with time zone`, ClickHouse `DateTime64(3, 'UTC')`).

## Physical schemas (relational)

Every service except Notification and Accounting has the Mehedi.EventBus.Outbox tables; every consumer has the inbox.
They are identical across services:

| Table | Key | Columns | Indexes |
|---|---|---|---|
| `outbox_messages` | `Id` (uuid = event id) | `Topic`, `Key`, `EventName` (varchar 200), `Payload` (text), `OccurredOnUtc`, `Attempts`, `NextAttemptOnUtc`, `PublishedOnUtc`, `DeadLetteredOnUtc`, `LastError` (2000), `LockId`, `LockedUntilUtc`, `TraceParent` (55), `TraceState` (512) | `(Topic, Key, OccurredOnUtc)`; `(PublishedOnUtc, DeadLetteredOnUtc, NextAttemptOnUtc, OccurredOnUtc)` |
| `inbox_messages` | `(EventId, Consumer)` | `EventName`, `ProcessedOnUtc` | `(ProcessedOnUtc)` |

Notification and Accounting have the inbox only: they publish nothing.

The diagrams show every column with its PostgreSQL type (`varchar` = `character varying`, `timestamptz` =
`timestamp with time zone`). Key markers: PK, FK and UK; a UK marker on several columns of one table can mean one
composite unique index, as the notes under each diagram say. Open the `.html` next to each image for the interactive
version.

### Wallet (`wallet`)

![Wallet database ERD](05-data/wallet.erd.svg)

[Interactive](05-data/wallet.erd.html) · source: [WalletDbContextModelSnapshot.cs](../../microservices/Wallet/src/Infrastructures/Wallet.Infrastructure/Persistence/Migrations/WalletDbContextModelSnapshot.cs)

| Table | Primary key | Unique / constraints | Foreign keys (all `RESTRICT`) | Other indexes |
|---|---|---|---|---|
| `verified_customers` | `customer_id` | | | |
| `wallets` | `id` | `customer_id`; `version` is a concurrency token | `customer_id` → `verified_customers` | `owner_id` |
| `holds` | `id` | | `wallet_id` → `wallets` | `(wallet_id, status)` |
| `transfers` | `id` | `hold_id` | `from_wallet_id`, `to_wallet_id` → `wallets`; `hold_id` → `holds` | `from_wallet_id`, `to_wallet_id`, `(status, created_on)` |
| `withdrawals` | `id` | `hold_id` | `wallet_id` → `wallets`; `hold_id` → `holds` | `wallet_id`, `(status, created_on)` |
| `ledger_entries` | `id` | `(posting_id, wallet_id)` | `wallet_id` → `wallets` (null for external accounts) | `(wallet_id, created_on)` |
| `top_ups` | `id` | status `Pending`/`Completed`/`Declined`, `decline_reason`, `card_reference` | `wallet_id` → `wallets` | `(status, created_on)` |
| `idempotency_keys` | `key` (varchar 300) | `version` is a concurrency token | | `expires_on` |

### Screening (`screening`)

![Screening database ERD](05-data/screening.erd.svg)

[Interactive](05-data/screening.erd.html) · source: [ScreeningDbContextModelSnapshot.cs](../../microservices/Screening/src/Infrastructures/Screening.Infrastructure/Persistence/Migrations/ScreeningDbContextModelSnapshot.cs)

| Table | Primary key | Unique / constraints | Other indexes |
|---|---|---|---|
| `sanctions_entries` | `id` | `version` (bigint) concurrency token; `aliases` is `text[]`; demo rows seeded by the migration | `ix_sanctions_entries_normalised_name` |
| `screening_checks` | `id` | `ux_screening_checks_source_event_id`; `ux_screening_checks_transfer_id` (where not null); `ux_screening_checks_customer_id_requested_on_utc` (where `customer_id` not null) | `ix_screening_checks_name_retention` on `screened_on_utc` where `screened_name` is not null |
| `idempotency_keys` | `key` (varchar 400) | | `ix_idempotency_keys_expires_on_utc` |

No foreign keys. The migration `SanctionsListAndIdempotencyKeys` also creates the publication `screening_cdc` for
`sanctions_entries` and `screening_checks` and grants `SELECT` on them to `screening_cdc`.

### Payout (`payout`)

![Payout database ERD](05-data/payout.erd.svg)

[Interactive](05-data/payout.erd.html) · source: [PayoutDbContextModelSnapshot.cs](../../microservices/Payout/src/Infrastructures/Payout.Infrastructure/Persistence/Migrations/PayoutDbContextModelSnapshot.cs)

| Table | Primary key | Unique / constraints | Other indexes |
|---|---|---|---|
| `payouts` | `id` | `ux_payouts_withdrawal_id`; `lease_token` concurrency token | `ix_payouts_due` on `next_attempt_at` where `status = 'Pending'` |

`payouts` carries the claim columns (`locked_by`, `locked_until`, `lease_token`), the retry state (`attempts`,
`next_attempt_at`, `last_error`), `outcome_unknown` (saved with each attempt and its bank request) and
`answer_due_at` (when the attempt's answer is due). The fake bank's `fake_bank.payments` moved to Partners
(migration `BankOverKafka` drops it here).

### Partners (`partners`)

![Partners database ERD](05-data/partners.erd.svg)

[Interactive](05-data/partners.erd.html) · source: [PartnersDbContextModelSnapshot.cs](../../microservices/Partners/src/Infrastructures/Partners.Infrastructure/Persistence/Migrations/PartnersDbContextModelSnapshot.cs)

| Table | Primary key | Columns | Other indexes |
|---|---|---|---|
| `fake_card.charges` | `top_up_id` | `wallet_id`, `amount`, `currency`, `outcome`, `reference` or `reason_code`, `requests`, `first_requested_at`, `answered_at` | |
| `fake_bank.payments` | `idempotency_key` (the payout id) | `amount`, `currency`, `calls`, `outcome`, `bank_reference` or `code`, `answered_attempt`, `first_call_at`, `answered_at` | |

Plus `outbox_messages` and `inbox_messages` (migration `InitialCreate`). One row per partner idempotency key: the
first definitive answer is stored and re-sent for a repeated key. The beneficiary reference is never stored.

### Notification (`notification`)

![Notification database ERD](05-data/notification.erd.svg)

[Interactive](05-data/notification.erd.html) · source: [NotificationDbContextModelSnapshot.cs](../../microservices/Notification/src/Infrastructures/Notification.Infrastructure/Persistence/Migrations/NotificationDbContextModelSnapshot.cs)

| Table | Primary key | Unique | Other indexes |
|---|---|---|---|
| `notifications` | `Id` | `DeduplicationKey` (varchar 200) | `SourceEventId`; `(CustomerId, CreatedOnUtc)` |

### Accounting (`accounting`)

![Accounting database ERD](05-data/accounting.erd.svg)

[Interactive](05-data/accounting.erd.html) · source: [AccountingDbContextModelSnapshot.cs](../../microservices/Accounting/src/Infrastructures/Accounting.Infrastructure/Persistence/Migrations/AccountingDbContextModelSnapshot.cs), [LedgerGuards.cs](../../microservices/Accounting/src/Infrastructures/Accounting.Infrastructure/Persistence/LedgerGuards.cs)

| Table | Primary key | Unique / checks | Foreign keys (all `RESTRICT`) | Other indexes |
|---|---|---|---|---|
| `accounts` | `code` (varchar 32) | `ux_accounts_number`; five rows seeded (`card-clearing`, `bank-settlement`, `customer-wallets`, `customer-holds`, `payout-clearing`) | | |
| `journal_entries` | `id` | `ux_journal_entries_business_key (kind, source_id)`; `CHECK amount > 0` | `reverses_entry_id` → `journal_entries` | `effective_at`, `source_id`, `reverses_entry_id` |
| `journal_lines` | `(entry_id, line_number)` | `CHECK amount > 0`; `CHECK side IN ('Debit', 'Credit')` | `entry_id` → `journal_entries`; `account_code` → `accounts` | `(account_code, effective_at)`, `(account_code, source_id)`, `(wallet_id, effective_at)` |
| `payout_outcomes` | `withdrawal_id` | | | |
| `wallet_balance_reports` | `top_up_id` | | | `(wallet_id, as_of)` |

Triggers, installed by the initial migration on PostgreSQL only:

- `<table>_append_only` (`BEFORE UPDATE OR DELETE`) and `<table>_no_truncate` (`BEFORE TRUNCATE`) on `journal_entries`,
  `journal_lines`, `payout_outcomes` and `wallet_balance_reports` raise SQLSTATE 55000. Corrections are reversing entries.
- `journal_entries_balanced` and `journal_lines_balanced` are `DEFERRABLE INITIALLY DEFERRED` constraint triggers: at
  commit each entry must have at least two lines, debits = credits = the entry's amount, and every line must share the
  entry's currency, effective time and (except for a reversal) source id; otherwise SQLSTATE 23514 aborts the commit.

### KYC (`kyc`, after event sourcing)

![KYC relational database ERD](05-data/kyc.erd.svg)

[Interactive](05-data/kyc.erd.html) · sources: [ApplicationDbContextModelSnapshot.cs (Postgres)](../../microservices/KYC/src/Infrastructures/KYC.Write.Postgres.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs), [JobsDbContextModelSnapshot.cs](../../microservices/KYC/src/Infrastructures/KYC.BackgroundJobs.Infrastructure/Persistence/Migrations/JobsDbContextModelSnapshot.cs), [EventSourcedCustomers migration](../../microservices/KYC/src/Infrastructures/KYC.Write.Postgres.Infrastructure/Migrations/20261218022855_EventSourcedCustomers.cs)

The customer is not in this database any more. What remains:

| Table | Primary key | Purpose and constraints |
|---|---|---|
| `idempotency_keys` | `key` (varchar 64: SHA-256 hex of `{operation}:{owner}:{Idempotency-Key}`) | An index of the idempotency records stored in event metadata; `operation`, `request_hash`, `response_status`, `response_body`; index `ix_idempotency_keys_created_on` for expiry |
| `event_subscription_checkpoints` | `name` | The publisher's `$all` position (`commit_position`, `prepare_position`) and its lease (`lease_owner`, `lease_until`); one row per subscription (default `kyc-customer-events`) |
| `outbox_messages`, `inbox_messages` | as above | Integration events staged by the publisher; the KYC.Worker inbox |
| `legacy_customers`, `legacy_customer_documents` | `Id` | The old `Customer` and `CustomerDocument` tables, renamed (not dropped) by `EventSourcedCustomers`. Not mapped by EF any more; read only by `LegacyCustomerImport`. Documents → customers is `ON DELETE CASCADE`; the filtered unique index `UX_Customer_OwnerId_Live` stays on `OwnerId` |
| `jobs.jobs` | `id` | The job store (own `JobsDbContext` and migrations). `ux_jobs_kind_owner_idempotency_key`; `CHECK status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled')`; `CHECK attempts >= 0 AND max_attempts >= 1`; partial indexes `ix_jobs_due` (Queued), `ix_jobs_leases` (Running), `ix_jobs_finished`, `ix_jobs_idempotency_keys`; `payload`/`result` are `jsonb` |

With `Database:Provider=SqlServer` the same write model lives in SQL Server with SQL Server types (`datetime2`,
`varchar`, `nvarchar(max)`; [snapshot](../../microservices/KYC/src/Infrastructures/KYC.Write.MsSql.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs));
the job store stays in PostgreSQL.

## KYC event store

EventStoreDB 24.10 through KurrentDB.Client 1.6.1 ([ADR 0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md),
[CustomerStreams.cs](../../microservices/KYC/src/Infrastructures/KYC.Write.Infrastructure/EventSourcing/CustomerStreams.cs),
[CustomerEventSerializer.cs](../../microservices/KYC/src/Infrastructures/KYC.Write.Infrastructure/EventSourcing/CustomerEventSerializer.cs)).

| Stream | Events | Notes |
|---|---|---|
| `customer-{customerId}` | `CustomerCreatedDomainEvent`, `CustomerUpdatedDomainEvent`, `CustomerVerifiedDomainEvent`, `CustomerRejectedDomainEvent`, `CustomerDeletedDomainEvent`, `CustomerDocumentUploadRequestedDomainEvent`, `CustomerDocumentUploadedDomainEvent`, `CustomerImportedDomainEvent` | The customer's only record. Appended with the aggregate's `Version` as expected revision (`NoStream` for a new customer); a wrong expected version is `ConcurrencyConflictException` (409) |
| `customerowner-{ownerId}` | `CustomerOwnerReserved`, `CustomerOwnerReleased` | One live customer per owner. No hyphen after `customer`, so it never matches the `customer-` prefix. Reservation grace `EventSourcing:OwnerReservationGrace` (30 s) |

- **Event data** is JSON. Created, updated and deleted events carry the full details (id, first and last name, date of
  birth, address, status, time, owner id); verified carries the owner id; rejected carries the reason; document events
  carry document id, kind, content type and size. `CustomerImportedDomainEvent` carries the full state of a legacy row
  and maps to no integration event.
- **Event metadata** ([EventMetadata.cs](../../microservices/KYC/src/Infrastructures/KYC.Write.Infrastructure/EventSourcing/EventMetadata.cs))
  is JSON: `traceParent`, `traceState` and `idempotency`, the idempotency records of the change (on its first event
  only). That copy is authoritative; `idempotency_keys` is an index that is repaired from it after a crash.
- **Keyed registration:** the customer id is derived from the scoped key (SHA-256, UUID version 8), so a concurrent
  repeat collides on `NoStream`.
- **Publishing:** `CustomerEventPublisher` (in KYC.API, one replica by lease) follows `$all` filtered on the prefix
  `customer-`, stages each mapped integration event with `IOutbox` (outbox id = stored event id) and advances
  `event_subscription_checkpoints` in the same relational transaction.
- **Reading:** `ICustomerSnapshotReader` rehydrates the current state from the stream. Lists and searches never read
  the event store.

## Read models

All read models are derived and can lag the write side (see [Consistency model](#consistency-model)).

| Store | Owner | Name | Content | Written by |
|---|---|---|---|---|
| MongoDB | KYC | database `KYC`, collection `CustomerQueryModel` | `_id` (customer id), `FirstName`, `LastName`, `Dob`, `Status`, `RejectionReason`, `OwnerId`, `Documents[]` (document id, kind, content type, size, uploaded at). A deleted customer's document is removed | KYC.Worker projection, upsert by id |
| Elasticsearch | KYC | alias `kyc-customers` → index `kyc-customers-v{Search:IndexVersion}` (default `-v1`) | `id`, `firstName`, `lastName`, `fullName` (text with autocomplete sub-field and `keyword`), `status`, `city`, `country`, `updatedOn`. A deleted customer is removed | KYC.Worker projection |
| Elasticsearch | Screening | aliases `screening-sanctions` and `screening-checks` → `-v{IndexVersion}`; strict mappings | sanctions: `id`, `fullName`, `aliases`, `normalisedName`, `listSource`, `program`, `isActive`, dates, `version`. checks: ids, `kind`, `status`, `reasonCode`, `screenedName`, `nameErasedOnUtc`, transfer fields, `amount`, `currency`, times, `matchedSanctionsEntryId`, `matchScore` | Screening.Worker CDC indexer (group `screening-indexer`), LSN as external version |
| ClickHouse | KYC | database `kyc`, table `kyc_customer_events` | `event_id`, `customer_id`, `event_type`, `status`, `country`, `age_band`, `occurred_on`; `ReplacingMergeTree`, `PARTITION BY toYYYYMM(occurred_on)`, `ORDER BY (customer_id, occurred_on, event_id)`. No name and no birth date | KYC.Worker projection (when `Analytics:Enabled`) |
| ClickHouse | Audit | database `audit`, table `audit_events_v2` | Envelope only: `event_id`, `event_name`, `source`, `subject_id` (the message key), `occurred_on`, `recorded_on`, `topic`, `kafka_partition`, `kafka_offset`, `trace_id`; `ReplacingMergeTree(first_recorded_rank)`, `ORDER BY (source, occurred_on, event_id)`, bloom filter indexes on `event_id` and `subject_id` ([schema.sql](../../microservices/Audit/internal/infrastructure/clickhouse/schema.sql)) | Audit consumer |
| ClickHouse | Analytics | database `analytics` (facts) | `customer_events`, `wallet_operations`, `transfer_requests`, `payout_requests`, `payout_results`, `screening_results`; each `ReplacingMergeTree`, `PARTITION BY toYYYYMM(occurred_on)`, `ORDER BY (event_name, occurred_on, event_id)` ([facts.sql](../../microservices/Analytics/internal/infrastructure/clickhouse/facts.sql)) | Analytics consumer (group `analytics`) |
| ClickHouse | Analytics | database `analytics_daily` | Per aggregate (`daily_volumes`, `daily_transfers`, `daily_kyc`, `daily_payouts`, `daily_screenings`): a `*_versions` `ReplacingMergeTree(version)` table, two refreshable materialized views (recent window and full rebuild, `REFRESH EVERY ... APPEND`) and a plain view that shows each day's newest version. Disposable: the next full rebuild recomputes it ([daily.sql](../../microservices/Analytics/internal/infrastructure/clickhouse/daily.sql)) | ClickHouse itself |

## Cache

KYC only, cache-aside in front of MongoDB, through `IDistributedCache` on the Redis protocol (DistCache by default,
Redis with the `redis` overlay). Keys are prefixed with the instance name `KYC`
([DependencyInjection.cs](../../microservices/KYC/src/Infrastructures/KYC.Cache.Infrastructure/DependencyInjection.cs)):

| Key (after the `KYC` prefix) | Value | Invalidation |
|---|---|---|
| `GetCustomerByIdQuery_{customerId}_generation` | the customer's current generation (a GUID) | removed by the projection after any change to that customer |
| `GetCustomerByIdQuery_{customerId}_{generation}` | one customer | unreachable once the generation changes; expires |
| `GetAllCustomerQuery` | the current list generation (a GUID) | removed by the projection after any change, which starts a new generation |
| `GetAllCustomerQuery_{generation}_{page}_{pageSize}` | one page of the list | unreachable once the generation changes; expires |

Expiry: `CacheOptions:ExpirationInSeconds` = 60 from the write, not extended by reads. The compose
DistCache runs with `--maxmemory 256mb --maxmemory-policy allkeys-lru`. The cache holds what MongoDB holds (including
the name), so it is no new copy of personal data in kind, only in place.

## Object storage

MinIO, bucket `kyc-documents` ([minio-init.sh](../../devops/minio/minio-init.sh)): anonymous access `none`,
versioning enabled, and a least-privilege user (`kyc-documents` by default) with a policy limited to `ListBucket` on the
bucket and `GetObject`/`PutObject`/`DeleteObject` on its objects.

- Object key: `customers/{customerId}/documents/{documentId}`
  ([DocumentObjectKeys](../../microservices/KYC/src/Application/KYC.Application/Abstractions/Documents/IDocumentStorage.cs)).
  Ids only: no file name, kind or personal data in the key.
- Files never pass through the API: the client uploads and downloads with short-lived presigned URLs. `.../complete`
  checks the stored size and content type before raising `kyc.customer-document-uploaded.v1`.
- Metadata (kind, content type, size, status, times) lives in the customer's stream, not in the bucket.

## Kafka topics as data

From [devops/kafka/topics.txt](../../devops/kafka/topics.txt); `kafka-init` creates them before any service starts and
never changes an existing topic. Keys are lower-case UUID strings. Replication factor is 1 (single compose broker).

| Topic | Key | Partitions | Retention | Cleanup | Kind |
|---|---|---|---|---|---|
| `kyc.customers` | customerId | 3 | 7 days | delete | domain events |
| `screening.requests` | transferId | 3 | 7 days | delete | domain events |
| `screening.results` | customerId or transferId | 3 | 7 days | delete | domain events |
| `wallet.events` | walletId (transfers: sender's wallet) | 3 | 7 days | delete | domain events |
| `payout.requests` | withdrawalId | 3 | 7 days | delete | domain events |
| `payout.results` | withdrawalId | 3 | 7 days | delete | domain events |
| `kyc.customers.dlq`, `kyc.dlq`, `screening.dlq`, `wallet.dlq`, `payout.dlq`, `notification.dlq`, `audit.dlq`, `analytics.dlq`, `accounting.dlq` | original key | 1 | 30 days | delete | dead letters |
| `screening.cdc.sanctions_entries` | row id | 1 | never | compact | Screening CDC (internal) |
| `screening.cdc.screening_checks` | row id | 3 | 7 days | delete | Screening CDC (internal) |
| `__debezium-heartbeat.screening.cdc` | — | 1 | 1 day | delete | Debezium heartbeats |
| `screening-connect.configs` / `.offsets` / `.status` | — | 1 / 5 / 3 | never | compact | Kafka Connect state |
| `realtime.owners` | customerId | 3 | never | compact | Realtime's customer → owner index; tombstone on delete |

Kafka is not an archive: each owning service's database (and KYC's event store) is the source of truth. The compose
Kafka keeps its data in the volume `kyc-kafka-data` (kept across `down`, deleted by `down --volumes`).

## Data lifecycle and retention

| Data | Lifetime | Mechanism |
|---|---|---|
| Idempotency keys (KYC, Wallet, Screening) | 24 hours | `Idempotency:KeyLifetime` (`1.00:00:00`); cleanup services delete expired rows (KYC `IdempotencyKeyCleanup`, Wallet and Screening `IdempotencyKeyCleanupService`). A KYC key's authoritative copy in event metadata stops answering after the lifetime |
| KYC job idempotency key | 24 hours | `BackgroundJobs:IdempotencyKeyLifetime`; the key is cleared from the job row |
| KYC finished jobs (and results) | 7 days | `BackgroundJobs:RetentionPeriod`, purged by the job worker's maintenance loop (every 30 s) |
| Screened names | 30 days after the check | `ScreenedNamePurgeService` sets `screened_name` to NULL and stamps `name_erased_on_utc` (`NameRetention:Retention` 30 days, `Interval` 1 h, `BatchSize` 500); the search index loses the name with the CDC change |
| Domain topics | 7 days | `retention.ms=604800000` |
| CDC `screening_checks` topic (holds the name) | 7 days | `retention.ms=604800000` |
| Dead-letter topics | 30 days | `retention.ms=2592000000`; inspected and replayed by hand |
| Inbox rows | pruned | by Mehedi.EventBus.Outbox ([events.md](../events.md#headers)); handlers are idempotent on business state too |
| KYC customer | kept | `Delete` is a soft delete: `CustomerDeletedDomainEvent` is appended, the owner reservation is released (`CustomerOwnerReleased`), and the MongoDB and Elasticsearch documents are removed. The stream keeps its history |
| Sanctions entries | kept | `DELETE /api/sanctions/{id}` is a soft delete (`is_active`, `removed_on_utc`) |
| Ledgers (Wallet, Accounting) | kept | Accounting's tables are append-only by trigger; corrections are reversals |
| Audit trail, analytics facts | kept | no TTL in the ClickHouse schemas |
| Legacy KYC tables | until a later migration | kept for the import and as the way back |

## Personal data

What counts as personal here: the customer's name, date of birth, address, documents and rejection reason. The Chabi
`sub` (`ownerId`) is a pseudonymous id. Rules from [CLAUDE.md](../../CLAUDE.md) and [events.md](../events.md#personal-data):

| Where | What it holds | Allowed by design |
|---|---|---|
| KYC event store (`customer-*`) | name, birth date, address, rejection reason, document metadata, owner id | yes: source of truth; soft delete keeps the history |
| KYC legacy tables | name, birth date, address, rejection reason, owner id | yes, until dropped |
| KYC MongoDB and cache | name, birth date, rejection reason, owner id, document metadata | yes |
| KYC Elasticsearch | name, city, country | yes |
| KYC ClickHouse | country and age band only | no name, no birth date |
| MinIO `kyc-documents` | document files | yes; private bucket, presigned URLs only, ids in keys |
| `kyc.customer-created.v1`, `kyc.customer-updated.v1` | `firstName`, `lastName` | the only events with personal data, for Screening |
| `kyc.customer-verified.v1` | `ownerId` | the only event with the owner id, for Wallet |
| Every other event | ids, statuses, reason codes, amounts, times | no personal data |
| Screening | normalised name on the check (30 days), in the CDC topic (7 days) and in `screening-checks` until the purge | yes; Screening owns the retention |
| Wallet | `owner_id`; `withdrawals.bank_account_ref` (opaque reference) | ids only |
| Payout | `beneficiary_ref` (opaque, at most 128 characters; never logged; the read API shows the last four characters) | yes |
| Notification | `Recipient` = `customer-{customerId}@wallet.example`, derived from the id | never a real name or email |
| Audit | envelope only (key and `event-*` headers) | never the payload |
| Analytics | payload fields except `firstName`, `lastName`, `ownerId`, `beneficiaryRef`, `bankReference` (no decoder fields for them) | ids, amounts, codes |
| Accounting | ids, amounts, currencies, times | no `beneficiaryRef` or `bankReference` |
| Realtime | `ownerId` in `realtime.owners` only; clients get ids and statuses | never names or amounts |
| Logs | — | personal data is never logged |

A new event that needs personal data is a design change: document it in `docs/events.md` and keep it to the minimum
one consumer needs. Screening erases the name at once on `kyc.customer-deleted.v1` (fixed; before, only the 30-day
purge did). Still open: the KYC event stream keeps the personal data after a soft delete (KYC review finding 14).

## Consistency model

- **Inside a service:** a use case changes one aggregate in one transaction (one stream append in KYC). Concurrency
  is optimistic: `wallets.version`, `sanctions_entries.version`, Payout's `lease_token`, KYC's expected stream revision.
- **Between services:** eventual, through the transactional outbox and an inbox per consumer. Delivery is at least once;
  `event-id` deduplicates and handlers are idempotent on business state (unique business keys, state checks).
- **KYC writes to reads:** the read side lags by the publisher hop, the relay poll, the broker and the projection
  (ADR 0005). Queries never read the write side; nothing projects inside the request.
- **KYC stream to outbox:** exactly once per checkpoint (staging and checkpoint share a transaction); outbox to Kafka is
  at least once.
- **Sagas:** transfers and withdrawals hold funds first and compensate by releasing the hold (see
  [wallet design](../wallet/README.md)). An unknown partner outcome is asked again, never compensated.
- **Screening search:** the CDC indexer writes with the row's LSN as external version, so a replay never overwrites a
  newer row; customer screening throws (and retries) while the index is behind, never returning a false "cleared".
- **Analytics:** facts deduplicate by event id (`FINAL`); aggregates count business ids, so redeliveries never double count.

## High availability (the `ha` overlay)

The default stack has one node per store. The `ha` overlay (`devops/scripts/up.sh all ha`) replicates the stores the
services write to; what it guarantees per store:

| Store | Replication | Acknowledged write survives | Reads |
|---|---|---|---|
| Kafka | 3 brokers, RF 3, `min.insync.replicas=2`, `acks=all` + idempotent producers, unclean election off | the loss of any one broker | consumers follow partition leaders |
| PostgreSQL 19 | primary + hot standby, asynchronous streaming (slot `standby_1`) | the standby's loss; the primary's loss only up to the replication lag | `<db>_ro` on the standby (`hot_standby_feedback=on`) |
| MongoDB (KYC read model) | replica set `rs0` of 3 | the loss of any one member (`w=majority`) | `primaryPreferred` (API) |
| Redis (KYC cache, `redis` overlay) | primary + replica, Sentinel | not needed: a cache; a failover may drop the last writes (misses) | primary |

PostgreSQL 19 features this relies on:

- **Failover slots** (17+): Debezium's logical slot `screening_cdc` is created with `failover = true`; the standby
  copies it (`sync_replication_slots=on`), and the primary does not let logical decoding pass what the standby has
  (`synchronized_standby_slots`). After a promotion the CDC stream continues from the same position, so Screening's
  index needs no new snapshot.
- **`WAIT FOR LSN`** (19): read-your-writes on the standby. Wallet notes the LSN of a command's commit and its query on
  `wallet_ro` first runs `WAIT FOR LSN '<lsn>' WITH (TIMEOUT ...)`; with PgBouncer in transaction mode it must be the
  first statement of the transaction that reads. Without a known LSN (another caller's write) a standby read is
  eventually consistent, as the KYC read model is.
- **Parallel autovacuum** (19, `autovacuum_max_parallel_workers`, per-table `autovacuum_parallel_workers`) and
  **`REPACK (CONCURRENTLY)`** (19, replaces `VACUUM FULL` / `CLUSTER` / pg_repack) for the high-churn
  `outbox_messages` and `inbox_messages` tables (every row inserted, updated and deleted):
  `devops/postgres/ha/maintenance.sh`. REPACK needs the tables' primary keys and a slot from
  `max_repack_replication_slots`.
- **`pg_stat_recovery`** and **`pg_stat_lock`** (19) feed the replication and lock-wait metrics; `log_lock_waits` is on
  by default in 19. JIT is off by default in 19 (and was already off here): these are short OLTP queries.

What it does not change: each service still owns one database, the outbox/inbox contract is the same, and a lost
asynchronous commit on a failover is covered by the outbox (re-send) and the inbox (deduplicate), never by manual
repair. The ha overlay also replicates EventStoreDB (three nodes), Elasticsearch (three nodes), Kafka Connect (two
workers), ClickHouse (two replicas, three Keepers) and MinIO (four nodes, erasure coded); not replicated yet: DistCache.

## Backup and restore considerations

The repository contains no backup tooling; these are the facts a backup plan must respect.

| Store | Compose volume | Role in a restore |
|---|---|---|
| EventStoreDB | `kyc-eventstore-data` | KYC's source of truth: back it up first |
| PostgreSQL (all service databases, `kyc`, `identity`) | `kyc-postgres-data` | Source of truth for Wallet, Screening, Payout, Partners, Notification, Accounting, Chabi; holds KYC's outbox, inbox, checkpoint and idempotency index |
| SQL Server (`mssql` overlay) | `kyc-mssql-data` | KYC write model instead of PostgreSQL |
| MinIO | `kyc-minio-data` | Document files (bucket versioning is on) |
| MongoDB, Elasticsearch | `kyc-mongo-data`, `kyc-elasticsearch-data` | Derived. KYC has no automated reindex yet (a mapping change bumps `Search:IndexVersion` and is rebuilt by hand) |
| ClickHouse | `kyc-clickhouse-data` | `audit` and `analytics` are rebuilt only by replaying topics still within retention; `analytics_daily` is recomputed from the facts |
| Kafka | `kyc-kafka-data` (+ `kyc-kafka-2-data`, `kyc-kafka-3-data` with `ha`) | Kept across `down`; 7 days of history at most (30 for DLQs) |
| PostgreSQL standby (`ha`) | `kyc-postgres-standby-data` | A replica, not a backup: a `DELETE` replicates too. Re-cloned from the primary, never restored |

Points that follow from the design:

- **KYC needs the event store and the `kyc` database from the same moment.** `event_subscription_checkpoints` points
  into `$all`; a database restored to an older point republishes events after its checkpoint under their stored ids
  (consumers deduplicate), while a checkpoint ahead of the restored event store would skip events.
- **Outboxes and inboxes restore with their service's data**, because they share its transactions; a restored producer
  may re-send staged events, which consumers absorb by `event-id` and business keys.
- **Accounting's tables are append-only**; a restore replaces the database, it cannot be "fixed" by updates.
- **Personal data in backups** follows the same retention as the live store: a backup taken before Screening's purge
  still holds names.

## Schema migration policy

- **EF Core migrations per service**, in the Infrastructure project (`Persistence/Migrations`), each service with its
  own snapshot. Every service has a unit test that fails when the model has changes without a migration
  (`HasPendingModelChanges`).
- **KYC has two write providers:** every model change needs a migration for both PostgreSQL
  (`KYC.Write.Postgres.Infrastructure`) and SQL Server (`Database__Provider=SqlServer`, `KYC.Write.MsSql.Infrastructure`),
  and the job store has its own (`KYC.BackgroundJobs.Infrastructure`, PostgreSQL only). The commands are in
  [CLAUDE.md](../../CLAUDE.md).
- **Applying:** in compose, once per service by the one-shot `<svc>-migrate` (the service's image with `--migrate`)
  before its API and worker start, which run with `Database:MigrateOnStartup=false`; elsewhere migrations are applied
  explicitly (`Database:MigrateOnStartup=true` remains for a single instance run by hand).
- **Data-preserving migrations:** renames instead of drops (`EventSourcedCustomers`), backfills in SQL
  (`IdempotencyExpiry` sets `expires_on`, `DeduplicateNotificationsByBusinessKey` fills keys,
  `AddIdempotentPayouts` marks `outcome_unknown`), and guards that refuse to run on bad data (`OneCustomerPerOwner`
  raises if an owner has two live customers; `OneCheckPerCustomerDetailsVersion` removes duplicates before its unique
  index).
- **Provider-specific SQL stays behind a check:** Accounting's triggers run only on Npgsql (`IsNpgsql()`), so the
  SQLite test factories still build the model.
- **ClickHouse:** schemas are created by the services on start (`CREATE ... IF NOT EXISTS`). Analytics drops and
  recreates its refreshable views on every start; a changed `*_versions` table needs a new name. Audit's table is
  versioned in its name (`audit_events_v2`).
- **Elasticsearch:** versioned index names behind an alias (`-v{IndexVersion}`); a mapping change is a new version.
- **Event store:** stored event type names and JSON property names are kept stable so old streams stay readable.
- **Topics:** never renamed or repartitioned in place; a new layout is a new topic ([events.md](../events.md#versioning)).
