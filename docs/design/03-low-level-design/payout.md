# Payout: low-level design

Source: `microservices/Payout`. Detailed reference: [README](../../../microservices/Payout/README.md) (processing
loop, fake bank, stuck payouts, idempotency); [event contract](../../events.md#payoutresults-payout-in-use);
[idempotency](../../idempotency.md); [wallet design](../../wallet/README.md) (case 6). Shared conventions:
[README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

Payout pays withdrawals out to a bank, the unreliable partner. It stores one `Payout` per withdrawal, calls the (fake)
bank with the payout id as idempotency key, retries transient failures with exponential backoff and jitter, never
retries a permanent decline, never fails a payout whose outcome is unknown, and reports the outcome on
`payout.results` so Wallet can capture or release the hold.

Owns: the `Payout` aggregate, the database `payout` (including the fake bank's table `fake_bank.payments`) and the
topic `payout.results` (as producer).

Never:

- moves money in a wallet (Wallet does, from the result);
- fails a payout after a timeout or crash mid-call (the bank may have paid; failing would make Wallet release money
  that left);
- logs or stores the beneficiary reference outside the payout row (the read API masks it to its last four characters);
- offers a write API (read only), uses `LISTEN` or advisory locks (it works through PgBouncer in transaction mode), or
  calls another service over HTTP.

## 2. Project structure

```text
src/
├── Core/Payout.Domain                     Payouts/ (Payout, PayoutStatus, PayoutRetryPolicy, PayoutFailureReasons,
│                                          domain events, IPayoutRepository), SeedWork
├── Application/Payout.Application         UseCases/Payouts: Commands/RequestPayoutCommand, Queries, Processing
│                                          (PayoutAttemptRunner, IPayoutClaimStore, PayoutProcessingOptions, JitterSource),
│                                          Monitoring (PendingPayouts, PayoutMonitoringOptions); Abstractions/Bank/IBankClient;
│                                          IntegrationEvents (contract, Consumed/PayoutRequestedConsumer, mapper, StableEventId)
├── Infrastructures/Payout.Infrastructure  Persistence/ (PayoutDbContext, PayoutClaimStore, repository, queries, UnitOfWork,
│                                          migrations), Bank/ (FakeBank, FakeBankLedger, FakeBankPayment, options),
│                                          Processing/PayoutProcessor, Monitoring/PendingPayoutMonitor, auth, OpenTelemetry
└── Presentation/
    ├── Payout.API                         PayoutsController (read only), /api/me, health, relay, migrations
    └── Payout.Worker                      consumer, processor, monitor; /health/*
```

`Payout.API / Payout.Worker → Payout.Infrastructure → Payout.Application → Payout.Domain`. The Domain depends only on
`Mehedi.Core.SharedKernel` (`DomainDependencyTests`).

## 3. Domain model

```mermaid
classDiagram
    class Payout {
        <<aggregate root>>
        Guid Id
        Guid WithdrawalId
        Guid WalletId
        long Amount
        string Currency
        string BeneficiaryRef
        PayoutStatus Status
        int Attempts
        DateTime? NextAttemptAt
        string? BankReference
        string? FailureReason
        string? LastError
        bool OutcomeUnknown
        Request(...)$ Payout
        IsDue(now) bool
        BeginAttempt(now, policy) bool
        Succeed(bankReference, now)
        Decline(bankCode, now)
        FailTransiently(errorCode, now, policy, randomSample)
        RecordUnknownOutcome(errorCode, now, policy, randomSample)
    }
    class PayoutRetryPolicy {
        <<value object>>
        int MaxAttempts
        TimeSpan BaseDelay
        TimeSpan MaxDelay
        double Jitter
        DelayAfter(failedAttempts, randomSample) TimeSpan
    }
    Payout ..> PayoutRetryPolicy
```

- **Invariants** (`DomainException`): ids not empty; amount positive; currency an ISO 4217 code; beneficiary reference
  1 to 128 characters (`MaxBeneficiaryRefLength`); bank reference and codes at most 64 characters; only a `Pending`
  payout changes; an outcome needs a started attempt.
- **`BeginAttempt`** counts the attempt and sets `OutcomeUnknown = true` before the call. Past `MaxAttempts` it starts
  an attempt only to resolve an unknown outcome; with every earlier answer definitive it fails the payout with
  `attempts-exhausted` instead.
- **Outcomes**: `Succeed` → `Succeeded` with the bank reference; `Decline` → `Failed` (`bank-declined`, the bank's
  code kept as `LastError`); `FailTransiently` (a definitive "not processed", 503) → `Pending` with
  `NextAttemptAt = now + delay`, or `Failed` (`attempts-exhausted`) after the last attempt; `RecordUnknownOutcome`
  (timeout, unexpected error) → `Pending`, still unknown, asked again with the same key, never failed.
- **`PayoutRetryPolicy.DelayAfter`**: `min(MaxDelay, BaseDelay · 2^(n-1))` scaled by a jitter factor in
  `[1 - Jitter, 1]`; default 5 attempts, 2 s, 5 min, 0.5.
- **Domain events**: `PayoutRequestedDomainEvent`, `PayoutAttemptFailedDomainEvent` (internal),
  `PayoutSucceededDomainEvent`, `PayoutFailedDomainEvent`; only the last two are mapped (`PayoutIntegrationEventMapper`).

```mermaid
stateDiagram-v2
    [*] --> Pending: Request (due now)
    Pending --> Pending: 503 / timeout / error (next_attempt_at = now + backoff)
    Pending --> Succeeded: bank accepted
    Pending --> Failed: bank declined (bank-declined)
    Pending --> Failed: out of attempts, last answer definitive (attempts-exhausted)
    Succeeded --> [*]
    Failed --> [*]
```

## 4. Application layer

Pipeline: `LoggingBehavior` (Mehedi.Application.SharedKernel) → `ValidationBehavior` (local; no validators are
registered today: input is checked by the aggregate).

| Request or component | Handler | Result |
|---|---|---|
| `RequestPayoutCommand(WithdrawalId, WalletId, Amount, Currency, BeneficiaryRef)` | `RequestPayoutCommandHandler` | `RequestPayoutResult(PayoutId, Created)`; an existing payout for the withdrawal returns `Created: false`; invalid input throws `DomainException` (retried, then `payout.dlq`) |
| `GetPayoutQuery(PayoutId)` | `GetPayoutQueryHandler` | `Result<PayoutDto>`, `NotFound` |
| `GetPayoutByWithdrawalQuery(WithdrawalId)` | `GetPayoutByWithdrawalQueryHandler` | `Result<PayoutDto>`, `NotFound` |
| `PayoutAttemptRunner.RunAsync(claim)` | not a mediator request; run by `PayoutProcessor` per claimed payout in its own scope | `PayoutAttemptOutcome`: `LeaseLost`, `NotDue`, `Succeeded`, `Failed`, `RetryScheduled`, `Error` |

Ports: `IPayoutRepository` (`FindIdByWithdrawalAsync`, `Add`), `IPayoutClaimStore` (`ClaimDueAsync`,
`LoadClaimedAsync`, `Release`), `IBankClient.PayAsync(BankPayoutRequest)` → `BankPayoutResponse` with `BankOutcome`
`Accepted` | `Declined` | `Unavailable`, `IPayoutQueries`, `IPendingPayoutStatisticsReader` (`UseCases/Payouts/Monitoring/PendingPayouts.cs`, statistics for the monitor).

## 5. API

Read only, for operators, demos and E2E checks. Reference: [README, Hosts](../../../microservices/Payout/README.md#hosts).

| Method | Route | Permission | Success | Errors |
|---|---|---|---|---|
| `GET` | `/api/payouts/{payoutId}` | `payout:read` | `200` payout | `404` |
| `GET` | `/api/payouts?withdrawalId={id}` | `payout:read` | `200` the withdrawal's payout | `400` (no UUID), `404` |
| `GET` | `/api/me` | signed in | `200` caller echo | `401` |

Body: `payoutId`, `withdrawalId`, `walletId`, `amount`, `currency`, `beneficiaryRef` (masked), `status`, `attempts`,
`nextAttemptAt`, `bankReference`, `failureReason`, `lastError`, `createdAt`, `updatedAt`, `completedAt`. No
`Idempotency-Key`: nothing is written over HTTP.

## 6. Messaging

| Direction | Topic | Key | Events |
|---|---|---|---|
| Consumed (group `payout`, inbox, dead letters `payout.dlq`) | `payout.requests` | withdrawalId | `wallet.payout-requested.v1` → `PayoutRequestedConsumer` → `RequestPayoutCommand` |
| Published (outbox, relay in Payout.API) | `payout.results` | withdrawalId | `payout.succeeded.v1` (`payoutId`, `withdrawalId`, `attempts`, `bankReference`), `payout.failed.v1` (`payoutId`, `withdrawalId`, `attempts`, `reasonCode`: `bank-declined` or `attempts-exhausted`) |

Result event ids are stable: `StableEventId.For(eventName, payoutId)` (UUIDv8 over SHA-256), used as the outbox row's
primary key, so a re-run can never stage a second, contradicting result. `occurred-on` is the domain event's time.
Results carry no amount; the bank's own decline code stays in Payout (`lastError`).

## 7. Persistence

`PayoutDbContext` on PostgreSQL (`ConnectionStrings:PayoutConnection`, database `payout`, through PgBouncer):

| Table | Key columns | Indexes and constraints |
|---|---|---|
| `payouts` | id, withdrawal_id, wallet_id, amount, currency, beneficiary_ref, status, attempts, next_attempt_at, bank_reference, failure_reason, last_error, outcome_unknown, created_at, updated_at, completed_at; shadow lease columns locked_by, locked_until, lease_token | unique `ux_payouts_withdrawal_id`; partial `ix_payouts_due` on `next_attempt_at` where `status = 'Pending'`; `lease_token` is the concurrency token |
| `fake_bank.payments` | idempotency_key, amount, currency, calls, outcome, bank_reference, code, first_call_at, answered_at | one row per key; written by `FakeBankLedger` in its own transactions |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

Migrations (`Persistence/Migrations`): `InitialCreate` (outbox, inbox), `AddPayouts`, `AddIdempotentPayouts`
(`outcome_unknown`, which it also sets on pending payouts whose last attempt timed out, erred or never answered; and
`fake_bank.payments`). Payout.API applies them when `Database:MigrateOnStartup` is true.

**Claim** (`PayoutClaimStore`, one statement, its own transaction):

```sql
UPDATE payouts AS p
SET locked_by = @processor, locked_until = @locked_until, lease_token = @token
WHERE p.id = ANY(ARRAY(
    SELECT id FROM payouts
    WHERE status = @pending
      AND next_attempt_at <= @now
      AND (locked_until IS NULL OR locked_until <= @now)
    ORDER BY next_attempt_at
    LIMIT @limit
    FOR UPDATE SKIP LOCKED))
RETURNING p.id
```

`ARRAY(...)` makes the planner run the locking subquery once, so `LIMIT` is honoured. Every later save checks `lease_token`, so a processor that lost its lease saves nothing.

## 8. Key sequences

### Request, claim, attempt, result

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka payout.requests
    participant C as PayoutRequestedConsumer (inbox)
    participant DB as payout DB
    participant P as PayoutProcessor
    participant A as PayoutAttemptRunner
    participant B as FakeBank (fake_bank.payments)
    participant R as Outbox relay (API)
    participant O as payout.results
    K->>C: wallet.payout-requested.v1 (group payout)
    C->>DB: payout for this withdrawal? no-op : INSERT payouts (Pending, due now) + inbox row
    loop every PollInterval, or at once after a full batch
        P->>DB: claim due payouts (SKIP LOCKED, lease_token, locked_until = now + Lease)
        P->>A: RunAsync(claim) per payout, own scope, up to BatchSize in parallel
        A->>DB: lease still ours and due? BeginAttempt: attempts += 1, outcome_unknown = true, SAVE
        A->>B: PayAsync(key = payoutId), timeout BankTimeout
        alt accepted
            A->>DB: Succeeded + outbox payout.succeeded.v1, release lease (one SaveChanges)
        else declined
            A->>DB: Failed (bank-declined) + outbox payout.failed.v1
        else 503
            A->>DB: Pending, next_attempt_at = now + backoff (or Failed attempts-exhausted)
        else timeout or error
            A->>DB: Pending, outcome_unknown, next_attempt_at = now + backoff (never failed)
        end
    end
    R->>O: publish (key withdrawalId, stable event id)
```

### Lease handover and crash recovery

```mermaid
sequenceDiagram
    autonumber
    participant P1 as Processor 1
    participant DB as payouts
    participant B as Bank
    participant P2 as Processor 2
    P1->>DB: claim payout X (lease_token T1)
    P1->>DB: attempt saved, outcome_unknown = true
    P1->>B: PayAsync(key X) ... hangs or the process dies
    Note over P1,DB: lease expires (Lease, 30 s; must exceed 2 x BankTimeout)
    P2->>DB: claim payout X (lease_token T2)
    P2->>DB: attempt saved
    P2->>B: PayAsync(key X): the bank returns its first definitive answer, pays nothing twice
    P2->>DB: record outcome + outbox row (checks T2)
    P1-->>DB: late save with T1 fails the concurrency check: nothing changes
```

## 9. Background processing

| Hosted service | Host | What | Schedule, coordination |
|---|---|---|---|
| `PayoutProcessor` | worker (`Payout:Processor:Enabled`) | claims due payouts and runs `PayoutAttemptRunner` for each | every `PollInterval` (1 s) when idle, at once after a full batch; `BatchSize` 10 concurrent; leases make any number of workers safe |
| `PendingPayoutMonitor` | worker (`Payout:Monitoring:Enabled`) | counts pending, stuck and unknown-outcome payouts with one aggregate query; reports gauges | every `Interval` (30 s); logs a warning when the stuck count changes to non-zero |
| Kafka consumer | worker | group `payout` on `payout.requests` | 5 attempts, then `payout.dlq` |
| Outbox relay | API (`Messaging:Outbox:RelayEnabled`) | publishes `payout.results` | batch 50 |

## 10. Configuration

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:PayoutConnection`, `ConnectionStrings:Kafka` | - | |
| `Payout:Processor:{Enabled,MaxAttempts,BaseDelay,MaxDelay,Jitter,BankTimeout,Lease,BatchSize,PollInterval}` | `true`, 5, 2 s, 5 min, 0.5, 5 s, 30 s, 10, 1 s | `Lease` must exceed twice `BankTimeout` |
| `Payout:Monitoring:{Enabled,StuckAfter,Interval}` | `true`, 15 min (`PAYOUT_STUCK_AFTER` in compose), 30 s | |
| `Payout:FakeBank:{FailureRate,DeclineShare,Latency,HangFor,Seed}` | 0.2, 0.2, 50 ms, 30 s, none | demo prefixes `FAIL-`, `FLAKY-`, `OK-` ignore `FailureRate` |
| `Messaging:Consumer:{GroupId,DeadLetterTopic,MaxAttempts}` | `payout`, `payout.dlq`, 5 | |
| `Messaging:Outbox:*` | relay on in the API | |
| `Database:MigrateOnStartup`, `Auth:*`, `Observability:*` | | |

Compose: `compose.payout.yml` (`payout-api` on `127.0.0.1:18083`, `payout-worker`).

## 11. Error handling and resilience

- **Three kinds of bank answer**: definitive success, definitive failure (decline; or 503 "nothing paid", retried
  until `MaxAttempts`), and unknown (timeout, unexpected exception). Unknown is never a failure: it is asked again with
  the same key, past `MaxAttempts` if need be, with the backoff capped at `MaxDelay`.
- **Crash windows**: the attempt and `outcome_unknown` are committed before the call, so a crash mid-call is resolved
  by asking again; a crash after the call but before the save repeats the call, which the bank's durable idempotency
  answers with its first answer; the status change and the outbox row commit together.
- **Lease fencing**: `lease_token` as concurrency token; a processor whose lease expired cannot overwrite another's
  outcome. The bank call is made with the payout id from any processor, so a takeover pays nothing twice.
- **Duplicate requests**: the inbox drops a repeated event id; a new event for a known withdrawal is a no-op (unique
  `ux_payouts_withdrawal_id`); a racing insert fails, the consumer retries and finds the payout.
- **Malformed requests** (non-positive amount, bad currency, empty or too long beneficiary) throw in the handler and
  are dead-lettered to `payout.dlq` after the retries.
- **The fake bank's idempotency** (`fake_bank.payments`): the first definitive answer for a key wins (one conditional
  `UPDATE ... WHERE outcome IS NULL`); a 503 is not remembered, the call count is; a known key with another amount or
  currency is declined `idempotency-key-reused`.
- **Compensation** is Wallet's: on `payout.failed.v1` it releases the hold.

## 12. Observability

- **Metrics** (meter `Payout`, observable gauges from `PendingPayoutMonitor`): `payout.pending.count`,
  `payout.pending.stuck.count`, `payout.pending.outcome_unknown.count`, `payout.pending.oldest.age`,
  `payout.pending.stuck.threshold`. A count older than five intervals is not reported (series go stale). Every replica
  reports the same table: aggregate with `max`. Plus the outbox relay's `outbox.*` and the standard instruments.
- **Alert**: `PayoutsStuckPending` in `devops/observability/alerts/payout.rules.yml`:
  `max(payout_pending_stuck_count) > 0` for 2 minutes, severity `warning`. Shown in Prometheus and Grafana (*Wallet
  services* dashboard); there is no Alertmanager, so it is not sent anywhere.
- **Traces**: OpenTelemetry over OTLP, sources `Payout`, `Mehedi.EventBus`, `Npgsql`.
- **Logs**: ids, attempts, codes and next attempt time; never the beneficiary reference.
- **Health**: `/health/ready` checks the database (`db`).

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Payout.Domain.UnitTests` | no | lifecycle, retry schedule, dependency rule |
| `Payout.Infrastructure.UnitTests` | no | processor on SQLite with a fake clock and a scripted bank, fake bank, mapper, outbox, idempotency (lease expiry mid-call, crash after the bank call, timeouts) |
| `Payout.Infrastructure.IntegrationTests` | yes | Testcontainers PostgreSQL (`PAYOUT_TEST_POSTGRES_IMAGE`): `SKIP LOCKED`, leases, outbox atomicity, inbox, fake bank under concurrent calls, lease handover, crash recovery |
| `Payout.API.Tests` | no | read API, `payout:read` policy, health |
| `Payout.Worker.Tests` | no | consumer through the inbox, processor wiring |

## 14. Known limitations and open issues

- A payout whose bank never answers definitively stays `Pending` forever and keeps Wallet's hold open. The alert shows
  it, but resolution is manual: nothing moves it to a review state.
- The bank is a fake, in-process in Payout.Worker; its table `fake_bank.payments` keeps rows forever.
- `payout.succeeded.v1` carries no `amount` / `currency`, so Accounting settles a payout with the amount of Wallet's
  events (an additive optional field is on the development to-do).
- No alert routing (no Alertmanager in the stack).
- The processor polls (no `LISTEN`, by design for PgBouncer), so a new payout waits up to `PollInterval`.
