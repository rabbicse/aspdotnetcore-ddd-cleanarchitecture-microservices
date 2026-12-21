# Partners service

> **Status: implemented.** The fake card gateway (case 3, top-ups) and the fake bank (case 6, payouts), moved out of
> Wallet and Payout. See the [wallet design](../../docs/wallet/README.md) and the [event contract](../../docs/events.md).

Stands in for the outside world: the card network Wallet charges for a top-up and the bank Payout pays withdrawals out
to. Wallet and Payout reach it **only through Kafka**: a request topic and a result topic per partner, keyed by the
partner's idempotency key (the top-up id, the payout id). It keeps each fake's memory in its own PostgreSQL database,
so a repeated request (a redelivery, a retry after a timeout, a restarted caller) gets the first answer again and
nothing is charged or paid twice.

Pattern it teaches: an unreliable partner behind asynchronous request/result messaging; idempotency keys honoured by
the partner; stable event ids, so a re-sent answer is the same event.

Owns: `CardCharge` (`fake_card.charges`), `BankPayment` (`fake_bank.payments`). No HTTP API.

## Topics

Consumes (group `partners`, behind the inbox; dead letters `partners.dlq`):

| Topic | Key | Events |
|---|---|---|
| `partners.card-charge-requests` | topUpId | `wallet.card-charge-requested.v1` (`topUpId`, `walletId`, `amount`, `currency`) |
| `partners.bank-payment-requests` | payoutId | `payout.bank-payment-requested.v1` (`payoutId`, `attempt`, `amount`, `currency`, `beneficiaryRef`) |

Produces (through the transactional outbox):

| Topic | Key | Events |
|---|---|---|
| `partners.card-charge-results` | topUpId | `partners.card-charge-approved.v1` (`topUpId`, `amount`, `currency`, `cardReference`), `partners.card-charge-declined.v1` (`topUpId`, `amount`, `currency`, `reasonCode`: `card-declined`, `idempotency-key-mismatch`) |
| `partners.bank-payment-results` | payoutId | `partners.bank-payment-accepted.v1` (`payoutId`, `attempt`, `bankReference`), `partners.bank-payment-declined.v1` (`payoutId`, `attempt`, `code`: `account-closed`, `idempotency-key-reused`), `partners.bank-payment-unavailable.v1` (`payoutId`, `attempt`, `code`: `unavailable`) |

Headers as everywhere (`event-name`, `event-id`, `occurred-on`, W3C trace context). `occurred-on` is when the answer
was decided, also when it is re-sent. The full contract, payload types included, is in [docs/events.md](../../docs/events.md).

## The fake card gateway

`Partners.Domain/CardCharges/CardCharge.cs` and `FakeCardRules.cs` (the decline rule), use case `ChargeCardCommand`,
settings `Partners:CardGateway`:

| Setting | Default | Meaning |
|---|---|---|
| `DeclineRate` | 0 | Share of new charges declined (`card-declined`); 0 approves every charge, as the in-process fake did |
| `Seed` | none | Fixed seed for the random declines |

- The first request for a top-up id decides the answer and keeps it in `fake_card.charges` (top-up id, wallet id,
  amount, currency, outcome, reference `fake-card-{topUpId:N}` or reason code, request count, first request and answer
  times).
- The same top-up id with the same amount and currency again: the stored answer is **re-sent** under the same event
  id; nothing is charged twice.
- The same top-up id with another amount or currency: declined with `idempotency-key-mismatch` (a real gateway's 422).
  That refusal is not stored and gets a new event id; the first charge stands. `CardCharge.Repeat` decides which of
  the two it is and returns the answer sent (`CardRepeat`: `Repeated` or `KeyMismatch`).

## The fake bank

`Partners.Domain/BankPayments/BankPayment.cs` and `FakeBankRules.cs`, use case `PayToBankCommand`, settings
`Partners:Bank`:

| Setting | Default | Meaning |
|---|---|---|
| `FailureRate` | 0.2 | Share of calls that fail (1 in 5) |
| `DeclineShare` | 0.2 | Share of the failures that are permanent declines (`account-closed`); the rest are half a **lost answer** (the bank pays and remembers it, but sends nothing) and half a 503 (`unavailable`, nothing paid) |
| `Seed` | none | Fixed seed for a reproducible run |

**Demo beneficiary references** (prefix, case-insensitive; they ignore `FailureRate`):

| `beneficiaryRef` | Outcome |
|---|---|
| `FAIL-…` | Always declined (`account-closed`): Payout fails the payout (`bank-declined`) after 1 attempt |
| `FLAKY-…` | `unavailable` on the first two calls, accepted on the third: Payout succeeds after 3 attempts |
| `OK-…` | Always accepted, 1 attempt |
| anything else | Random: fails at `FailureRate` |

`fake_bank.payments` (moved here from Payout's database) has one row per idempotency key: amount, currency, call
count, the first definitive answer (accepted with its reference `FB-…`, or declined with its code), the attempt it was
decided for and when. So:

- the first definitive answer for a key is returned for every later call (re-sent under the same event id);
- a 503 is not remembered (nothing was paid), the call count is (so `FLAKY-` keeps counting across restarts);
- a lost answer is how the fake simulates a timeout: the payment is stored as accepted and **no event is sent**; only
  Payout's next attempt with the same key (after its `BankTimeout` and backoff) learns of the payment;
- a known key sent with another amount or currency is declined with `idempotency-key-reused` (not stored).

`BankPayment.Call` says which case a call was (`BankCall`: `Decided` with the behaviour, `Repeated`, or `KeyReused`), so
the use case only logs and answers. Amounts are the `Money` value object (positive minor units, ISO 4217 code; two
amounts are equal when both parts are), mapped as an EF complex property onto the same `amount` and `currency` columns.

The beneficiary reference is read for its demo prefix only: never stored, never logged, never in an answer.

## Idempotency

| Where | At least once because | What makes it safe |
|---|---|---|
| Both request topics | Kafka redelivers; the caller's outbox relays a request more than once | The inbox drops a redelivered event id, in the same transaction as the fake's memory and the answer's outbox row |
| Card charge | Wallet stages one request per top-up, but a request could arrive again under a new event id | `fake_card.charges` is keyed by the top-up id: the stored answer is re-sent, nothing is charged twice |
| Bank payment | Payout asks again on every attempt with the same key (the payout id) | `fake_bank.payments` is keyed by the payout id: the first definitive answer is returned for every later attempt |
| Answers | The relay publishes at least once; a repeated request re-sends a stored answer | Stored answers have stable event ids (`StableEventId`, UUIDv8 over SHA-256 of the event name and the key; a 503 over the key and the attempt). A re-sent answer finds its outbox row and **re-arms** it (queued again if it was published or dead-lettered, left alone while pending, staged anew if pruned), as Screening does; consumers' inboxes drop the copy |

## Hosts

One host, one image (`--target worker`, also the default):

- **Partners.Worker**: the Kafka consumer, the **outbox relay** (there is no API to host it; `Messaging:Outbox:RelayEnabled`
  is true here) and, with `Database:MigrateOnStartup` or `--migrate` (compose's one-shot `partners-migrate`), the migrations. A web host only for
  `/health/live` and `/health/ready` (database check). Container port 8080.

No HTTP API: Wallet and Payout learn everything from the result topics, and the fakes' tables can be read with SQL.
An operator read API (`GET /api/card-charges/{topUpId}`, `GET /api/bank-payments/{payoutId}`) would be easy to add,
but nothing needs it yet.

## Persistence and messaging

- **Write store**: `PartnersDbContext` on PostgreSQL (`ConnectionStrings:PartnersConnection`, database `partners`
  through PgBouncer in transaction mode; no `EnableRetryOnFailure`). Migration `InitialCreate`: `fake_card.charges`,
  `fake_bank.payments`, `outbox_messages`, `inbox_messages`. Both fakes' rows carry a `version` the aggregate bumps on
  every request (the optimistic-concurrency token, a column rather than PostgreSQL's `xmin` so SQLite tests use the same
  token): two requests for one key handled at once commit only the first; the other is a `ConcurrencyConflictException`
  (as is a duplicate first insert), the inbox transaction rolls back and the consumer retries it.
- **Publishing**: `UnitOfWork` maps the aggregates' answers through `PartnersIntegrationEventMapper` and stages them
  with `IOutbox` (or re-arms a stable one) in the same `SaveChanges`.
- **Consuming**: group `partners` on the two request topics, behind the inbox (outermost filter, same database). A
  malformed request (non-positive amount, bad currency, empty or too long beneficiary) fails validation and is
  dead-lettered to `partners.dlq` after the consumer's retries.

## ADR: partners behind Kafka

**Context.** The card gateway lived inside Wallet (`FakeCardGateway`, an in-memory dictionary) and was called
synchronously in the middle of `POST /api/wallets/{id}/top-ups`; the bank lived inside Payout.Worker (`FakeBank`, its
memory in table `fake_bank.payments` of Payout's database) and was called synchronously by the payout processor with a
timeout, retries and the payout id as idempotency key. Every other hop between components already went through Kafka;
these two did not, so a top-up depended on a call that holds an HTTP request open, the bank's memory shared a database
with its caller, and neither fake could be replaced, scaled or failed independently.

**Decision.** Both fakes move to a service of their own, Partners, which Wallet and Payout reach only through Kafka:
one request topic and one result topic per partner (`partners.card-charge-requests/-results`,
`partners.bank-payment-requests/-results`), keyed by the partner's idempotency key (top-up id, payout id), so every
message about one charge or payment is read in order. Requests and answers leave through transactional outboxes and
arrive through idempotent inboxes. The partner keeps its idempotency memory in its own database (`partners`) and
answers a repeated key with its first definitive answer, under a stable event id.

**Consequences.**

- **Top-ups are asynchronous.** `POST .../top-ups` stores a `Pending` top-up, its `Idempotency-Key` response (`202`) and
  `wallet.card-charge-requested.v1` in one transaction; Wallet.Worker credits it on `partners.card-charge-approved.v1`
  or declines it. Clients poll `GET /api/top-ups/{id}` (or follow Realtime). The in-flight lease the synchronous
  top-up needed is gone: nothing happens outside a transaction any more.
- **Payout still owns the retries.** Each attempt is a `payout.bank-payment-requested.v1` with the same key; Payout
  waits `BankTimeout` for an answer. No answer is an **unknown outcome** (the bank may have paid, as the fake's lost
  answer simulates): asked again with the same key after the backoff, never failed. Leases and `SKIP LOCKED` claims
  stay; a late answer for an older attempt is harmless (a definitive answer holds for the key; a 503 for an older
  attempt is ignored).
- **Stable event ids and re-sending.** Because the same answer can be sent many times, it must always be the same
  event: ids derive from the event name and the key, and a re-send re-arms the existing outbox row.
- **The fakes' memory is the partner's.** `fake_bank.payments` left Payout's database; Payout no longer knows how the
  bank remembers keys, as with a real bank.
- **More latency and moving parts.** Each partner call is now two outbox relays and two consumer hops (about a second
  or two on the compose stack), and a lost answer costs Payout's `BankTimeout` plus a backoff. Monitoring covers the
  long tails: Payout's `PayoutsStuckPending`, Wallet's pending top-up and withdrawal gauges.
- **A real partner** would be an outbound adapter inside Partners (an `HttpClient` with the key as
  `Idempotency-Key`, timeouts, retries of 5xx) behind the same topics: Wallet and Payout would not change. Its
  webhooks or polling would feed the result topics.

**Alternatives considered.**

- *HTTP from Wallet and Payout to a Partners API.* Keeps a synchronous dependency and the request-scoped timeout
  problem, and needs a second idempotency mechanism for the HTTP hop; rejected for "every hop through Kafka".
- *Keep the fakes in-process.* Least work, but the bank's memory stays in its caller's database and the demo hides
  the asynchronous nature of real partners; rejected.

## Layout

```text
Partners/
├── src/
│   ├── Core/Partners.Domain/                    # CardCharges/ (CardCharge, FakeCardRules), BankPayments/ (BankPayment,
│   │                                            # FakeBankRules), SeedWork/ (Money, DomainException, ConcurrencyConflictException)
│   ├── Application/Partners.Application/        # ChargeCardCommand, PayToBankCommand, consumers, events, mapper,
│   │                                            # StableEventId, options, random sources
│   ├── Infrastructures/Partners.Infrastructure/ # EF (fake_card, fake_bank, outbox, inbox), UnitOfWork (re-arm), Kafka,
│   │                                            # OpenTelemetry, migrations
│   └── Presentation/Partners.Worker/            # consumer + outbox relay + migrations, health
└── tests/
    ├── Partners.Domain.UnitTests/               # aggregates, Money, fake bank and card rules, dependency rule
    ├── Partners.Infrastructure.UnitTests/       # both fakes end to end on SQLite (re-arm, mismatch, FLAKY-, lost answer),
    │                                            # concurrency (version), mapper, consumer settings, migrations up to date
    ├── Partners.Infrastructure.IntegrationTests/# Testcontainers PostgreSQL: migrations, inbox + outbox round trip
    └── Partners.Worker.Tests/                   # host, health, consumers through the inbox
```

## Build and test

Run from `microservices/Partners`:

```bash
dotnet build Partners.slnx
dotnet test  Partners.slnx --filter "Category!=Integration&Category!=E2E"   # no Docker
dotnet test  tests/Partners.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet run --project src/Presentation/Partners.Worker                         # http://localhost:5885/health/live

# every model change needs a migration
dotnet tool exec -y dotnet-ef@10.0.16 -- migrations add <Name> --project src/Infrastructures/Partners.Infrastructure \
  --startup-project src/Presentation/Partners.Worker --output-dir Persistence/Migrations
docker build -t partners-worker --target worker .
```

`PARTNERS_TEST_POSTGRES_IMAGE` picks another PostgreSQL image for the integration tests (default `postgres:19-alpine`).

Compose: overlay `devops/compose/compose.partners.yml` (`partners-worker`), on database `partners` through PgBouncer
(`PARTNERS_DB_PASSWORD`). Package versions live only in `Directory.Packages.props` and match Payout's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/partners-ci.yml`](../../.github/workflows/partners-ci.yml).
