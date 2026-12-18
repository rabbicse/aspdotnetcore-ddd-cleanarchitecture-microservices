# 9. Testing

## 9.1 The test pyramid

```text
            ▲  few, slow     k6 load tests · end-to-end (KYC E2E, Audit E2E, storyline E2E, web Playwright E2E on the compose stack)
           ╱ ╲
          ╱   ╲              Integration (real PostgreSQL, SQL Server, MongoDB, DistCache, Redis, Elasticsearch,
         ╱     ╲             ClickHouse, Kafka, Mailpit via Testcontainers)
        ╱       ╲            API and worker tests (the whole HTTP or consume pipeline in memory, fakes for I/O)
       ╱         ╲
      ▼ many, fast           Unit: Domain · Application · Infrastructure logic
```

Conventions across the .NET services:

- xUnit + NSubstitute; code takes a `TimeProvider`, tests use `FixedTimeProvider`.
- Docker-dependent test classes are tagged `[Trait("Category", "Integration")]` or `"E2E"`, so the fast filter
  `Category!=Integration&Category!=E2E` excludes them.
- The `Testing` environment turns off what would reach out: job workers (`BackgroundJobs:Enabled=false`), the outbox
  relay and consumers (`Messaging:Consumer:Enabled=false`), OpenTelemetry, analytics and auth. API test factories
  (`WebApplicationFactory`) swap databases for SQLite in memory (wallet services) or fakes (KYC's `KycApiFactory`,
  `InMemoryJobs` running jobs inline, `FakeDocumentStorage`).
- Every Domain has a `DomainDependencyTests` test that fails if it gains a forbidden dependency.
- Every EF model has a test that fails if the model changes without a new migration (KYC: one per write provider).

## 9.2 Per service

| Service | Fast (no Docker) | Integration (Testcontainers) |
|---|---|---|
| KYC | `KYC.Domain.UnitTests`, `KYC.Application.UnitTests`, `KYC.Infrastructure.UnitTests`, `KYC.API.Tests` (status codes, problem details, auth and ownership for every protected endpoint, idempotency replay/`422`/`409`) | `KYC.Infrastructure.IntegrationTests`: write side per provider (PostgreSQL and SQL Server), screening results through the real inbox and outbox, jobs, MongoDB, DistCache and Redis, Elasticsearch, ClickHouse |
| Wallet | Domain, Application, Infrastructure (SQLite), `Wallet.API.Tests`, `Wallet.Worker.Tests` | `Wallet.Infrastructure.IntegrationTests` (PostgreSQL) |
| Screening | Domain (normalisation, matching, rules), Application, Infrastructure (SQLite), API, Worker | PostgreSQL (migrations, publication, inbox + outbox, concurrent purges) and Elasticsearch (matching, near misses, versioned indexing) |
| Payout | Domain (lifecycle, retry schedule), Infrastructure (processor and bank answers on SQLite with a fake clock: timeouts, unknown outcomes, stale answers, lease fencing), API, Worker | PostgreSQL: `SKIP LOCKED`, leases, outbox atomicity, idempotent payouts, pending statistics |
| Partners | Domain (aggregates, fake bank rules), Infrastructure (both fakes end to end on SQLite: re-sent answers, key mismatch, `FLAKY-`, lost answer; mapper; migrations), Worker (consumers through the inbox) | PostgreSQL: migrations, inbox + outbox round trip |
| Notification | Domain, Application (templates, money, fan-out), Infrastructure, Worker | PostgreSQL + Mailpit + Kafka: a failed attempt survives the inbox rollback, a crash resends with the same `Message-ID`, dead letters |
| Accounting | Domain, Application, API and Worker on SQLite | PostgreSQL (balance trigger, append-only triggers) |
| Gateway | `Gateway.API.Tests`: the real gateway on Kestrel in front of fake services (routing, headers, `502`, `413`, `429`, CORS, WebSockets, edge auth) | — |
| Audit, Analytics, Realtime (Go) | `go test ./...` | `go test -tags integration ./internal/...` (ClickHouse and/or Kafka) |
| Message sandbox (Go) | `go test ./...` | `go test -tags integration ./...` (PostgreSQL store, SMTP + HTTP in process) |
| Web client | `npm test` (Vitest: API client, money, idempotency, proxy, tokens) | — (browser E2E with Playwright on the stack: 9.3) |
| Mobile client | `flutter test` (unit + widget tests, HTTP faked) | — |

Commands, from each service's folder:

```bash
dotnet test <S>.slnx --filter "Category!=Integration&Category!=E2E"        # fast
dotnet test tests/<S>.Infrastructure.IntegrationTests                        # needs Docker
dotnet test tests/KYC.Domain.UnitTests --filter "FullyQualifiedName~CustomerTests"   # one class
dotnet test KYC.slnx --collect:"XPlat Code Coverage"                         # coverage (coverlet)
go test ./... && go test -tags integration ./internal/...                    # Go services
```

Test images can be overridden: `KYC_TEST_POSTGRES_IMAGE` (default `postgres:19-alpine`), `KYC_TEST_MSSQL_IMAGE`,
`WALLET_TEST_POSTGRES_IMAGE`, `PAYOUT_TEST_POSTGRES_IMAGE`, `NOTIFICATION_TEST_POSTGRES_IMAGE`,
`NOTIFICATION_TEST_MAILPIT_IMAGE`, `NOTIFICATION_TEST_KAFKA_IMAGE`. With Docker reached through a slow gateway address,
set `TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1`.

## 9.3 End-to-end tests

**KYC E2E** (`microservices/KYC/tests/KYC.EndToEndTests`) is black-box against the running stack and skips itself
unless `KYC_E2E_BASE_URL` is set:

```bash
devops/scripts/up.sh all
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test microservices/KYC/tests/KYC.EndToEndTests
```

**Audit E2E** (`microservices/Audit/test/e2e`, build tag `e2e`) checks that KYC's events reach the audit trail:
`KYC_E2E_BASE_URL=… AUDIT_E2E_BASE_URL=http://localhost:8090 go test -tags e2e ./test/e2e`.

**Storyline E2E** (`tests/Storyline.EndToEndTests`, its own `global.json` and central package props) runs the six
core cases across services, speaking HTTP like a client, and references no production code:

| Test | Case | Checks |
|---|---|---|
| `Onboarding_cleared_…` | 1 | Two customers cleared, verified, get a BDT wallet and a welcome email |
| `Onboarding_flagged_…` | 2 | *Ivan Sanctioned* is flagged, rejected, gets no wallet and a "could not verify" email |
| `A_top_up_is_credited_once_…` | 3 | `202 Pending` → `Completed` once Partners' card gateway answers over Kafka; the same key replays the `202` (`Idempotency-Replayed: true`); other body `422`; credited once; email |
| `A_transfer_cleared_…` | 4 | `202 Screening` → `Completed`; both balances moved; "sent" and "received" emails |
| `A_transfer_over_the_limit_…` | 5 | Over 50,000 BDT → `Rejected` / `amount-over-limit`; hold released |
| `Withdrawals_are_paid_out_or_compensated` | 6 | `OK-` paid; `FAIL-` failed and released; `FLAKY-` paid after 3 attempts (each a request to Partners' fake bank over Kafka); the Payout API agrees |
| `Moving_more_than_the_available_balance_…` | rule | `409`, nothing held |
| `Every_wallets_ledger_sums_to_its_balance` | ledger | Signed entries sum to the balance; a transfer's legs cancel out |
| `Accounting_posts_balanced_entries_…` | ledger | Balanced `top-up`, `transfer-hold` and `transfer-completed` entries; trial balance balanced; no mismatch |

Everything that crosses a service is awaited by polling with a timeout (onboarding 120 s, transfers 60 s,
withdrawals 180 s, emails 90 s), never a fixed sleep; reruns against a stack that already holds data pass. The tests
skip unless a `STORYLINE_*_URL` variable is set; unset ones default to the compose host ports.

```bash
devops/scripts/up.sh postgres wallet screening payout partners notification accounting   # or: up.sh all
STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests
```

| Variable | Default |
|---|---|
| `STORYLINE_KYC_URL` | `http://localhost:8080` |
| `STORYLINE_WALLET_URL` | `http://localhost:18081` |
| `STORYLINE_SCREENING_URL` | `http://localhost:18082` |
| `STORYLINE_PAYOUT_URL` | `http://localhost:18083` |
| `STORYLINE_SANDBOX_URL` | `http://localhost:18099` |
| `STORYLINE_ACCOUNTING_URL` | `http://localhost:18087` |

**Web browser E2E** (`clients/web/e2e`, Playwright, Chromium) drives the same six cases through the web client, the
way a customer would: the web app (`:13080`) reaches every API through the gateway, and the tests only click, type and
read the pages (accessible locators). Two customers in two browser contexts play both sides of a transfer.

| Spec | Case | Checks |
|---|---|---|
| `onboarding.spec.ts` | 1, 2 | Verified on `/onboarding`, the wallet open on `/` and `/wallet`, welcome email on `/notifications`; *Ivan Sanctioned* rejected, no wallet, "could not verify" email |
| `top-up.spec.ts` | 3 | The first response is dropped after Wallet got the request: "The outcome is unknown", submit again (same `Idempotency-Key`), "Already applied", one credit in balance and ledger |
| `transfers.spec.ts` | 4, 5 | Cleared: both balances and ledgers move, "sent"/"received" emails; over ৳50,000.00: `Rejected` / `amount-over-limit`, hold released |
| `withdrawals.spec.ts` | 6 | `OK-` paid out, `FAIL-` failed and released; balance, ledger, emails |
| `smoke.spec.ts` | — | Every page loads without console errors; the Realtime WebSocket connects and says `hello` |

It waits with the Storyline budgets (onboarding 120 s, sagas 60 s, payouts 240 s, emails 90 s) and skips unless
`E2E_WEB_URL` is set:

```bash
devops/scripts/up.sh all                       # or the web-e2e.yml overlay list
cd clients/web && npm ci && npx playwright install chromium
E2E_WEB_URL=http://localhost:13080 npm run test:e2e
npx playwright show-report                     # after a failure: report, then show-trace for a trace
```

Run every E2E suite on a stack **without** the `identity` overlay.

## 9.4 Load tests (k6)

`microservices/KYC/tests/load/k6/customers.js`, run by the `loadtest` overlay (profile `loadtest`):

```bash
devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6                    # smoke
K6_SCENARIO=load devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # another scenario
k6 run -e BASE_URL=http://localhost:8080 -e SCENARIO=stress microservices/KYC/tests/load/k6/customers.js
```

| Scenario | Shape | Use it to |
|---|---|---|
| `smoke` | 1 VU, 30 s | Check the script and the system work |
| `load` | Ramp to 20 VUs, hold | Measure normal-traffic latency |
| `stress` | Ramp to 100 VUs | Find where it degrades |
| `spike` | Sudden 150 VUs | Check recovery from bursts |

Thresholds (failure rate and p95 latency) are in the script; k6 exits non-zero when one is broken, so it gates CI.
Numbers from a laptop are only relative. A k6 scenario for transfers is still on the to-do list.

## 9.5 Chaos you can switch on

| Knob | Effect |
|---|---|
| `PARTNERS_BANK_FAILURE_RATE` (default 0.2) | Share of fake-bank requests (Partners) that fail (lost answers, 503s, declines) |
| `PAYOUT_MAX_ATTEMPTS` (default 5) | Attempts before `attempts-exhausted` |
| `MESSAGE_SANDBOX_SMTP_FAILURE_RATE` (`0.5`: some retries; `1`: everything ends in `notification.dlq`) | SMTP refuses a share of emails with `451` |
| `MESSAGE_SANDBOX_SMTP_DELAY` | Slow SMTP answers |
| Stopping a container (`up.sh … -- stop payout-worker`) | Watch the outbox, leases and retries recover |
