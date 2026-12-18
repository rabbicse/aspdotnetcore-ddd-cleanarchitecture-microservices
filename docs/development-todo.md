# Development to-do

Working list for the digital wallet showcase. The design is in [wallet/README.md](wallet/README.md). Updated 2026-12-17.

Legend: `[ ]` open · `[x]` done · **(you)** needs the repo owner (accounts, keys, decisions).

## Where things stand

- **KYC and Audit are on `master`:** [PR #29](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/pull/29) (KYC) and [PR #30](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/pull/30) (Audit) are merged.
  - KYC uses Mehedi.Mediator, EventBus 3.0 with an outbox and inbox, and `KYC.Worker` drives the read models.
  - Review findings #3 (paged `GET /api/customers`), #6 and #7 are resolved; #1 (auth) is resolved too (Chabi tokens, `feature/kyc-auth`).
  - Tests: 374 fast and 73 integration, green; the E2E suite was updated for the paged list but not rerun.
- **The `Mehedi.*` packages are on nuget.org:** Mediator 1.0.0, Core.SharedKernel 2.0.0, Application.SharedKernel 2.0.0, EventBus.Abstractions 3.2.0, EventBus.Kafka 3.2.0 and EventBus.Outbox 1.0.0. KYC uses EventBus 3.1.0; the skeletons use 3.2.0.
- **Build-order step 1 of the wallet design is mostly done:**
  - The Kafka consumer reads `event-name` and string keys (EventBus 3.0).
  - KYC has an inbox.
  - `docs/events.md` is the event contract.
- **Identity** is [Chabi](identity.md), run by the compose overlay `identity`; the template scaffold is gone. KYC, Wallet, Screening and Payout verify its tokens.
- **Audit** (Go, ClickHouse) is built and merged; it is in the system and events diagrams.
- **Wallet, Notification, Screening and Payout implement their core cases** (cases 1–6 of the [wallet design](wallet/README.md)), with unit, API/worker and Testcontainers tests and CI. KYC.Worker consumes Screening's customer results (group `kyc-screening`), and KYC limits a customer's token to their own record.
- **Clients:** the Next.js web client (`clients/web`, overlay `web` on :13080) and the Flutter app (`clients/mobile`; Android and iOS built in CI).
- **Compose runs everything:** overlays `wallet`, `screening`, `payout`, `notification` (with the Go message sandbox) and `web` are in `all`; `identity` stays opt-in and turns auth on for every API and Chabi sign-in for the web client.
- **Shared infrastructure is ready:** one Postgres database per service, Kafka topics created up front, MinIO for documents.
- **Storyline E2E:** `tests/Storyline.EndToEndTests` runs all six cases against the compose stack (`storyline-e2e.yml`).
- **Analytics** (Go, ClickHouse; branch `feature/analytics-service`) builds cross-service business analytics from the integration events (overlay `analytics`, API on :18085, Grafana dashboard *Wallet business*).
- **Accounting** (C#; branch `feature/accounting-service`) keeps a general ledger posted from the integration events: chart of accounts, balanced append-only journal entries, trial balance and reconciliation (overlay `accounting`, API on :18087).
- **Gateway** (YARP, `microservices/Gateway`; branch `feature/api-gateway`): one entry point on :18090 (overlay `gateway`), routes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`, `/realtime` (WebSockets).

## 0. Release the packages (blocks CI)

- [ ] **(you)** Renew the NuGet API key, or set up trusted publishing.
- [ ] **(you)** Add trusted-publishing policies for `mehedi.eventbus.outbox` and `mehedi.eventbus.abstractions`.
- [ ] **(you)** Re-run the `Mehedi.Core.SharedKernel` v2.0.0 release.
- [ ] Push `Mehedi.Application.SharedKernel` branch `remove-mediatr`. It releases as 2.0.1.
- [ ] Merge abstractions [#4](https://github.com/rabbicse/mehedi.eventbus.abstractions/pull/4) and kafka [#3](https://github.com/rabbicse/mehedi.eventbus.kafka/pull/3). The workflow auto-bumps them to 3.0.1.
- [x] Tag `mehedi.eventbus.outbox` `v1.0.0`.
- [ ] Bump KYC `Directory.Packages.props` to the released versions. Check that CI passes on PR #29.

## 1. Land KYC

- [x] PR #29: merged into `master` (CI still waits for the packages in section 0).
- [ ] Tear down the test stack on 192.168.0.50 (project `kyc`) and remove `~/work/kyc` and `~/work/kycfeed`.
- [x] Fix a doc contradiction. CLAUDE.md says "never put personal data in an integration event", but `kyc.customer-created.v1` and `-updated.v1` carry the name on purpose, for Screening. State the exception in CLAUDE.md, ADR 0005 and the wiki.
- [x] KYC open review findings:
  - #3: page `GET /api/customers` (skip/take, `pageSize` 1..100, default 20).
  - #6: Mongo namespace rename (already consistent; marked resolved).
  - #7: the unused collection helper (removed; only the built-in `_id` index is needed).
- [x] KYC finding #1 (auth): verify Chabi tokens in KYC (see [identity.md](identity.md)), and limit a customer's token to their own record (`Customer.OwnerId` = `sub`, `GET /api/customers/me`, one customer per user).

## 2. Shared groundwork for new services

- [x] Write `docs/events.md`, the single event contract:
  - Every topic, key, event name and payload field, and who produces and consumes it.
  - Which events may carry personal data.
- [x] Service skeletons for Wallet, Notification, Screening and Payout: KYC's slim layout (Domain / Application / Infrastructure / API / Worker), health endpoints, OpenTelemetry, architecture and health tests, Dockerfile. Notification has no API.
- [x] Wire EF Core, the outbox and the inbox into the skeletons (Mehedi.EventBus 3.2.0, Outbox 1.0.0). Notification has the inbox only.
- [x] Postgres: one database per service, through `devops/postgres` init scripts plus PgBouncer entries.
- [x] Kafka: create topics up front in compose (an init container), instead of relying on `CreateMissingTopics`.
- [x] CI: one workflow per service (`<service>-ci.yml`) with path filters, modelled on `kyc-ci.yml`. Workflow files go over SSH, because the `gh` token lacks `workflow` scope.
- [x] Add a short "how to add a service" page to the wiki.
- [x] MinIO object storage overlay (`minio`): private bucket `kyc-documents`, versioning, a least-privilege service user.
- [x] KYC documents and photos: presigned upload and download URLs, metadata in the write DB, `kyc.customer-document-uploaded.v1` with ids only (in `docs/events.md`).

## 3. Audit trail service: Go + ClickHouse (branch `feature/audit-trail`)

- [x] Scope settled: the service is written in **Go** and stores to **ClickHouse**.
  - It keeps the envelope only (event id, name, subject, times, position, trace id), never the payload.
  - It consumes every domain topic (`AUDIT_KAFKA_TOPICS`: all six).
- [x] Domain `audit.Entry` (standard library only). Use cases: `Recorder` and `Queries` (cursor paging).
- [x] ClickHouse store:
  - `ReplacingMergeTree` plus `FINAL`, so the table itself is idempotent by event id (table `audit_events_v2`; version = first recording, so a redelivery never moves `recorded_on`).
  - Users `audit_writer` (create table, insert, select) and `audit_reader` (select), created by `devops/clickhouse/audit-init.sh`.
- [x] Consumer (franz-go):
  - Batch insert, then commit.
  - Retries forever while ClickHouse is down.
  - Malformed messages go to `audit.dlq`.
  - Continues the publisher's trace.
- [x] Read API:
  - `GET /api/audit` (filters, cursor) and `GET /api/audit/{eventId}`.
  - RFC 9457 errors, health endpoints.
- [x] Docker: distroless images, `consumer` and `api` targets.
- [x] Compose:
  - `audit` overlay, plus `compose.clickhouse.yml` split out of analytics.
  - Scripts (sh + ps1) updated; `all` includes audit.
- [x] Tests:
  - Unit: domain, use cases, handlers.
  - Testcontainers: store, append-only grants, and consumer end to end with dedupe and DLQ.
  - Go E2E against the stack.
- [x] CI: `audit-ci.yml`. KYC CI's end-to-end job runs the audit overlay and the Go E2E.
- [x] Docs: service README (design decisions inside), wallet design, devops README, CLAUDE.md.
- [x] Archify diagrams: add Audit to the system and events diagrams.
- [x] Push `feature/audit-trail` and open the PR ([#30](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/pull/30), merged).
- [ ] Later:
  - Metrics (Prometheus or OTLP: entries/s, lag, DLQ count).
  - A Grafana panel.
  - Optional retention TTL.
- [x] Add the wallet topics to `AUDIT_KAFKA_TOPICS` (audit reads every domain topic).

## 4. Wallet: cases 1 and 3

- [x] Domain:
  - `Wallet` with `Money` (BDT, minor units), `Hold` and `LedgerEntry`.
  - Methods: `Credit`, `PlaceHold`, `CaptureHold`, `ReleaseHold`.
  - Invariant: available balance ≥ 0.
- [x] Consume `kyc.customer-verified.v1` → keep a local verified-customer row → open the wallet → `wallet.opened.v1`.
- [x] `POST /api/wallets/{id}/top-ups` with an `Idempotency-Key` table (keys scoped per operation and wallet), plus a fake card gateway.
- [x] Optimistic concurrency on `wallets.version`.
- [x] Outbox publishes to `wallet.events`.
- [x] Unit, API, worker and Testcontainers integration tests. The E2E through compose is part of the storyline suite (section 8).
- [x] Wallet ownership: the wallet's owner is the token `sub` KYC publishes in `kyc.customer-verified.v1` (`ownerId`); `GET /api/wallets/me`.
- [x] An expiry job for `idempotency_keys` (`IdempotencyKeyCleanupService`, keys expire after 24 h).

## 5. Notification

- [x] Consume `wallet.events` and `kyc.customer-rejected.v1`.
- [x] Inbox, send through SMTP (MailKit) to the message sandbox, retry with backoff, and dead-letter to `notification.dlq`. The notifications log commits outside the inbox transaction, so a sent email is never re-sent.
- [x] Templates: welcome, rejected, topped-up, transfer sent/received/rejected, withdrawal completed/failed.
- [x] Tests, including a forced SMTP failure that ends in the DLQ.
- [x] Message sandbox (`tools/message-sandbox`, Go): fake SMTP + SMS provider with an inbox page and a JSON API; replaces Mailpit in compose.

## 6. Screening, plus the transfer saga (cases 2, 4, 5)

- [x] Screening:
  - Seeded fake sanctions list and a name matcher.
  - Consumes `kyc.customer-created/updated.v1`.
  - Publishes `screening.customer-cleared/flagged.v1` (reason code only).
- [x] KYC: a new consumer for `screening.results` (group `kyc-screening`, dead letters `kyc.dlq`) that calls `Verify`/`Reject`; stale results are ignored. The manual endpoints stay.
- [x] Screening: transfer rules (amount over 50,000 BDT, the recipient was flagged, or the sender was flagged). A transfer is screened once.
  - Consumes `screening.requests`.
  - Publishes `screening.transfer-cleared/flagged.v1`.
- [x] Wallet: the `Transfer` aggregate as the saga state.
  - `POST /api/transfers` places a hold and answers `202`.
  - Cleared: post both wallets and the ledger in one transaction.
  - Flagged: release the hold.
  - `GET /api/transfers/{id}`.
- [x] E2E for cases 2, 4 and 5, plus a ledger-sums-to-zero check (storyline suite, section 8).
- [x] Screening: the 30-day name purge job (`ScreenedNamePurgeService` in Screening.API, batched and replica-safe; CDC removes the name from the search index).
- [ ] Screening: consume `kyc.customer-deleted.v1` and erase the name at once.
- [x] Screening: sanctions list as a table (`sanctions_entries`, demo seed) with an admin API (`/api/sanctions`, `screening:admin`, idempotent `POST`); fuzzy matching on Elasticsearch (`ISanctionsMatcher`, deterministic `SanctionsMatchRule`: one typo in words of 6+ letters, score >= 0.9) with the matched entry and score on the check; `GET /api/screenings/search` and `/api/sanctions/search`.
  - Debezium (Kafka Connect, overlay `screening`) streams the two tables to `screening.cdc.*`; Screening.Worker indexes them with the LSN as external version.
  - Customer screening waits until the index has caught up with the table and retries while Elasticsearch is down (never a false "cleared"); Worker readiness reflects it.
- [ ] Screening: a real sanctions list import (OFAC/UN/EU format) and phonetic/transliteration matching.

## 7. Payout, plus the withdrawal saga (case 6)

- [x] Payout:
  - A `Payout` keyed by withdrawal id (a duplicate is ignored).
  - A fake bank that fails or times out about 1 in 5 calls (`FAIL-`, `FLAKY-`, `OK-` beneficiary prefixes for demos).
  - 5 attempts by default, exponential backoff with jitter.
  - Publishes `payout.succeeded/failed.v1`.
- [x] Wallet: the `Withdrawal` saga. `POST /api/withdrawals` places a hold; then capture, or release as compensation. `GET /api/withdrawals/{id}`.
- [x] Background retries: the payouts table is the work queue (`SKIP LOCKED` claims with leases, no `LISTEN`, so it works through PgBouncer), never Hangfire.
- [x] E2E: one success, plus a forced failure that releases the hold (storyline suite, section 8).
- [x] The fake bank keeps paid and declined keys in the database (`fake_bank.payments`); a timeout or crash mid-call is asked again with the same key and never fails the payout ([idempotency](idempotency.md)).
- [x] Alert on stuck payouts: Payout.Worker's `payout.pending.*` gauges (pending longer than `Payout:Monitoring:StuckAfter`, 15 min in Docker; oldest age; outcome unknown) and the Prometheus rule `PayoutsStuckPending` (`devops/observability/alerts`, promtool-tested), shown in Grafana's *Wallet services* dashboard. Still open: an Alertmanager to route it, and a manual-review state.
- [ ] Retention for `fake_bank.payments` (kept forever today).

## 8. Storyline tests

- [x] One E2E suite that runs all six cases through the root compose: `tests/Storyline.EndToEndTests`, CI `storyline-e2e.yml`.
- [ ] A k6 scenario for transfers.
- [ ] Check that one trace spans every service in Jaeger.

## 9. Identity and gateway

- [x] Replace the Identity template with [Chabi](https://github.com/rabbicse/chabi) tokens: overlay `identity`, JWT validation in Wallet, Screening and Payout ([identity.md](identity.md)).
- [x] KYC verifies Chabi tokens (`Auth:*`; `kyc:read` on list, search, analytics; `kyc:review` on verify, reject, delete; a customer reaches only their own customer, documents and jobs).
- [x] YARP gateway: routes every API and the realtime WebSocket, prefix stripped; correlation id, per-client rate limits, body limit, CORS, active health checks, OpenTelemetry; JWT check at the edge with `identity` (`microservices/Gateway`).
- [ ] Clients switch to the gateway (today they call KYC and Wallet directly).

## 10. Root compose

- [x] Overlays `wallet`, `screening`, `payout`, `notification` (with the message sandbox) and `web`, all in `up.sh all`; `identity` turns their auth on.
- [x] `screening` brings Kafka Connect + Debezium (`debezium-init`, REST on :18084) and implies `search`; PostgreSQL runs with `wal_level=logical`.
- [x] `devops/README.md`: a port table for every service.
- [x] Add the gateway: overlay `gateway` (:18090) in `all`, with `compose.gateway.identity.yml` and `compose.gateway.observability.yml`.
- [x] Extend the observability overlay to Wallet, Screening, Payout and Notification: `compose.<svc>.observability.yml` (added by the scripts with `observability`); Npgsql, outbox, MailKit and Elasticsearch telemetry; Grafana dashboard *Wallet services*.

## 11. Clients

- [x] Next.js web app: sign up, KYC status, wallet balance, top-up, transfer, withdraw, transaction history, notifications (`web-ci.yml`).
- [x] Flutter app (Android and iOS) with the same flows (`mobile-ci.yml`; iOS built unsigned on `macos-latest`, on manual runs only).
- [ ] Both call the gateway only.
- [x] Live updates over WebSocket for web and mobile, replacing polling: KYC status, balance, transfer and withdrawal status, notifications (`microservices/Realtime`, Go; overlay `realtime`, :18086; the wallet screens re-read on a push and poll less; branch `feature/realtime-push`).
  - A small push service consumes `wallet.events` and `kyc.customers` from Kafka and pushes each signed-in user their own events (by token `sub`, through the gateway); clients reconnect with backoff and fall back to polling.
  - Events stay ids and statuses only: the client re-reads the resource through the API after a push.

## 11b. Analytics service: Go + ClickHouse (branch `feature/analytics-service`)

- [x] Source is the integration events on Kafka (the public contract), not CDC from the service databases; group `analytics`, dead letters `analytics.dlq`, at least once.
- [x] Facts in database `analytics` (`ReplacingMergeTree` per domain, keyed by event id, read with `FINAL`); personal data and partner references are never decoded.
- [x] Daily aggregates in `analytics_daily`, recomputed by refreshable materialized views per business id (a redelivery or a republish under a new id never double counts): volumes, transfer outcomes and time to decision, KYC funnel, payouts (attempts, latency), screenings.
- [x] Least-privilege users `analytics_writer` / `analytics_reader` (`devops/clickhouse/analytics-init.sh`); facts append only.
- [x] Read-only API `/api/analytics/*` with optional Chabi verification (`analytics:read`, granted to `operator`).
- [x] Grafana: ClickHouse plugin and the *Wallet business* dashboard with the observability overlay.
- [x] Unit and Testcontainers tests, `analytics-ci.yml`; verified on 192.168.0.50 with the storyline E2E.
- [ ] Archify diagrams: add Analytics to the system and events diagrams.
- [x] At scale: the refreshable views rewrite only the last `ANALYTICS_RECENT_DAYS` (7) days every 30 s, reading twice that many days of facts, into versioned `daily_*_versions` tables; a full rebuild (daily and on start) covers later outcomes (branch `feature/analytics-incremental`).
- [ ] An Analytics page for operators in the web client.

## 11c. Accounting service: general ledger (branch `feature/accounting-service`)

- [x] Chart of accounts (card clearing, bank settlement, customer wallets with a per-wallet sub-ledger, customer holds, payout clearing); posting rules for every money event of `wallet.events`, `screening.requests`, `payout.requests` and `payout.results`; group `accounting`, dead letters `accounting.dlq`.
- [x] Balanced, append-only journal: a deferred constraint trigger checks debits = credits per entry, triggers refuse UPDATE/DELETE/TRUNCATE; corrections are reversals (`accounting:adjust`).
- [x] Idempotency: inbox by event id plus one entry per `(kind, source id)` with a stable id; any arrival order posts the same ledger.
- [x] Read API `/api/*` (accounts, balances as of, journal entries, trial balance, reconciliation) behind `accounting:read`; unit, API, worker and Testcontainers tests, `accounting-ci.yml`; a storyline check.
- [x] Run the Testcontainers tests and the storyline with `accounting` on 192.168.0.50 (13 integration tests; storyline 9/9 with the trial balance balanced).
- [ ] Contract: an optional `amount` + `currency` on `payout.succeeded.v1` (additive) so a payout settles without waiting for Wallet's event; a card settlement event to clear `card-clearing`.
- [ ] Daily close (lock a period, carry balances forward) and a runtime database role that cannot run DDL or disable the triggers.
- [ ] Archify diagrams: add Accounting to the system and events diagrams.

## 12. Docs and polish

- [x] Root README: the storyline, a status table and the "run everything" command.
- [x] Regenerate the system-design diagrams: the gateway and Realtime are drawn as built (the clients still call KYC
  and Wallet directly), Accounting is in the architecture and both sagas, Realtime in the event backbone.
- [x] Wiki: refresh Roadmap, Architecture-Overview and Events-and-Messaging, and add a page per service (`docs/wiki/*-Service.md`, `API-Gateway.md`; sidebar and Home index).
- [x] Archify diagrams: add Audit.
- [x] Archify diagrams: the system and event diagrams draw the message sandbox and `audit_events_v2`; the system design set is in `docs/system-design/`.
- [x] CLAUDE.md: generalize from "KYC is the only service".

## 13. KYC: full event sourcing on EventStoreDB (next)

Today EventStoreDB is a write-only side log, not event sourcing: `Customer` lives in PostgreSQL/SQL Server through EF
Core, the unit of work stages integration events in the outbox in the same transaction, and only *after* the commit
`UnitOfWork.DispatchAsync` appends the domain events to `customer-{id}` (best effort: a crash or an EventStoreDB outage
in that window loses them from the stream; `LogDispatchFailed`). Nothing reads the stream back (no `ReadStreamAsync`,
no subscription), yet README and the manual say "event sourcing". Goal: the stream becomes the source of truth.

- [ ] ADR `microservices/KYC/docs/adr/0006-event-sourced-customer.md`: the decisions below, the trade-offs, and why the
  Postgres outbox goes (no shared transaction with EventStoreDB).
- [ ] Domain: `Customer` rehydrates from its events (`Apply`/`When` per event, a `Version`); the seven events
  (created, updated, verified, rejected, deleted, document requested/uploaded) carry everything state needs. Domain
  stays dependency-free (`DomainDependencyTests`).
- [ ] Write: an event-sourced `ICustomerRepository` (read stream → rehydrate; append with the expected revision →
  409 on a conflict, as today). Pick the client: `EventStore.Client.Grpc.Streams` 23.3.9 is the legacy line; check
  the maintained KurrentDB .NET client (.NET 10, never 11.x).
- [ ] Publishing: a catch-up subscription (`$ce-customer`) maps domain events to the *same* integration events on
  `kyc.customers` (key, headers, payloads unchanged; `docs/events.md` byte-compatible), with a deterministic
  `event-id` from the stored event id so every consumer's inbox dedupes redeliveries; checkpoint in Postgres;
  at least once. Decide the host (API or Worker) and how it shares the relay's leases.
- [ ] Idempotency keys keep their HTTP semantics (`docs/idempotency.md`): e.g. customer id derived from
  (caller, key) so a repeated create hits `StreamState.NoStream` and replays; payload hash for the 422.
- [ ] One live customer per owner without the relational index `UX_Customer_OwnerId_Live`: a reservation stream
  `customer-owner-{ownerId}` appended with an expected state, released on delete; keep the 409 and the job's
  permanent failure (`OwnerAlreadyHasCustomerException`).
- [ ] Screening results consumer: the aggregate append and the inbox mark can no longer share a transaction;
  rely on deterministic event ids and idempotent-by-state transitions, and say so in the ADR.
- [ ] `ICustomerSnapshotReader` rehydrates from the stream (projections in KYC.Worker unchanged); lists still come from
  Mongo/Elasticsearch, never from the event store.
- [ ] Relational write DB keeps idempotency keys, inbox, checkpoint and the job store; drop the `Customer` /
  `CustomerDocument` tables with migrations for BOTH providers, or keep SQL Server only for those tables. Decide
  whether the `mssql` overlay still makes sense.
- [ ] One-off, idempotent import of existing rows into streams (the server has ~100 customers whose streams may be
  incomplete), run before the switch.
- [ ] Tests: rehydration, concurrency, idempotent create, owner reservation, subscription mapping and ids (unit);
  an in-memory event store for `KycApiFactory`; Testcontainers EventStoreDB tests; `KYC.EndToEndTests` and the
  storyline must pass unchanged (HTTP and Kafka contracts stay the same).
- [ ] Docs: KYC architecture/configuration/testing, root CLAUDE.md write path, README, manual chapters 2–3, the
  system-design diagrams.

## Mehedi.\* package change list (for you)

- [ ] `Mehedi.Core.SharedKernel`: `IReadDbContext` should take `PagedResult` and a `CancellationToken`.
- [ ] Replace Newtonsoft.Json with System.Text.Json wherever it remains.
- [ ] `Mehedi.EventBus.Abstractions`: tag-based trusted publishing, the same as the other repos.
