# Payout: low-level design

Source: `microservices/Payout`. Detailed reference: [README](../../../microservices/Payout/README.md) (processing
loop, the bank over Kafka, stuck payouts, idempotency); [event contract](../../events.md#payoutresults-payout-in-use);
the bank: [Partners LLD](partners.md);
[idempotency](../../idempotency.md); [wallet design](../../wallet/README.md) (case 6). Shared conventions:
[README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

Payout pays withdrawals out to a bank, the unreliable partner. It stores one `Payout` per withdrawal and asks the bank
**through Kafka only**: each attempt publishes `payout.bank-payment-requested.v1` on `partners.bank-payment-requests`
with the payout id as idempotency key, and the answer comes back on `partners.bank-payment-results` (the fake bank
runs in [Partners](partners.md)). It retries transient failures with exponential backoff and jitter, never retries a
permanent decline, never fails a payout whose outcome is unknown (no answer by the deadline), and reports the outcome
on `payout.results` so Wallet can capture or release the hold.

Owns: the `Payout` aggregate, the database `payout` and the topics `payout.results` and
`partners.bank-payment-requests` (as producer). The bank's idempotency memory (`fake_bank.payments`) is Partners', not
Payout's.

Never:

- moves money in a wallet (Wallet does, from the result);
- fails a payout whose attempt got no answer (the bank may have paid; failing would make Wallet release money that
  left);
- logs or stores the beneficiary reference outside the payout row (the read API masks it to its last four characters);
- offers a write API (read only), uses `LISTEN` or advisory locks (it works through PgBouncer in transaction mode), or
  calls another service or the bank over HTTP or in-process;
- waits on the bank inside a lease: a round only stages a request or records a timeout.

## 2. Project structure

```text
src/
├── Core/Payout.Domain                     Payouts/ (Payout, PayoutStatus, PayoutRetryPolicy, PayoutFailureReasons,
│                                          domain events, IPayoutRepository), SeedWork
├── Application/Payout.Application         UseCases/Payouts: Commands/RequestPayoutCommand, Answers/RecordBankAnswerCommand,
│                                          Queries, Processing (PayoutAttemptRunner, IPayoutClaimStore, PayoutProcessingOptions,
│                                          JitterSource), Monitoring (PendingPayouts, PayoutMonitoringOptions);
│                                          Abstractions/Bank (BankOutcome, BankErrorCodes); IntegrationEvents (contract,
│                                          PayoutTopics, Consumed/PayoutRequestedConsumer + BankPaymentResultConsumer, mapper,
│                                          StableEventId)
├── Infrastructures/Payout.Infrastructure  Persistence/ (PayoutDbContext, PayoutClaimStore, repository, queries, UnitOfWork,
│                                          migrations), Processing/PayoutProcessor, Monitoring/PendingPayoutMonitor,
│                                          Messaging/ConsumerSettings, auth, OpenTelemetry
└── Presentation/
    ├── Payout.API                         PayoutsController (read only), /api/me, health, relay, migrations
    └── Payout.Worker                      consumers (requests, bank answers), processor, monitor; /health/*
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
        DateTime? AnswerDueAt
        Request(...)$ Payout
        IsDue(now) bool
        BeginAttempt(now, policy, answerTimeout) bool
        Succeed(bankReference, now)
        Decline(bankCode, now)
        FailTransiently(errorCode, now, policy, randomSample)
        ApplyUnavailable(attempt, errorCode, now, policy, randomSample) bool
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

- **`Request`** throws `DomainException` only for an empty payout or withdrawal id. Any other broken rule
  (`BrokenRule`: wallet id empty, amount not positive, currency not an ISO 4217 code, beneficiary reference not 1 to 128
  characters, `MaxBeneficiaryRefLength`) creates the payout already `Failed` with `invalid-request` and 0 attempts,
  `LastError` naming the rule (`invalid-wallet-id`, `invalid-amount`, `invalid-currency`, `invalid-beneficiary-ref`)
  and the bad value stored empty, raising `PayoutRequestedDomainEvent` then `PayoutFailedDomainEvent`, so Wallet's saga
  compensates instead of waiting on a dead letter. Bank references and codes are the bank's: kept to 64 characters.
- **`Version`** (`version`, a concurrency token) starts at 1 and goes up with every change; a stale save throws
  `ConcurrencyConflictException`. The lease token (`Fence`) stays as the processors' fence.
- **`Advance(now, policy, answerTimeout, sample)`** decides what a claimed payout does next and returns a
  `PayoutAdvance` (`NotDue`, `Requested`, `RequestedToResolve`, `TimedOut`, `Failed`): past `AnswerDueAt` it records the
  unknown outcome (`timeout`); when due it begins an attempt. Beginning an attempt counts it, sets `OutcomeUnknown = true` and `AnswerDueAt = now + BankTimeout` (also the
  next due time, to notice a missing answer) and raises `PayoutBankPaymentRequestedDomainEvent`: the request. Past
  `MaxAttempts` it starts an attempt only to resolve an unknown outcome; with every earlier answer definitive it fails
  the payout with `attempts-exhausted` instead.
- **`ApplyBankAnswer(outcome, attempt, ...)`** returns a `BankAnswerOutcome`: `Applied`, `Ignored` (final already with
  the same outcome), `Contradicting` (final with another outcome: nothing changes, the published outcome stands) or
  `Stale` (an older attempt, or a 503 for an attempt already answered). Accepted → `Succeeded` with the bank reference;
  declined → `Failed` (`bank-declined`, the bank's code kept as `LastError`); a 503 applies only to the latest attempt
  whose outcome is still unknown, then → `Pending` with
  `NextAttemptAt = now + delay`, or `Failed` (`attempts-exhausted`) after the last attempt; `RecordUnknownOutcome`
  (inside `Advance`, no answer by `AnswerDueAt`: `timeout`) → `Pending`, still unknown, asked again with the same key, never failed.
  Accepted and declined settle a pending payout whatever attempt they name (they are definitive for the key).
- **`PayoutRetryPolicy.DelayAfter`**: `min(MaxDelay, BaseDelay · 2^(n-1))` scaled by a jitter factor in
  `[1 - Jitter, 1]`; default 5 attempts, 2 s, 5 min, 0.5.
- **Domain events**: `PayoutRequestedDomainEvent`, `PayoutAttemptFailedDomainEvent` (internal),
  `PayoutBankPaymentRequestedDomainEvent`, `PayoutSucceededDomainEvent`, `PayoutFailedDomainEvent`; the last three are
  mapped (`PayoutIntegrationEventMapper`).

```mermaid
stateDiagram-v2
    [*] --> Pending: Request (due now)
    [*] --> Failed: Request with a broken rule (invalid-request)
    Pending --> Pending: attempt (request in the outbox, answer due by now + BankTimeout)
    Pending --> Pending: 503 for the latest attempt / no answer by the deadline (next_attempt_at = now + backoff)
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
| `RequestPayoutCommand(WithdrawalId, WalletId, Amount, Currency, BeneficiaryRef)` | `RequestPayoutCommandHandler` | `RequestPayoutResult(PayoutId, Created)`; an existing payout for the withdrawal returns `Created: false`; a request breaking a rule creates a `Failed` payout (`invalid-request`, published); only empty ids throw (`RequestPayoutCommandValidator`, then `payout.dlq`) |
| `GetPayoutQuery(PayoutId)` | `GetPayoutQueryHandler` | `Result<PayoutDto>`, `NotFound` |
| `GetPayoutByWithdrawalQuery(WithdrawalId)` | `GetPayoutByWithdrawalQueryHandler` | `Result<PayoutDto>`, `NotFound` |
| `RecordBankAnswerCommand(PayoutId, Attempt, Outcome, Detail)` | `RecordBankAnswerCommandHandler` | `BankAnswerResult`: `Applied`, `Ignored` (a repeat), `Contradicting` (logged as a warning), `Stale`, from `Payout.ApplyBankAnswer`; `UnknownPayout` (logged, not dead-lettered). Applying an answer fences the row (`IPayoutClaimStore.Fence`: lease ended, new `lease_token`) |
| `PayoutAttemptRunner.RunAsync(claim)` | not a mediator request; run by `PayoutProcessor` per claimed payout in its own scope | `PayoutAttemptOutcome`: `LeaseLost`, `NotDue`, `Requested` (attempt and request staged, from `Payout.Advance`), `TimedOut` (deadline passed, outcome unknown), `Failed` (`attempts-exhausted`), `Error` |

Ports: `IPayoutRepository`, `IPayoutClaimStore` (`ClaimDueAsync`, `LoadClaimedAsync`, `Release`, `Fence`),
`IPayoutQueries`, `IPendingPayoutStatisticsReader` (`UseCases/Payouts/Monitoring/PendingPayouts.cs`, statistics for
the monitor). `BankOutcome` (`Accepted` | `Declined` | `Unavailable`) and `BankErrorCodes` (`timeout`, `unavailable`,
`account-closed`) describe the bank's answers; there is no bank client port: the bank is a pair of topics.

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
| Consumed (same group) | `partners.bank-payment-results` | payoutId | `partners.bank-payment-accepted.v1` (`bankReference`), `-declined.v1` (`code`), `-unavailable.v1` (`code`), each with `payoutId`, `attempt` → `BankPaymentResultConsumer` → `RecordBankAnswerCommand` |
| Published (outbox, relay in Payout.API) | `partners.bank-payment-requests` | payoutId | `payout.bank-payment-requested.v1` (`payoutId`, `attempt`, `amount`, `currency`, `beneficiaryRef`), one per attempt |
| Published (outbox, relay in Payout.API) | `payout.results` | withdrawalId | `payout.succeeded.v1` (`payoutId`, `withdrawalId`, `attempts`, `bankReference`), `payout.failed.v1` (`payoutId`, `withdrawalId`, `attempts`, `reasonCode`: `bank-declined`, `attempts-exhausted` or `invalid-request`) |

Result event ids are stable: `StableEventId.For(eventName, payoutId)` (UUIDv8 over SHA-256), used as the outbox row's
primary key, so a re-run can never stage a second, contradicting result. A bank request's id is
`StableEventId.For(name, "{payoutId}:{attempt}")`: a relayed copy of one attempt is the same event, and each attempt a
new one (Partners' inbox drops copies; its memory answers repeated keys). `occurred-on` is the domain event's time.
Results carry no amount; the bank's own decline code stays in Payout (`lastError`).

## 7. Persistence

`PayoutDbContext` on PostgreSQL (`ConnectionStrings:PayoutConnection`, database `payout`, through PgBouncer):

| Table | Key columns | Indexes and constraints |
|---|---|---|
| `payouts` | id, withdrawal_id, wallet_id, amount, currency, beneficiary_ref, status, attempts, next_attempt_at, answer_due_at, bank_reference, failure_reason, last_error, outcome_unknown, created_at, updated_at, completed_at; shadow lease columns locked_by, locked_until, lease_token | unique `ux_payouts_withdrawal_id`; partial `ix_payouts_due` on `next_attempt_at` where `status = 'Pending'`; `lease_token` is the concurrency token |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

Migrations (`Persistence/Migrations`): `InitialCreate` (outbox, inbox), `AddPayouts`, `AddIdempotentPayouts`
(`outcome_unknown`, which it also sets on pending payouts whose last attempt timed out, erred or never answered; and,
then, `fake_bank.payments`), `BankOverKafka` (`answer_due_at`; drops `fake_bank.payments` and its schema: the bank's
memory moved to Partners). Pending payouts carry over: one whose last outcome is unknown is asked again. Payout.API applies them when `Database:MigrateOnStartup` is true.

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

### Request, attempt, answer, result

```mermaid
sequenceDiagram
    autonumber
    participant K as Kafka payout.requests
    participant C as PayoutRequestedConsumer (inbox)
    participant DB as payout DB
    participant P as PayoutProcessor + PayoutAttemptRunner
    participant R as Outbox relay (API)
    participant B as Partners (fake bank) via Kafka
    participant A as BankPaymentResultConsumer (inbox)
    participant O as payout.results
    K->>C: wallet.payout-requested.v1 (group payout)
    C->>DB: payout for this withdrawal? no-op : INSERT payouts (Pending, due now) + inbox row
    P->>DB: claim due payouts (SKIP LOCKED, lease_token, locked_until = now + Lease)
    P->>DB: BeginAttempt: attempts += 1, outcome_unknown, answer_due_at = now + BankTimeout,<br/>outbox payout.bank-payment-requested.v1 (one SaveChanges, lease checked)
    R->>B: partners.bank-payment-requests (key payoutId)
    B-->>A: partners.bank-payment-results (accepted, declined or unavailable)
    A->>DB: RecordBankAnswerCommand: Succeeded / Failed / due again after backoff,<br/>outbox row, fence the row (new lease_token), inbox row
    R->>O: payout.succeeded.v1 or payout.failed.v1 (key withdrawalId, stable event id)
```

### No answer: unknown outcome, asked again

```mermaid
sequenceDiagram
    autonumber
    participant P as PayoutProcessor
    participant DB as payouts
    participant B as Partners (fake bank) via Kafka
    participant A as BankPaymentResultConsumer
    P->>DB: attempt 1 + request (answer_due_at = now + 30 s)
    P-->>B: payout.bank-payment-requested.v1 (key X, attempt 1)
    Note over B: the bank pays and stores the acceptance,<br/>but sends nothing (a lost answer)
    P->>DB: answer_due_at passed: RecordUnknownOutcome (timeout), next_attempt_at = now + backoff
    P->>DB: attempt 2 + request (same key X)
    P-->>B: payout.bank-payment-requested.v1 (key X, attempt 2)
    B-->>A: stored acceptance re-sent (same event id), names attempt 1
    A->>DB: Succeed (definitive for the key, whatever attempt): nothing paid twice
```

A processor that claimed the payout while the answer was being recorded loses its save (the answer replaced
`lease_token`); an answer recorded while a processor saves fails its own save and the consumer retries, then finds the
payout final or the answer stale.

## 9. Background processing

| Hosted service | Host | What | Schedule, coordination |
|---|---|---|---|
| `PayoutProcessor` | worker (`Payout:Processor:Enabled`) | claims due payouts and runs `PayoutAttemptRunner` for each | every `PollInterval` (1 s) when idle, at once after a full batch; `BatchSize` 10 concurrent; leases make any number of workers safe |
| `PendingPayoutMonitor` | worker (`Payout:Monitoring:Enabled`) | counts pending, stuck and unknown-outcome payouts with one aggregate query; reports gauges | every `Interval` (30 s); logs a warning when the stuck count changes to non-zero |
| Kafka consumers | worker | group `payout` on `payout.requests` and `partners.bank-payment-results` | 5 attempts, then `payout.dlq` |
| Outbox relay | API (`Messaging:Outbox:RelayEnabled`) | publishes `partners.bank-payment-requests` and `payout.results` | batch 50 |

## 10. Configuration

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:PayoutConnection`, `ConnectionStrings:Kafka` | - | |
| `Payout:Processor:{Enabled,MaxAttempts,BaseDelay,MaxDelay,Jitter,BankTimeout,Lease,BatchSize,PollInterval}` | `true`, 5, 2 s, 5 min, 0.5, 30 s, 30 s, 10, 1 s | `BankTimeout` (`PAYOUT_BANK_TIMEOUT` in compose): how long an attempt waits for the answer, two relays and two Kafka hops included; `Lease` covers one short round (a claim and one save) |
| `Payout:Monitoring:{Enabled,StuckAfter,Interval}` | `true`, 15 min (`PAYOUT_STUCK_AFTER` in compose), 30 s | |
| `Messaging:Consumer:{GroupId,DeadLetterTopic,MaxAttempts}` | `payout`, `payout.dlq`, 5 | |
| `Messaging:Outbox:*` | relay on in the API | |
| `Database:MigrateOnStartup`, `Auth:*`, `Observability:*` | | |

Compose: `compose.payout.yml` (`payout-api` on `127.0.0.1:18083`, `payout-worker`); the scripts add `compose.partners.yml`
(the bank). The fake bank's settings are Partners' (`Partners:Bank:*`).

## 11. Error handling and resilience

- **Three kinds of bank answer**: definitive success, definitive failure (decline; or 503 "nothing paid", retried
  until `MaxAttempts`), and unknown (no answer by `answer_due_at`). Unknown is never a failure: it is asked again with
  the same key, past `MaxAttempts` if need be, with the backoff capped at `MaxDelay`. A late accepted or declined
  answer still settles the payout.
- **No crash window around the bank**: the attempt and its request commit in one transaction (outbox), checked against
  the lease token, so there is no moment in which the bank was asked and Payout does not know it. A relayed copy of a
  request has the same event id; a repeated key gets the bank's first definitive answer again.
- **Lease fencing**: `lease_token` as concurrency token; a processor whose lease expired, or whose payout got an answer
  meanwhile (the answer replaces the token), cannot overwrite the outcome.
- **Stale and foreign answers**: a 503 for an older attempt, or one after another answer, is ignored; an answer for a
  final payout changes nothing (a contradicting one is logged as a warning); an answer for an unknown payout is logged
  and ignored, not dead-lettered.
- **Duplicate requests**: the inbox drops a repeated event id; a new event for a known withdrawal is a no-op (unique
  `ux_payouts_withdrawal_id`); a racing insert fails, the consumer retries and finds the payout.
- **Malformed messages** (a request with a non-positive amount, bad currency, empty or too long beneficiary; an answer
  with an empty or too long bank reference) throw in the handler and are dead-lettered to `payout.dlq` after the
  retries.
- **Partners not running**: every attempt times out and the payout stays pending (asked again), watched by
  `PayoutsStuckPending`.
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
- **Health**: `/health/ready` checks the database.

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Payout.Domain.UnitTests` | no | lifecycle, retry schedule, dependency rule |
| `Payout.Infrastructure.UnitTests` | no | `PayoutProcessorTests`, `PayoutIdempotencyTests` (SQLite, fake clock; the test plays the bank: requests staged through the outbox, timeouts, late, stale, repeated and contradicting answers, an answer against a processor's lease), `PendingPayoutMonitorTests`, mapper, unit of work, messaging, migrations up to date |
| `Payout.Infrastructure.IntegrationTests` | yes | Testcontainers PostgreSQL (`PAYOUT_TEST_POSTGRES_IMAGE`): `PayoutClaimStoreTests` (`SKIP LOCKED`, leases, competing processors), `PayoutIdempotencyTests` (concurrent contradicting answers), `PayoutOutboxTests`, `PendingPayoutStatisticsTests` |
| `Payout.API.Tests` | no | `PayoutsApiTests` (read API, masking), `AuthTests` (`payout:read`), host and messaging wiring |
| `Payout.Worker.Tests` | no | `PayoutRequestedConsumerTests` (requests and bank answers through the inbox and processor), host, messaging wiring |

## 14. Known limitations and open issues

- A payout whose bank never answers definitively stays `Pending` forever and keeps Wallet's hold open. The alert shows
  it, but resolution is manual: nothing moves it to a review state.
- The bank is a fake ([Partners](partners.md)); a real bank would be an adapter inside Partners behind the same topics.
- Each attempt costs two outbox relays and two Kafka hops; a lost answer costs `BankTimeout` plus a backoff.
- `payout.succeeded.v1` carries no `amount` / `currency`, so Accounting settles a payout with the amount of Wallet's
  events (an additive optional field is on the development to-do).
- No alert routing (no Alertmanager in the stack).
- The processor polls (no `LISTEN`, by design for PgBouncer), so a new payout waits up to `PollInterval`.
