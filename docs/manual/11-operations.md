# 11. Operations and troubleshooting

## 11.1 Day-to-day commands

```bash
devops/scripts/up.sh all -- ps                       # state and health of every container
devops/scripts/up.sh all -- logs -f wallet-worker    # follow one service
devops/scripts/up.sh all -- restart payout-worker    # restart one service
devops/scripts/up.sh all -- config                   # the merged configuration
devops/scripts/up.sh all -- down                     # stop, keep the data volumes
devops/scripts/up.sh all -- down --volumes           # stop and delete every volume
```

Always pass the **same overlay list** to every command. Data lives in named volumes (`kyc-*-data`), the Kafka
broker's included (`kyc-kafka-data`), so `down` keeps topics and unconsumed messages; only `down --volumes` empties
them. `kafka-init` creates any missing topic from `devops/kafka/topics.txt` on every start.

### 11.1.1 One-shot init containers

Each prepares a server on **every** start, is idempotent (creates what is missing, resets passwords and policies to
the values in `devops/.env`, never deletes anything) and exits; dependants wait with
`condition: service_completed_successfully`.

| Container | Overlay | Prepares |
|---|---|---|
| `kafka-init` | base | Every topic in `kafka/topics.txt` (warns, never repartitions, if an existing topic has fewer partitions) |
| `postgres-init` | postgres | Service roles and databases, `CONNECT` revoked from `PUBLIC`, the `screening_cdc` replication role |
| `minio-init` | minio | Bucket `kyc-documents`, user `kyc-documents` and its policy |
| `audit-init` | audit | Database `audit`, users `audit_writer` / `audit_reader` |
| `analytics-init` | analytics | Databases `analytics`, `analytics_daily`, users `analytics_writer` / `analytics_reader` |
| `identity-init` | identity | Chabi tenant `wallet`, permissions, role `operator`, application `wallet-app` |
| `debezium-init` | screening | `PUT`s the `screening-cdc` connector config once `screening-migrate` has migrated, waits until it runs |
| `<svc>-migrate` | each service with a database | Applies the service's migrations once with its own image (`--migrate`; Go consumers `migrate`) and exits; the service's API and worker start after it (11.3) |

If `up --wait` fails with `container …-init exited (1)`, read its log (`up.sh … -- logs kafka-init`); usually a wrong
admin password in `devops/.env` for an existing volume.

## 11.2 PostgreSQL and PgBouncer

Every service reaches PostgreSQL through PgBouncer in **transaction** pooling mode (`edoburu/pgbouncer`, SCRAM auth,
`max_prepared_statements=200`). Each transaction may run on a different server connection, so nothing may rely on
session state.

| Rule | Why |
|---|---|
| Client settings `No Reset On Close=true;Max Auto Prepare=0` | PgBouncer resets server connections; automatic prepared statements are per server connection |
| Never `EnableRetryOnFailure` | It would re-run the unit of work's dispatch with the events already cleared |
| Session features (`LISTEN/NOTIFY`, advisory locks, `SET`, logical replication) go **directly** to `postgres:5432` | They do not survive transaction pooling: KYC's job store (`ConnectionStrings:JobsConnection`) and Debezium do this |
| Run heavy migration tooling against the direct port where possible | Multi-statement DDL gains nothing from transaction pooling |
| Pools | Each service database `max_db_connections=PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS` (20); `kyc` 60; all under `max_connections=200` |

```bash
# psql through PgBouncer, and PgBouncer's admin console, from a throwaway container on the stack network
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d kyc
docker run --rm -it --network kyc-net -e PGPASSWORD=<POSTGRES_PASSWORD> postgres:19-alpine \
  psql -h pgbouncer -p 6432 -U kyc -d pgbouncer -c 'SHOW POOLS;'
```

| Symptom | Cause and fix |
|---|---|
| A service role cannot log in through PgBouncer | `postgres-init` did not run (it comes with the postgres overlay), or PgBouncer was not recreated after a password changed: run `up` again |
| PgBouncer unhealthy, log says `password authentication failed` | The volume was initialised with a different `POSTGRES_PASSWORD`: `ALTER ROLE kyc PASSWORD '…'` as `postgres`, or `down --volumes` |
| `prepared statement "…" does not exist` | The client is missing `Max Auto Prepare=0` / `No Reset On Close=true`, or `max_prepared_statements` is 0 |
| KYC `/async` jobs stay `Queued` | No worker: check `BackgroundJobs:Enabled` and that `ConnectionStrings:JobsConnection` reaches PostgreSQL directly (host port 15432), not PgBouncer |
| `/bin/sh^M: bad interpreter` in postgres or pgbouncer logs | The `.sh` files were checked out with CRLF; `devops/.gitattributes` forces LF: re-checkout or convert them |

## 11.3 Migrations

- Every .NET service manages its schema with EF Core migrations. In compose they run **once, in a one-shot**:
  `<svc>-migrate` starts the service's own image with `--migrate` (KYC: `kyc-api:local --migrate`, write database and
  job store; Notification and Partners: their worker image), applies the pending migrations and exits 0. The API and
  the worker wait for it (`service_completed_successfully`) and run with `Database__MigrateOnStartup=false`, so the
  replicas of scale mode (11.9) never migrate, let alone at the same moment. A failed migration leaves the one-shot
  exited 1 and the service not started: `up.sh … -- logs <svc>-migrate`, fix, `up` again.
- `Database:MigrateOnStartup` still works for a single instance run by hand (KYC has it on in `Development`); off
  everywhere else. Outside compose, apply migrations as a deployment step (the image with `--migrate`,
  `dotnet ef database update` or a migration bundle).
- A unit test in each service fails when the model changes without a migration.
- **KYC needs a migration for both write providers** (PostgreSQL and SQL Server), plus its job store has its own
  migrations (chapter 12).
- KYC's `OneCustomerPerOwner` migration refuses to run, changing nothing, if an owner already has two live customers:
  soft delete all but one of each, then migrate again.
- The Go consumers' ClickHouse schema runs the same way: `audit-migrate` / `analytics-migrate` run
  `<svc>-consumer migrate` (Audit creates `audit_events_v2` and copies the version-1 table once; Analytics recreates
  its refreshable views on every deploy, and a changed fact table needs a new name); the consumers run with
  `AUDIT_MIGRATE_ON_START` / `ANALYTICS_MIGRATE_ON_START=false` (default `true` outside compose).
- Screening's migration creates the publication `screening_cdc`; the replication slot is created by Debezium.

## 11.4 Dead letters and replay

A message that keeps failing is retried with backoff, then published to the consuming service's dead-letter topic
(`kyc.customers.dlq`, `kyc.dlq`, `screening.dlq`, `wallet.dlq`, `payout.dlq`, `notification.dlq`,
`accounting.dlq`, `audit.dlq`, `analytics.dlq`) and the partition moves on. **Nothing reads a dead-letter topic
automatically.** The alert `MessagesDeadLettered` (critical, `devops/observability/alerts/messaging.rules.yml`) fires
as soon as a dead-letter topic's end offset moves, with the topic and `service` as labels. The procedure:

1. **Inspect.** Read the topic with its headers; `dlq-error`, `dlq-error-type`, `dlq-source-topic`,
   `dlq-source-position`, `dlq-consumer` and `dlq-attempts` say what failed, where and how often.

   ```bash
   docker run --rm --network kyc-net apache/kafka:3.9.0 /opt/kafka/bin/kafka-console-consumer.sh \
     --bootstrap-server kafka:9092 --topic wallet.dlq --from-beginning \
     --property print.key=true --property print.headers=true --timeout-ms 10000
   ```

2. **Fix the cause**: a down dependency (database, Elasticsearch, SMTP), a bug, or a producer that broke the
   contract.
3. **Replay** the message to its `dlq-source-topic` with the **original key, payload and event headers**
   (`event-name`, `event-id`, `occurred-on`, `traceparent`). The repository ships no replay tool, so this is a manual
   operation with any Kafka client that can set headers. Replaying is safe by design: every consumer is behind an
   inbox **and** idempotent on business state, so a message whose effect already happened changes nothing.

Typical causes per service:

| Dead letters on | Usually |
|---|---|
| `screening.dlq` | The sanctions index stayed behind or Elasticsearch was down past 10 attempts; or a transfer request with a currency other than `BDT` or a non-positive amount |
| `payout.dlq` | A malformed request: non-positive amount, bad currency, empty or over-long (128+) `beneficiaryRef` |
| `notification.dlq` | SMTP refused every attempt (for example `MESSAGE_SANDBOX_SMTP_FAILURE_RATE=1`) |
| `kyc.customers.dlq` | A projection (MongoDB, Elasticsearch, ClickHouse) kept failing |
| `kyc.dlq` | The write database was down while applying screening results |
| `audit.dlq`, `analytics.dlq` | A message without a valid `event-id`, an unversioned name, a bad time, or a payload that breaks the contract |

The **outbox** has a dead-letter state of its own: after `Messaging:Outbox:MaxAttempts` (10) failed publishes a row
is marked dead-lettered in `outbox_messages`; the gauge `outbox.messages.dead_lettered.current` counts them and they
need an operator (alert `OutboxMessagesDeadLettered`). A broker outage alone only delays events (alerts
`OutboxRelayStuck`, `OutboxBacklogGrowing`); a consumer that stops or falls behind shows as `ConsumerGroupStalled` or
`ConsumerGroupLagHigh`.

## 11.5 Stuck payouts (`PayoutsStuckPending`)

The alert fires when a payout has been `Pending` longer than `PAYOUT_STUCK_AFTER` (15 minutes) for 2 minutes. Each
stuck payout keeps its withdrawal's hold open in Wallet: the safe side for money.

1. Check `payout_pending_outcome_unknown_count` in Grafana (*Wallet services*): non-zero means the bank gives no
   answer within `BankTimeout` and the payout is asked again with the same key, forever by design. The bank is
   Partners: check that partners-worker runs (`up.sh` adds the `partners` overlay with `payout`) and consumes
   `partners.bank-payment-requests`, and that payout-worker consumes `partners.bank-payment-results` (lag,
   `partners.dlq`, `payout.dlq`).
2. Read payout-worker's log for the warning "payout(s) pending longer than".
3. List them: `SELECT id, attempts, last_error, outcome_unknown, created_at FROM payouts WHERE status = 'Pending';`
   (database `payout`), or `GET /api/payouts?withdrawalId=…`.
4. If payout-worker is not processing at all, restart it; claims are leased, so another processor takes over when a
   lease (30 s) ends.
5. Resolving a payout the bank never answers is **manual** today: there is no review state yet, and without an
   Alertmanager the alert is shown, not sent.

The same holds for Wallet's `TopUpsStuckPending` (a top-up waiting for the card gateway longer than 5 minutes: check
partners-worker and the `partners.card-charge-*` topics, then
`SELECT id, wallet_id, amount_minor, created_on FROM top_ups WHERE status = 'Pending'` in database `wallet`) and
`WithdrawalsStuckPending` (usually with `PayoutsStuckPending`). Neither is ever failed on a timer; only a transfer
waiting for Screening is rejected after 10 minutes (`screening-timeout`).

Onboarding has two alerts of its own. `CustomersStuckPending`: a customer Pending longer than 15 minutes, so
Screening's result is not arriving; check screening-worker (and its Elasticsearch index), `screening.dlq`, then
kyc-worker's group `kyc-screening` and `kyc.dlq`; list them with
`db.CustomerQueryModel.find({status: "Pending"}).sort({pendingSince: 1})` in MongoDB database `KYC`. An operator can
still decide by hand (`kyc:review`). `VerifiedCustomersWithoutWallet`: a customer verified more than 15 minutes ago with
no `wallet.opened.v1`; check KYC's outbox, wallet-worker's group `wallet` on `kyc.customers` and `wallet.dlq`, then that
analytics-consumer is not behind (the alert is computed by analytics-api from its facts; the query is in
`microservices/Analytics/README.md`, *Onboarding check*).

## 11.6 Search, CDC and analytics

| Symptom | Cause and fix |
|---|---|
| A new sanctions entry is not matched yet | CDC lag (about 1 s); customer screening waits for the index (`sanctions-index` readiness) |
| Screening.Worker not ready, screening messages retried | The index is behind the table or Elasticsearch is down; check `curl -s localhost:18084/connectors/screening-cdc/status` |
| PostgreSQL disk grows after removing the screening overlay | The replication slot holds WAL while the connector is down: `SELECT pg_drop_replication_slot('screening_cdc');` as `postgres` |
| Elasticsearch exits with `vm.max_map_count … too low` | Linux host: `sudo sysctl -w vm.max_map_count=262144` |
| `GET /api/customers/search` answers `503` | Elasticsearch is unreachable |
| Analytics numbers lag | Aggregates refresh every 30 s; outcomes later than 7 days wait for the daily full rebuild |
| Grafana's Jaeger datasource says *404 Not Found* | `GF_FEATURE_TOGGLES_ENABLE=jaegerEnableGrpcEndpoint` is missing |
| Grafana panels say *No data* | The service is not running with the observability overlay, or there is no traffic; check <http://localhost:19090/targets> |
| *Wallet business* is empty | The `analytics` overlay is off, or Grafana could not install the ClickHouse plugin (needs internet on first start) |

## 11.7 Common failures

| Symptom | Cause and fix |
|---|---|
| `Missing devops/.env`, or *Set … in devops/.env* | Copy `devops/.env.example` to `devops/.env` and fill it in; run Compose with `--env-file devops/.env` |
| `service "x" depends on undefined service`, or a service missing from `ps` | Pass the same overlay list to every command |
| `Bind for 127.0.0.1:NNNN failed: port is already allocated` | Change that port's variable in `devops/.env` |
| SQL Server container exits immediately | `MSSQL_SA_PASSWORD` fails the complexity policy |
| API restarts with connection errors | A dependency was not ready yet; `up.sh … -- ps` shows health |
| `/health/ready` returns `503` | The JSON body names the failing check (write database, cache, job store, index) |
| `POST` works but `GET` returns `404` right after | Eventual consistency; or the projection failed (KYC.Worker logs, `kyc.customers.dlq`) |
| `GET /api/wallets/me` always `404` | Auth is off (there is no user), or the customer is not verified yet |
| Every API answers `401` | The `identity` overlay is on: send a Chabi token, or run without it |
| Gateway answers `502` with `"service": "…"` | That service's overlay is not running |
| Realtime pushes do not arrive for an old customer | The owner index was bootstrapped from 7 days of `kyc.customers`; owners verified earlier get pushes after their next verification and fall back to polling meanwhile |
| Kafka connection errors from the host | Use `localhost:29092` from the host and `kafka:9092` from containers |
| Windows: `up.ps1 cannot be loaded because running scripts is disabled` | `powershell -ExecutionPolicy Bypass -File devops\scripts\up.ps1 …` |

## 11.8 Password rotation

| Secret | How to rotate |
|---|---|
| `WALLET_DB_PASSWORD`, `SCREENING_DB_PASSWORD`, `PAYOUT_DB_PASSWORD`, `NOTIFICATION_DB_PASSWORD`, `ACCOUNTING_DB_PASSWORD`, `IDENTITY_DB_PASSWORD`, `SCREENING_CDC_PASSWORD` | Change in `devops/.env` and run `up` again: `postgres-init` applies them on every start, and Compose recreates PgBouncer and the services whose environment changed |
| `POSTGRES_PASSWORD` (role `kyc`), `POSTGRES_ADMIN_PASSWORD` | Applied only when the data volume is initialised: `ALTER ROLE … PASSWORD '…'` as `postgres` (for example with the `psql` container above, `-h postgres -p 5432 -U postgres`), then update `devops/.env` and run `up`; or recreate the volume |
| `AUDIT_CLICKHOUSE_*`, `ANALYTICS_CLICKHOUSE_*` | Change and run `up`: `audit-init` / `analytics-init` reset the users' passwords on every start |
| `KYC_DOCUMENTS_S3_SECRET`, MinIO root | Change and run `up`: `minio-init` resets the service user and policy on every start |
| `GRAFANA_ADMIN_PASSWORD`, `DISTCACHE_PASSWORD`, `MSSQL_SA_PASSWORD`, `CHABI_ADMIN_KEY` | Change and recreate the affected containers; for servers that store the password in their volume (Grafana, SQL Server), change it in the server too or recreate the volume |
| Passwords from old git history | Earlier revisions committed development passwords in `appsettings.*.json`: treat them as compromised and rotate wherever they were used |

## 11.9 Scaling

`devops/scripts/up.sh all scale` runs every API and worker as `SCALE_REPLICAS` (default 2) replicas
(`compose.scale.yml` and `compose.<overlay>.scale.yml`; [devops/README.md](../../devops/README.md#scale-mode-several-replicas-of-every-service)).
The APIs then have no host ports: use the gateway (`http://localhost:18090/<service>/...`). Check it:

```bash
devops/scripts/up.sh all scale -- ps --format '{{.Service}} {{.Status}}' | sort | uniq -c   # 2 of each, healthy
devops/scripts/up.sh all scale -- ps --all --format '{{.Service}} {{.Status}}' | grep migrate  # each exited (0), once
```

- **Workers** scale by replicas up to the partition count (3 per domain topic); all of one aggregate's events share a
  partition, so they stay in order. A fourth replica only stands by; `screening.cdc.sanctions_entries` has one
  partition, so one screening-worker indexes it.
- **Outbox relays** run in every API replica (and in each Partners worker). A claim is one serializable `UPDATE` that
  leases a batch of rows for 30 s; a row is not due while an older row with the same topic and key is leased or
  backing off. So two relays never publish one key at the same time, and a lost race returns an empty batch. A relay
  slower than the lease can publish a row twice (the consumers' inbox drops the second); two rows of one key with the
  *same* `OccurredOnUtc` that a batch boundary splits can be published by two relays out of order (rare: same key,
  same microsecond, backlog above the batch size of 50).
- **Migrations** never run in a replica: `<svc>-migrate` applies them once before the replicas start (11.3).
- **Notification** is at least once: a replica stopped between the SMTP accept and the `Sent` commit, or a partition
  moved mid-message, sends that email again (same `Message-ID`).
- **Realtime** limits connections per user *per replica* (`REALTIME_MAX_CONNECTIONS_PER_USER`).
- **Payout** processors scale freely: `FOR UPDATE SKIP LOCKED` claims disjoint payouts.
- **KYC job workers** scale across instances (`SKIP LOCKED`, leases, fenced updates).
- **Realtime** replicas each read every event (no consumer group for dispatch), so no sticky sessions are needed.
- **Cleanup services** (idempotency keys, Screening's name purge) are safe on several replicas.
- Kafka in Compose is a single node with replication factor 1; a real cluster would use 3 with
  `min.insync.replicas=2`.
