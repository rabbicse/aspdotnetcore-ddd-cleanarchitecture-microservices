# Storyline end-to-end tests

The digital wallet's six core cases ([docs/wallet/README.md](../../docs/wallet/README.md)), black-box, against a
running compose stack: KYC, Screening, Wallet, Payout and Notification, linked only by Kafka, with the message sandbox
as the customers' inboxes. The project references no production code; it speaks HTTP like a client. It is
self-contained like a service (`global.json`, `Directory.Build.props`, `Directory.Packages.props` with central package
management; .NET 10, xUnit).

| Test | Case | What it checks |
|---|---|---|
| `Onboarding_cleared_…` | 1 | Two new customers are cleared by Screening, verified by KYC, get a BDT wallet and a welcome email |
| `Onboarding_flagged_…` | 2 | `Ivan Sanctioned` (demo sanctions list) is flagged in the Screening API, rejected by KYC, gets no wallet and a "could not verify" email |
| `A_top_up_is_credited_once_…` | 3 | `202 Pending` → `Completed` once Partners' card gateway answers over Kafka; the same `Idempotency-Key` replays the same `202` (`Idempotency-Replayed: true`); same key, other body → `422`; charged once; email |
| `A_transfer_cleared_…` | 4 | `202 Screening` → `Completed`; both balances moved; Screening shows `Cleared`; "sent" and "received" emails |
| `A_transfer_over_the_limit_…` | 5 | Over 50,000 BDT → held while screened → `Rejected` / `amount-over-limit`; hold released; email |
| `Withdrawals_are_paid_out_or_compensated` | 6 | `OK-` → paid; `FAIL-` → failed, hold released; `FLAKY-` → paid after 3 attempts (each one a request to Partners' fake bank over Kafka); the Payout API agrees (masked reference); emails |
| `Moving_more_than_the_available_balance_…` | rule | Transfer and withdrawal over the available balance → `409`, nothing held |
| `Every_wallets_ledger_sums_to_its_balance` | ledger | Each wallet's signed entries sum to its balance; a transfer's two legs cancel out |
| `Accounting_posts_balanced_entries_…` | ledger | Accounting posts a balanced `top-up` entry and `transfer-hold` + `transfer-completed`; trial balance balanced; no reconciliation mismatch for the wallet |

A class fixture runs onboarding once per run (three new customers, names unique to the run); the other tests use the two
wallets it opened. The tests of the class run one after another in no fixed order, so each money-moving test funds its
own operations and asserts balance changes, not absolute balances. Reruns against a stack that already holds data pass.
Everything that crosses a service is awaited by polling with a timeout (onboarding 120 s, transfers 60 s, withdrawals
180 s, emails 90 s), never by a fixed sleep. The Wallet client sends back the newest `X-Read-After` a write answered
on every `GET` (`ReadYourWritesHandler`, as microservices/Wallet/docs/api.md asks), so with the `ha` overlay a read
after the suite's own write waits for the standby instead of reading it behind; `ReadYourWritesHandlerTests` check
that handler without a stack (they run even when the storyline is skipped).

## Running

The tests skip themselves unless at least one `STORYLINE_*_URL` variable is set; unset ones default to the compose host
ports.

| Variable | Default |
|---|---|
| `STORYLINE_KYC_URL` | `http://localhost:8080` |
| `STORYLINE_WALLET_URL` | `http://localhost:18081` |
| `STORYLINE_SCREENING_URL` | `http://localhost:18082` |
| `STORYLINE_PAYOUT_URL` | `http://localhost:18083` |
| `STORYLINE_SANDBOX_URL` | `http://localhost:18099` |
| `STORYLINE_ACCOUNTING_URL` | `http://localhost:18087` |

From the repository root:

```bash
cp devops/.env.example devops/.env                                   # once
devops/scripts/up.sh postgres wallet screening payout partners notification accounting   # or: up.sh all
STORYLINE_KYC_URL=http://localhost:8080 dotnet test tests/Storyline.EndToEndTests
devops/scripts/up.sh postgres wallet screening payout partners notification accounting -- down --volumes
```

Run it on a stack without the `identity` overlay: with auth on, every API answers `401`.

In scale mode (`up.sh ... gateway scale`) the APIs have no host ports; point the variables at the gateway's routes
instead (a base URL may carry a path; the tests use relative paths). The message sandbox keeps its own port:

```bash
devops/scripts/up.sh postgres wallet screening payout partners notification accounting gateway scale
G=http://localhost:18090
STORYLINE_KYC_URL=$G/kyc STORYLINE_WALLET_URL=$G/wallet STORYLINE_SCREENING_URL=$G/screening \
  STORYLINE_PAYOUT_URL=$G/payout STORYLINE_ACCOUNTING_URL=$G/accounting STORYLINE_SANDBOX_URL=http://localhost:18099 \
  dotnet test tests/Storyline.EndToEndTests
```

## CI

`.github/workflows/storyline-e2e.yml` builds the tests, starts the overlays `postgres search wallet screening payout
partners notification accounting` (the base file brings KYC, MongoDB, DistCache, Kafka and EventStoreDB; search, MinIO, analytics, audit,
observability and the web client are not needed), runs the tests and, on failure, uploads `docker compose ps` and every
container's log. It runs on pushes to `master` that touch `microservices/**`, `tools/message-sandbox/**`, `devops/**`
or this project, and on demand (`workflow_dispatch`).
