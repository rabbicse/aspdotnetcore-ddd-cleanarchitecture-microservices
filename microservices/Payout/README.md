# Payout service

> **Status: core case implemented** (case 6, the payout half of a withdrawal). See the
> [wallet design](../../docs/wallet/README.md) and the [event contract](../../docs/events.md).

Pays withdrawals out to a bank: the unreliable partner. Stores a `Payout` keyed by the withdrawal id (a duplicate
request is ignored), calls a fake bank that times out or fails about 1 call in 5, retries transient failures with
exponential backoff and jitter (5 attempts by default), never retries a permanent decline, and reports the outcome so
Wallet can capture the hold or release it (compensation).

Pattern it teaches: Calling an unreliable partner: timeout, retry with backoff, idempotent partner call, failure
reported back for compensation.

Owns: `Payout`.

## How a payout runs

```text
payout.requests ──wallet.payout-requested.v1──► Payout.Worker consumer (inbox transaction)
                                                  └─ INSERT payouts (Pending, due now); duplicate withdrawalId → ignored
Payout.Worker processor, every PollInterval or at once after a full batch:
  1. claim   UPDATE payouts … WHERE id = ANY(ARRAY(SELECT … FOR UPDATE SKIP LOCKED LIMIT n)) → lease (locked_until, lease_token)
  2. attempt attempts += 1, saved before the call (a crash mid-call still counts the attempt)
  3. call    fake bank, idempotency key = payoutId, timeout = BankTimeout
  4. record  accepted  → Succeeded + payout.succeeded.v1          ┐ one SaveChanges: status change and
             declined  → Failed (bank-declined) + payout.failed.v1  │ outbox row commit together; the save
             transient → Pending, next_attempt_at = now + backoff   │ checks the lease token, so a processor
                         (or Failed, attempts-exhausted, if last)  ┘ that lost its lease changes nothing
Payout.API outbox relay ──► payout.results (keyed by withdrawalId)
```

- **Durable**: the payouts table is the work queue. Attempt count, next attempt time and lease live in the row, so a
  restart loses nothing. A processor that dies loses its claims when the lease ends (`Lease`, 30 s), and another
  processor picks them up. Any number of workers can run side by side; `FOR UPDATE SKIP LOCKED` makes them claim
  disjoint payouts without waiting on each other.
- **PgBouncer (transaction mode)**: the claim is one statement, its own transaction. No advisory locks, no `LISTEN`;
  an idle processor polls.
- **Idempotent partner call**: the payout id is the bank's idempotency key. A retry after a timeout whose request did
  reach the bank, or a second processor repeating a call after taking over a lease, gets the first answer back and
  pays nothing twice.
- **Backoff**: delay after `n` failed attempts = `min(MaxDelay, BaseDelay · 2^(n-1))` × a jitter factor in
  `[1 - Jitter, 1]`: 2 s, 4 s, 8 s, 16 s (before jitter) with the defaults.
- **Transient vs permanent**: a timeout, a 503 (`unavailable`) or an unexpected exception (`error`) is retried; a
  decline (`account-closed`) fails the payout at once.

### Settings (`Payout:Processor`, Payout.Worker)

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` (`false` in Testing) | Run the processor |
| `MaxAttempts` | 5 | Attempts in all; then `attempts-exhausted` |
| `BaseDelay` / `MaxDelay` | 2 s / 5 min | Backoff before jitter |
| `Jitter` | 0.5 | Random share of each delay (0 none, 1 full) |
| `BankTimeout` | 5 s | One bank call; longer is a transient `timeout` |
| `Lease` | 30 s | Claim reservation; must exceed twice `BankTimeout` |
| `BatchSize` | 10 | Payouts claimed and processed concurrently per round |
| `PollInterval` | 1 s | Idle wait between rounds |

## The fake bank

`Payout.Infrastructure/Bank/FakeBank.cs`, in-process in Payout.Worker (settings `Payout:FakeBank`):

| Setting | Default | Meaning |
|---|---|---|
| `FailureRate` | 0.2 | Share of calls that fail (1 in 5) |
| `DeclineShare` | 0.2 | Share of the failures that are permanent declines (`account-closed`); the rest are transient, half a hang (timeout) and half a 503 |
| `Latency` | 50 ms | Normal answer time |
| `HangFor` | 30 s | How long a "timeout" call hangs (the processor gives up after `BankTimeout`) |
| `Seed` | none | Fixed seed for a reproducible run |

**Demo beneficiary references** (prefix, case-insensitive; they ignore `FailureRate`):

| `beneficiaryRef` | Outcome |
|---|---|
| `FAIL-…` | Always declined (`account-closed`): `payout.failed.v1`, `reasonCode` `bank-declined`, 1 attempt |
| `FLAKY-…` | 503 on the first two calls, accepted on the third: `payout.succeeded.v1`, 3 attempts (about 6 s with the default backoff) |
| `OK-…` | Always accepted: `payout.succeeded.v1`, 1 attempt |
| anything else | Random: fails at `FailureRate` |

The bank remembers paid and declined keys in memory (a restarted worker forgets them; no money moves). It never logs
the beneficiary reference, and neither does Payout; the read API masks it to its last four characters.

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
  `lease_token` as shadow properties; `lease_token` is the concurrency token), `outbox_messages` and `inbox_messages`
  (`InitialCreate`).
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
    ├── Payout.Infrastructure.UnitTests/       # processor (SQLite, fake clock, scripted bank), fake bank, mapper, outbox
    ├── Payout.Infrastructure.IntegrationTests/# Testcontainers PostgreSQL: SKIP LOCKED, leases, outbox atomicity, inbox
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
