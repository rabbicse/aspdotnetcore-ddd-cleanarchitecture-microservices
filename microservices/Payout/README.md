# Payout service

> **Status: core case implemented** (case 6, the payout half of a withdrawal). See the
> [wallet design](../../docs/wallet/README.md) and the [event contract](../../docs/events.md).

Pays withdrawals out to a bank: the unreliable partner. Stores a `Payout` keyed by the withdrawal id (a duplicate
request is ignored), asks the bank to pay **through Kafka only** (the fake bank runs in the
[Partners service](../Partners/README.md); it loses its answer or fails about 1 request in 5), retries transient
failures with exponential backoff and jitter (5 attempts by default), never retries a permanent decline, never fails a
payout whose outcome is unknown (the bank may have paid), and reports the outcome so Wallet can capture the hold or
release it (compensation).

Pattern it teaches: Talking to an unreliable partner over messages: request/result topics, an answer deadline,
retry with backoff, an idempotency key the partner honours, "no answer" as an unknown outcome, failure reported back
for compensation.

Owns: `Payout`.

## How a payout runs

```text
payout.requests ──wallet.payout-requested.v1──► Payout.Worker consumer (inbox transaction)
                                                  └─ INSERT payouts (Pending, due now); duplicate withdrawalId → ignored;
                                                     a request that can never be paid → INSERT Failed (invalid-request)
                                                     + payout.failed.v1, the bank is never asked
Payout.Worker processor, every PollInterval or at once after a full batch:
  1. claim    UPDATE payouts … WHERE id = ANY(ARRAY(SELECT … FOR UPDATE SKIP LOCKED LIMIT n)) → lease (locked_until, lease_token)
  2. Payout.Advance decides (the runner only loads, calls it, releases the lease and saves):
  2a. due, no answer awaited → attempt: attempts += 1, outcome_unknown = true, answer_due_at = now + BankTimeout
              (= next_attempt_at) and payout.bank-payment-requested.v1 {payoutId, attempt, …} in the outbox: one
              SaveChanges, checked against version and the lease token
  2b. due, answer awaited (answer_due_at passed, no answer) → timeout: last_error = timeout, outcome stays unknown,
              next_attempt_at = now + backoff; the next 2a asks again with the same key, even past MaxAttempts
Payout.API outbox relay ──► partners.bank-payment-requests (keyed by payoutId) ──► Partners (fake bank)
partners.bank-payment-results ──► Payout.Worker consumer (inbox transaction), RecordBankAnswerCommand → Payout.ApplyBankAnswer:
             accepted    → Succeeded + payout.succeeded.v1            ┐ one SaveChanges: status change and outbox row
             declined    → Failed (bank-declined) + payout.failed.v1  │ commit together; the row is fenced (lease ended,
             unavailable → Pending, next_attempt_at = now + backoff   │ new lease token), so a processor holding a lease
                           (or Failed, attempts-exhausted, if last);  │ on it fails its save instead of overwriting the
                           only for the latest attempt, else stale    ┘ answer
Payout.API outbox relay ──► payout.results (keyed by withdrawalId)
```

- **Durable**: the payouts table is the work queue. Attempt count, next attempt time, the answer deadline and the lease
  live in the row, so a restart loses nothing. A processor that dies loses its claims when the lease ends (`Lease`,
  30 s), and another processor picks them up. Any number of workers can run side by side; `FOR UPDATE SKIP LOCKED`
  makes them claim disjoint payouts without waiting on each other. Nothing waits on the bank: a round only stages a
  request or records a timeout, so the lease covers one short transaction.
- **PgBouncer (transaction mode)**: the claim is one statement, its own transaction. No advisory locks, no `LISTEN`;
  an idle processor polls.
- **Kafka only**: the request and the attempt commit in one transaction (outbox), so there is no window in which the
  bank was asked and Payout does not know it. The answer comes back on `partners.bank-payment-results`, keyed by the
  payout id, through the inbox.
- **Idempotent partner**: the payout id is the bank's idempotency key on every attempt. Accepted and declined are
  definitive for the key: the bank stores them and re-sends them for any later attempt (under a stable event id), so a
  retry after a lost answer learns of the earlier payment and pays nothing twice (see [Idempotency](#idempotency)).
- **Backoff**: delay after `n` failed attempts = `min(MaxDelay, BaseDelay · 2^(n-1))` × a jitter factor in
  `[1 - Jitter, 1]`: 2 s, 4 s, 8 s, 16 s (before jitter) with the defaults. A timeout waits `BankTimeout` first.
- **Transient vs permanent vs unknown**: a decline (`account-closed`) fails the payout at once. A 503
  (`partners.bank-payment-unavailable.v1`) is a definitive "nothing paid, try later" for its attempt: retried, and
  after the last attempt the payout fails (`attempts-exhausted`); a 503 about an older attempt is stale and ignored. No
  answer by `answer_due_at` leaves the outcome **unknown**: the bank may have paid. It is asked again with the same
  key until the bank answers definitively, past `MaxAttempts` if need be (backoff capped at `MaxDelay`), because
  failing it would make Wallet release a hold for money that may have left. An accepted or declined answer that
  arrives late (after the deadline) still settles the payout.
- **The aggregate decides**: `Payout` has three entry points, `Request`, `Advance` (the processor) and
  `ApplyBankAnswer` (the bank's answers); handlers load, call one, save, log. `ApplyBankAnswer` returns `Applied`,
  `Ignored` (the same outcome again on a final payout: no change, no event), `Contradicting` (another outcome on a
  final payout: no change, logged as a warning; a published outcome is never reopened) or `Stale` (a 503 about an
  older attempt or one already answered, or an answer before any attempt).
- **Invalid requests**: a `wallet.payout-requested.v1` that can never be paid (no wallet, non-positive amount, a
  currency that is not three upper-case letters, an empty or longer than 128 characters beneficiary reference) is
  recorded as a payout that failed at once: `reasonCode` `invalid-request`, `attempts` 0, the broken rule in
  `lastError` (`invalid-wallet-id`, `invalid-amount`, `invalid-currency`, `invalid-beneficiary-ref`), the offending
  value not stored. `payout.failed.v1` goes out (stable event id, like every outcome), so Wallet releases the hold
  instead of waiting forever. Only a request without a withdrawal id (nobody to tell) is refused by
  `RequestPayoutCommandValidator` and dead-lettered.
- **Answers for unknown payouts** are logged as a warning and ignored (not dead-lettered): Partners only answers what
  Payout asked, so such a message is foreign or very old, and retrying it would never help.

### Settings (`Payout:Processor`, Payout.Worker)

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` (`false` in Testing) | Run the processor |
| `MaxAttempts` | 5 | Attempts in all; then `attempts-exhausted`, unless the last outcome is unknown (then asked again) |
| `BaseDelay` / `MaxDelay` | 2 s / 5 min | Backoff before jitter |
| `Jitter` | 0.5 | Random share of each delay (0 none, 1 full) |
| `BankTimeout` | 30 s (`PAYOUT_BANK_TIMEOUT` in compose) | How long an attempt waits for the bank's answer on `partners.bank-payment-results` (two outbox relays and two Kafka hops included); then the outcome is unknown (`timeout`) and the payout is asked again after the backoff |
| `Lease` | 30 s | Claim reservation for one round (a claim and one save) |
| `BatchSize` | 10 | Payouts claimed and processed concurrently per round |
| `PollInterval` | 1 s | Idle wait between rounds |

## Stuck payouts: metrics and alert

A payout whose bank never answers definitively (no answers, outcome unknown) is asked again with the same key forever
and stays `Pending`, and so does Wallet's hold on the withdrawn amount. That is the safe side for money, but someone
has to look. Payout.Worker's `PendingPayoutMonitor` counts the pending payouts every `Interval` with one aggregate
query (`count(*) FILTER (...)`, `min(created_at)` over the rows the partial index `ix_payouts_due` covers) and reports
the latest count as observable gauges on the `Payout` meter:

| Instrument (Prometheus name) | Unit | Meaning |
|---|---|---|
| `payout.pending.count` (`payout_pending_count`) | `{payout}` | payouts not final yet |
| `payout.pending.stuck.count` (`payout_pending_stuck_count`) | `{payout}` | pending longer than `StuckAfter` |
| `payout.pending.outcome_unknown.count` (`payout_pending_outcome_unknown_count`) | `{payout}` | pending, last attempt without a definitive answer (awaited, or timed out) |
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

## The bank (Partners)

The fake bank is not in Payout any more: it runs in the [Partners service](../Partners/README.md), with its durable
idempotency memory (`fake_bank.payments`, now in the `partners` database). Payout talks to it only through Kafka:

| Direction | Topic | Events |
|---|---|---|
| Payout → bank | `partners.bank-payment-requests` (key payoutId) | `payout.bank-payment-requested.v1` (`payoutId`, `attempt`, `amount`, `currency`, `beneficiaryRef`) |
| bank → Payout | `partners.bank-payment-results` (key payoutId) | `partners.bank-payment-accepted.v1` (`bankReference`), `-declined.v1` (`code`), `-unavailable.v1` (`code`), each with `payoutId` and `attempt` |

The demo beneficiary references still apply (the fake bank reads them; settings `Partners:Bank:*` there):

| `beneficiaryRef` | Outcome |
|---|---|
| `FAIL-…` | Always declined (`account-closed`): `payout.failed.v1`, `reasonCode` `bank-declined`, 1 attempt |
| `FLAKY-…` | 503 on the first two requests, accepted on the third: `payout.succeeded.v1`, 3 attempts (about 6 s of backoff plus the Kafka hops) |
| `OK-…` | Always accepted: `payout.succeeded.v1`, 1 attempt |
| anything else | Random: fails at the bank's failure rate; a "timeout" means the bank paid but sent no answer, so Payout asks again after `BankTimeout` and the backoff, and gets the stored acceptance |

The `payout` compose overlay needs `partners` (the scripts add it); without it every payout times out and stays
pending (watched by the alert below). Payout neither logs nor stores the beneficiary reference outside its own
`payouts` row; the read API masks it to its last four characters.

## Idempotency

| Where | At least once because | What makes it safe |
|---|---|---|
| `payout.requests` consumer | Kafka redelivers; Wallet may publish a request again | The inbox drops a redelivered event id (same transaction as the payout row). A new event for a withdrawal that already has a payout is a no-op (`RequestPayoutCommand` finds it; unique index `ux_payouts_withdrawal_id` backs the check), never a dead letter. The topic is keyed by withdrawal id, so one withdrawal's requests are handled one at a time; if two ever raced, the loser's insert fails, the consumer retries, and the retry is the no-op |
| Bank request | One request per attempt; the outbox relays at least once; a processor that lost its lease | Idempotency key = payout id on every attempt; the bank (Partners) keeps its first definitive answer for the key and re-sends it. Each request's event id is derived from the payout id and the attempt (`StableEventId`), so a relayed copy is the same event (Partners' inbox drops it). The attempt and its request commit together, checked against the lease token: a processor that lost its lease stages nothing |
| `partners.bank-payment-results` consumer | Kafka redelivers; the bank re-sends its stored answer for every later attempt; an answer may arrive after the deadline, or while a processor holds the payout | The inbox drops a redelivered event id. A final payout ignores any answer (`Payout.ApplyBankAnswer`: a repeat is `Ignored`, a contradicting one is logged as a warning); a 503 counts only for the latest attempt with an unknown outcome. Every change bumps the payout's `version` (concurrency token) and recording an answer also fences the row (ends the lease, new lease token), so a processor's concurrent save, or a second answer from the same read, fails (`ConcurrencyConflictException`) instead of overwriting it; the consumer retries its own failed save and then finds the payout final |
| `payout.results` | The relay publishes at least once | A payout reaches one final state (domain rule), committed with its outbox row. The event id is derived from the payout id and the event name (`StableEventId`, UUIDv8 over SHA-256) and is the outbox row's primary key, so a second, contradicting result can never be staged. `occurred-on` is the domain event's time |
| HTTP | — | Read-only (`GET` only): no `Idempotency-Key` needed. A future `POST` follows Wallet's standard ([api.md](../Wallet/docs/api.md#idempotency)) |

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `payout.results` | withdrawalId | `payout.succeeded.v1` (`payoutId`, `withdrawalId`, `attempts`, `bankReference`), `payout.failed.v1` (`payoutId`, `withdrawalId`, `attempts`, `reasonCode`: `bank-declined`, `attempts-exhausted` or `invalid-request`) |
| `partners.bank-payment-requests` | payoutId | `payout.bank-payment-requested.v1` (`payoutId`, `attempt`, `amount`, `currency`, `beneficiaryRef`) |

Consumes:

| Topic | Events |
|---|---|
| `payout.requests` | `wallet.payout-requested.v1` |
| `partners.bank-payment-results` | `partners.bank-payment-accepted.v1`, `partners.bank-payment-declined.v1`, `partners.bank-payment-unavailable.v1` |

Every message leaves through a transactional outbox and arrives through an idempotent inbox, with KYC's headers
(`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database (`payout`); no HTTP or
in-process calls to other services or partners. A malformed request (non-positive amount, bad currency, empty
beneficiary, no wallet) becomes a failed payout (`invalid-request`, see above), so the withdrawal is compensated; only
a request without a withdrawal id, or an acceptance with an empty or too long bank reference (the bank may have paid,
so the payout must stay pending for a human), fails in the handler and is dead-lettered to `payout.dlq` after the
consumer's retries.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Payout.API**: read-only, for operators, demos and E2E checks (Wallet learns outcomes from `payout.results`):

  | Endpoint | Answer |
  |---|---|
  | `GET /api/payouts/{payoutId}` | the payout, `404` if unknown |
  | `GET /api/payouts?withdrawalId={id}` | the withdrawal's payout, `404` if none, `400` without a UUID (the query's validator) |

  Body: `payoutId`, `withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` (masked), `status`
  (`Pending`/`Succeeded`/`Failed`), `attempts`, `nextAttemptAt`, `bankReference`, `failureReason`, `lastError`,
  `createdAt`, `updatedAt`, `completedAt`. Both need the operator permission `payout:read` (policy of the same name)
  when `Auth:Enabled`; auth is off in `Development`, `Testing` and `Docker`. `GET /api/me` echoes the caller. See
  [docs/identity.md](../../docs/identity.md). It runs the outbox relay; with `--migrate` (compose's one-shot
  `payout-migrate`) it applies the migrations and exits.
- **Payout.Worker**: the Kafka consumers (payout requests, the bank's answers) and the payout processor. A web host only so it can answer `/health/live` and
  `/health/ready`.

## Persistence and messaging

- **Write store**: `PayoutDbContext` on PostgreSQL (`ConnectionStrings:PayoutConnection`, database `payout` through
  PgBouncer in transaction mode; no `EnableRetryOnFailure`). Tables: `payouts` (migration `AddPayouts`: unique
  `withdrawal_id`, partial index on `next_attempt_at` for pending payouts, lease columns `locked_by`, `locked_until`,
  `lease_token` as shadow properties; `outcome_unknown` from `AddIdempotentPayouts`; `answer_due_at` from
  `BankOverKafka`; `version`, the aggregate's optimistic concurrency token, bumped by every change. Two concurrency
  tokens: `version` and `lease_token` (claims and fencing). The unit of work turns a failed check into
  `ConcurrencyConflictException`; the API's exception handler answers it with `409`), `outbox_messages` and `inbox_messages`
  (`InitialCreate`). `BankOverKafka` also drops the fake bank's `fake_bank.payments` (created by
  `AddIdempotentPayouts`): the fake bank and its memory moved to the Partners service. Pending payouts carry over: one
  whose last attempt's outcome is unknown is asked again with the same key.
- **Publishing**: `UnitOfWork` maps the aggregate's domain events through `PayoutIntegrationEventMapper` (only the
  outcomes and the bank requests leave the service) and stages them with `IOutbox` in the same `SaveChanges`. The relay runs in Payout.API.
- **Consuming**: consumer group `payout` on `payout.requests` and `partners.bank-payment-results`, behind the inbox (outermost filter, same database);
  failures are retried, then dead-lettered to `payout.dlq` (`Messaging:Consumer`).

## Layout

```text
Payout/
├── src/
│   ├── Core/Payout.Domain/                    # Payouts/: Payout aggregate (Request, Advance, ApplyBankAnswer),
│   │                                          # PayoutRetryPolicy, outcomes, codes, events, IPayoutRepository
│   ├── Application/Payout.Application/        # UseCases/Payouts: RequestPayoutCommand, Answers (RecordBankAnswerCommand),
│   │                                          # queries, Processing (PayoutAttemptRunner, IPayoutClaimStore)
│   ├── Infrastructures/Payout.Infrastructure/ # EF (payouts, claim store with SKIP LOCKED), PayoutProcessor, Kafka
│   └── Presentation/
│       ├── Payout.API/                        # PayoutsController, /api/me, health
│       └── Payout.Worker/                     # consumer + processor, health
└── tests/
    ├── Payout.Domain.UnitTests/               # lifecycle, retry schedule, dependency rule
    ├── Payout.Infrastructure.UnitTests/       # processor + answers (SQLite, fake clock; the test plays the bank), mapper,
    │                                          # outbox, idempotency (timeouts, late/stale/repeated answers, answer vs lease)
    ├── Payout.Infrastructure.IntegrationTests/# Testcontainers PostgreSQL: SKIP LOCKED, leases, outbox atomicity, inbox,
    │                                          # concurrent answers, answer vs a processor's lease
    ├── Payout.API.Tests/                      # read API, payout:read policy, health
    └── Payout.Worker.Tests/                   # consumers through the inbox (requests, bank answers), processor wiring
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
`payout-worker`), layered on `compose.yml` and `compose.postgres.yml`, with `compose.partners.yml` for the bank.

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire (the processor is this service's own code). CI:
[`.github/workflows/payout-ci.yml`](../../.github/workflows/payout-ci.yml).
