# Screening service

> **Status: implemented** (cases 1–2 and 4–5 of the [wallet design](../../docs/wallet/README.md#core-cases)). KYC does
> not consume the customer results and Wallet does not request transfer screening yet, so in the full stack the loop
> closes once those land; until then the results wait on `screening.results`. Open items are listed under
> [Not done yet](#not-done-yet).

The AML check. Screens new and changed customers against a seeded, **fictional** sanctions list (choreography
participant in onboarding) and screens transfers on Wallet's request (request/reply over Kafka): an amount above the
single-transfer limit (50,000 BDT) or a party flagged at onboarding is flagged. A flag carries a reason code, never the
matched personal data.

Pattern it teaches: Choreography participant; request/reply over Kafka; a tiny rules engine over a fake sanctions list.

Owns: `ScreeningCheck`.

## Core cases

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

- **1–2 Onboarding.** `kyc.customer-created.v1` and `kyc.customer-updated.v1` (on `kyc.customers`) → the customer's
  normalised full name is matched against the sanctions list → `screening.customer-cleared.v1` or
  `screening.customer-flagged.v1` (`reasonCode` `sanctions-match`) on `screening.results`, keyed by `customerId`. An
  update is a new check (the name may have changed); the newest check is the customer's current result.
- **4–5 Transfer screening.** `wallet.transfer-screening-requested.v1` (on `screening.requests`) → the rules below →
  `screening.transfer-cleared.v1` or `screening.transfer-flagged.v1` on `screening.results`, keyed by `transferId`.

### The rules

| Check | Rule | Reason code |
|---|---|---|
| Customer | Every word of a sanctions-list entry appears in the customer's name (any order, any case, accents and punctuation ignored) | `sanctions-match` |
| Transfer | `amount` > 5,000,000 minor units (50,000 BDT); exactly 50,000 BDT is cleared | `amount-over-limit` |
| Transfer | The recipient's latest customer check is flagged | `recipient-flagged` |
| Transfer | The sender's latest customer check is flagged | `sender-flagged` (not in `docs/events.md` yet) |

The first rule that matches, in this order, names the reason. A customer Screening has never screened counts as not
flagged. Only `BDT` and positive amounts are accepted; anything else fails validation and, after the consumer's
retries, lands in `screening.dlq`.

Name normalisation (`ScreenedName`): Unicode accents removed, lower case, every character that is not a letter or digit
becomes a space, spaces collapsed. `"  José O'Brien-Smith "` → `"jose o brien smith"`.

### Demo: trigger a flag

The list (`SanctionsList.FictionalEntries` in `Screening.Domain`) is invented and obviously fake:

| Entry | Register in KYC as (first name / last name) |
|---|---|
| Ivan Sanctioned | `Ivan` / `Sanctioned` |
| Olga Embargo | `Olga` / `Embargo` |
| Boris Blacklist | `Boris` / `Blacklist` |
| Mallory Watchlist | `Mallory` / `Watchlist` |
| Victor Frozen-Assets | `Victor` / `Frozen-Assets` (or `Frozen Assets`) |

Case, accents, word order and extra middle names don't matter (`"SANCTIONED"` / `"Ivan Petrov"` matches too). Any
other name, for example `Rahim` / `Uddin`, is cleared. A transfer of more than 50,000 BDT (`amount` > `5000000`), or to
or from a flagged customer, is flagged.

```bash
# with the screening overlay running (API on :18082)
curl -s -X POST http://localhost:8080/api/customers -H 'Content-Type: application/json' \
  -d '{"firstName":"Ivan","lastName":"Sanctioned", ...}'          # KYC; note the customer id
curl -s "http://localhost:18082/api/screenings?customerId=<id>"   # Status "Flagged", ReasonCode "sanctions-match"
```

## Idempotency

- The **inbox** (`inbox_messages`, consumer `screening`) skips an `event-id` it has handled; the check, its outbox row
  and the inbox mark commit in one transaction.
- A check remembers the event that asked for it (`source_event_id`, unique): a request handled before is a no-op.
- A **transfer is screened once** (`transfer_id`, unique where not null): if Wallet asks again under a new event id, the
  finished check stands and nothing more is published (Wallet already has, or will get, the first answer).

## Personal data and retention

`kyc.customer-created.v1` and `-updated.v1` are the only events that carry personal data (the name). Screening is the
consumer that stores it, so it owns its retention:

- **Stored:** only the *normalised* full name, on the customer's check (`screening_checks.screened_name`), so an operator
  can tell why a check was flagged. Never the raw event, never the date of birth or address (KYC doesn't send them).
- **Never logged, never published.** Logs carry ids, statuses and reason codes only; `ScreenCustomerCommand` and
  `ScreenedName` override `ToString` so a name cannot reach a log line by accident; validation messages don't repeat
  values, so a dead letter's `dlq-error` carries no name. The API never returns the name. Results carry ids and a
  reason code.
- **Policy:** keep the name for **30 days** after the check, then erase it (`ScreeningCheck.ForgetName`, which keeps the
  outcome: transfer screening only needs "flagged or not"). Erase it at once when the customer is deleted
  (`kyc.customer-deleted.v1`).
- **TODO:** the purge job (a periodic `ForgetName` over checks older than 30 days) and consuming
  `kyc.customer-deleted.v1` are not built yet.

## Read API

Screening.API is read-only; no service calls it (Kafka is the only link). For operators, demos and E2E assertions.

| Endpoint | Returns |
|---|---|
| `GET /api/screenings?customerId={id}` | The customer's checks, newest first (at most 50) |
| `GET /api/screenings?transferId={id}` | The transfer's check |
| `GET /api/screenings/{id}` | One check, or `404` |

Exactly one of `customerId` and `transferId` (else `400`). A check: `id`, `kind` (`Customer`, `Transfer`), `status`
(`Cleared`, `Flagged`), `reasonCode`, `customerId`, `transferId`, `senderCustomerId`, `recipientCustomerId`, `amount`,
`currency`, `requestedOnUtc` (the requesting event's time), `screenedOnUtc`. Never the name.

Auth: Chabi access tokens with the **`screening:read`** permission (`403` without it, `401` without a token); `GET
/api/me` echoes the caller. `Auth:Enabled` is off in `Development`, `Testing` and `Docker`. See
[docs/identity.md](../../docs/identity.md).

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `screening.results` | customerId or transferId | `screening.customer-cleared.v1`, `-customer-flagged.v1`, `-transfer-cleared.v1`, `-transfer-flagged.v1` |

Consumes (group `screening`, dead letters to `screening.dlq`):

| Topic | Events |
|---|---|
| `kyc.customers` | `kyc.customer-created.v1`, `kyc.customer-updated.v1` (these two carry the name, on purpose); the others are skipped |
| `screening.requests` | `wallet.transfer-screening-requested.v1` |

Headers as KYC's (`event-name`, `event-id`, `occurred-on`, W3C trace context). Its own PostgreSQL database
(`screening`); no HTTP calls to other services.

## Hosts

Two hosts, two images (`--target api`, the default, and `--target worker`):

- **Screening.API**: the read API above, `/health/*`, and the **outbox relay** (`Messaging:Outbox:RelayEnabled`) that
  publishes the results. Applies the migrations at startup when `Database:MigrateOnStartup` is true (`Docker`).
- **Screening.Worker**: runs the Kafka consumers (`CustomerScreeningConsumer`, `TransferScreeningConsumer`); its
  handlers stage results into the same outbox table. A web host only so it can answer `/health/live` and `/health/ready`.

## Persistence

`ScreeningDbContext` on PostgreSQL (`ConnectionStrings:ScreeningConnection`, database `screening` through PgBouncer in
transaction mode; no `EnableRetryOnFailure`):

| Table | What |
|---|---|
| `screening_checks` | One row per check: kind, status, reason code, customer id and normalised name (customer checks), transfer, sender, recipient, amount, currency (transfer checks), source event id, requested/screened times, `name_erased_on_utc` |
| `outbox_messages` | Results waiting for the relay (Mehedi.EventBus.Outbox) |
| `inbox_messages` | Events the worker has handled |

Migrations: `InitialCreate` (outbox, inbox), `AddScreeningChecks`.

## Layout

`Screening.API / Screening.Worker → Screening.Infrastructure → Screening.Application → Screening.Domain`.

```text
Screening/
├── src/
│   ├── Core/Screening.Domain/                      # ScreeningCheck, ScreenedName, SanctionsList, TransferRules
│   ├── Application/Screening.Application/          # UseCases/Screenings: ScreenCustomer/ScreenTransfer commands,
│   │                                               # queries, ports; IntegrationEvents: contract, consumers, mapper
│   ├── Infrastructures/Screening.Infrastructure/   # EF Core (screening_checks, outbox, inbox), repository, Kafka, auth, OTel
│   └── Presentation/
│       ├── Screening.API/                          # /api/screenings, /api/me, /health/*, OpenAPI
│       └── Screening.Worker/                       # Kafka consumers behind the inbox; /health/* only
└── tests/
    ├── Screening.Domain.UnitTests/                 # normalisation, matching, rules, aggregate, dependency rule
    ├── Screening.Application.UnitTests/            # handlers (NSubstitute, FixedTimeProvider), consumers, mapper
    ├── Screening.Infrastructure.UnitTests/         # model + migrations, repository and outbox on SQLite
    ├── Screening.Infrastructure.IntegrationTests/  # PostgreSQL (Testcontainers): migrations, indexes, inbox + outbox
    ├── Screening.API.Tests/                        # WebApplicationFactory: read API, auth, health
    └── Screening.Worker.Tests/                     # WebApplicationFactory: the consume → screen → outbox pipeline
```

## Build and test

Run from `microservices/Screening`:

```bash
dotnet build Screening.slnx
dotnet test  Screening.slnx --filter "Category!=Integration&Category!=E2E"   # no Docker
dotnet test  tests/Screening.Infrastructure.IntegrationTests                  # Testcontainers: needs Docker
dotnet run --project src/Presentation/Screening.API      # http://localhost:5385/openapi/v1.json
dotnet run --project src/Presentation/Screening.Worker   # http://localhost:5386/health/live

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Screening.Infrastructure \
  --startup-project src/Presentation/Screening.API --output-dir Persistence/Migrations
docker build -t screening-api --target api .
docker build -t screening-worker --target worker .
```

Compose: overlay `devops/compose/compose.screening.yml` (`screening-api` on `127.0.0.1:${SCREENING_API_PORT:-18082}`,
`screening-worker`), needs `SCREENING_DB_PASSWORD` in `devops/.env`.

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's. Mehedi.Mediator,
never MediatR; no Hangfire. CI: [`.github/workflows/screening-ci.yml`](../../.github/workflows/screening-ci.yml).

## Not done yet

- The name purge job and consuming `kyc.customer-deleted.v1` (see [retention](#personal-data-and-retention)).
- `sender-flagged` is not in `docs/events.md` yet.
- An E2E test through the compose stack (needs KYC to consume `screening.results`).
- `screening:review` (an operator overriding a flag) is out of scope.
