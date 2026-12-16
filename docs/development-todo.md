# Development to-do

Working list for the digital wallet showcase. The design is in [wallet/README.md](wallet/README.md). Updated 2026-12-16.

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
- **Wallet, Notification, Screening and Payout are skeletons:** layout, health endpoints, tests and CI, plus EF Core on PostgreSQL, the outbox, the inbox and Kafka consumers with placeholder handlers; no business logic.
- **Shared infrastructure is ready:** one Postgres database per service, Kafka topics created up front, MinIO for documents.
- **Not built yet:** the services' business logic, the gateway, the root compose and both clients.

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
- [x] KYC finding #1 (auth): verify Chabi tokens in KYC (see [identity.md](identity.md)). Follow-up: limit a customer's token to their own record (`sub`).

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
  - It consumes every domain topic (`AUDIT_KAFKA_TOPICS`, `kyc.customers` today).
- [x] Domain `audit.Entry` (standard library only). Use cases: `Recorder` and `Queries` (cursor paging).
- [x] ClickHouse store:
  - `ReplacingMergeTree` plus `FINAL`, so the table itself is idempotent by event id.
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
  - Add the wallet topics as those services land.

## 4. Wallet: cases 1 and 3

- [ ] Domain:
  - `Wallet` with `Money` (BDT, minor units), `Hold` and `LedgerEntry`.
  - Methods: `Credit`, `PlaceHold`, `CaptureHold`, `ReleaseHold`.
  - Invariant: available balance ≥ 0.
- [ ] Consume `kyc.customer-verified.v1` → keep a local verified-customer row → open the wallet → `wallet.opened.v1`.
- [ ] `POST /api/wallets/{id}/top-ups` with an `Idempotency-Key` table, plus a fake card gateway.
- [ ] Optimistic concurrency on `wallets.version`.
- [ ] Outbox publishes to `wallet.events`.
- [ ] Unit, integration and E2E tests: verify a customer through KYC's manual endpoint, the wallet opens, top up, and a replayed key changes nothing.

## 5. Notification

- [ ] Consume `wallet.events` and `kyc.customer-rejected.v1`.
- [ ] Inbox, send through SMTP to Mailpit, retry with backoff, and dead-letter to `notification.dlq`.
- [ ] Templates: welcome, rejected, topped-up, transfer completed/rejected, withdrawal completed/failed.
- [ ] Tests, including a forced SMTP failure that ends in the DLQ.

## 6. Screening, plus the transfer saga (cases 2, 4, 5)

- [ ] Screening:
  - Seeded fake sanctions list and a name matcher.
  - Consumes `kyc.customer-created/updated.v1`.
  - Publishes `screening.customer-cleared/flagged.v1` (reason code only).
- [ ] KYC: a new consumer for `screening.results` that calls `Verify`/`Reject`. Keep the manual endpoints.
- [ ] Screening: transfer rules (amount over 50,000, or the recipient was flagged).
  - Consumes `screening.requests`.
  - Publishes `screening.transfer-cleared/flagged.v1`.
- [ ] Wallet: the `Transfer` aggregate as the saga state.
  - `POST /api/transfers` places a hold and answers `202`.
  - Cleared: post both wallets and the ledger in one transaction.
  - Flagged: release the hold.
  - `GET /api/transfers/{id}`.
- [ ] E2E for cases 2, 4 and 5, plus a ledger-sums-to-zero check.

## 7. Payout, plus the withdrawal saga (case 6)

- [ ] Payout:
  - A `Payout` keyed by withdrawal id (a duplicate is ignored).
  - A fake bank that fails or times out about 1 in 5 calls.
  - Up to 3 attempts with exponential backoff.
  - Publishes `payout.succeeded/failed.v1`.
- [ ] Wallet: the `Withdrawal` saga. `POST /api/withdrawals` places a hold; then capture, or release as compensation. `GET /api/withdrawals/{id}`.
- [ ] Background retries use the Postgres job store pattern from KYC, never Hangfire.
- [ ] E2E: one success, plus a forced failure that releases the hold.

## 8. Storyline tests

- [ ] One E2E suite that runs all six cases through the root compose.
- [ ] A k6 scenario for transfers.
- [ ] Check that one trace spans every service in Jaeger.

## 9. Identity and gateway

- [x] Replace the Identity template with [Chabi](https://github.com/rabbicse/chabi) tokens: overlay `identity`, JWT validation in Wallet, Screening and Payout ([identity.md](identity.md)).
- [x] KYC verifies Chabi tokens (`Auth:*`; `kyc:read` on list, search, analytics, jobs, document downloads; `kyc:review` on verify, reject, delete).
- [ ] YARP gateway: route KYC and Wallet, check JWTs.
- [ ] Clients switch to the gateway.

## 10. Root compose

- [ ] A `devops/compose` profile that builds and runs every service, its worker, the gateway, Mailpit and the web client, with one command.
- [ ] `devops/README.md`: a port table for every service.

## 11. Clients

- [ ] Next.js web app: sign up, KYC status, wallet balance, top-up, transfer, withdraw, transaction history.
- [ ] Flutter app (Android and iOS) with the same flows.
- [ ] Both call the gateway only.

## 12. Docs and polish

- [ ] Root README: the storyline, a status table and the "run everything" command.
- [ ] Wiki: refresh Roadmap, Architecture-Overview and Events-and-Messaging, and add a page per service.
- [x] Archify diagrams: add Audit.
- [ ] Archify diagrams: update the system and event diagrams as services land.
- [ ] CLAUDE.md: generalize from "KYC is the only service".

## Mehedi.\* package change list (for you)

- [ ] `Mehedi.Core.SharedKernel`: `IReadDbContext` should take `PagedResult` and a `CancellationToken`.
- [ ] Replace Newtonsoft.Json with System.Text.Json wherever it remains.
- [ ] `Mehedi.EventBus.Abstractions`: tag-based trusted publishing, the same as the other repos.
