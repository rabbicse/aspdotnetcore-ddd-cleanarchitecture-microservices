# Development to-do

Working list for the digital wallet showcase. The design is in [wallet/README.md](wallet/README.md). Updated 2026-12-18.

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
- **KYC is event sourced** (branch `feature/kyc-event-sourcing`, ADR 0006): customers live in their EventStoreDB streams; see section 13.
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
- [ ] Tear down the test stack on the test server (project `kyc`) and remove `~/work/kyc` and `~/work/kycfeed`.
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
- [x] Screening: consume `kyc.customer-deleted.v1` and erase the name at once (`ForgetCustomerNameCommand`).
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
- [ ] Retention for `fake_bank.payments` (kept forever today; now in Partners' database).
- [x] Partners (`microservices/Partners`): the fake card gateway and the fake bank moved out of Wallet and Payout into a
  worker reached only through Kafka (`partners.card-charge-*`, `partners.bank-payment-*`, dead letters `partners.dlq`,
  database `partners`, overlay `partners`, `partners-ci.yml`). Top-ups are asynchronous (`202`, `GET /api/top-ups/{id}`);
  Payout's bank attempts are request/result events with an answer timeout. Wallet rejects transfers Screening has not
  answered within `Sagas:TransferTimeout` and alerts on stuck top-ups and withdrawals.

## 8. Storyline tests

- [x] One E2E suite that runs all six cases through the root compose: `tests/Storyline.EndToEndTests`, CI `storyline-e2e.yml`.
- [ ] A k6 scenario for transfers.
- [ ] Check that one trace spans every service in Jaeger.

## 9. Identity and gateway

- [x] Replace the Identity template with [Chabi](https://github.com/rabbicse/chabi) tokens: overlay `identity`, JWT validation in Wallet, Screening and Payout ([identity.md](identity.md)).
- [x] KYC verifies Chabi tokens (`Auth:*`; `kyc:read` on list, search, analytics; `kyc:review` on verify, reject, delete; a customer reaches only their own customer, documents and jobs).
- [x] YARP gateway: routes every API and the realtime WebSocket, prefix stripped; correlation id, per-client rate limits, body limit, CORS, active health checks, OpenTelemetry; JWT check at the edge with `identity` (`microservices/Gateway`).
- [x] Clients switch to the gateway: the web proxy sends KYC and Wallet calls to `{GATEWAY_URL}/kyc|/wallet` (and maps the rewritten `Location` back to `/backend/...`), live updates go to `/realtime/ws`, the mobile app derives every API from `GATEWAY_URL`; the sandbox and Chabi stay direct; overlay `web` depends on `gateway`.
- [x] Redraw the diagrams that showed the clients calling KYC and Wallet directly and the partners in-process (`docs/system-design`, `docs/wallet/diagrams`, `docs/design/04-c4`, `docs/diagrams`, the data ERDs): the gateway hop in every client sequence, Partners as its own service over Kafka, the transfer timeout; a new top-up sequence.

## 10. Root compose

- [x] Overlays `wallet`, `screening`, `payout`, `notification` (with the message sandbox) and `web`, all in `up.sh all`; `identity` turns their auth on.
- [x] `screening` brings Kafka Connect + Debezium (`debezium-init`, REST on :18084) and implies `search`; PostgreSQL runs with `wal_level=logical`.
- [x] `devops/README.md`: a port table for every service.
- [x] Add the gateway: overlay `gateway` (:18090) in `all`, with `compose.gateway.identity.yml` and `compose.gateway.observability.yml`.
- [x] Extend the observability overlay to Wallet, Screening, Payout and Notification: `compose.<svc>.observability.yml` (added by the scripts with `observability`); Npgsql, outbox, MailKit and Elasticsearch telemetry; Grafana dashboard *Wallet services*.

## 11. Clients

- [x] Next.js web app: sign up, KYC status, wallet balance, top-up, transfer, withdraw, transaction history, notifications (`web-ci.yml`).
- [x] Flutter app (Android and iOS) with the same flows (`mobile-ci.yml`; iOS built unsigned on `macos-latest`, on manual runs only).
- [x] Both call the gateway only (the message sandbox and Chabi stay direct).
- [x] Playwright browser E2E of the six core cases through the web client on the compose stack (`clients/web/e2e`, `web-e2e.yml`; skips unless `E2E_WEB_URL` is set).
- [ ] Playwright with `AUTH_MODE=chabi` (sign-up and sign-in through Chabi, the `identity` overlay); the mobile app end to end.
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
- [x] Unit and Testcontainers tests, `analytics-ci.yml`; verified on the test server with the storyline E2E.
- [ ] Archify diagrams: add Analytics to the system and events diagrams.
- [x] At scale: the refreshable views rewrite only the last `ANALYTICS_RECENT_DAYS` (7) days every 30 s, reading twice that many days of facts, into versioned `daily_*_versions` tables; a full rebuild (daily and on start) covers later outcomes (branch `feature/analytics-incremental`).
- [ ] An Analytics page for operators in the web client.

## 11c. Accounting service: general ledger (branch `feature/accounting-service`)

- [x] Chart of accounts (card clearing, bank settlement, customer wallets with a per-wallet sub-ledger, customer holds, payout clearing); posting rules for every money event of `wallet.events`, `screening.requests`, `payout.requests` and `payout.results`; group `accounting`, dead letters `accounting.dlq`.
- [x] Balanced, append-only journal: a deferred constraint trigger checks debits = credits per entry, triggers refuse UPDATE/DELETE/TRUNCATE; corrections are reversals (`accounting:adjust`).
- [x] Idempotency: inbox by event id plus one entry per `(kind, source id)` with a stable id; any arrival order posts the same ledger.
- [x] Read API `/api/*` (accounts, balances as of, journal entries, trial balance, reconciliation) behind `accounting:read`; unit, API, worker and Testcontainers tests, `accounting-ci.yml`; a storyline check.
- [x] Run the Testcontainers tests and the storyline with `accounting` on the test server (13 integration tests; storyline 9/9 with the trial balance balanced).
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

## 13. KYC: full event sourcing on EventStoreDB (branch `feature/kyc-event-sourcing`)

EventStoreDB used to be a write-only side log (customers in PostgreSQL/SQL Server through EF Core, the domain events
appended after the commit, best effort, never read back). Now the stream is the source of truth; the decisions are in
`microservices/KYC/docs/adr/0006-event-sourced-customer.md`.

- [x] ADR 0006: KurrentDB.Client 1.6.1 (not the legacy `EventStore.Client.Grpc.Streams`) against the EventStoreDB
  24.10 server; the publisher in KYC.API with its checkpoint in the write DB; legacy tables renamed and imported,
  `mssql` overlay kept; the screening consumer without a shared transaction. The Postgres outbox stays as the publisher's
  staging table, so the relay and the Kafka contract are untouched.
- [x] Domain: `Customer.Rehydrate`, `Apply`/`Mutate` per event, `Version`, `MarkCommitted`; events carry the full
  state they set (plus internal `CustomerImportedDomainEvent`). Domain stays dependency-free.
- [x] Write: `EventSourcedCustomerRepository` / `EventSourcedUnitOfWork` (expected revision; a conflict is
  `ConcurrencyConflictException`, `409`).
- [x] Publishing: `CustomerEventPublisher`, a catch-up subscription to `$all` with the server-side prefix filter
  `customer-` (no `$ce-customer` projection needed), stages the same integration events with the stored event id as
  outbox id and `event-id`, in one transaction with its checkpoint; one replica by lease. Verified on the server:
  headers, key and payload of `kyc.customers` unchanged, nothing republished after the switch.
- [x] Idempotency keys: records in the first event's metadata, `idempotency_keys` as a repaired index; a keyed
  registration derives the customer id from the key; replay, `422`, in-flight `409` unchanged.
- [x] One live customer per owner: reservation stream `customerowner-{ownerId}` (not `customer-owner-`, which would
  fall under the publisher's `customer-` prefix), released on delete, with a grace period for a reservation whose
  customer stream never appeared; `409` and the job's permanent failure kept.
- [x] Screening results consumer: append first, then the inbox mark; redeliveries absorbed by idempotent-by-state
  transitions; conflicts retried.
- [x] `ICustomerSnapshotReader` rehydrates from the stream; lists stay on Mongo/Elasticsearch.
- [x] Relational write DB: idempotency index, checkpoint, outbox, inbox (and the job store); migration
  `EventSourcedCustomers` for BOTH providers renames `Customer`/`CustomerDocument` to `legacy_*`. The `mssql` overlay
  still makes sense for that relational part.
- [x] One-off, idempotent import (`LegacyCustomerImport`, `EventSourcing:ImportLegacyCustomers`, on in `Docker`).
  Rehearsed on the server with a throwaway stack: rows written by the old version, then the new images on the same
  data; streams already complete were left alone.
- [x] Tests: rehydration, concurrency, idempotent create, owner reservation, publisher lease/checkpoint/ids, serializer,
  import (unit, in-memory event store); `KycApiFactory` on the real write side over the in-memory store; Testcontainers
  EventStoreDB tests for both providers (full integration suite 121/121 on the server); `KYC.EndToEndTests` 8/8
  against the switched stack.
- [ ] Storyline E2E (`tests/Storyline.EndToEndTests`) on the full wallet stack: not run yet for this branch.
- [x] Docs: KYC architecture/configuration/testing/api/review findings, KYC README, EventStore project README, root
  CLAUDE.md and README, `docs/idempotency.md`, manual chapters 2, 3, 7 and 13.
- [x] The system-design diagrams (`docs/system-design`, `docs/diagrams`) show the event-sourced write path.
- [ ] The manual PDF (`docs/manual/digital-wallet-manual.pdf`) needs rebuilding for the changed chapters.
- [ ] Later: a migration that drops `legacy_customers` / `legacy_customer_documents` once every deployment has run
  the import (both providers).
- [x] Deploy to the server (`~/work/kyc`): the import runs at the API's start; the worker needs
  `ConnectionStrings__EventStoreDbConnection` (in `devops/compose/compose.yml` now).

## 14. End-to-end flow review (2026-12-18)

A walk through the whole journey (sign-up → sign-in → KYC → wallet → every case → operator) on both clients, and
of the saga design.

**Sagas.** The design holds: no central orchestrator. Onboarding (cases 1–2) is choreography; money (cases 3–6) is
orchestrated by its owner, Wallet, whose `Transfer` / `Withdrawal` aggregates are the saga state (timeouts,
compensation), talking to the others over Kafka only.

- [x] Onboarding has no stuck-process alert (money sagas do): a customer Pending for longer than screening should take,
  or verified without a wallet, goes unnoticed. Add gauges and alerts (`CustomersStuckPending`,
  `VerifiedCustomersWithoutWallet`). Done: kyc-worker's `kyc.customers.pending.*` gauges from the MongoDB read model
  (`kyc.rules.yml`); the wallet gap is computed by analytics-api from the event facts, since Wallet opens the wallet
  in the same transaction that records the verified customer and cannot see a verification that never reached it
  (`analytics.rules.yml`, Analytics README *Onboarding check*); promtool tests for both.

**Identity (Chabi supports more than we switch on).** Chabi has TOTP MFA with recovery codes, security keys as a second
factor, passwordless passkeys (`CHABI_PASSKEYS`), password reset and email verification; the compose stack sets none of
it (`CHABI_MFA_KEY` unset, `CHABI_MAILER=log`, wallet-app has no `webauthn_*`, `redirect_uris` or `track_devices`, and
`identity-init` never updates an existing app). Since switched on for the stack and the web client (ticked below).

- [x] Compose and `identity-init`: `CHABI_MFA_KEY`, `CHABI_PASSKEYS=true`, password-reset and email-verification URLs,
  Chabi's mail to the message sandbox over SMTP; patch wallet-app on every run (`webauthn_rp_id`, `webauthn_origins`,
  `track_devices`), tenant `mfa_remember_days`. (Settings table: [identity.md](identity.md#what-the-stack-switches-on).)
- [x] Web: MFA challenge at sign-in (TOTP or recovery code, security key), a Security page (enrol TOTP with a QR code,
  recovery codes, security keys, passkeys, change password, sessions), passkey sign-in, forgot / reset password, email
  verification.
- [x] Web: route protection on the server (`proxy.ts`, Next.js 16's name for `middleware.ts`) with `returnTo`; a refused refresh mid-use sends the user to
  sign-in; sign-out clears the per-user `localStorage`; the operator link and page only for operators.
- [x] Mobile: MFA challenge at sign-in, TOTP enrolment with recovery codes, forgot password, change password; a
  biometric app lock (`local_auth`); secure-storage options (Android: the package's default Keystore ciphers, since
  `encryptedSharedPreferences` is deprecated in flutter_secure_storage 10+, and no Auto Backup; iOS first-unlock
  this-device keychain). Branch `feature/mobile-auth-mfa`; see `clients/mobile/README.md`.
- [x] Mobile: known devices (wallet-app's `track_devices`): the first sign-in's `device.token` kept in secure storage
  across sign-out and sent as `device_token` on login and the MFA step (no new device and new-device email at every
  sign-in), replaced when Chabi issues a new one; "Remember this device" at the MFA step (`remember_device`). Branch
  `feature/mobile-device-token`.
- [ ] Mobile passkeys: wait for Chabi (its docs disclaim native passkey sign-in); needs `assetlinks.json` and
  `apple-app-site-association` on a real domain. Documented under "Known limits" in `clients/mobile/README.md`.
- [x] Playwright and Flutter tests for the new auth screens (Chabi mode: sign-up, sign-in with TOTP, sign-out). Web:
  `clients/web/e2e/auth.spec.ts` (`E2E_AUTH_MODE=chabi`; TOTP, recovery code, reset and verification emails,
  passkeys and a security key on the virtual authenticator). Flutter: faked HTTP and biometrics (MFA step,
  forgot/reset, Security screen, app lock).

**Sign-in style.** Both clients use Chabi's direct login, not authorization code + PKCE. With Chabi API-only (no hosted
login page) the password is typed into our own UI either way, so PKCE adds no protection here; revisit when Chabi gains
a hosted login UI.

**Journey gaps found (not fixed yet):**

- [x] Transfer and withdrawal history API: `GET /api/wallets/{walletId}/transfers` (sent and received) and
  `.../withdrawals`, newest first, `limit` / `offset`, owner or `wallet:read` (microservices/Wallet/docs/api.md).
- [x] Transfer and withdrawal history comes from the browser's `localStorage` (web) or is missing (mobile): use the
  lists above in both clients. Mobile done (History on the wallet tab: Activity / Transfers / Withdrawals, branch
  `feature/mobile-journey-gaps`). Web done (branch `feature/web-history`): Transfers (sent and received) and
  Withdrawals on the wallet screen from the server, "Load more" by `offset`, in-progress items followed until final,
  re-read on live pushes; `wallet-web:operations:*` is gone (sign-out still clears old keys).
- [ ] Ledger: paging and filters (both clients show the last 50). Paging done in both clients ("Load more" raises
  `limit` by 50 up to 500, since the ledger has no `offset`); filters open.
- [ ] A rejected customer cannot reapply or correct details; no KYC detail editing in either client (the API allows it).
- [ ] Operator console covers KYC verify/reject only: no document viewing, search, screening, sanctions, payouts,
  accounting or analytics pages; mobile has none (fine: operators use the web).
- [ ] The message sandbox is read without a token by customer id (dev tool, but anyone can read any inbox): an
  in-app notifications API would replace it.
- [x] Mobile: past transfers/withdrawals list, follow a top-up after its 30 s wait, the ৳50,000 limit shown, a
  confirmation step before sending. Done: History with paging, status chips and sent/received; pending top-up ids
  kept per wallet on the device until final, shown as *Processing* and re-read or followed; limit and confirmation
  on Send, confirmation on Withdraw (`clients/mobile/README.md`).
- [x] Showcase: screenshots of the web and mobile flows in the README ([docs/screenshots](screenshots/README.md): web from Playwright, `clients/web/e2e/showcase.spec.ts`; mobile from the Flutter web build at phone size).

## Mehedi.\* package change list (for you)

- [ ] `Mehedi.Core.SharedKernel`: `IReadDbContext` should take `PagedResult` and a `CancellationToken`.
- [ ] Replace Newtonsoft.Json with System.Text.Json wherever it remains.
- [ ] `Mehedi.EventBus.Abstractions`: tag-based trusted publishing, the same as the other repos.

## Chabi change list (for you)

Found in the 2026-12-18 review; this repo works around each by configuration or documents it.

- [ ] Require MFA per tenant, app or role (operators at least); today each user opts in.
- [ ] `amr` / `acr` claims in the access token, and step-up, so APIs can demand MFA for money movement or operator
  actions.
- [ ] Turn self sign-up off per app, and a default role for self-registered users.
- [ ] Native passkey sign-in (Android Credential Manager, iOS AuthenticationServices, Flutter) tested on devices.
- [ ] Passkey-first sign-up (an account with no password).
- [ ] Email or SMS one-time codes as a second factor.
- [ ] RFC 7009 token revocation and OIDC RP-initiated logout; a hosted login UI (would make code + PKCE worthwhile).
