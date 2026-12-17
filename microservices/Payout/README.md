# Payout service

> **Status: core case implemented** (case 6, the payout half of a withdrawal). See the
> [wallet design](../../docs/wallet/README.md) and the [event contract](../../docs/events.md).

Pays withdrawals out to a bank: the unreliable partner. Stores a `Payout` keyed by the withdrawal id (a duplicate
request is ignored), calls a fake bank that times out or fails about 1 call in 5, retries transient failures with
exponential backoff and jitter (5 attempts by default), never retries a permanent decline, never fails a payout whose
outcome is unknown (the bank may have paid), and reports the outcome so Wallet can capture the hold or release it
(compensation).

Pattern it teaches: Calling an unreliable partner: timeout, retry with backoff, idempotent partner call, failure
reported back for compensation.

Owns: `Payout`.

## How a payout runs

```text
payout.requests ──wallet.payout-requested.v1──► Payout.Worker consumer (inbox transaction)
                                                  └─ INSERT payouts (Pending, due now); duplicate withdrawalId → ignored
Payout.Worker processor, every PollInterval or at once after a full batch:
  1. claim   UPDATE payouts … WHERE id = ANY(ARRAY(SELECT … FOR UPDATE SKIP LOCKED LIMIT n)) → lease (locked_until, lease_token)
  2. attempt attempts += 1, outcome_unknown = true, saved before the call (a crash mid-call still counts the
             attempt, and leaves its outcome unknown)
  3. call    fake bank, idempotency key = payoutId, timeout = BankTimeout
  4. record  accepted  → Succeeded + payout.succeeded.v1          ┐ one SaveChanges: status change and
             declined  → Failed (bank-declined) + payout.failed.v1  │ outbox row commit together; the save
             503       → Pending, next_attempt_at = now + backoff   │ checks the lease token, so a processor
                         (or Failed, attempts-exhausted, if last)   │ that lost its lease changes nothing
             timeout / → Pending, outcome_unknown, now + backoff:   │
             error       asked again with the same key, never      │
                         failed, even past MaxAttempts             ┘
Payout.API outbox relay ──► payout.results (keyed by withdrawalId)
```

- **Durable**: the payouts table is the work queue. Attempt count, next attempt time and lease live in the row, so a
  restart loses nothing. A processor that dies loses its claims when the lease ends (`Lease`, 30 s), and another
  processor picks them up. Any number of workers can run side by side; `FOR UPDATE SKIP LOCKED` makes them claim
  disjoint payouts without waiting on each other.
- **PgBouncer (transaction mode)**: the claim is one statement, its own transaction. No advisory locks, no `LISTEN`;
  an idle processor polls.
- **Idempotent partner call**: the payout id is the bank's idempotency key. A retry after a timeout whose request did
  reach the bank, a second processor repeating a call after taking over a lease, or a restarted worker repeating a call
  its predecessor made before crashing gets the first answer back and pays nothing twice (see
  [Idempotency](#idempotency)).
- **Backoff**: delay after `n` failed attempts = `min(MaxDelay, BaseDelay · 2^(n-1))` × a jitter factor in
  `[1 - Jitter, 1]`: 2 s, 4 s, 8 s, 16 s (before jitter) with the defaults.
- **Transient vs permanent vs unknown**: a decline (`account-closed`) fails the payout at once. A 503
  (`unavailable`) is a definitive "nothing paid, try later": retried, and after the last attempt the payout fails
  (`attempts-exhausted`). A timeout or an unexpected exception (`error`) leaves the outcome **unknown**: the bank may
  have paid. It is retried with the same key until the bank answers definitively, past `MaxAttempts` if need be
  (backoff capped at `MaxDelay`), because failing it would make Wallet release a hold for money that may have left.

### Settings (`Payout:Processor`, Payout.Worker)

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` (`false` in Testing) | Run the processor |
| `MaxAttempts` | 5 | Attempts in all; then `attempts-exhausted`, unless the last outcome is unknown (then asked again) |
| `BaseDelay` / `MaxDelay` | 2 s / 5 min | Backoff before jitter |
| `Jitter` | 0.5 | Random share of each delay (0 none, 1 full) |
| `BankTimeout` | 5 s | One bank call; longer is a transient `timeout` |
| `Lease` | 30 s | Claim reservation; must exceed twice `BankTimeout` |
| `BatchSize` | 10 | Payouts claimed and processed concurrently per round |
| `PollInterval` | 1 s | Idle wait between rounds |

## Stuck payouts: metrics and alert

A payout whose bank never answers definitively (timeouts, outcome unknown) is asked again with the same key forever
and stays `Pending`, and so does Wallet's hold on the withdrawn amount. That is the safe side for money, but someone
has to look. Payout.Worker's `PendingPayoutMonitor` counts the pending payouts every `Interval` with one aggregate
query (`count(*) FILTER (...)`, `min(created_at)` over the rows the partial index `ix_payouts_due` covers) and reports
the latest count as observable gauges on the `Payout` meter:

| Instrument (Prometheus name) | Unit | Meaning |
|---|---|---|
| `payout.pending.count` (`payout_pending_count`) | `{payout}` | payouts not final yet |
| `payout.pending.stuck.count` (`payout_pending_stuck_count`) | `{payout}` | pending longer than `StuckAfter` |
| `payout.pending.outcome_unknown.count` (`payout_pending_outcome_unknown_count`) | `{payout}` | pending, last bank call without a definitive answer |
| `payout.pending.oldest.age` (`payout_pending_oldest_age_seconds`) | `s` | age of the oldest pending payout (0 without any), aged to the export |
| `payout.pending.stuck.threshold` (`payout_pending_stuck_threshold_seconds`) | `s` | `StuckAfter`, for dashboards |

The callbacks never query the database; a count older than five intervals (database unreachable) is not reported, so
the series go stale instead of repeating old numbers. Every worker replica reports the same table: aggregate with
`max`. The worker logs a warning whenever the stuck count changes to a non-zero value.

The alert is a Prometheus rule, `PayoutsStuckPending` (`devops/observability/alerts/payout.rules.yml`):
`max(payout_pending_stuck_count) > 0` for 2 minutes. The threshold lives in the service (`StuckAfter`), not in the rule.
Grafana's **Wallet services** dashboard shows the gauges and the firing alerts. The stack has no Alertmanager, so the
alert is visible (Prometheus `/alerts`, Grafana) but not sent anywhere. See devops/README.md, *Alerts*.

### Settings (`Payout:Monitoring`, Payout.Worker)

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` (`false` in Testing) | Run the periodic count |
| `StuckAfter` | 15 min (`PAYOUT_STUCK_AFTER` in compose) | A payout pending longer than this counts as stuck |
| `Interval` | 30 s | How often the pending payouts are counted |

## The fake bank

`Payout.Infrastructure/Bank/FakeBank.cs`, in-process in Payout.Worker (settings `Payout:FakeBank`):

| Setting | Default | Meaning |
|---|---|---|
| `FailureRate` | 0.2 | Share of calls that fail (1 in 5) |
| `DeclineShare` | 0.2 | Share of the failures that are permanent declines (`account-closed`); the rest are transient, half a "timeout" (the bank pays, then hangs, so its answer is lost) and half a 503 (nothing paid) |
| `Latency` | 50 ms | Normal answer time |
| `HangFor` | 30 s | How long a "timeout" call hangs after paying (the processor gives up after `BankTimeout`); then it throws `TimeoutException` |
| `Seed` | none | Fixed seed for a reproducible run |

**Demo beneficiary references** (prefix, case-insensitive; they ignore `FailureRate`):

| `beneficiaryRef` | Outcome |
|---|---|
| `FAIL-…` | Always declined (`account-closed`): `payout.failed.v1`, `reasonCode` `bank-declined`, 1 attempt |
| `FLAKY-…` | 503 on the first two calls, accepted on the third: `payout.succeeded.v1`, 3 attempts (about 6 s with the default backoff) |
| `OK-…` | Always accepted: `payout.succeeded.v1`, 1 attempt |
| anything else | Random: fails at `FailureRate` |

The bank keeps its memory in the database, table `fake_bank.payments` (one row per idempotency key: amount, currency,
call count, the first definitive answer and when it was given), written by `FakeBankLedger` in transactions of its
own, never Payout's (as a real partner's would be). So its idempotency survives a restart and holds across workers:

- the first definitive answer for a key (accepted with its reference, or declined) is returned for every later call;
  concurrent calls with one key agree (the answer is written by one conditional `UPDATE … WHERE outcome IS NULL`);
- a 503 is not remembered (nothing was paid); the call count is (so `FLAKY-` keeps counting across a restart);
- a known key sent with another amount or currency is declined with `idempotency-key-reused` (a real API's 422).

The table belongs to the fake: a real bank keeps this on its side, and the table goes with the fake. Rows are kept
forever for now. Neither the bank nor Payout logs or stores the beneficiary reference in it; the read API masks it to
its last four characters.

## Idempotency

| Where | At least once because | What makes it safe |
|---|---|---|
| `payout.requests` consumer | Kafka redelivers; Wallet may publish a request again | The inbox drops a redelivered event id (same transaction as the payout row). A new event for a withdrawal that already has a payout is a no-op (`RequestPayoutCommand` finds it; unique index `ux_payouts_withdrawal_id` backs the check), never a dead letter. The topic is keyed by withdrawal id, so one withdrawal's requests are handled one at a time; if two ever raced, the loser's insert fails, the consumer retries, and the retry is the no-op |
| Bank call | 5 attempts with backoff; a lease that expires while a call is in flight (another processor repeats it); a crash between the call and the commit (the next worker repeats it) | Idempotency key = payout id on every call; the fake bank's durable memory returns the original answer. The attempt is saved with `outcome_unknown = true` before the call, so a timeout, an error or a crash is resolved by asking again, never by failing the payout. A processor that lost its lease saves nothing (lease token is the concurrency token) |
| `payout.results` | The relay publishes at least once; a re-run after a crash recomputes the outcome | A payout reaches one final state (domain rule), committed with its outbox row. The event id is derived from the payout id and the event name (`StableEventId`, UUIDv8 over SHA-256) and is the outbox row's primary key, so a re-run produces the same id (inboxes drop it) and can never stage a second, contradicting result. `occurred-on` is the domain event's time |
| HTTP | — | Read-only (`GET` only): no `Idempotency-Key` needed. A future `POST` follows Wallet's standard ([api.md](../Wallet/docs/api.md#idempotency)) |

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `payout.results` | withdrawalId | `payout.succeeded.v1` (`payoutId`, `withdrawalId`, `attempts`, `bankReference`), `payout.failed.v1` (`payoutId`, `withdrawalId`, `attempts`, `reasonCode`: `bank-declined` or `attempts-exhausted`) |

Consumes:

| Topic | Events |
|---|---|
| `payout.requests` | `wallet.payout-requested.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`payout`); no HTTP calls to
other services. A malformed request (non-positive amount, bad currency, empty beneficiary) fails in the handler and is
dead-lettered to `payout.dlq` after the consumer's retries.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Payout.API**: read-only, for operators, demos and E2E checks (Wallet learns outcomes from `payout.results`):

  | Endpoint | Answer |
  |---|---|
  | `GET /api/payouts/{payoutId}` | the payout, `404` if unknown |
  | `GET /api/payouts?withdrawalId={id}` | the withdrawal's payout, `404` if none, `400` without a UUID |

  Body: `payoutId`, `withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` (masked), `status`
  (`Pending`/`Succeeded`/`Failed`), `attempts`, `nextAttemptAt`, `bankReference`, `failureReason`, `lastError`,
  `createdAt`, `updatedAt`, `completedAt`. Both need the operator permission `payout:read` (policy of the same name)
  when `Auth:Enabled`; auth is off in `Development`, `Testing` and `Docker`. `GET /api/me` echoes the caller. See
  [docs/identity.md](../../docs/identity.md). It also applies the migrations (`Database:MigrateOnStartup`, on in
  `Docker`) and runs the outbox relay.
- **Payout.Worker**: the Kafka consumer and the payout processor. A web host only so it can answer `/health/live` and
  `/health/ready`.

## Persistence and messaging

- **Write store**: `PayoutDbContext` on PostgreSQL (`ConnectionStrings:PayoutConnection`, database `payout` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Tables: `payouts` (migration `AddPayouts`: unique
  `withdrawal_id`, partial index on `next_attempt_at` for pending payouts, lease columns `locked_by`, `locked_until`,
  `lease_token` as shadow properties; `lease_token` is the concurrency token; `outcome_unknown` from
  `AddIdempotentPayouts`, which also marks pending payouts whose last attempt timed out, erred or never answered),
  `outbox_messages` and `inbox_messages` (`InitialCreate`), and the fake bank's `fake_bank.payments`
  (`AddIdempotentPayouts`).
- **Publishing**: `UnitOfWork` maps the aggregate's domain events through `PayoutIntegrationEventMapper` (only the
  outcomes leave the service) and stages them with `IOutbox` in the same `SaveChanges`. The relay runs in Payout.API.
- **Consuming**: consumer group `payout` on `payout.requests`, behind the inbox (outermost filter, same database);
  failures are retried, then dead-lettered to `payout.dlq` (`Messaging:Consumer`).

## Layout

```text
Payout/
├── src/
│   ├── Core/Payout.Domain/                    # Payouts/: Payout aggregate, PayoutRetryPolicy, events, IPayoutRepository
│   ├── Application/Payout.Application/        # UseCases/Payouts: RequestPayoutCommand, queries, Processing
│   │                                          # (PayoutAttemptRunner, IPayoutClaimStore); Abstractions/Bank (IBankClient)
│   ├── Infrastructures/Payout.Infrastructure/ # EF (payouts, claim store with SKIP LOCKED), FakeBank, PayoutProcessor
│   └── Presentation/
│       ├── Payout.API/                        # PayoutsController, /api/me, health
│       └── Payout.Worker/                     # consumer + processor, health
└── tests/
    ├── Payout.Domain.UnitTests/               # lifecycle, retry schedule, dependency rule
    ├── Payout.Infrastructure.UnitTests/       # processor (SQLite, fake clock, scripted bank), fake bank, mapper, outbox,
    │                                          # idempotency (lease expiry mid-call, crash after the bank call, timeouts)
    ├── Payout.Infrastructure.IntegrationTests/# Testcontainers PostgreSQL: SKIP LOCKED, leases, outbox atomicity, inbox,
    │                                          # fake bank under concurrent calls, lease handover, crash recovery
    ├── Payout.API.Tests/                      # read API, payout:read policy, health
    └── Payout.Worker.Tests/                   # consumer through the inbox, processor wiring
```

## Build and test

Run from `microservices/Payout`:

```bash
dotnet build Payout.slnx
dotnet test  Payout.slnx --filter "Category!=Integration&Category!=E2E"   # no Docker
dotnet test  tests/Payout.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet run --project src/Presentation/Payout.API      # http://localhost:5485/openapi/v1.json
dotnet run --project src/Presentation/Payout.Worker   # http://localhost:5486/health/live

# every model change needs a migration
dotnet tool exec -y dotnet-ef@10.0.16 -- migrations add <Name> --project src/Infrastructures/Payout.Infrastructure \
  --startup-project src/Presentation/Payout.API --output-dir Persistence/Migrations
docker build -t payout-api --target api .
docker build -t payout-worker --target worker .
```

With Docker reached through a gateway address that is slow to connect, set `TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1`
(for example when the tests run in a container on `--network host`). `PAYOUT_TEST_POSTGRES_IMAGE` picks another
PostgreSQL image (default `postgres:19-alpine`).

Compose: overlay `devops/compose/compose.payout.yml` (`payout-api` on `127.0.0.1:${PAYOUT_API_PORT:-18083}`,
`payout-worker`), layered on `compose.yml` and `compose.postgres.yml`.

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire (the processor is this service's own code). CI:
[`.github/workflows/payout-ci.yml`](../../.github/workflows/payout-ci.yml).
