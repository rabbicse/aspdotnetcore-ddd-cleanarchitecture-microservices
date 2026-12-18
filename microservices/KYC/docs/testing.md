# Testing

```text
            ▲  few, slow     k6 load tests · End-to-end (compose stack)
           ╱ ╲
          ╱   ╲              Integration (real PostgreSQL, SQL Server, MongoDB, DistCache, Elasticsearch, ClickHouse via Testcontainers)
         ╱     ╲
        ╱       ╲            API tests (whole HTTP pipeline in memory, fakes for I/O)
       ╱         ╲
      ▼ many, fast           Unit: Domain · Application · Infrastructure logic
```

| Project | Needs Docker | Runs in CI | What it proves |
|---|---|---|---|
| `KYC.Domain.UnitTests` | no | yes | Aggregate invariants, address equality, domain events, transitions idempotent by state, rehydration from events and `Version` (`CustomerRehydrationTests`) |
| `KYC.Application.UnitTests` | no | yes | Validators (incl. analytics windows), handler behavior (incl. save failure, broker outage), cache-aside queries, validation pipeline, screening results (idempotency, stale results), ownership rules, idempotency keys (replay, reused key, in flight, per-owner scope), a re-run registration job, late redelivered projection events |
| `KYC.Infrastructure.UnitTests` | no | yes | Read-model projections (Mongo, search), event bus wiring, analytics row mapping / age bands / batching writer, DI wiring is valid, EF model matches the migrations of each write provider; the event-sourced write side on the in-memory event store and SQLite (`Write/`: repository and unit of work, owner reservations, idempotency records in metadata and their recovery, the publisher's lease and checkpoint, the event serializer's stored shape, the legacy import) |
| `KYC.API.Tests` | no | yes | On the real event-sourced repository and unit of work over an in-memory event store (`KycApiFactory`). Status codes, problem-details, content negotiation, OpenAPI document, liveness, auth and ownership (`AuthTests`, `OwnershipTests`: owner vs another customer vs operator for every protected endpoint), `Idempotency-Key` replay / `422` / `409` and repeated transitions (`IdempotencyApiTests`) |
| `KYC.Infrastructure.IntegrationTests` | **yes** | yes | `KurrentEventStreamStore` on a real EventStoreDB (appends, expected revisions, the filtered catch-up subscription); the event-sourced write side on EventStoreDB plus real PostgreSQL and SQL Server (`WriteSideTests`, run once per provider: streams, concurrency conflicts, owner reservations under concurrent registrations, two requests with one idempotency key, index recovery, the publisher running from its checkpoint, the outbox relay, the `EventSourcedCustomers` migration and the legacy import), screening results through the real inbox and unit of work (`ScreeningResultsTests`, per provider), job owners and per-owner idempotency keys (reused key with another payload, key expiry), Mongo queries, DistCache cache behavior, Elasticsearch search, ClickHouse schema, de-duplication and analytics queries |
| `KYC.EndToEndTests` | **yes** (stack) | yes | Create → read through the real running containers |
| `tests/load/k6` | stack | smoke only | Latency and error-rate thresholds |

## Running

```bash
dotnet test KYC.slnx --filter "Category!=Integration&Category!=E2E"    # seconds; no Docker
dotnet test tests/KYC.Infrastructure.IntegrationTests                   # Docker required
# Images: KYC_TEST_POSTGRES_IMAGE (default postgres:19-alpine), KYC_TEST_MSSQL_IMAGE (default mcr.microsoft.com/mssql/server:2022-latest)
dotnet test KYC.slnx --collect:"XPlat Code Coverage"                    # coverage (coverlet)
```

### End-to-end

E2E tests skip themselves unless `KYC_E2E_BASE_URL` is set, so a plain `dotnet test` never fails for lack of a stack.

```bash
../../devops/scripts/up.sh all                       # the stack is defined in devops/ at the repository root
KYC_E2E_BASE_URL=http://localhost:8080 dotnet test tests/KYC.EndToEndTests
../../devops/scripts/up.sh all down --volumes
```

The cross-service storyline (KYC with Screening, Wallet, Payout and Notification: the six wallet cases) has its own E2E
project at the repository root, [`tests/Storyline.EndToEndTests`](../../../tests/Storyline.EndToEndTests/README.md),
which skips itself unless a `STORYLINE_*_URL` variable is set and runs in CI in `storyline-e2e.yml`.

### Load tests (k6)

```bash
../../devops/scripts/up.sh all
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6                  # smoke
../../devops/scripts/up.sh all loadtest -- --profile loadtest run --rm -e SCENARIO=load k6 # steady load
```

Or with a local k6: `k6 run -e BASE_URL=http://localhost:8080 -e SCENARIO=stress tests/load/k6/customers.js`.

| Scenario | Shape | Use it to |
|---|---|---|
| `smoke` | 1 VU, 30 s | Check the script and the system work |
| `load` | ramp to 20 VUs, hold | Measure normal-traffic latency |
| `stress` | ramp to 100 VUs | Find where it degrades |
| `spike` | sudden 150 VUs | Check recovery from bursts |

Thresholds (failure rate and p95 latency) are defined in the script; k6 exits non-zero when one is broken, so it can gate a pipeline.
Run load tests against an environment that resembles production — numbers from a laptop are only relative.

## Writing tests

- Domain/Application: plain xUnit + NSubstitute. Use `FixedTimeProvider` instead of the system clock.
- New endpoint: add a case to `CustomersApiTests`; the factory (`KycApiFactory`) already replaces databases and the broker.
- New persistence behavior: add an integration test with the existing fixtures; tag the class
  `[Trait("Category", "Integration")]` so the fast filter excludes it.

## CI

`.github/workflows/kyc-ci.yml` runs on changes under `microservices/KYC`:
restore → build (warnings visible) → fast tests → integration tests → coverage artifact, then a second job that starts the
compose stack, runs the E2E tests and a k6 smoke test.
