# Partners: low-level design

Source: `microservices/Partners`. Detailed reference: [README](../../../microservices/Partners/README.md) (both fakes,
idempotency, the ADR "partners behind Kafka"); [event contract](../../events.md#partnerscard-charge-requests-wallet-in-use);
[idempotency](../../idempotency.md); callers: [Wallet](wallet.md) (top-ups) and [Payout](payout.md) (withdrawals).
Shared conventions: [README](README.md#shared-conventions-net-services).

## 1. Purpose and boundaries

Partners stands in for the outside world: the card network Wallet charges for a top-up and the bank Payout pays
withdrawals out to. Wallet and Payout reach it **only through Kafka**: one request topic and one result topic per
partner, keyed by the partner's idempotency key (the top-up id, the payout id). Each fake keeps its memory in the
`partners` database, so a repeated request (a redelivery, a retry after a timeout, a restarted caller) gets the first
answer again and nothing is charged or paid twice.

Owns: the `CardCharge` and `BankPayment` aggregates, the database `partners` (`fake_card.charges`,
`fake_bank.payments`) and the topics `partners.card-charge-results` and `partners.bank-payment-results` (as producer).

Never:

- offers an HTTP API (a worker only; the tables can be read with SQL);
- stores or logs the beneficiary reference (read for its demo prefix only) or any card data (there is none);
- decides anything for the callers: Wallet credits or declines the top-up, Payout owns the retries and the timeout.

## 2. Project structure

```text
src/
├── Core/Partners.Domain                     CardCharges/ (CardCharge, CardChargeOutcome, CardRepeat, CardDeclineReasons,
│                                            FakeCardRules, events, ICardChargeRepository), BankPayments/ (BankPayment,
│                                            BankPaymentOutcome, BankBehaviour, BankCall, BankCodes, FakeBankRules,
│                                            events, IBankPaymentRepository), SeedWork (AggregateRoot, DomainException,
│                                            ConcurrencyConflictException, Money)
├── Application/Partners.Application         UseCases/CardCharges (ChargeCardCommand, CardGatewayOptions),
│                                            UseCases/BankPayments (PayToBankCommand, FakeBankOptions), Randomness
│                                            (BankRandomSource, CardRandomSource), IntegrationEvents (contract,
│                                            PartnersTopics, Consumed/PartnerRequestConsumers, mapper, StableEventId)
├── Infrastructures/Partners.Infrastructure  Persistence/ (PartnersDbContext, configurations, repositories, UnitOfWork
│                                            with re-arm, migrations), Messaging/ConsumerSettings, OpenTelemetry
└── Presentation/Partners.Worker             consumers + outbox relay + migrations; /health/* only
```

`Partners.Worker → Partners.Infrastructure → Partners.Application → Partners.Domain`. The Domain depends only on
`Mehedi.Core.SharedKernel` (`DomainDependencyTests`).

## 3. Domain model

| Aggregate | Key | State | Behaviour |
|---|---|---|---|
| `CardCharge` | `TopUpId` (= `Id`) | `WalletId`, `Amount` (`Money`), `Outcome` (`Approved` / `Declined`), `Reference` (`fake-card-{topUpId:N}`), `ReasonCode`, `Requests`, `FirstRequestedAt`, `AnsweredAt`, `Version` | `Charge(topUpId, walletId, Money amount, decline, now)` decides once and raises the answer; `Repeat(Money amount, now)` returns a `CardRepeat` (`Repeated` / `KeyMismatch`, outcome, reason): it re-raises the stored answer with its original time, or raises a not-stored decline `idempotency-key-mismatch` for another amount or currency |
| `BankPayment` | `IdempotencyKey` (= `Id`, the payout id) | `Amount` (`Money`), `Calls`, `Outcome` (`Accepted` / `Declined`, or none yet), `BankReference` (`FB-` + 16 hex), `Code`, `AnsweredAttempt`, `FirstCallAt`, `AnsweredAt`, `Version` | `Open(payoutId, Money amount, now)`; `Call(attempt, Money amount, decide, now)` counts the call, then answers (below) and returns a `BankCall` (`Decided` / `Repeated` / `KeyReused`, the behaviour when decided) |

`BankPayment.Call`:

- another amount or currency for a known key → declined `idempotency-key-reused` (not stored);
- a key with a definitive answer → that answer raised again;
- otherwise `FakeBankRules.Decide(beneficiaryRef, calls, failureRate, declineShare, ...)` picks a `BankBehaviour`:
  `Accept` and `Decline` (`account-closed`) are stored and raised; `Unavailable` (`unavailable`, a 503) is raised, not
  stored; `LoseAnswer` stores an acceptance and raises **nothing** (the caller's timeout case).

`FakeBankRules` (pure, random numbers as parameters): `FAIL-` always declines, `FLAKY-` is unavailable on calls 1-2
and accepted from call 3, `OK-` always accepts (case-insensitive, ignoring `FailureRate`); anything else fails with
probability `failureRate`, a `declineShare` of the failures being declines and the rest half lost answers, half 503s.

Domain events: `CardChargeApprovedDomainEvent`, `CardChargeDeclinedDomainEvent` (with `Stored`),
`BankPaymentAcceptedDomainEvent`, `BankPaymentDeclinedDomainEvent` (with `Stored`), `BankPaymentUnavailableDomainEvent`.
All are mapped (`PartnersIntegrationEventMapper`).

```mermaid
stateDiagram-v2
    state "BankPayment (one per payout id)" as BP {
        [*] --> Open: first call
        Open --> Open: unavailable (503, not stored; calls += 1)
        Open --> Accepted: accept (answered) or lost answer (stored, nothing sent)
        Open --> Declined: decline (account-closed)
        Accepted --> Accepted: later call: stored answer re-sent
        Declined --> Declined: later call: stored answer re-sent
    }
```

A `CardCharge` is final from its first request: `Approved` or `Declined`, re-sent for every repeat.

`Money` (`SeedWork`) is a value object (`Create` checks a positive amount and an upper-case ISO 4217 code; the
validators reuse `Money.IsCurrencyCode`), mapped as an EF complex property on the same `amount` / `currency` columns.
Both aggregates carry a `version` concurrency token bumped by every change (`Repeat` and `Call` are read-modify-write
too); the unit of work turns a stale version or a duplicate key into `ConcurrencyConflictException`, and the
consumer's retry reloads.

## 4. Application layer

Pipeline: `LoggingBehavior` (Mehedi.Application.SharedKernel) → `ValidationBehavior` (local) → handler.

| Request | Validator | Handler | Result |
|---|---|---|---|
| `ChargeCardCommand(TopUpId, WalletId, Amount, Currency)` | ids not empty, amount > 0, currency 3 letters | `ChargeCardCommandHandler`: first request → `CardCharge.Charge` (declined when `FakeCardRules.Declines(DeclineRate, sample)` for a `CardRandomSource` sample); a known id → `Repeat` | `CardChargeResult(Outcome, ReasonCode, Repeated)` |
| `PayToBankCommand(PayoutId, Attempt, Amount, Currency, BeneficiaryRef)` | id not empty, attempt > 0, amount > 0, currency 3 letters, beneficiary 1-128 characters | `PayToBankCommandHandler`: finds or opens the `BankPayment`, `Call` with `FakeBankRules.Decide` and two `BankRandomSource` samples | `BankPaymentResult(Result, Behaviour, Calls)` (`Result` from `BankCall`; `Behaviour` null for a re-sent or refused answer) |

A failed validation throws: the consumer retries, then dead-letters to `partners.dlq`. Ports: `ICardChargeRepository`,
`IBankPaymentRepository`, `IUnitOfWork`, `IIntegrationEventMapper`, `TimeProvider`.

## 5. API

None. Partners is a worker; Wallet and Payout learn everything from the result topics. The fakes' tables can be read
with SQL. An operator read API (`GET /api/card-charges/{topUpId}`, `GET /api/bank-payments/{payoutId}`) would be easy
to add; nothing needs it yet.

## 6. Messaging

| Direction | Topic | Key | Events |
|---|---|---|---|
| Consumed (group `partners`, inbox, dead letters `partners.dlq`) | `partners.card-charge-requests` | topUpId | `wallet.card-charge-requested.v1` → `CardChargeRequestedConsumer` → `ChargeCardCommand` |
| Consumed (same group) | `partners.bank-payment-requests` | payoutId | `payout.bank-payment-requested.v1` → `BankPaymentRequestedConsumer` → `PayToBankCommand` |
| Published (outbox, relay in Partners.Worker) | `partners.card-charge-results` | topUpId | `partners.card-charge-approved.v1` (`topUpId`, `amount`, `currency`, `cardReference`), `partners.card-charge-declined.v1` (`topUpId`, `amount`, `currency`, `reasonCode`) |
| Published (same) | `partners.bank-payment-results` | payoutId | `partners.bank-payment-accepted.v1` (`payoutId`, `attempt`, `bankReference`), `-declined.v1` (`code`), `-unavailable.v1` (`code`) |

Event ids (`StableEventId`, UUIDv8 over SHA-256): a stored answer's id derives from the event name and the key, so a
re-sent answer is the same event and the callers' inboxes drop it; a 503's from the payout id and the attempt; a
not-stored refusal (`idempotency-key-mismatch`, `idempotency-key-reused`) gets a new UUIDv7. `occurred-on` is when the
answer was decided, also when it is re-sent. `attempt` of an accepted or declined answer is the attempt it was first
given for.

## 7. Persistence

`PartnersDbContext` on PostgreSQL (`ConnectionStrings:PartnersConnection`, database `partners`, role `partners`,
through PgBouncer in transaction mode; no `EnableRetryOnFailure`). Migration `InitialCreate`:

| Table | Columns | Keys |
|---|---|---|
| `fake_card.charges` | top_up_id, wallet_id, amount, currency, outcome, reference, reason_code, requests, first_requested_at, answered_at | PK `top_up_id` |
| `fake_bank.payments` | idempotency_key, amount, currency, calls, outcome, bank_reference, code, answered_attempt, first_call_at, answered_at | PK `idempotency_key` (the payout id); no beneficiary column |
| `outbox_messages`, `inbox_messages` | Mehedi.EventBus.Outbox | PK event id |

The primary keys back the "one row per key" rule: two first requests racing for one key cannot both insert; the loser
fails, the consumer retries and finds the row. Requests are keyed by that same id, so they arrive in order anyway.

**Re-arm** (`UnitOfWork`): staging a re-sent answer finds its stable event id in `outbox_messages` already. A row still
pending is left alone; a published or dead-lettered one is queued again with a fresh attempt count; a row the retention
cleanup deleted is staged anew. The fake's memory, the answer's outbox row and the inbox row commit in one
`SaveChanges`: an answer leaves if, and only if, it was kept.

## 8. Key sequences

### Card charge (top-up)

```mermaid
sequenceDiagram
    autonumber
    participant W as Wallet (outbox)
    participant K as Kafka
    participant C as CardChargeRequestedConsumer (inbox)
    participant DB as partners DB
    participant R as Outbox relay (Partners.Worker)
    W->>K: wallet.card-charge-requested.v1 on partners.card-charge-requests (key topUpId)
    K->>C: group partners
    C->>DB: fake_card.charges row for topUpId? Repeat : Charge (approve, or decline by FakeCardRules at DeclineRate)
    C->>DB: answer staged in outbox_messages (stable id) + inbox row, one SaveChanges
    R->>K: partners.card-charge-approved.v1 / -declined.v1 on partners.card-charge-results
    K-->>W: Wallet.Worker credits or declines the top-up
    Note over C,DB: a repeated request for the same top-up id re-arms the stored answer:<br/>same event id, nothing charged twice
```

### Bank payment, with a lost answer

```mermaid
sequenceDiagram
    autonumber
    participant P as Payout (outbox)
    participant K as Kafka
    participant B as BankPaymentRequestedConsumer (inbox)
    participant DB as partners DB
    participant R as Outbox relay
    P->>K: payout.bank-payment-requested.v1 (key payoutId, attempt 1)
    K->>B: group partners
    B->>DB: Open + Call: FakeBankRules says LoseAnswer → stored Accepted, nothing staged
    Note over P: no answer by BankTimeout: unknown outcome, backoff
    P->>K: payout.bank-payment-requested.v1 (same key, attempt 2)
    K->>B: group partners
    B->>DB: Call: definitive answer known → raise it again (attempt 1, original time)
    B->>DB: outbox row (stable id) + inbox row
    R->>K: partners.bank-payment-accepted.v1 on partners.bank-payment-results
    K-->>P: Payout succeeds the payout: paid once
```

A `FLAKY-` payout gets `partners.bank-payment-unavailable.v1` for attempts 1 and 2 (not stored, call count kept) and
`-accepted.v1` on attempt 3.

## 9. Background processing

| Hosted service | What | Coordination |
|---|---|---|
| Kafka consumers (Mehedi.EventBus) | group `partners` on the two request topics | 5 attempts, then `partners.dlq` |
| Outbox relay (Mehedi.EventBus.Outbox) | publishes the answers; here in the worker (`Messaging:Outbox:RelayEnabled`), as there is no API | leases, batch 50, ordered per key |
| Migrations | applied once by `partners-migrate` (`--migrate`) in compose; on start when `Database:MigrateOnStartup` | |

## 10. Configuration

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:PartnersConnection`, `ConnectionStrings:Kafka` | - | |
| `Partners:CardGateway:{DeclineRate,Seed}` | 0, none | share of new charges declined (`PARTNERS_CARD_DECLINE_RATE`) |
| `Partners:Bank:{FailureRate,DeclineShare,Seed}` | 0.2, 0.2, none | `PARTNERS_BANK_FAILURE_RATE`, `PARTNERS_BANK_DECLINE_SHARE`, `PARTNERS_BANK_SEED` |
| `Messaging:Consumer:{Enabled,GroupId,DeadLetterTopic,MaxAttempts}` | `true`, `partners`, `partners.dlq`, 5 | off in `Testing` |
| `Messaging:Outbox:{RelayEnabled,BatchSize,MaxAttempts}` | `true`, 50, 10 | off in `Testing` |
| `Database:MigrateOnStartup`, `Observability:*` | | |

Compose: `compose.partners.yml` (`partners-worker`, no host port); `up.sh` adds it with `wallet` or `payout`, and
`all` includes it. IDE: `http://localhost:5885/health/live`.

## 11. Error handling and resilience

- **Redeliveries**: the inbox drops a repeated event id in the same transaction as the fake's memory and the answer.
- **Repeated keys under new event ids** (Payout's retries, a restarted caller): the stored answer is re-sent under its
  stable id; nothing is charged or paid twice.
- **Key misuse**: a known key with another amount or currency is refused (`idempotency-key-mismatch`,
  `idempotency-key-reused`) and not stored; the first answer stands.
- **Malformed requests**: validation fails, retried, then `partners.dlq`.
- **Crash between steps**: nothing outside the transaction; a crash before the commit leaves no memory and no answer,
  and the redelivered request is handled afresh.
- **Lost answers** are on purpose (the bank's `LoseAnswer`): the caller's timeout and same-key retry recover them.

## 12. Observability

- **Traces**: OpenTelemetry over OTLP, sources `Partners`, `Mehedi.EventBus` (consume and publish spans, W3C context
  from the request), `Npgsql`; off in `Testing`.
- **Metrics**: meter `Partners`, the outbox relay's `Mehedi.EventBus.Outbox`, runtime and Npgsql instruments.
- **Logs**: ids, attempts, call counts and behaviours; never the beneficiary reference.
- **Health**: `/health/live` (process) and `/health/ready` (database check `db`).
- **Alerts**: none here; the callers watch the long tails (Wallet's `TopUpsStuckPending`, Payout's
  `PayoutsStuckPending`).

## 13. Testing

| Project | Docker | Covers |
|---|---|---|
| `Partners.Domain.UnitTests` | no | `AggregateTests` (both aggregates, fake bank rules), `DomainDependencyTests` |
| `Partners.Infrastructure.UnitTests` | no | both fakes end to end on SQLite: `CardGatewayTests` (stable ids, decline rate, re-arm of a published answer, pending answer left alone, mismatch, inbox), `FakeBankTests` (`OK-`, `FAIL-`, `FLAKY-`, lost answer, reused key, beneficiary not stored), `MapperAndMessagingTests`, `WriteModelTests` (migrations up to date) |
| `Partners.Infrastructure.IntegrationTests` | yes | `PartnersPostgresTests` on Testcontainers PostgreSQL (`PARTNERS_TEST_POSTGRES_IMAGE`): migrations, a bank request round trip through inbox and outbox with a re-sent answer |
| `Partners.Worker.Tests` | no | `ConsumerTests` (requests through the inbox, answers staged), `HostTests` (health, nothing runs in `Testing`) |

CI: `.github/workflows/partners-ci.yml`. The storyline E2E drives both fakes through Wallet and Payout.

## 14. Known limitations and open issues

- Both partners are fakes; a real one would be an outbound adapter inside Partners behind the same topics (webhooks or
  polling feeding the result topics), with no change in Wallet or Payout.
- The card gateway approves everything by default; there is no settlement of card money to the bank (see Accounting's
  open points).
- `fake_card.charges` and `fake_bank.payments` keep their rows forever.
- No operator read API; inspect the tables with SQL.
