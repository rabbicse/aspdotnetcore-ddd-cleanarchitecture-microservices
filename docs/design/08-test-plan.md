# 8. Test plan

This chapter describes how the Digital Wallet System is tested: the strategy, the levels per service, environments and
test data, entry and exit criteria, how to run each suite, which CI workflow runs it, a traceability matrix from the six
core use cases and the main non-functional areas to concrete tests, and the known gaps. Every project, class and
command named here exists in the repository.

## 8.1 Strategy

- **Most checks are fast and need no Docker.** Domain and application rules, the HTTP pipeline, workers and consumers
  are tested in memory with fakes, SQLite and `TimeProvider` (`FixedTimeProvider`), so a full .NET suite runs in
  seconds to minutes.
- **Real infrastructure where behaviour depends on it.** Transactions, concurrency tokens, `SKIP LOCKED`, triggers, the
  outbox/inbox, Kafka dead letters, Elasticsearch matching, ClickHouse schemas and EventStoreDB revisions are tested
  against real engines with Testcontainers.
- **Black-box end to end on the compose stack.** KYC's own E2E, Audit's E2E and the cross-service Storyline E2E (the six
  core cases) speak HTTP to running containers; they skip themselves when no stack URL is set.
- **Performance is measured, not assumed.** A k6 script with thresholds gates the KYC smoke run in CI.
- **Each service is tested on its own**, in its own workflow, triggered by changes to its folder.

```mermaid
flowchart TB
  K6["k6 smoke / load / stress / spike (KYC)"]
  E2E["End to end on compose: KYC.EndToEndTests, Audit e2e, Storyline.EndToEndTests"]
  INT["Infrastructure integration: Testcontainers (.NET), go test -tags integration"]
  API["API / host / worker tests in memory: WebApplicationFactory + SQLite + fakes; Gateway on Kestrel"]
  UNIT["Unit: Domain, Application, Infrastructure logic; Go unit; web vitest; Flutter test"]
  K6 --- E2E --- INT --- API --- UNIT
```

Rules all .NET suites follow: xUnit and NSubstitute; Docker-dependent classes are tagged
`[Trait("Category", "Integration")]` or `[Trait("Category", "E2E")]` so the fast filter
`Category!=Integration&Category!=E2E` excludes them; every Domain project has a `DomainDependencyTests`; code takes
`TimeProvider`.

## 8.2 Test levels per service

### .NET services

| Service | Unit (no Docker) | API / host / worker (in memory) | Integration (Testcontainers) |
|---|---|---|---|
| KYC | `KYC.Domain.UnitTests` (aggregate, value objects, rehydration), `KYC.Application.UnitTests` (handlers, validators, ownership, screening results, projections), `KYC.Infrastructure.UnitTests` (event-sourced write side on in-memory store and SQLite, publisher, serializer, projections, migrations up to date for both providers in `WriteModelTests`) | `KYC.API.Tests` with `KycApiFactory` (in-memory event store, fake broker, `InMemoryJobs`, `FakeDocumentStorage`): `CustomersApiTests`, `AuthTests`, `OwnershipTests`, `IdempotencyApiTests`, `AnalyticsApiTests`, `HttpCurrentCallerTests` | `KYC.Infrastructure.IntegrationTests`: EventStoreDB, PostgreSQL and SQL Server (`WriteSideTests`, `ScreeningResultsTests`), job store (`PostgresJobQueueTests`), MongoDB, DistCache and Redis (`CacheTests`), Elasticsearch, ClickHouse, MinIO (`S3DocumentStorageTests`) |
| Wallet | `Wallet.Domain.UnitTests` (`TopUpTests`, `TransferTests`, ...), `Wallet.Application.UnitTests` (`TopUpHandlerTests`, `TransferTimeoutHandlerTests`, ...), `Wallet.Infrastructure.UnitTests` (`ConcurrencyTests`, `IdempotencyStoreTests`, `SagaStoreTests`, `UnitOfWorkTests`) | `Wallet.API.Tests` (`WalletAPIFactory`, SQLite): `WalletApiTests`, `AuthTests`, `OwnershipApiTests`, `IdempotencyApiTests`; `Wallet.Worker.Tests` (`WalletWorkerFactory`): `ConsumerTests` | `Wallet.Infrastructure.IntegrationTests/WriteStoreTests` (PostgreSQL) |
| Screening | `Screening.Domain.UnitTests` (`SanctionsMatchRuleTests`, `ScreenedNameTests`, `NameRetentionPolicyTests`), `Screening.Application.UnitTests`, `Screening.Infrastructure.UnitTests` (`CdcIndexerTests`, `ScreenedNamePurgeTests`) | `Screening.API.Tests` (`ScreeningAPIFactory`): `ScreeningsApiTests`, `SanctionsApiTests`, `AuthTests`; `Screening.Worker.Tests`: `ScreeningFlowTests`, `SanctionsIndexWaitTests` | `Screening.Infrastructure.IntegrationTests` (PostgreSQL, Elasticsearch): `ScreeningPersistenceTests`, `PublicationTests`, `ElasticsearchSearchTests`, `ScreenedNamePurgeTests` |
| Payout | `Payout.Domain.UnitTests` (`PayoutTests`, `PayoutRetryPolicyTests`), `Payout.Infrastructure.UnitTests` (`PayoutProcessorTests` with scripted bank answers, `PayoutIdempotencyTests`, `PendingPayoutMonitorTests`) | `Payout.API.Tests` (`PayoutAPIFactory`): `PayoutsApiTests`, `AuthTests`; `Payout.Worker.Tests`: `PayoutRequestedConsumerTests` | `Payout.Infrastructure.IntegrationTests` (PostgreSQL): `PayoutClaimStoreTests`, `PayoutIdempotencyTests`, `PayoutOutboxTests`, `PendingPayoutStatisticsTests` |
| Partners | `Partners.Domain.UnitTests` (`CardChargeTests`, `BankPaymentTests`, `FakeBankRulesTests`), `Partners.Infrastructure.UnitTests` (`CardGatewayTests`, `FakeBankTests`, `MapperTests`, `WriteModelTests`) | `Partners.Worker.Tests` (`PartnersWorkerFactory`): `ConsumerTests`, `HostTests` | `Partners.Infrastructure.IntegrationTests` (PostgreSQL): `PartnersPostgresTests` |
| Notification | `Notification.Domain.UnitTests`, `Notification.Application.UnitTests` (`NotificationFanOutTests`, `NotificationTemplatesTests`), `Notification.Infrastructure.UnitTests` (`EmailTests`) | `Notification.Worker.Tests` (`NotificationWorkerFactory`): `NotificationFlowTests` | `Notification.Infrastructure.IntegrationTests` (PostgreSQL, Kafka): `NotificationPipelineTests`, `DeadLetterTests`, `MessageSandboxTests` |
| Accounting | `Accounting.Domain.UnitTests` (`JournalEntryTests`, `SettlementTests`), `Accounting.Application.UnitTests` (`PostingTests`, `ReportTests`), `Accounting.Infrastructure.UnitTests` (`LedgerStoreTests`) | `Accounting.API.Tests` (`AccountingAPIFactory`): `LedgerApiTests`, `AuthTests`; `Accounting.Worker.Tests`: `ConsumerTests` | `Accounting.Infrastructure.IntegrationTests` (PostgreSQL): `LedgerGuardTests`, `IdempotencyTests` |
| Gateway | `Gateway.API.Tests/UnitTests` | `Gateway.API.Tests` runs the gateway on Kestrel in front of fake services (`GatewayFixture`): `ProxyTests`, `AuthTests`, `RateLimitTests` | — |

The API and worker factories run in the `Testing` environment: the outbox relay and the Kafka consumer are off
(`Messaging:Consumer:Enabled=false`), PostgreSQL is replaced by SQLite, and messages are handed to consumers directly.

### Go services and tools

| Component | Unit (`go test ./...`) | Integration (`-tags integration`, Testcontainers) | E2E |
|---|---|---|---|
| Audit | `internal/api/handlers_test.go`, `internal/application/application_test.go`, `internal/domain/audit/entry_test.go`, `internal/infrastructure/kafka/consumer_test.go` | `internal/infrastructure/clickhouse/store_integration_test.go`, `internal/infrastructure/kafka/consumer_integration_test.go` | `test/e2e/audit_e2e_test.go` (`-tags e2e`, run by `kyc-ci.yml`) |
| Analytics | `internal/api/api_test.go` (incl. `TestAuth`), `internal/application/ingest_test.go`, `queries_test.go`, `internal/infrastructure/clickhouse/schema_test.go`, `internal/infrastructure/kafka/consumer_test.go` | `clickhouse/migrate_integration_test.go`, `store_integration_test.go`, `window_integration_test.go`, `kafka/consumer_integration_test.go` | — |
| Realtime | `internal/auth/auth_test.go`, `internal/config/config_test.go`, `internal/kafka/kafka_test.go`, `internal/push/hub_test.go`, `route_test.go`, `internal/ws/handler_test.go` | `internal/kafka/kafka_integration_test.go` | — |
| Message sandbox (`tools/message-sandbox`) | HTTP API, SMTP server and MIME, memory store, app, config, domain, platform | `internal/adapters/store/postgres/postgres_integration_test.go`, `internal/sandbox/sandbox_integration_test.go` | — |

### Clients

| Client | Checks | Tests |
|---|---|---|
| Web (`clients/web`) | `npm run lint` (ESLint, zero warnings), `npm run typecheck` (`next typegen && tsc --noEmit`), `npm test` (Vitest), `npm run build` | `lib/api/{http,kyc,sandbox,wallet}.test.ts`, `lib/idempotency.test.ts`, `lib/money.test.ts`, `lib/realtime.test.ts`, `lib/server/{server,session}.test.ts` |
| Mobile (`clients/mobile`) | `dart format --set-exit-if-changed`, `flutter analyze`, `flutter test` (no backend), `flutter build apk --debug`, `flutter build ios --debug --no-codesign` | `test/core/{api_client,idempotency_keys,money}_test.dart`, `test/features/{auth_repository,kyc_api,messages_api,realtime_client,wallet_api}_test.dart`, `test/widgets/{money_screens,onboarding_flow}_test.dart` |

### End to end

| Suite | Scope | Skips unless |
|---|---|---|
| `microservices/KYC/tests/KYC.EndToEndTests` (`CustomerLifecycleTests`) | KYC through the running containers: readiness, register and read back from the read model, list, background registration, validation problems, `404` | `KYC_E2E_BASE_URL` is set |
| `microservices/Audit/test/e2e` | A registered and verified customer appears in the audit trail; API input validation | Run with `-tags e2e` against the stack |
| `tests/Storyline.EndToEndTests` (`StorylineTests`) | The six core cases across KYC, Screening, Wallet, Payout, Notification and Accounting, with the message sandbox as the inbox | Any `STORYLINE_*_URL` is set |
| `clients/web/e2e` (Playwright, Chromium) | The six core cases driven through the web client's pages (web app → gateway → services), two customers in two browser contexts; a smoke spec (every page without console errors, the Realtime WebSocket connects) | `E2E_WEB_URL` is set |

Storyline polls with timeouts (onboarding 120 s, transfers 60 s, withdrawals 180 s, emails 90 s), never fixed sleeps,
asserts balance changes rather than absolute balances, and passes on a stack that already holds data. The web
Playwright suite uses the same budgets (payouts 240 s) with `expect(...).toPass()`, registers new customers with names
unique to the run, and keeps a trace, screenshot and video of every failed test.

### Performance (k6)

`microservices/KYC/tests/load/k6/customers.js`: register a customer, poll until the read model has it, read it three
times, list a page on about 10% of iterations.

| Scenario | Shape |
|---|---|
| `smoke` (default) | 1 VU for 30 s |
| `load` | Ramp to 20 VUs over 1 min, hold 3 min, ramp down 30 s |
| `stress` | Ramp 50 → 100 → 200 VUs over 5 min, then down |
| `spike` | 10 VUs, jump to 150 for 1 min, back to 10 |

Thresholds (k6 exits non-zero when one is broken):

| Metric | Threshold |
|---|---|
| `http_req_failed` | rate < 1% |
| `http_req_duration{name:create}` | p95 < 800 ms |
| `http_req_duration{name:get_by_id}` | p95 < 300 ms |
| `http_req_duration{name:list}` | p95 < 500 ms |
| `projection_lag_ms` (write to readable) | p95 < 5,000 ms |
| `checks` | rate > 99% |

Only KYC has a load script. Numbers from a laptop or a CI runner are relative.

## 8.3 Environments and test data

| Environment | Used by | Characteristics |
|---|---|---|
| In-process `Testing` | API, host and worker tests | Auth off unless a test turns it on with a test RSA key (`AuthTests`); relay and consumer off; SQLite or in-memory stores; fake broker, job store and document storage (the card gateway and the bank are the Partners service, tested on its own) |
| Testcontainers | Integration tests (.NET and Go) | Fresh containers per fixture: PostgreSQL, SQL Server, EventStoreDB, MongoDB, DistCache, Redis, Elasticsearch, ClickHouse, Kafka, MinIO. KYC images overridable with `KYC_TEST_POSTGRES_IMAGE`, `KYC_TEST_MSSQL_IMAGE` |
| Compose stack (`devops/compose`) | KYC E2E, Audit E2E, Storyline E2E, k6, manual testing | `devops/.env` copied from `devops/.env.example`; auth off (`Docker` environment); **run without the `identity` overlay**, or every API answers `401` |
| Compose stack with `identity` | Manual security testing | Chabi on `:18080`; tokens from `POST /api/v1/auth/login`; operator role assigned with the root key (`docs/identity.md`) |

Test data:

- Unit and API tests build their own data; no shared fixtures across classes.
- Screening's demo sanctions list (`sanctions_entries` seed) contains `Ivan Sanctioned`, used by case 2.
- The fake bank's outcome (Partners) is driven by the beneficiary prefix: `OK-` pays, `FAIL-` declines, `FLAKY-` fails then pays;
  anything else uses `FailureRate`.
- Transfers above 50,000 BDT are flagged by Screening (case 5).
- Storyline uses names unique to the run; emails go to `customer-{customerId}@wallet.example` in the message sandbox.
- No production or real personal data is used anywhere.

## 8.4 Entry and exit criteria

| Level | Entry | Exit |
|---|---|---|
| Unit and in-memory | Code builds in Release with warnings visible | All tests pass; for a model change, `WriteModelTests` confirms migrations exist for every provider |
| Integration | Docker available; unit level green | All `Category=Integration` tests (or `-tags integration`) pass |
| E2E and Storyline | Images build; stack starts with `--wait` and all health checks pass | All tests pass; on failure, container state and logs are collected |
| k6 smoke | E2E green on the same stack | Every threshold met |
| Clients | `npm ci` / `flutter pub get` succeed | Lint, type check or analyze, tests and build pass |
| Release of a change | The service's workflow is green; Storyline green for changes under `microservices/**`, `devops/**` or the message sandbox (on `master`) | No open failing test; known flaky tests (8.8) re-run before being treated as failures |

## 8.5 How to run

KYC (from `microservices/KYC`):

```bash
dotnet test KYC.slnx --filter "Category!=Integration&Category!=E2E"   # unit + in-memory API, no Docker
dotnet test tests/KYC.Infrastructure.IntegrationTests                  # Testcontainers
dotnet test tests/KYC.Domain.UnitTests --filter "FullyQualifiedName~CustomerTests"
cp ../../devops/.env.example ../../devops/.env && ../../devops/scripts/up.sh all
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6          # smoke
K6_SCENARIO=load ../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # load|stress|spike
../../devops/scripts/up.sh all down --volumes
```

Other .NET services (from `microservices/<S>`, `<S>` = Wallet, Screening, Payout, Notification, Accounting, Gateway):

```bash
dotnet test <S>.slnx --filter "Category!=Integration&Category!=E2E"
dotnet test tests/<S>.Infrastructure.IntegrationTests --filter "Category=Integration"   # not Gateway
dotnet test Gateway.slnx                                                                  # Gateway: no Docker
```

Go services (from `microservices/Audit`, `microservices/Analytics`, `microservices/Realtime`):

```bash
go test -race -count=1 ./...
go test -count=1 -tags integration ./internal/...
# Audit E2E against the stack (with the audit overlay):
KYC_E2E_BASE_URL=http://localhost:8080 AUDIT_E2E_BASE_URL=http://localhost:8090 go test -count=1 -tags e2e -v ./test/e2e
```

Message sandbox (from `tools/message-sandbox`): `go test -race -count=1 ./...` and
`go test -count=1 -tags integration ./...`.

Storyline (from the repository root):

```bash
devops/scripts/up.sh postgres search wallet screening payout notification accounting
STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests
devops/scripts/up.sh postgres search wallet screening payout notification accounting -- down --volumes
```

Web browser E2E (from `clients/web`, against a stack with `web realtime gateway`, e.g. `up.sh all`):

```bash
npx playwright install chromium
E2E_WEB_URL=http://localhost:13080 npm run test:e2e
npx playwright show-report        # after a failure; npx playwright show-trace test-results/<test>/trace.zip
```

Clients: `npm run lint && npm run typecheck && npm test && npm run build` in `clients/web`;
`flutter analyze && flutter test` in `clients/mobile`.

## 8.6 CI mapping

All workflows are in `.github/workflows` and run on `workflow_dispatch`; all but `storyline-e2e.yml` and `web-e2e.yml` also run on
pushes and pull requests that touch their paths.

| Workflow | Runs |
|---|---|
| `kyc-ci.yml` | Job 1: Release build; fast tests (`Category!=Integration&Category!=E2E`, coverage); `KYC.Infrastructure.IntegrationTests`. Job 2: compose stack (`postgres search analytics audit loadtest`), `KYC.EndToEndTests`, Audit `-tags e2e`, k6 smoke; logs uploaded |
| `wallet-ci.yml`, `screening-ci.yml`, `payout-ci.yml`, `notification-ci.yml`, `accounting-ci.yml` | Release build; fast tests (`Category!=Integration&Category!=E2E`); `<S>.Infrastructure.IntegrationTests` (with `--filter "Category=Integration"` in Wallet, Screening and Notification); Docker images |
| `gateway-ci.yml` | Release build; `Gateway.slnx` tests; image; smoke test of the running image |
| `audit-ci.yml`, `analytics-ci.yml`, `realtime-ci.yml` | `gofmt`, `go vet -tags integration` (Audit also `e2e`), `go test -race ./...`, `go test -tags integration ./internal/...`, images |
| `message-sandbox-ci.yml` | `gofmt`, `go vet`, unit tests, `-tags integration ./...`, image |
| `web-ci.yml` | `npm ci`, lint, type check, Vitest, `next build`, image |
| `mobile-ci.yml` | `dart format`, `flutter analyze`, `flutter test`, debug APK; iOS debug build only on manual dispatch |
| `storyline-e2e.yml` | Push to `master` touching `microservices/**`, `tools/message-sandbox/**`, `devops/**` or the project, or manual: compose stack `postgres search wallet screening payout notification accounting`, `Storyline.EndToEndTests`; `compose ps` and logs uploaded |
| `web-e2e.yml` | Push to `master` touching `clients/web/**`, `microservices/**`, `tools/message-sandbox/**` or `devops/**`, or manual: the storyline stack plus `web realtime gateway`, Chromium, `npm run test:e2e`; on failure the Playwright report, traces and compose logs uploaded |

Failed .NET tests are reported as annotations by `.github/scripts/report-failures.py`.

## 8.7 Requirements traceability

The requirements document ([01-requirements.md](01-requirements.md)) defines the `FR-*` and `NFR-*` ids. This matrix is
organised by the six core use cases of [`docs/wallet/README.md`](../wallet/README.md) and the main non-functional areas,
so each requirement id maps to the row of its use case or area.

### Core use cases

| Use case | Unit / application | API, worker, integration | End to end |
|---|---|---|---|
| UC-1 Onboarding, cleared (register → screened → verified → wallet opened → welcome) | `KYC.Domain.UnitTests/CustomerTests`; `KYC.Application.UnitTests/CreateCustomerCommandHandlerTests`, `ScreeningResultHandlerTests` (`Cleared_verifies_a_pending_customer_...`), `CustomerIntegrationEventMapperTests`; `Screening.Application.UnitTests/ScreenCustomerCommandHandlerTests`; `Wallet.Application.UnitTests/WithdrawalAndWalletHandlerTests` (`A_verified_customer_is_recorded_and_gets_an_empty_wallet`) | `KYC.API.Tests/CustomersApiTests`; `KYC.Infrastructure.IntegrationTests/ScreeningResultsTests`; `Screening.Worker.Tests/ScreeningFlowTests` (`A_new_customer_with_a_clean_name_is_cleared`); `Wallet.Worker.Tests/ConsumerTests` (`Customer_verified_opens_a_wallet_and_publishes_wallet_opened`); `Notification.Worker.Tests/NotificationFlowTests` (`Wallet_opened_sends_welcome_...`) | `StorylineTests.Onboarding_cleared_verifies_the_customers_and_opens_their_wallets`; `KYC.EndToEndTests/CustomerLifecycleTests`; web `e2e/onboarding.spec.ts` |
| UC-2 Onboarding, flagged (sanctions match → rejected → notification) | `Screening.Domain.UnitTests/SanctionsMatchRuleTests`, `SanctionsEntryTests`; `KYC.Application.UnitTests/ScreeningResultHandlerTests` (`Flagged_rejects_a_pending_customer_...`) | `Screening.Worker.Tests/ScreeningFlowTests` (`A_new_customer_on_the_sanctions_list_is_flagged_...`); `Screening.Infrastructure.IntegrationTests/ElasticsearchSearchTests`; `NotificationFlowTests` (`Customer_rejected_from_kyc_sends_rejected`) | `StorylineTests.Onboarding_flagged_rejects_the_customer_and_opens_no_wallet`; web `e2e/onboarding.spec.ts` |
| UC-3 Top-up (`202 Pending`, card gateway in Partners over Kafka, `Idempotency-Key`) | `Wallet.Domain.UnitTests/TopUpTests`, `WalletAccountTests`, `MoneyTests`, `PostingTests`; `Wallet.Application.UnitTests/TopUpHandlerTests`; `Partners.Domain.UnitTests/CardChargeTests`; `Partners.Infrastructure.UnitTests/CardGatewayTests`; `Accounting.Application.UnitTests/PostingTests` | `Wallet.API.Tests/WalletApiTests`, `IdempotencyApiTests`; `Wallet.Infrastructure.IntegrationTests/WriteStoreTests` (`A_top_up_request_writes_the_top_up_the_key_and_the_charge_request_and_the_approval_the_posting`); `Wallet.Worker.Tests/ConsumerTests` (`Card_charge_approved_credits_the_wallet_once_and_publishes_topped_up`, `Card_charge_declined_declines_the_top_up_and_publishes_top_up_declined`); `Partners.Worker.Tests/ConsumerTests`; `Accounting.Worker.Tests/ConsumerTests` (`A_top_up_posts_its_entry_with_the_event_as_source`) | `StorylineTests.A_top_up_is_credited_once_however_often_it_is_sent`, `Accounting_posts_balanced_entries_for_a_top_up_and_a_transfer`; web `e2e/top-up.spec.ts` |
| UC-4 P2P transfer cleared (hold → screened → both wallets posted) | `Wallet.Domain.UnitTests/TransferTests`; `Wallet.Application.UnitTests/TransferHandlerTests` (`A_transfer_holds_the_senders_money_...`, `Cleared_posts_both_wallets_and_the_ledger`); `Screening.Application.UnitTests/ScreenTransferCommandHandlerTests` (`A_transfer_between_customers_Screening_cleared_is_cleared`) | `Wallet.Worker.Tests/ConsumerTests` (`Transfer_cleared_completes_the_transfer_once`); `WriteStoreTests` (`A_cleared_transfer_posts_both_wallets_and_the_ledger_in_one_transaction`); `ScreeningFlowTests` (`A_transfer_between_clean_customers_is_cleared_and_screened_only_once`); `NotificationFlowTests` (`A_completed_transfer_emails_both_customers`) | `StorylineTests.A_transfer_cleared_by_screening_moves_the_money`; web `e2e/transfers.spec.ts` |
| UC-5 Transfer flagged (over limit or sanctioned party → hold released) | `TransferHandlerTests` (`Flagged_releases_the_hold`, `A_result_for_a_finished_transfer_changes_nothing`); `ScreenTransferCommandHandlerTests` (`An_amount_over_50000_BDT_is_flagged`, `A_recipient_flagged_at_onboarding_flags_the_transfer`, `A_sender_flagged_...`) | `Wallet.Worker.Tests/ConsumerTests` (`Transfer_flagged_rejects_the_transfer_and_releases_the_hold`, `A_flagged_transfer_ignores_a_late_clearance_...`, `The_timeout_sweep_rejects_a_transfer_left_in_screening_and_releases_the_hold`); `Wallet.Application.UnitTests/TransferTimeoutHandlerTests`; `ScreeningFlowTests` (`A_transfer_over_the_limit_is_flagged`) | `StorylineTests.A_transfer_over_the_limit_is_rejected_and_the_hold_released`; web `e2e/transfers.spec.ts` |
| UC-6 Withdrawal (hold → bank payout → capture, or release on failure) | `Wallet.Domain.UnitTests/WithdrawalTests`; `WithdrawalAndWalletHandlerTests` (`Payout_succeeded_captures_the_hold_...`, `Payout_failed_releases_the_hold_...`); `Payout.Domain.UnitTests/PayoutTests`, `PayoutRetryPolicyTests`; `Payout.Infrastructure.UnitTests/PayoutProcessorTests`; `Partners.Infrastructure.UnitTests/FakeBankTests` | `Payout.Worker.Tests/PayoutRequestedConsumerTests`; `Partners.Worker.Tests/ConsumerTests`; `Partners.Infrastructure.IntegrationTests/PartnersPostgresTests`; `Payout.Infrastructure.IntegrationTests/PayoutIdempotencyTests`, `PayoutClaimStoreTests`, `PayoutOutboxTests`; `WriteStoreTests` (`A_withdrawal_saga_runs_on_postgres`); `Wallet.Worker.Tests/ConsumerTests` (`Payout_succeeded_and_failed_settle_withdrawals`) | `StorylineTests.Withdrawals_are_paid_out_or_compensated`; web `e2e/withdrawals.spec.ts` |
| Business rule: no negative balance | `TransferHandlerTests` (`Not_enough_money_is_a_conflict_and_nothing_is_stored`), `WithdrawalAndWalletHandlerTests` (`Not_enough_money_is_a_conflict`) | `Wallet.API.Tests/WalletApiTests` (`A_transfer_without_enough_money_is_409_and_stores_nothing`) | `StorylineTests.Moving_more_than_the_available_balance_is_a_conflict` |

### Non-functional areas

| Area | Tests |
|---|---|
| Idempotency (`Idempotency-Key`, inbox, business keys) | `KYC.API.Tests/IdempotencyApiTests`; `Wallet.API.Tests/IdempotencyApiTests`; `Wallet.Infrastructure.UnitTests/IdempotencyStoreTests`; `TransferHandlerTests` (`A_repeated_request_replays_the_transfer_and_holds_nothing_more`, `An_expired_key_is_a_new_transfer_...`); `WriteStoreTests` (`An_idempotency_key_is_stored_once`, `The_cleanup_deletes_expired_keys_only`, `A_redelivered_event_is_handled_once_through_the_inbox`); `Wallet.Worker.Tests/ConsumerTests` (`Cleared_twice_under_two_event_ids_posts_the_transfer_once`); `ScreeningFlowTests` (`A_redelivered_customer_event_is_handled_once`); `NotificationFlowTests` (`A_redelivered_event_is_not_sent_twice`, `The_same_fact_published_again_under_a_new_event_id_is_not_sent_twice`); `Payout.Infrastructure.IntegrationTests/PayoutIdempotencyTests`; `Accounting.Infrastructure.IntegrationTests/IdempotencyTests`; `StorylineTests.A_top_up_is_credited_once_however_often_it_is_sent` |
| Consistency and concurrency | `Wallet.Infrastructure.UnitTests/ConcurrencyTests`; `WriteStoreTests` (`Two_changes_to_one_wallet_from_the_same_version_cannot_both_commit`, `The_database_refuses_a_second_posting_of_the_same_withdrawal`); `KYC.Infrastructure.IntegrationTests/KurrentEventStreamStoreTests`, `WriteSideTests`; `KYC.API.Tests/OwnershipTests` (`Two_registrations_of_one_user_at_the_same_moment_leave_one_customer_...`); `ScreeningResultHandlerTests` (`A_stale_result_about_details_changed_since_the_screening_is_a_no_op`); `ScreeningFlowTests` (`An_older_customer_event_arriving_after_a_newer_one_publishes_no_contradicting_result`); `Accounting.Infrastructure.IntegrationTests/LedgerGuardTests`; `StorylineTests.Every_wallets_ledger_sums_to_its_balance`; k6 `projection_lag_ms` |
| Security (authentication, authorization, ownership, privacy, edge) | `AuthTests` in KYC, Wallet, Screening, Payout, Accounting and Gateway API tests; `KYC.API.Tests/OwnershipTests`, `HttpCurrentCallerTests`; `Wallet.API.Tests/OwnershipApiTests`; `OwnershipHandlerTests` (KYC and Wallet application); Realtime `internal/auth/auth_test.go`, `internal/ws/handler_test.go`; Analytics `internal/api/api_test.go` (`TestAuth`); `Gateway.API.Tests/ProxyTests`, `RateLimitTests`; Screening `ScreenedNameTests`, `NameRetentionPolicyTests`, `ScreenedNamePurgeTests`. See [07-security-design.md](07-security-design.md#710-security-testing) |
| Performance | `microservices/KYC/tests/load/k6/customers.js` thresholds (8.2); smoke in `kyc-ci.yml` |
| Resilience (retries, backoff, dead letters, unknown outcomes, leases) | `PayoutProcessorTests` (transient retry, timeout, attempts exhausted, lease); `PayoutRetryPolicyTests`; `PayoutIdempotencyTests` (a lost answer asked again with the same key, lease fencing); Partners `FakeBankTests` (`A_lost_answer_pays_and_sends_nothing_and_the_next_attempt_learns_of_the_payment`); `Wallet.Application.UnitTests/TransferTimeoutHandlerTests`; `PendingPayoutMonitorTests`; `Notification.Infrastructure.IntegrationTests/DeadLetterTests`; `NotificationFlowTests` (`A_failed_send_fails_the_message_so_the_consumer_retries_it`); `ScreeningFlowTests` (`A_bad_request_fails_so_the_consumer_retries_and_dead_letters_it`); `Screening.Worker.Tests/SanctionsIndexWaitTests`; `Wallet.Worker.Tests/ConsumerTests` (`A_result_for_an_unknown_transfer_fails_so_it_is_retried_then_dead_lettered`); `KYC.Infrastructure.IntegrationTests/PostgresJobQueueTests`, `KYC.Infrastructure.UnitTests/JobRetryPolicyTests`; Audit `internal/infrastructure/kafka/consumer_integration_test.go`; `Gateway.API.Tests/ProxyTests` (`A_service_that_is_not_running_is_502_with_a_problem_body`) |
| Architecture rules | `DomainDependencyTests` in every .NET Domain test project; `KYC.Infrastructure.UnitTests/WriteModelTests` (migrations up to date per provider) |

## 8.8 Known gaps and flaky tests

| Item | Detail |
|---|---|
| Flaky: Audit `TestConsumerRecordsDeduplicatesAndDeadLetters` | `microservices/Audit/internal/infrastructure/kafka/consumer_integration_test.go`. Reading the dead letter from `audit.dlq` has a 30 s budget; under heavy parallel load (many Testcontainers at once) it can time out. Re-run alone before treating it as a failure |
| E2E only without auth | KYC E2E, Audit E2E, Storyline and k6 run on a stack without `identity`; authentication is covered only by in-process `AuthTests` with a test key, never against a running Chabi |
| Gateway in E2E only through the web client | Storyline calls the services directly; the web Playwright suite goes through the gateway (and Realtime's WebSocket route), the mobile client is not tested end to end |
| Realtime, Analytics, Audit not in Storyline | Their behaviour across services is covered by their own unit and integration tests (and Audit's E2E in `kyc-ci.yml`), not by the six-case run |
| Load tests | Only KYC has a k6 script; only `smoke` runs in CI. No load test for wallet money movements |
| Clients | Web and mobile have unit and widget tests only; no browser or device end-to-end tests; the iOS build runs only on manual dispatch |
| Storyline trigger | Runs on pushes to `master` (and manually), not on pull requests |
| Security | No SAST, dependency or image scanning, fuzzing or penetration testing in CI |
| Coverage | Collected for KYC (`XPlat Code Coverage`) only; no coverage gate |
| Integration tests use real images | Tests need Docker and network access to pull images; CI runners provide both |
