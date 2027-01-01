# 10. Operations and maintenance design

How the running system is observed, kept healthy, backed up and upgraded. The manual already covers the
mechanics: telemetry wiring, metrics, dashboards and the alert in
[chapter 8](../manual/08-observability.md); the workflows in [chapter 10](../manual/10-ci-cd.md); day-to-day
commands, PgBouncer, migrations, dead letters, stuck payouts, CDC symptoms, password rotation and scaling in
[chapter 11](../manual/11-operations.md). This document links to those and adds service-level objectives, incident
runbooks, backup and restore, data maintenance and upgrade rules. Commands assume the `all` overlay set; always pass
the same overlay list as the running stack.

## 10.1 Service catalogue

Host ports are bound to `127.0.0.1` and configurable in `devops/.env`. All .NET hosts and the Go services listen on
8080 inside the network; the Docker health probe is what `up --wait` and `ps` report.

| Compose service | Overlay | Host port | Health endpoints | Docker health probe |
|---|---|---|---|---|
| `api` (KYC.API) | base | 8080 | `/health/live`, `/health/ready` (write database, job store, event store, MongoDB, Kafka, cache; 5 s timeout per check) | TCP connect only |
| `worker` (KYC.Worker) | base | none (8080 in network) | `/health/live`, `/health/ready` (write database, event store, MongoDB, Kafka, cache) | `/health/live` |
| `wallet-api`, `wallet-worker` | wallet | 18081 (API) | `/health/live`, `/health/ready` (database) | API: `/health/ready`; worker: `/health/live` |
| `screening-api`, `screening-worker` | screening | 18082 (API) | same; the worker's ready check includes `sanctions-index` | API: `/health/ready`; worker: `/health/live` |
| `kafka-connect` (Debezium) | screening | 18084 | `GET /connectors`, `/connectors/screening-cdc/status` | `GET /connectors` |
| `payout-api`, `payout-worker` | payout | 18083 (API) | `/health/live`, `/health/ready` | `/health/live` |
| `partners-worker` | partners (added by `wallet` and `payout`) | none | `/health/live`, `/health/ready` (database; in network) | `/health/live` |
| `notification-worker` | notification | none | `/health/live`, `/health/ready` (in network) | `/health/live` |
| `message-sandbox` | notification | 18099 (UI/API), 11025 (SMTP) | `/healthz` | `healthcheck` subcommand |
| `accounting-api`, `accounting-worker` | accounting | 18087 (API) | `/health/live`, `/health/ready` | `/health/live` |
| `audit-api`, `audit-consumer` | audit | 8090 (API); consumer health on `:8081` in network | `/health/live`, `/health/ready` (ClickHouse, tables) | `healthcheck` subcommand |
| `analytics-api`, `analytics-consumer` | analytics | 18085 (API); consumer health on `:8081` in network | same | `healthcheck` subcommand |
| `realtime` | realtime | 18086 (`/ws`) | `/health/live`, `/health/ready` (owner index loaded, broker answers) | `healthcheck` subcommand |
| `gateway` | gateway | 18090 (with `scale`: none, 2 replicas) | `/health/live`, `/health/ready` (YARP active checks) | `/health/live` |
| `gateway-limits` | gateway | none | Valkey `PING` | `valkey-cli ping` |
| `gateway-lb` (HAProxy) | gateway + scale | 18090 | `/lb/health` (200 while a gateway replica passes `/health/ready`) | `/lb/health` |
| `web` | web | 13080 | `/api/health` | `/api/health` |
| `chabi` | identity | 18080 | Chabi's own | `chabi healthcheck` |

Infrastructure: PostgreSQL 15432, PgBouncer 16432, MongoDB 27117, DistCache 16379 (Redis 16380 with `redis`), Kafka
29092 (host listener), EventStoreDB 12113, Elasticsearch 19200, ClickHouse 18123/19000, MinIO 19900/19901, SQL Server
11433 (`mssql`), and the observability backends below. Full table: [`devops/README.md`](../../devops/README.md#ports).

Fixed gap: KYC.Worker used to have no health endpoint, and KYC's `/health/ready` did not check EventStoreDB, Kafka or
MongoDB. Both KYC hosts now check them (`KYC.Hosting` `AddKycReadinessChecks`, each check bounded by a 5 s timeout);
the container probes stay on the cheap liveness (or TCP) so a slow dependency never restarts a container. The other
.NET services' `/health/ready` still check only their database (and Screening.Worker its sanctions index).

## 10.2 Observability

Pipeline and wiring are in [manual chapter 8](../manual/08-observability.md). In short: services export OTLP to the
OpenTelemetry Collector (`otel-collector`, 14317/14318), which sends traces to Jaeger v2 (UI 16686), metrics to its
Prometheus exporter (`:8889`, scraped by Prometheus on 19090 every 15 s, together with the collector's own `:8888`)
and logs to Loki (13100); Grafana (13000) has all three as datasources, plus ClickHouse with `analytics`.

| What | Where |
|---|---|
| Dashboards (provisioned from `devops/observability/grafana/dashboards`) | *KYC API overview* (`kyc-overview`), *Wallet services* (`wallet-services`), *Wallet business* (`wallet-business`, ClickHouse) |
| Alerting rules | `devops/observability/alerts/*.rules.yml`, unit-tested by their `*.rules.test.yml` files with `promtool`; `messaging.rules.yml` covers dead-letter topics, consumer-group lag (from `kafka-exporter`) and the outbox backlog |
| The alerts | `PayoutsStuckPending`: `max(payout_pending_stuck_count) > 0` for 2m, severity `warning`; threshold `Payout:Monitoring:StuckAfter` (`PAYOUT_STUCK_AFTER`, 15 min) applied in payout-worker. `TopUpsStuckPending` and `WithdrawalsStuckPending`: `max(wallet_topups_pending_stuck_count) > 0` / `max(wallet_withdrawals_pending_stuck_count) > 0` for 2m; thresholds `Sagas:Monitoring:TopUpStuckAfter` (5 min) and `WithdrawalStuckAfter` (30 min) applied in wallet-worker |
| Routing | None: no Alertmanager, so alerts show in Prometheus `/alerts` and Grafana only |
| Retention | Prometheus 7 days (`--storage.tsdb.retention.time=7d`), Loki 168 h, Jaeger in-memory storage (lost with its container) |

**Missing alerts** (recommended, not configured): `outbox.oldest_pending.age` above one minute,
`outbox.messages.dead_lettered.current` above zero, a rising `outbox.messages.failed` rate, any new message on a
`*.dlq` topic, consumer-group lag (needs a Kafka lag exporter; the stack has none), and `up == 0` for the scrape
targets. Adding an Alertmanager plus an `alerting.alertmanagers` block in `prometheus.yml` is the prerequisite for
any of them reaching a person.

## 10.3 Service-level indicators and objectives

These are **targets**, derived from the k6 thresholds in `microservices/KYC/tests/load/k6/customers.js` and the
alerting configuration. They are not measured guarantees: CI runs only the k6 smoke scenario (1 virtual user, 30 s)
against KYC, and nothing records compliance over time.

| SLI | Target | Source | How to observe |
|---|---|---|---|
| KYC API failed requests | < 1 % | k6 `http_req_failed: rate<0.01` | `http.server.request.duration` with 5xx status (*KYC API overview*, 5xx ratio) |
| Register customer latency (`POST /api/customers`) | p95 < 800 ms | k6 `http_req_duration{name:create}` | *KYC API overview*, latency by route |
| Get customer by id (cached read) | p95 < 300 ms | k6 `{name:get_by_id}` | same |
| List customers (one page) | p95 < 500 ms | k6 `{name:list}` | same |
| Write to readable (relay, Kafka, projection) | p95 < 5 s | k6 `projection_lag_ms` | k6 only; in production `outbox.oldest_pending.age` covers the first hop |
| k6 checks passing | > 99 % | k6 `checks: rate>0.99` | k6 summary |
| Payout resolution | No payout `Pending` longer than 15 min | `PayoutsStuckPending` | `payout_pending_stuck_count`, *Wallet services* |
| Top-up resolution | No top-up `Pending` longer than 5 min | `TopUpsStuckPending` | `wallet_topups_pending_stuck_count` (Prometheus; not on a dashboard yet) |
| Event publish lag | Oldest unpublished outbox row < 1 min | manual 8.3 recommendation | `outbox.oldest_pending.age` |
| Dead letters | Zero new messages on `*.dlq` per day | design: every DLQ message needs an operator | Kafka console consumer (10.4.2) |
| Sanctions index freshness | Index caught up within seconds of a change (CDC lag about 1 s) | Screening README | Screening.Worker `/health/ready` (`sanctions-index`) |
| Business analytics freshness | Daily aggregates at most 30 s behind for the last 7 days | `ANALYTICS_REFRESH_INTERVAL`, `ANALYTICS_RECENT_DAYS` | *Wallet business* |

The `load`, `stress` and `spike` k6 scenarios exist (`K6_SCENARIO`) with the same thresholds; run `load` before a
release that changes the KYC read or write path to check the latency targets under 20 users.

## 10.4 Runbooks

Each runbook: symptom, how to confirm, what to do. Existing runbooks in the manual are linked, not repeated.

### 10.4.1 Consumer lag

- **Symptom**: reads stay `404` after a write for long, wallet operations do not progress, analytics stalls.
- **Confirm**: describe the consumer groups (`kyc-projections`, `kyc-screening`, `wallet`, `screening`,
  `screening-indexer`, `payout`, `notification`, `accounting`, `audit-trail`, `analytics`, `realtime`):

  ```bash
  docker run --rm --network kyc-net apache/kafka:3.9.0 /opt/kafka/bin/kafka-consumer-groups.sh \
    --bootstrap-server kafka:9092 --describe --all-groups
  ```

  `LAG` growing on one group points at that service. Realtime's dispatcher reads without a group and is not listed.
- **Act**: check the worker is running and healthy (`up.sh all -- ps`, its log). A worker that retries one message
  holds its partition until the message succeeds or is dead-lettered (backoff up to `MaxAttempts`: 5 for most
  workers, 10 for Screening), so lag on a single partition usually means a failing dependency: fix it and the
  worker catches up. Scale out only up to 3 replicas (the partition count).

### 10.4.2 Messages on a dead-letter topic

Procedure (inspect with headers `dlq-error`, `dlq-error-type`, `dlq-source-topic`, `dlq-source-position`,
`dlq-consumer`, `dlq-attempts`; fix the cause; replay with the original key, payload and event headers) and typical
causes per topic: [manual 11.4](../manual/11-operations.md#114-dead-letters-and-replay). Additions:

- DLQ topics keep messages **30 days**; an unread dead letter is deleted after that. Check them at least weekly.
- The broker's data lives in the volume `kyc-kafka-data`, so recreating the `kafka` container keeps the dead letters;
  `down --volumes` deletes them. Copy them out before that.
- Replaying is safe only to the `dlq-source-topic` with the original `event-id`, because the inboxes deduplicate by
  event id; a replay under a new id is a new event to every consumer.
- A dead-lettered **outbox** row (`outbox.messages.dead_lettered.current` > 0) is a different thing: the producer
  could not publish after `Messaging:Outbox:MaxAttempts` (10). The repository ships no tool to requeue it: fix the
  cause, then an operator decides per row in that service's `outbox_messages`.

### 10.4.3 Stuck payouts

Follow [manual 11.5](../manual/11-operations.md#115-stuck-payouts-payoutsstuckpending). The withdrawal's hold stays
open, so no money is lost while a payout waits; there is no review state, so resolving a payout the bank never
answers is manual.

The bank is Partners, reached over Kafka: when `payout_pending_outcome_unknown_count` grows, check that
`partners-worker` runs and consumes `partners.bank-payment-requests`, and that payout-worker consumes
`partners.bank-payment-results` (lag, `partners.dlq`, `payout.dlq`). Wallet's `TopUpsStuckPending` and
`WithdrawalsStuckPending` are handled the same way (`partners.card-charge-*` topics for top-ups); neither is failed on
a timer.

### 10.4.4 Debezium connector down or Screening index behind

- **Symptom**: Screening.Worker not ready; customer screening retried and possibly dead-lettered on `screening.dlq`;
  new sanctions entries not matched.
- **Confirm**: `curl -s localhost:18084/connectors/screening-cdc/status` (connector and task `RUNNING`?);
  `up.sh all -- logs kafka-connect debezium-init`; Elasticsearch health on 19200.
- **Act**: restart the task (`curl -X POST localhost:18084/connectors/screening-cdc/restart?includeTasks=true`) or
  re-run `up` (`debezium-init` re-registers the connector). Customer screening never clears a name while the index
  is behind; it waits, so a short outage only delays verifications. After the index catches up, replay any
  `screening.dlq` messages. If the screening overlay is removed for good, drop the replication slot
  ([manual 11.6](../manual/11-operations.md#116-search-cdc-and-analytics)), or PostgreSQL keeps WAL indefinitely.

### 10.4.5 EventStoreDB down

- **Symptom**: KYC writes (`POST/PUT/DELETE /api/customers…`, verify/reject, screening results) fail; reads still
  work from MongoDB and the cache. KYC's `/health/ready` (API and worker) is red (check `eventstore`).
- **Confirm**: `up.sh all -- ps eventstore`, its log, the UI on 12113.
- **Act**: restart `eventstore`. Nothing is lost on the KYC side: the publisher resumes from its checkpoint in the
  write database (retry delay 5 s, single holder by lease) and publishes everything appended since. Screening results
  that failed meanwhile are retried by KYC.Worker (group `kyc-screening`) and, once its attempts are spent, land on
  `kyc.dlq` for replay.

### 10.4.6 PgBouncer or PostgreSQL pool exhaustion

- **Symptom**: requests time out after about 30 s (`query_wait_timeout`), `/health/ready` red on the database check.
- **Confirm**: `SHOW POOLS;` on the PgBouncer admin console ([manual 11.2](../manual/11-operations.md#112-postgresql-and-pgbouncer));
  `cl_waiting` above zero and `sv_active` at the pool limit. On PostgreSQL, `SELECT datname, state, count(*) FROM
  pg_stat_activity GROUP BY 1, 2;` shows long `idle in transaction` sessions or slow queries (slow statements over
  500 ms are logged; `pg_stat_statements` is loaded).
- **Budget**: pools are `kyc` 60 and 20 per service database (seven, `partners` included), 200 server connections,
  as many as PostgreSQL's `max_connections=200`, so with every pool full nothing is left for direct connections. Direct connections are outside that budget: KYC's job store, Debezium's replication
  connection, migrations and operators' `psql`. Adding replicas does not add server connections (PgBouncer caps them)
  but adds waiting clients.
- **Act**: find and fix the slow query or the long transaction; raise `PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS` /
  `PGBOUNCER_MAX_DB_CONNECTIONS` only together with `max_connections`.
- **With the `ha` overlay** there are two bouncers, so each gets half: `kyc` 24 and 9 per service database
  (`PGBOUNCER_HA_*`), 2 x (24 + 7 x 9) = 174 of 200 on the primary; the `<db>_ro` routes use the standby's own 200.
  Check both bouncers' `SHOW POOLS;` (`pgbouncer`, `pgbouncer-2`).

### 10.4.7 Kafka down

- **Symptom**: consumers stop; producers' `outbox.messages.pending` and `outbox.oldest_pending.age` grow.
- **What holds**: every producer writes to its outbox in the same transaction as the change, so APIs keep accepting
  writes and the relays publish the backlog when the broker returns (in order per key, with backoff). KYC's publisher
  keeps its checkpoint. Realtime pushes stop; clients fall back to re-reading.
- **Act**: restart `kafka` (`up.sh all -- up -d kafka`). Its data directory is the volume `kyc-kafka-data`, so a
  recreated container (and `down`) keeps the topics, unconsumed messages, dead letters, consumer offsets, Kafka
  Connect's offsets and `realtime.owners`. Do **not** run `down --volumes`: that deletes the volume, the new broker
  starts empty and `kafka-init` recreates the topics; a Debezium connector without offsets then behaves as new
  (`snapshot.mode: initial`), and Realtime rebuilds its owner index from the retained `kyc.customers`.
- Watch for outbox rows reaching `MaxAttempts` (10) during a long outage: they become dead-lettered rows (10.4.2).
- **With the `ha` overlay** one broker down is not an outage: partitions keep two in-sync replicas, which meets
  `min.insync.replicas=2`, so `acks=all` producers and the consumers carry on (`KafkaBrokerMissing`,
  `KafkaUnderReplicatedPartitions` warn). Two brokers down is this runbook again (`KafkaPartitionBelowMinIsr`).

### 10.4.10 PostgreSQL standby or primary lost (ha overlay)

- **Standby lost** (`PostgresStandbyNotStreaming`): the primary keeps serving; reads on `<db>_ro` fail; Debezium
  pauses because `synchronized_standby_slots` waits for the standby, so Screening's index stops following. The primary
  keeps WAL for the standby up to `max_slot_wal_keep_size` (4 GB, `PostgresSlotRetainingWal` at 2 GB). Restart it;
  past 4 GB re-clone it ([manual 11.10.3](../manual/11-operations.md#11103-re-clone-the-standby)).
- **Primary lost**: writes fail (the outboxes are in the same database, so nothing is half-published); reads on
  `<db>_ro` continue. Promote the standby by hand with `pg_promote()` and repoint PgBouncer, KYC's job store and
  Debezium ([manual 11.10.2](../manual/11-operations.md#11102-promote-the-standby-manual-failover)). Debezium resumes
  from its synced failover slot. Replication is asynchronous: the last commits before the crash can be missing
  (`PostgresReplicationLagHigh` bounds them); producers re-send from their outbox, consumers deduplicate.
- **Next step**: Patroni + etcd for automatic promotion and HAProxy for a stable primary address.

### 10.4.11 MongoDB member or Redis primary lost (ha overlay)

- **MongoDB**: a secondary down changes nothing; the primary down triggers an election (seconds) and the driver
  retries writes once (`retryWrites`), so KYC.Worker's projections continue and the API reads from a secondary meanwhile.
  Restart the member; it resyncs from the oplog.
- **Redis** (`redis` overlay): Sentinel promotes `redis-2` once `redis` has been unreachable for 5 s; KYC follows
  through the Sentinels. The old primary rejoins as a replica when started.

### 10.4.8 ClickHouse down

- **Affects**: the Audit trail (`audit-consumer`), the Analytics service, KYC's own analytics projection, and the
  *Wallet business* dashboard. No money or customer flow depends on it.
- **Act**: restart `clickhouse`. The Go consumers retry and dead-letter (`audit.dlq`, `analytics.dlq`); their
  `/health/ready` is red meanwhile. KYC's analytics writer is best effort: it retries an insert
  `MaxInsertAttempts` times, then drops the batch with an error log, so KYC's `/api/analytics/*` may under-count
  after an outage (never over-count). Analytics' daily aggregates recompute on the next refresh and full rebuild.

### 10.4.9 Cache down (DistCache or Redis)

- **Affects**: KYC reads. The cache-aside service has no fallback: a cache error fails `GET /api/customers…`, and
  `/health/ready` is red. The projection handler invalidates cache keys after each projection, so KYC.Worker's
  messages fail and retry, and past 5 attempts land on `kyc.customers.dlq`.
- **Act**: restart `distcache` (or `redis`). The cache needs no restore: entries are rebuilt from MongoDB on the next
  miss. Replay any `kyc.customers.dlq` messages from the outage.

## 10.5 Data classification for recovery

| Store | Holds | Source of truth? |
|---|---|---|
| EventStoreDB (`kyc-eventstore-data`) | Customer streams, owner reservations | **Yes**: KYC customers |
| PostgreSQL `kyc` | Idempotency index, publisher checkpoint, outbox, inbox, job store (`jobs`), `legacy_*` | Yes for jobs and checkpoint; the idempotency index is repairable from stream metadata |
| PostgreSQL `wallet`, `payout`, `accounting` | Wallets, ledger, sagas (top-ups, transfers, withdrawals); payouts; the general ledger | **Yes** |
| PostgreSQL `partners` | The fakes' idempotency memory (`fake_card.charges`, `fake_bank.payments`) | Yes for the demo (losing it lets a repeated key be charged or paid again) |
| PostgreSQL `screening` | `sanctions_entries`, `screening_checks` | **Yes** |
| PostgreSQL `notification` | Notifications log (prevents re-sending) | Yes (losing it risks duplicate emails on replay) |
| PostgreSQL `identity` + `kyc-chabi-data` | Chabi users, tenants; signing keys | **Yes** (losing the keys invalidates every token) |
| MinIO `kyc-documents` (`kyc-minio-data`) | Document and photo files (versioned) | **Yes** |
| MongoDB (`kyc-mongo-data`) | KYC read model | Derived, but no rebuild tool ships and `kyc.customers` keeps only 7 days: back it up |
| Elasticsearch (`kyc-elasticsearch-data`) | `kyc-customers`; `screening-sanctions`, `screening-checks` | KYC index: derived, no reindex tool. Screening indexes: rebuildable by a fresh CDC snapshot |
| ClickHouse `audit` | Audit envelopes | **Yes** for history older than Kafka's 7 days |
| ClickHouse `analytics` / `analytics_daily` / `kyc` | Facts; daily aggregates; KYC analytics | Facts: source for history beyond 7 days; aggregates: derived (full rebuild); `kyc`: derived, best effort |
| Kafka (`kyc-kafka-data`) | Topics, offsets, dead letters, `realtime.owners` | Kept across `down`; 7 days of history (30 for DLQs); outboxes hold what is unpublished |
| DistCache / Redis | Cache | Disposable |
| Prometheus, Loki, Grafana | Telemetry (7 days), Grafana settings | Disposable; dashboards are provisioned from the repository |

## 10.6 Backup and restore

None of this is automated in the repository; it is the procedure to follow before a release (9.7) and on a schedule.
Take backups while writes are quiet; the stores are independent, so a backup across them is not one consistent point.

- **PostgreSQL, per database** (`kyc`, `wallet`, `screening`, `payout`, `notification`, `accounting`, `identity`),
  custom format, from inside the container as `postgres`:

  ```bash
  for db in kyc wallet screening payout notification accounting identity; do
    devops/scripts/up.sh all -- exec -T postgres pg_dump -U postgres -Fc "$db" > "backup/$db.dump"
  done
  ```

  Roles are recreated by `postgres-init` from `devops/.env`, so `pg_dumpall --globals-only` is optional. Restore into
  an empty database with `pg_restore -U postgres -d <db> --no-owner --role=<db>` (stop the service first). `pg_dump`
  writes triggers after the data, so Accounting's append-only and balance triggers do not block the restore; they do
  block restoring into a database that still has rows (truncate is rejected), so drop and recreate it. The screening
  dump includes the publication but not the replication slot: after a restore drop the old slot if it survived and
  let Debezium snapshot again.
- **EventStoreDB**: stop `eventstore`, archive the volume, start it again:

  ```bash
  devops/scripts/up.sh all -- stop eventstore
  docker run --rm -v kyc-eventstore-data:/data -v "$PWD/backup":/backup alpine tar czf /backup/eventstore.tgz -C /data .
  devops/scripts/up.sh all -- start eventstore
  ```

  Restore the archive and the `kyc` database **from the same backup**: the publisher's checkpoint in `kyc` is a
  position in the event store, and a checkpoint ahead of the restored store would skip new events.
- **MinIO**: mirror the bucket with the root credentials (`mc mirror kyc/kyc-documents <target>` from a `pgsty/mc`
  container on `kyc-net`), or archive `kyc-minio-data` with MinIO stopped.
- **ClickHouse**: archive `kyc-clickhouse-data` with `clickhouse` stopped (no backup disk is configured for
  ClickHouse's `BACKUP` command). `audit` is the part that matters.
- **MongoDB**: `mongodump` inside the `mongo` container, or archive `kyc-mongo-data` with it stopped.
- **Chabi**: the `identity` database dump plus an archive of `kyc-chabi-data`.
- **`devops/.env`**: keep a copy in a secret store; without it the volumes cannot be opened by the services.
- **Test the restore**: restore into a throwaway stack (another checkout with a different `name:` is not supported by
  the fixed volume names, so use a separate Docker host or context) and run the E2E tests against it.

## 10.7 Data maintenance

| Task | Mechanism | Setting | Notes |
|---|---|---|---|
| Idempotency keys | KYC.API `IdempotencyKeyCleanup`; Wallet.API and Screening.API `IdempotencyKeyCleanupService` | KYC `Idempotency:KeyLifetime` (24 h), `CleanupInterval` (1 h); Wallet/Screening `KeyLifetime` 1 day, `Cleanup:Interval` 15 min, `BatchSize` 1000 | Automatic; safe on several replicas |
| Screened-name purge | Screening.API `ScreenedNamePurgeService` | `NameRetention:Retention` 30 days, `Interval` 1 h, `BatchSize` 500 | Sets the name to NULL; CDC carries the erasure to the index within about a second |
| Outbox and inbox rows | Mehedi.EventBus.Outbox relay | KYC: `Messaging:Outbox:PublishedRetention` 7 days, `InboxRetention` 30 days | Automatic; dead-lettered outbox rows stay until handled |
| `legacy_customers`, `legacy_customer_documents` | Planned migration, both KYC providers | | Drop once every deployment has imported (ADR 0006); keep until then as the way back |
| Dead-letter topics | Kafka retention | 30 days | Inspect weekly (10.4.2); nothing reads them automatically |
| Domain topics | Kafka retention | 7 days | Bounds any replay or rebuild from Kafka |
| Abandoned uploads | MinIO | `MINIO_API_STALE_UPLOADS_EXPIRY=24h` | Automatic |
| Replication slot | PostgreSQL | | Drop `screening_cdc` if Debezium is retired (10.4.4) |
| Telemetry | Prometheus 7 days, Loki 168 h | | Automatic |

## 10.8 Capacity and scaling notes

Scaling rules are in [manual 11.9](../manual/11-operations.md#119-scaling). Constraints to plan around:

- **Partitions = 3** for every domain topic (`devops/kafka/topics.txt`), so at most three active consumers per group.
  `kafka-init` never repartitions an existing topic; more partitions means a topic change and changes key placement.
- **KYC's publisher is single-active by design**: it follows `$all` and holds a lease on its checkpoint row
  (`EventSourcing:Publisher:LeaseDuration` 30 s); extra API replicas wait as standbys. Publish throughput for
  customers is one process.
- **Outbox relays** run in every API replica with leases, so a second replica adds failover, not parallel publish of
  one key.
- **SKIP LOCKED workers**: payout processors (lease 30 s) and KYC job workers scale freely across replicas.
- **Single-node infrastructure** by default: Kafka (replication factor 1), EventStoreDB (`EVENTSTORE_CLUSTER_SIZE: 1`),
  Elasticsearch, ClickHouse and PostgreSQL are single nodes; they are the real limit and the single points of
  failure. The `ha` overlay replicates Kafka (3 brokers, RF 3, min ISR 2), PostgreSQL (hot standby, manual
  promotion), PgBouncer (2), MongoDB (replica set of 3) and Redis (replica + Sentinel); EventStoreDB, Elasticsearch,
  ClickHouse and MinIO are the next phase.
- **Read scaling**: the standby serves read-only routes (`<db>_ro` on both bouncers). Wallet's queries use
  `wallet_ro` and wait for their own last write with PostgreSQL 19's `WAIT FOR LSN` (read-your-writes).
- **Connection budget**: 10.4.6.
- **Host resources**: Elasticsearch needs `vm.max_map_count=262144` on Linux; Kafka Connect's heap is
  `SCREENING_CONNECT_HEAP_OPTS` (512 MB max by default); PostgreSQL is tuned for a developer machine
  (`shared_buffers=256MB`).

## 10.9 Dependency and upgrade maintenance

- **.NET 10 only**: every service targets `net10.0` with SDK `10.0.100` and `rollForward: latestFeature`. Packages
  versioned with the runtime (`Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore*`, `Microsoft.Extensions.*`)
  stay on 10.x; Dependabot ignores their major upgrades for KYC.
- **OpenTelemetry stays on 1.20.x**: `OpenTelemetry.Api` 1.21+ pulls a .NET 11 `System.Diagnostics.DiagnosticSource`.
  `Npgsql.OpenTelemetry` is deliberately absent (its current release needs Npgsql 10).
- **Never add MediatR or Hangfire**: the mediator is Mehedi.Mediator; background jobs are KYC's own PostgreSQL job
  store.
- **Mehedi.\* packages** come from NuGet, released by tag from their own repositories; bump them in each service's
  `Directory.Packages.props`, all services together when the outbox, inbox or header format changes.
- **Dependabot** covers only KYC (NuGet and Docker) and the GitHub Actions. Other services' NuGet packages, Go
  modules, npm and Flutter dependencies are upgraded by hand: run that unit's CI and the storyline afterwards.
- **Infrastructure images** are pinned in the compose files. Upgrade one at a time and check data compatibility:
  PostgreSQL major versions need `pg_upgrade` or dump/restore (the image is 19; `io_method` needs 18+);
  EventStoreDB is 24.10 with KurrentDB.Client 1.6.1; Elasticsearch is 9.6 with the 9.x client line (client and server majors
  move together; an 8.15 volume needs one start on 8.19 first, see `devops/README.md`).
- **Go toolchain**: modules declare `go 1.27.0`; images build with `golang:1.27`.

## 10.10 Housekeeping

- Docker disk: `up --build` leaves dangling images and build cache; prune them periodically
  (`docker image prune`, `docker builder prune`), never `docker volume prune` on a host with data.
- Remove staged deployment copies once a release is accepted; keep one previous copy.
- Review `devops/.env` against `devops/.env.example` after every pull; rotate any `CHANGE_ME` value still in use.
- Keep `docs/development-todo.md` and `microservices/KYC/docs/review-findings.md` current with known operational gaps.
- Regenerate the system-design diagrams and the manual PDF when the deployment changes (both listed as open in
  `docs/development-todo.md`).
