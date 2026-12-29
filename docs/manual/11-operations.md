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
| `kafka-init` | base | Every topic in `kafka/topics.txt` (warns, never repartitions, if an existing topic has fewer partitions); with `ha` RF 3 and `min.insync.replicas=2`, after waiting for all three brokers |
| `postgres-init` | postgres | Service roles and databases, `CONNECT` revoked from `PUBLIC`, the `screening_cdc` replication role; with `ha` also role `replicator`, slot `standby_1` and role `postgres_exporter` |
| `minio-init` | minio | Bucket `kyc-documents`, user `kyc-documents` and its policy |
| `audit-init` | audit | Database `audit`, users `audit_writer` / `audit_reader` |
| `analytics-init` | analytics | Databases `analytics`, `analytics_daily`, users `analytics_writer` / `analytics_reader` |
| `identity-init` | identity | Chabi tenant `wallet`, permissions, role `operator`, application `wallet-app` |
| `debezium-init` | screening | `PUT`s the `screening-cdc` connector config once `screening-migrate` has migrated, waits until it runs (with `ha`: `slot.failover=true`) |
| `<svc>-migrate` | each service with a database | Applies the service's migrations once with its own image (`--migrate`; Go consumers `migrate`) and exits; the service's API and worker start after it (11.3) |
| `mongo-keyfile`, `mongo-init` | ha | The replica set's keyfile (random, on a volume); replica set `rs0` (initiate or add missing members) and user `kyc` |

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
| Gateway answers `502` (or `503`) with `"service": "…"` | That service's overlay is not running, or none of its replicas passes `/health/ready` (`503`) |
| Gateway answers `400` *Idempotency-Key required* | A top-up, transfer or withdrawal `POST` without the header; send a new key per operation |
| Gateway answers `429` | Rate limited: wait `Retry-After`. Without edge auth all host clients share one address bucket; money movements have a small `strict` bucket (`GATEWAY_RATE_LIMIT_STRICT_*`) |
| Gateway logs *The shared rate-limit store (Redis) is unreachable or failing* | `gateway-limits` is down: each replica limits at `limit / ExpectedReplicas` until it answers again (*answers again* in the log) |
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
- **Gateway**: `gateway scale` runs two replicas behind HAProxy (`gateway-lb` on `:18090`); their rate-limit buckets
  are shared in `gateway-limits` (Valkey). The gateway itself spreads each route over the service's replicas (Docker
  DNS, refreshed every 10 s) and retries a safe request once on another replica.
- **Cleanup services** (idempotency keys, Screening's name purge) are safe on several replicas.
- Kafka in Compose is a single node with replication factor 1 by default; the `ha` overlay (11.10) runs three
  brokers with replication factor 3 and `min.insync.replicas=2`.
- `devops/scripts/up.sh all scale ha` combines several replicas of every API and worker with the replicated
  infrastructure.

## 11.10 High availability (the `ha` overlay)

`devops/scripts/up.sh all ha` (add `redis` for the Sentinel-managed cache) replicates the infrastructure the services
write to. Start it on fresh volumes (`down --volumes` first): a single-node volume does not convert in place.

| Component | Replicas | Survives | Failover |
|---|---|---|---|
| Kafka | `kafka`, `kafka-2`, `kafka-3` (KRaft, each broker + controller) | one broker | automatic (partition leaders move; clients list all three brokers) |
| PostgreSQL | `postgres` primary, `postgres-standby` hot standby (streaming, async) | the standby; the primary only by manual promotion | **manual** (`pg_promote()`, below) |
| PgBouncer | `pgbouncer`, `pgbouncer-2` | one bouncer | automatic (Npgsql multi-host `Host=pgbouncer,pgbouncer-2`) |
| MongoDB | replica set `rs0`: `mongo`, `mongo-2`, `mongo-3` | one member | automatic (election; the driver follows) |
| Redis (`redis` overlay) | `redis` primary, `redis-2` replica, 3 Sentinels | the primary | automatic (Sentinel, 5 s); KYC asks the Sentinels |
| EventStoreDB | `eventstore`, `eventstore-2`, `eventstore-3` (cluster size 3, gossip, insecure) | one node, the leader included | automatic (election; the client follows the leader) |
| Elasticsearch (`search`) | `elasticsearch`, `elasticsearch-2`, `elasticsearch-3`, every index 1 replica | one node | automatic (master election with 2 of 3; the clients list all three nodes and fail over) |
| Kafka Connect (`screening`) | `kafka-connect`, `kafka-connect-2` in group `screening-connect` | one worker | automatic (the task moves at once on a clean stop, within 30 s, `scheduled.rebalance.max.delay.ms`, after a crash) |
| ClickHouse (`analytics` / `audit`) | `clickhouse`, `clickhouse-2` (one shard, multi-leader), `clickhouse-keeper-1..3` | one replica; one keeper | none needed: both replicas take inserts and queries (the Go services list both, KYC uses the alias `clickhouse-replicas`) |
| MinIO (`minio` overlay) | `minio-1` .. `minio-4`, one erasure set of 4 drives (EC:2), HAProxy `minio` in front | one node for writes, two for reads | automatic (HAProxy skips a node within 4 s; objects heal onto it when it is back) |

Not replicated yet: DistCache.

Settings that make a lost node cost nothing:

- **Kafka**: every topic RF 3, `min.insync.replicas=2` (kafka-init, also re-applied to existing topics), offsets and
  transaction state RF 3, `unclean.leader.election.enable=false`. The .NET services produce with `acks=all` and
  `enable.idempotence=true` (hard-coded by Mehedi.EventBus.Kafka 3.2.0, `Kafka:Settings` cannot weaken them); the Go
  services use franz-go's defaults, which are the same. Consumers commit offsets only after the handler and the inbox
  are done (`enable.auto.offset.store=false`), so a broker failover redelivers at most, and the inbox drops the repeat.
- **PostgreSQL**: `hot_standby_feedback=on`; Debezium's slot is a **failover slot** (`slot.failover=true`), copied to
  the standby (`sync_replication_slots=on`); the primary holds logical decoding back until the standby has the WAL
  (`synchronized_standby_slots=standby_1`), so the copy is never behind Debezium. `max_slot_wal_keep_size=4GB` keeps a
  dead standby from filling the disk.
- **MongoDB**: KYC writes with `w=majority`; the API reads `primaryPreferred` (a cache fill from a lagging secondary would
  cache the old state).
- **EventStoreDB**: an append is acknowledged when two of the three nodes have it, so a new leader has every
  acknowledged event. KYC connects with every node and `nodePreference=leader` (reads too: no stale rebuild in the
  worker's projections), rediscovers for up to 10 s during an election, and retries a read or append that failed on
  the leader change (`EventStoreRetry`, twice); a repeated append at the same expected revision with the same event
  ids is idempotent, and optimistic concurrency (`WrongExpectedVersion` → `409`) is never retried. The publisher's
  `$all` subscription resubscribes from its checkpoint, which moves in the same transaction as the outbox rows it
  stages (outbox id = event id): no event lost, none staged twice. A volume from a single-node stack is refused
  (`eventstore-ha-guard`): start on fresh volumes.
- **Elasticsearch**: `Search__NumberOfReplicas=1` on KYC and Screening (applied to existing indices at startup too), so
  each shard lives on two nodes; a lost node's replicas are rebuilt on the two left after a minute
  (`index.unassigned.node_left.delayed_timeout`). Without `ha` the services keep 0 replicas: a single node with
  replicas would stay yellow forever.
- **ClickHouse**: the databases are `Replicated` (DDL through Keeper) and every table a `Replicated*MergeTree`, so an
  insert on either replica reaches the other. Replication is asynchronous (no `insert_quorum`: with it, one stopped
  replica would stop every insert); an insert acknowledged by a replica that then loses its disk before the other
  fetched it is gone, but the consumers' events stay on Kafka. Retries are safe: each Go batch carries an
  `insert_deduplication_token` (hash of its event ids) and KYC's retried block is identical, so the replicated table
  drops the repeat; the `ReplacingMergeTree` key and `FINAL` collapse anything else (a batch redelivered in another
  shape). DDL waits only for live replicas (`distributed_ddl_output_mode=throw_only_active`).
- **MinIO**: every object is split into 2 data + 2 parity shards, one per node: read quorum 2, write quorum 3 (MinIO
  adds one when parity equals data). HAProxy keeps the name `minio` and the host ports, so KYC's `ServiceUrl`, the
  presigned URLs (`localhost:19900`, signed for that host, valid on every node) and `minio-init` are unchanged.

### 11.10.1 Check the replicas

```bash
H="devops/scripts/up.sh all ha --"
# PostgreSQL: the standby streams, and Debezium's slot is synced to it
$H exec postgres psql -U postgres -c "SELECT application_name, state, sync_state, replay_lag FROM pg_stat_replication"
$H exec postgres-standby psql -U postgres -c "SELECT slot_name, slot_type, failover, synced FROM pg_replication_slots"
$H exec postgres-standby psql -U postgres -c "SELECT * FROM pg_stat_recovery"          # PostgreSQL 19
# Kafka: replicas and in-sync replicas of a topic
$H exec kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server kafka:9092 --describe --topic wallet.events
# MongoDB: member states
$H exec mongo mongosh -u root -p <MONGO_ROOT_PASSWORD> --quiet --eval 'rs.status().members.map(m => m.name + " " + m.stateStr)'
# Redis: the current primary, as the Sentinels see it
$H exec redis-sentinel-1 redis-cli -p 26379 sentinel get-master-addr-by-name kyc-cache
# EventStoreDB: every member's state (Leader / Follower / ...) as one node's gossip sees it
$H exec eventstore curl -s http://localhost:2113/gossip | python3 -c 'import json,sys; [print(m["httpEndPointIp"], m["state"], m["isAlive"]) for m in json.load(sys.stdin)["members"]]'
# Elasticsearch: nodes, health, replicas per index, where each shard is
$H exec elasticsearch-2 curl -s 'localhost:9200/_cat/nodes?v&h=name,master,heap.max'
$H exec elasticsearch-2 curl -s 'localhost:9200/_cluster/health?pretty'
$H exec elasticsearch-2 curl -s 'localhost:9200/_cat/shards/kyc-*,screening-*?v&h=index,shard,prirep,state,node'
# Kafka Connect: which worker runs the connector and its task (either worker answers)
$H exec kafka-connect-2 curl -s localhost:8083/connectors/screening-cdc/status
# ClickHouse: replicas per table, queue and delay; Keeper roles; rows on each replica
$H exec clickhouse clickhouse-client --user kyc --password <CLICKHOUSE_PASSWORD> -q "SELECT database, table, is_readonly, active_replicas, total_replicas, queue_size, absolute_delay FROM system.replicas"
for k in 1 2 3; do $H exec clickhouse-keeper-$k sh -c 'echo mntr | nc 127.0.0.1 9181 | grep zk_server_state'; done
for h in clickhouse clickhouse-2; do $H exec $h clickhouse-client --user kyc --password <CLICKHOUSE_PASSWORD> -q "SELECT count() FROM audit.audit_events_v2"; done
# MinIO: nodes and drives online, healing (mc from the minio-init image, which has the root credentials)
MC='mc alias set c http://minio:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" > /dev/null &&'
$H run --rm --no-deps --entrypoint sh minio-init -c "$MC mc admin info c && mc admin heal c"
$H exec minio-1 curl -s -o /dev/null -w '%{http_code}\n' http://minio:9000/minio/health/cluster   # 200 = write quorum
```

Grafana's *HA replication* dashboard and the alerts in `devops/observability/alerts-ha/ha.rules.yml`
(`PostgresStandbyNotStreaming`, `PostgresReplicationLagHigh`, `PostgresStandbyReplayBacklog`,
`PostgresRecoveryPaused`, `PostgresFailoverSlotNotSynced`, `PostgresSlotRetainingWal`, `PostgresDown`, `PostgresExporterDown`;
with `shard` they cover Wallet's second pair too, job `postgres-shard-2`),
`KafkaBrokerMissing`, `KafkaUnderReplicatedPartitions`, `KafkaPartitionBelowMinIsr`) watch the same numbers,
`devops/observability/alerts-ha/eventstore.rules.yml` the event store (`EventStoreNodeDown`, `EventStoreNoLeader`,
`EventStoreMultipleLeaders`, `EventStoreNodeNotInCluster`, `EventStoreFollowerBehind`; job `eventstore`, each node's
`/metrics`); with
`search` and `screening`, `devops/observability/ha-overlays/search/search.rules.yml` (`ElasticsearchClusterRed`,
`ElasticsearchClusterNotGreen` after 5 min, `ElasticsearchNodesMissing` below 3 nodes, `ElasticsearchNodeUnreachable`)
and `ha-overlays/screening/connect.rules.yml` (`KafkaConnectWorkerDown`, `KafkaConnectNoWorker`,
`KafkaConnectConnectorNotRunning`, `KafkaConnectTaskNotRunning`, `KafkaConnectConnectorWithoutTask`);
`alerts-ha/clickhouse.rules.yml` watches ClickHouse (`ClickHouseReplicaReadOnly`, `ClickHouseKeeperSessionLost`,
`ClickHouseReplicationQueueHigh`, `ClickHouseReplicationDelayHigh`, `ClickHouseReplicaDown`, `ClickHouseKeeperDown`,
`ClickHouseKeeperNoLeader`);
with `minio`, `alerts-ha/minio.rules.yml` adds `MinioNodeOffline`, `MinioDrivesOffline`, `MinioWriteQuorumLost`,
`MinioReadQuorumLost` and `MinioClusterUnreachable` (cluster metrics scraped through HAProxy, job `minio`).

### 11.10.2 Promote the standby (manual failover)

There is no automatic PostgreSQL failover yet. When the primary is lost for good:

1. Make sure the old primary is really down (or stop it: `$H stop postgres`); two primaries would split the data.
2. Promote: `$H exec postgres-standby psql -U postgres -c "SELECT pg_promote(wait => true)"`. It leaves recovery,
   keeps its synced logical slots (they become normal slots there) and accepts writes.
3. Point the clients at it. Until a Patroni/HAProxy setup gives the primary a stable name, that means overriding
   `PGBOUNCER_DB_HOST=postgres-standby` on both bouncers, `ConnectionStrings__JobsConnection` (KYC API) and
   `database.hostname` of the Debezium connector (`devops/debezium/screening-cdc.json`), then `up` again. Debezium
   resumes from the synced slot `screening_cdc`; no new snapshot.
4. The old primary rejoins as a standby only after `pg_rewind` (checksums are on, `wal_log_hints=on`) or a fresh
   clone (11.10.3).

Asynchronous replication: a commit acknowledged on the old primary in the last moment before the crash may be missing
on the standby (`PostgresReplicationLagHigh` shows how much was at risk). The outbox/inbox design makes that a lost
or repeated message at worst, never a half-applied one.

Next step (not in this repository yet): Patroni with etcd manages both nodes and promotes automatically, HAProxy
(or PgBouncer pointed at Patroni's REST health checks) routes to whichever node is primary, and
`synchronous_standby_names` can make the commit wait for the standby when no acknowledged write may be lost.

### 11.10.3 Re-clone the standby

If the standby fell behind past `max_slot_wal_keep_size` (its slot shows `wal_status = lost`) or was promoted and
diverged:

```bash
$H stop postgres-standby && $H rm -f postgres-standby
docker volume rm kyc-postgres-standby-data
$H up -d postgres-standby        # postgres-init recreates slot standby_1 if needed; the entrypoint runs pg_basebackup
```

### 11.10.4 Maintenance of the outbox and inbox tables (PostgreSQL 19)

```bash
devops/scripts/up.sh all ha -- --profile maintenance run --rm pg-maintenance
PG_REPACK_FORCE=1 ...                                   # repack whatever the dead-row ratio (set it on the service)
```

`devops/postgres/ha/maintenance.sh` sets per-table autovacuum on every `outbox_messages` / `inbox_messages` (2 % dead
rows instead of 20 %, `autovacuum_parallel_workers = 2`) and runs `REPACK (CONCURRENTLY, ANALYZE)` on a table whose
dead rows exceed 20 %: the table is rebuilt while the relay and the consumers keep writing (only the final swap takes
an `ACCESS EXCLUSIVE` lock), and PostgreSQL 19 replaces `pg_repack` / `VACUUM FULL` for this. It cannot run inside a
transaction, and a transaction whose snapshot predates the repack sees the table empty afterwards (nothing here
holds one that long).

### 11.10.5 Losing a node

| Lost | What happens | Action |
|---|---|---|
| One Kafka broker | Leaders move within seconds; producers and consumers continue (ISR 2 of 3 still meets `min.insync.replicas`); `KafkaBrokerMissing`, `KafkaUnderReplicatedPartitions` | Start it again; it catches up by itself |
| Two Kafka brokers | No KRaft quorum, and every partition is below `min.insync.replicas`: producers fail (the outbox relays keep the messages and retry) | Bring one back |
| `postgres-standby` | Primary unaffected, except Debezium pauses (`synchronized_standby_slots`); `<db>_ro` reads fail (Wallet falls back as it is coded to); `PostgresStandbyNotStreaming` | Start it; if `wal_status` is `lost`, re-clone (11.10.3) |
| `postgres` (primary) | Writes fail; reads on `<db>_ro` continue; `PostgresDown` | Promote (11.10.2) |
| `postgres-shard-2` (Wallet's second shard, `shard` overlay) | Top-ups and transfers of the customers on virtual shards 32-63 answer `503` with `Retry-After`; transfers to them are still accepted (the recipient read on `postgres-shard-2-standby`) and credited once the shard is back; their reads continue on the standby; the first shard keeps working; Wallet.Worker waits for the shard instead of dead-lettering (other messages on the same partitions wait too); every wallet-api replica stays ready, `/health/shards` answers `503` naming `wallet_02`; `PostgresDown` after a minute (drill `devops/drills/shard-primary-down.sh`, results in docs/design/11-postgres-sharding-plan.md section 8) | Start it; writes resume about 5-7 s later (PgBouncer's `server_login_retry` is 2 s). Promote `postgres-shard-2-standby` (11.10.2) only if it is lost for good |
| One PgBouncer | Npgsql skips it for new connections; a request that picks an idle pooled connection to it fails once (measured: one `500`, then `201`s) | Start it again |
| One MongoDB member | A secondary: nothing. The primary: an election (measured 12 s), then writes resume | Start it again; it resyncs |
| Redis primary | Sentinel promotes `redis-2` after 5 s (measured: KYC reads again after 6-7 s; a cache error fails KYC reads until then, 10.4.9 of the design) | Start it; Sentinel makes it a replica |
| One EventStoreDB node (a follower) | Nothing: two of three still commit; `EventStoreNodeDown` | Start it; it rejoins as a follower and copies what it missed |
| The EventStoreDB leader | An election (measured: 0.8-1.9 s after a kill, 6-10 s after a graceful stop), KYC's in-flight calls are retried and wait for the new leader (slowest `POST` 1.7-5.7 s), the publisher resubscribes from its checkpoint; `EventStoreNodeDown` | Start it; it rejoins as a follower (7-13 s) |
| Two EventStoreDB nodes | No quorum, no leader: KYC writes fail once the client's rediscovery and the retries run out (`500`; not drilled), reads of the read model continue; `EventStoreNoLeader` | Bring one back |
| One Elasticsearch node | Search and indexing continue on the other two (the clients mark the node dead and retry on the next); yellow for about a minute, then green once the replicas are rebuilt; `ElasticsearchNodesMissing`, `ElasticsearchNodeUnreachable` | Start it; it rejoins and shards rebalance onto it |
| Two Elasticsearch nodes | No master (quorum 2 of 3): searches fail with `503`, Screening.Worker is not ready and customer screening waits | Bring one back |
| The Kafka Connect worker running the CDC task | The other worker starts the connector and task: within seconds after a clean stop (measured 4 s), within 30 s plus the session timeout after a crash (measured 15 s); changes made meanwhile wait in the slot and arrive then; `KafkaConnectWorkerDown` | Start it; it rejoins the group (the task stays where it is) |
| One ClickHouse replica | The other takes every insert and query; a batch that was in flight on the stopped one fails and is retried there; `ClickHouseReplicaDown` | Start it again; it fetches the missed parts and DDL from Keeper (`queue_size` back to 0) |
| One ClickHouse Keeper | Nothing visible: two of three keep the quorum (a new leader within seconds if it led); `ClickHouseKeeperDown` | Start it again; it catches up from the leader |
| Two ClickHouse Keepers | No quorum: the replicated tables turn read only, inserts fail and the consumers retry (events wait on Kafka); queries still answer; `ClickHouseKeeperNoLeader`, `ClickHouseReplicaReadOnly` | Bring one keeper back |
| One MinIO node | HAProxy skips it; uploads and downloads continue (3 of 4 drives meet the write quorum of 3); `MinioNodeOffline`, `MinioDrivesOffline` | Start it; `minio-heal` rewrites the shards it missed once every drive is online |
| Two MinIO nodes | Downloads continue (read quorum 2); uploads fail (`PUT` `503`, KYC's `complete` `409`), `/minio/health/cluster` `503`; `MinioWriteQuorumLost` | Bring one back (the first seconds after it starts, a few writes still fail while the nodes reconnect) |
| HAProxy `minio` | No S3 endpoint: presigned `PUT`/`GET` are refused, KYC's `complete` waits for the S3 client's retries and the gateway answers `504` after 30 s; signing download URLs still works; `MinioClusterUnreachable` | Start it (`restart: unless-stopped` covers a crash); a second balancer needs a floating address, which Compose does not have |
| One ScyllaDB node (`scylla` overlay) | Two of three replicas still make `LOCAL_QUORUM`: the activity feed reads and the projection keep working; `ScyllaNodeDown`, `ScyllaPeerUnreachable` | Start it again; it catches up by hinted handoff; after more than three hours down, `nodetool repair` (11.10.8) |
| Two ScyllaDB nodes | No quorum: `/activity` answers `503`, the projection waits and retries the same event (its lag grows), `WalletActivityStoreUnavailable`; the ledger and the sagas are unaffected | Bring one back; the projection catches up by itself |

### 11.10.6 Measured (test server, `up.sh all redis ha`)

| Check | Result |
|---|---|
| Start, images cached | 202 s to all healthy; 49 containers, about 5.9 GiB RAM in all, of which the ha additions take about 1 GiB (kafka-2/3 about 690 MiB, mongo-2/3 180 MiB, standby 63 MiB, bouncer, Sentinels, exporters) |
| Storyline E2E (9 tests) | passed with every node up, again with `kafka-2` stopped, and again after the failover drills |
| `kafka-2` stopped | ISR 2 of 3 on every partition, KRaft leader unchanged; 500 of 500 messages produced with `acks=all` and consumed back |
| Standby | `pg_stat_replication`: `standby_1 streaming async`, replay lag under 1 ms; `screening_cdc` on the standby with `failover = true, synced = true` |
| `wallet_ro` | through either bouncer: `pg_is_in_recovery() = t`; `WAIT FOR LSN '<primary LSN>' WITH (TIMEOUT '2s')` returns `success` |
| `pg-maintenance` | `REPACK (CONCURRENTLY, ANALYZE)` on the wallet and kyc outbox/inbox tables while the stack ran (wallet outbox 144 KiB to 96 KiB) |
| `mongo-2` stopped, then the primary | KYC list and get answer `200`; new primary elected in 12 s |
| Redis primary stopped | `redis-2` promoted, KYC reads `200` again after 6-7 s; the old primary rejoins as a replica |
| `pgbouncer` stopped | one KYC `POST` failed (`500`), the next ones `201`; Wallet `/health/ready` stayed `200` |

EventStoreDB cluster (test server, `up.sh all ha` and `up.sh all scale ha`; each drill: a KYC `POST` through the
gateway every 0.2 s for 40 s, the leader stopped or killed after about 10 s):

| Check | Result |
|---|---|
| Memory | 240-251 MiB per node (three nodes about 730 MiB), against about 490 MiB for the default single node |
| Leader killed (`docker kill`) | new leader after 0.8-1.9 s; 200 of 200 `POST`s `201` (slowest 1.7 s, 15 calls retried); all 200 in the read model 3 s after the last; exactly one `kyc.customer-created.v1` per customer on `kyc.customers` |
| Leader stopped (`docker stop`) | new leader after 5.9-9.7 s; 199 of 200 `201` (one `500`) until `EventStoreRetry` also covered the two answers a stopping leader gives (`Server Is Not Ready`, `DeadlineExceeded "Timeout"`); since then 200 of 200 in each of two drills (slowest 5.7 s, 26-27 calls retried); every customer in the read model (checked on the API directly; the gateway's rate limit answers `429` to a tight polling loop) and exactly one `kyc.customer-created.v1` each |
| Rejoin | the stopped node is a follower 7.1-13 s after its start; writer checkpoints equal on the three nodes |
| Alerts | while the node is down: `EventStoreNodeDown` firing, one current leader; after the rejoin: none |
| Storyline E2E (9 tests) | passed before and after the drills, with `all ha` and with `all scale ha` |

Search tier (test server, `up.sh all scale ha`: 87 containers, 70 of them running, 9.4 GiB RAM for the whole stack):

| Check | Result |
|---|---|
| Memory | each Elasticsearch node (256 MB heap) 770-800 MiB, so the cluster adds about 1.6 GiB over one 512 MB node; `kafka-connect-2` 616 MiB; the two exporters 7-10 MiB each |
| All up | cluster green, 3 nodes, `kyc-customers-v1`, `screening-sanctions-v1`, `screening-checks-v1` each 1 primary + 1 replica; storyline 9/9; a new KYC customer is found by search in 1.6 s, a new sanctions entry is in Elasticsearch (through CDC) in 0.9 s |
| `elasticsearch` stopped (the node with the service name and host port) | KYC search, sanctions and checks search `200`, Screening.Worker ready; new customer found in 1.7 s, CDC change in 1.5 s; yellow (2 replicas unassigned) for about a minute, green on two nodes after 72 s; `ElasticsearchNodesMissing` pending, then firing |
| `elasticsearch` started again | rejoined, 3 nodes and green after 31 s |
| Kafka Connect worker running the task stopped (`docker stop`) | task `RUNNING` on the other worker 4 s after the stop completed (a clean leave reassigns at once; the 30 s delay is for a worker that vanishes); a sanctions change in Elasticsearch in 1.1 s; storyline 9/9; `KafkaConnectWorkerDown` pending; started again, it rejoins the group and the task stays put |
| `up.sh all ha` (no scale) | 67 containers healthy in 152 s; storyline 9/9 |
| `elasticsearch-3` and the task's Connect worker killed (`docker kill`, a crash) | task `RUNNING` on the other worker after 15 s (the dead worker's status lingers until its session times out); searches `200`, a new customer found in 1.2 s, a CDC change in 0.6 s; after 141 s `KafkaConnectWorkerDown` and `ElasticsearchNodeUnreachable` (elasticsearch-3) firing, `ElasticsearchNodesMissing` pending; both started again: 3 nodes and green, every alert resolved, CDC 1.3 s |

ClickHouse (test server, `up.sh all ha` and `up.sh all scale ha`, the drills of `compose.clickhouse.ha.yml`):

| Check | Result |
|---|---|
| Start | `all ha` 112-146 s to all healthy (49 containers, 6.4 GiB in all), `all scale ha` 128 s (69 containers; images cached); `clickhouse` 307-318 MiB, `clickhouse-2` 320-337 MiB, each keeper 39-147 MiB |
| Schema | `kyc`, `audit`, `analytics`, `analytics_daily` Replicated on both replicas; 12 `ReplicatedReplacingMergeTree` + 1 `ReplicatedMergeTree`, every one with 2 of 2 active replicas; no plain MergeTree |
| Storyline E2E (9 tests, through the gateway) | 9/9 with every node up, with `clickhouse-2` stopped during the run, with the Keeper leader stopped, and after both came back (`all ha` and `all scale ha`) |
| `clickhouse-2` stopped while the storyline ran (`all ha`, `all scale ha`) | ingestion went on on `clickhouse` (audit rows 77-78 to 120, `wallet_operations` 19 to 30 while it was down); a consumer with a connection to `clickhouse-2` retried that batch once (connection reset, next attempt 0.5 s later on `clickhouse`: 4 retries with scale, 1 without), KYC's worker retried none, nothing dropped; the Analytics API answered `200` on :18085 and through the gateway, KYC's `/api/analytics/funnel` and the audit API `200`; `ClickHouseReplicaDown` pending after 49-51 s |
| `clickhouse-2` started again | healthy and replication queue empty 9-10 s after the start; row counts equal on both replicas in every table (audit 120 = 120, KYC facts 12 = 12) |
| Keeper leader stopped | a follower took over within 10 s; replicas kept their Keeper sessions, no read-only table; storyline 9/9; rows equal on both (audit 180 = 180); `ClickHouseKeeperDown` firing |

### 11.10.7 MinIO (object storage)

With `minio` and `ha`, `compose.minio.ha.yml` runs `minio-1` .. `minio-4` (`minio server http://minio-{1...4}:9000/data`,
one drive each) and turns the service `minio` into HAProxy (`devops/minio/haproxy.cfg`). One erasure set of four drives,
default parity EC:2: each object becomes 2 data and 2 parity shards, one per node, so it costs twice its size; a read
needs 2 shards, a write 3 (MinIO raises the write quorum by one when parity equals data). Distributed locks need a
majority of the nodes too, which gives the same answer: one node down costs nothing, two stop the writes.

- **Same endpoints.** HAProxy keeps the name and the host ports, so KYC's `Documents:S3:ServiceUrl`
  (`http://minio:9000`), the presigned URLs (`Documents:S3:PublicUrl`, `http://localhost:19900`: the signature covers
  that host, and every node verifies it the same way), `minio-init` and the console (`:19901`) are unchanged. HAProxy
  checks `/minio/health/live` every 2 s, takes a node out after two failed checks or at once when a connection to it
  fails, and retries a request on another node when its connection failed before anything was sent.
- **Healing.** An object written while a node is down lacks that node's shard. MinIO rewrites it when the object is
  read or when its scanner reaches it; on the test server nothing was healed within 5 minutes otherwise. `minio-heal`
  (`devops/minio/minio-heal.sh`) asks `mc admin info` every 15 s and runs `mc admin heal -r` on `kyc-documents` once
  every drive is online again. By hand (`H` as in 11.10.1):

  ```bash
  MC='mc alias set c http://minio:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" > /dev/null &&'
  $H run --rm --no-deps --entrypoint sh minio-init -c "$MC mc admin heal -r c/kyc-documents"   # Healed: 12/40 objects
  $H logs minio-heal
  ```

- **Health.** `/minio/health/live` per node (the container checks), `/minio/health/cluster` through HAProxy (`200`
  while the cluster has write quorum, `503` without). Metrics: Prometheus job `minio` scrapes
  `/minio/v2/metrics/cluster` through HAProxy (`MINIO_PROMETHEUS_AUTH_TYPE=public`, reachable only on the stack network
  and `127.0.0.1`); `alerts-ha/minio.rules.yml` fires `MinioNodeOffline` / `MinioDrivesOffline` after 1 minute,
  `MinioWriteQuorumLost` / `MinioReadQuorumLost` after 30 s, `MinioClusterUnreachable` when the scrape fails for a
  minute (HAProxy down, or every node).
- **Existing data.** The cluster starts on its own volumes (`kyc-minio-1-data` .. `4`); the single-node volume
  `kyc-minio-data` is not touched and is used again without `ha`. To carry its documents over, start the old volume
  next to the cluster and mirror the bucket (latest versions only; older versions stay in the old volume):

  ```bash
  docker run -d --name minio-old --network kyc-net -v kyc-minio-data:/data \
    -e MINIO_ROOT_USER=<MINIO_ROOT_USER> -e MINIO_ROOT_PASSWORD=<MINIO_ROOT_PASSWORD> \
    pgsty/minio:RELEASE.2026-08-04T00-00-00Z server /data
  docker run --rm --network kyc-net --entrypoint sh pgsty/mc:RELEASE.2026-12-07T07-00-00Z -c \
    'mc alias set old http://minio-old:9000 <USER> <PASSWORD> && mc alias set new http://minio:9000 <USER> <PASSWORD> &&
     mc mirror --preserve old/kyc-documents new/kyc-documents'
  docker rm -f minio-old
  ```

- **Addresses.** Docker gives a restarted container whatever address is free on the network, often one a stopped
  peer had. MinIO caches its peers' addresses, so with the default cache a node took the restarted `minio-3` for
  `minio-2` ("drive ID mismatch") and the cluster stayed below write quorum (`/minio/health/cluster` `503`) for the 10
  minutes measured, although three nodes were up. `MINIO_DNS_CACHE_TTL=5s` makes the nodes resolve each other again.
- **The balancer.** HAProxy is one container (`restart: unless-stopped`). Without it nothing reaches MinIO: uploads
  and downloads are refused, KYC's `complete` times out. A pair needs a floating address (keepalived, a cloud load
  balancer); clients cannot list two S3 endpoints.

Measured on the test server (`up.sh all ha` and `up.sh all scale ha`; uploads through the gateway: declare, `PUT` to
the presigned URL, `complete`, then download through a presigned URL and compare SHA-256):

| Check | Result |
|---|---|
| Start, images cached | `all ha` 268 s to healthy (66 containers), `all scale ha` 131 s (87). MinIO adds about 0.35 GiB: nodes 72-208 MiB each, HAProxy 22 MiB, `minio-heal` 2 MiB |
| Storyline E2E (9 tests) | 9/9 with `all ha` and with `all scale ha` |
| All nodes up | 10/10 uploads (`PUT` 200, `complete` 204), 10/10 downloads match |
| `minio-2` stopped | 20/20 uploads in each run, all downloads match; the first uploads after the stop were slow (run 1: 15 uploads in 38 s; run 2: one `PUT` 10 s, one 2 s); `mc` straight after `docker stop` and `docker kill`: 25/25 `PUT`s, at most 458 ms. `MinioNodeOffline`, `MinioDrivesOffline` firing after about 90 s |
| `minio-3` stopped too | uploads `PUT` `503` (3/3), `complete` `409`; downloads 30/30 match; `/minio/health/cluster` `503`; `MinioWriteQuorumLost` firing after 74 s |
| `minio-3` back (with `minio-2` still down) | before `MINIO_DNS_CACHE_TTL`: 2/5 and 4/5 uploads `503` 10 s later, and once the cluster stayed below write quorum for 10 minutes (wrong peer address, above); with it: 40/40 `PUT`s, one a second from the start, the first 416 ms |
| `minio-2` back | without `minio-heal`: still 19 of 33 objects on its drive after 275 s; reading an object healed it; `mc admin heal -r` healed the other 12 in 1 s. A heal in the first seconds after the start healed 0 of 31, hence `minio-heal`'s minute of settling; with it, 52 of 60 objects healed 51-57 s after the start, all 60 on the drive |
| HAProxy stopped | `PUT`s refused (2/2), `complete` `504` after 30 s, `download-url` `200` but the `GET` refused; `MinioClusterUnreachable` firing; after the start 3/3 uploads, all 34 downloads match |

### 11.10.8 ScyllaDB (the activity feed, `scylla` overlay)

The feed (`GET /api/wallets/{id}/activity`) is a read model: PostgreSQL's ledger is the truth, and the feed can always
be rebuilt from `wallet.events` within the topic's 7 days. Nothing in Wallet's money path reads it.

```bash
S="devops/scripts/up.sh all scylla ha --"                  # the same overlay list as the running stack
$S exec scylla nodetool status                             # every node UN (Up/Normal), one rack each
$S exec scylla cqlsh -e "DESCRIBE KEYSPACE wallet_activity" # replication {'datacenter1': '3'}
$S exec scylla nodetool repair wallet_activity             # after a node was down longer than the hint window (3 h)
$S exec kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server kafka:9092 \
   --describe --group wallet-activity                      # the projection's lag in messages
```

- **Rebuild or replay the feed** (a bad projection was fixed, or the keyspace was lost): stop `wallet-worker` (the
  group must have no members), reset `--group wallet-activity --topic wallet.events --reset-offsets --to-earliest
  --execute`, start `wallet-worker`. The rows are upserts keyed by event id, so a replay over existing rows writes no
  duplicates. A lost keyspace is recreated by `scylla-init` on the next `up`.
- **The store is down** (`WalletActivityStoreUnavailable`, `/activity` `503`): check `nodetool status`; the projection
  does not dead-letter while it waits, so once a quorum is back the feed catches up with no action.
- **From one node to three**: `up.sh all scylla ha` on the single node's volume works: the new nodes join one after
  the other and `scylla-init` raises the keyspace from RF 1 to 3 one step at a time. Run `nodetool repair
  wallet_activity` afterwards if the cluster did not stream the data itself.
- **Measured** (test server, `up.sh all scylla ha`, 66 containers, 238 s to healthy): three nodes at about 85 MiB
  each; storyline 9/9 before and after the drills; every wallet's feed equal to its ledger (money lines, signed
  amounts, sum = balance; 41 rows over 4 wallets at the end). With `scylla` stopped: 40 of 40 feed reads `200`, 3
  top-ups and a transfer accepted and in the feed 2 s later; the node back `UN` 12 s after its start. Replay of
  `wallet-activity` from offset 0 (19 events, 23 rows rewritten): 23 rows before and after, caught up in 39 s.
- **Turn the feed off**: drop the `scylla` overlay; `/activity` answers `503` "The activity feed is turned off." and
  Wallet is otherwise unchanged. The `wallet-activity` group keeps its offsets in Kafka for when it comes back.

