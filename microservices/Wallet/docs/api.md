# Wallet HTTP API

The contract the web and mobile clients build against. `Wallet.API.Tests/WalletApiTests.cs` pins it. The OpenAPI
document is at `/openapi/v1.json`.

- Amounts are `long` **minor units** (poisha) of **BDT**; the currency is always `"BDT"`.
- Ids are GUIDs; times are UTC ISO 8601.
- Errors are RFC 9457 problem details (`application/problem+json`); validation failures carry an `errors` map.

## Auth

With `Auth:Enabled=true` every endpoint but `/health/*` needs a Chabi access token (`Authorization: Bearer ...`; see
[docs/identity.md](../../../docs/identity.md)); without one the answer is `401`. Auth is off in `Development`, `Docker`
and `Testing`.

### Ownership

Every wallet has an **owner**: the Chabi subject (`sub`) of the user who registered the customer in KYC. KYC publishes
it as `ownerId` in `kyc.customer-verified.v1`, and Wallet.Worker stores it on the wallet (`wallets.owner_id`,
indexed) and on `verified_customers`. A customer registered with auth off has no owner, and neither has its wallet:
only operators can use it. The application decides through `ICurrentCaller`
(`Wallet.Application/Abstractions/Identity`; the API's implementation is `HttpCurrentCaller`):

| Caller | Reads (wallet, ledger, transfer, withdrawal) | Moves money (top-up, transfer, withdrawal) |
|---|---|---|
| The wallet's owner (token `sub` = `ownerId`) | yes | yes |
| An operator with `wallet:read` | any wallet | only their own |
| An operator with `wallet:operate` | any wallet | any wallet |
| Any other signed-in user | `403` | `403` |
| Anyone, with auth off (`Development`, `Docker`, `Testing`) | yes | yes |

- `GET /api/wallets/{id}`, `.../ledger` and `POST .../top-ups`: the wallet's owner (or an operator, as above).
- `POST /api/transfers`: the owner of `fromWalletId`. The recipient can be anyone's wallet.
- `GET /api/transfers/{id}`: the owner of the sender's **or** of the recipient's wallet, so both sides can follow it.
- `POST /api/withdrawals` and `GET /api/withdrawals/{id}`: the wallet's owner.
- `GET /api/wallets/me`: the caller's own wallet (the one whose owner is the token's `sub`); `404` until KYC has
  verified the customer the caller registered, and always `404` with auth off (there is no user).
- `GET /api/wallets?customerId=`: anyone signed in may look a customer's wallet up, so a client can address a
  transfer; a caller who is neither the owner nor an operator gets only `{ walletId, customerId, currency }`.
- An unknown id is `404` for everyone; an existing one that is not the caller's is `403` problem details. On the
  `POST`s the check comes before the idempotency replay, so another user's `Idempotency-Key` never returns the owner's
  stored answer.

## Endpoints

| Method and path | Success | Errors |
|---|---|---|
| `GET /api/wallets/me` | `200` WalletResponse (the caller's own) | `404` no wallet (yet), or auth off |
| `GET /api/wallets?customerId={id}` | `200` WalletResponse (owner, operator) or WalletSummary (anyone else) | `400` empty id, `404` no wallet |
| `GET /api/wallets/{walletId}` | `200` WalletResponse | `403`, `404` |
| `GET /api/wallets/{walletId}/ledger?limit=50` | `200` LedgerEntryResponse[] (newest first) | `400` limit outside 1..500, `403`, `404` |
| `POST /api/wallets/{walletId}/top-ups` | `201` TopUpResponse | `400`, `403`, `404`, `409`, `422` |
| `POST /api/transfers` | `202` `{ transferId, status: "Screening" }` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/transfers/{transferId}` | `200` TransferResponse | `403`, `404` |
| `POST /api/withdrawals` | `202` `{ withdrawalId, status: "PayoutPending" }` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/withdrawals/{withdrawalId}` | `200` WithdrawalResponse | `403`, `404` |

There is no endpoint to open a wallet: Wallet.Worker opens one when KYC publishes `kyc.customer-verified.v1` (case 1).
A client that just got verified polls `GET /api/wallets/me` (or `GET /api/wallets?customerId=`) until it answers `200`.

### Bodies

```jsonc
// WalletResponse. balance is what the wallet holds; availableBalance = balance minus open holds.
{ "walletId": "...", "customerId": "...", "balance": 650000, "availableBalance": 550000,
  "currency": "BDT", "version": 9, "openedOn": "2026-12-16T14:33:51.99Z" }

// WalletSummary: GET /api/wallets?customerId= for a caller who neither owns the wallet nor is an operator.
{ "walletId": "...", "customerId": "...", "currency": "BDT" }

// LedgerEntryResponse: the wallet's own entries, signed (+ credit, - debit). kind: TopUp | Transfer | Withdrawal.
// postingId is the top-up, transfer or withdrawal id; the other leg of each posting is another wallet or an
// external account (card gateway, bank), and every posting sums to zero.
{ "entryId": "...", "postingId": "...", "kind": "Transfer", "amount": -250000, "createdOn": "..." }

// POST /api/wallets/{walletId}/top-ups      body { "amount": 1000000 }
// 201 TopUpResponse (balances after the top-up):
{ "topUpId": "...", "walletId": "...", "amount": 1000000, "currency": "BDT", "balance": 1000000, "availableBalance": 1000000 }

// POST /api/transfers                       body { "fromWalletId": "...", "toWalletId": "...", "amount": 250000 }
// GET  /api/transfers/{id}; status: Screening | Completed | Rejected; rejectionReason is Screening's reason code.
{ "transferId": "...", "fromWalletId": "...", "toWalletId": "...", "amount": 250000, "currency": "BDT",
  "status": "Rejected", "rejectionReason": "amount-over-limit", "createdOn": "...", "updatedOn": "..." }

// POST /api/withdrawals                     body { "walletId": "...", "amount": 100000, "bankAccountRef": "..." }
// GET  /api/withdrawals/{id}; status: PayoutPending | Completed | Failed; failureReason is Payout's reason code.
{ "withdrawalId": "...", "walletId": "...", "amount": 100000, "currency": "BDT",
  "status": "Completed", "failureReason": null, "createdOn": "...", "updatedOn": "..." }
```

`bankAccountRef` is an opaque reference to a beneficiary the client already registered (1 to 64 characters), never a
raw account number; it travels to Payout as `beneficiaryRef` in `wallet.payout-requested.v1` and is not logged.

### Validation (`400`)

- Top-up `amount`: 1 to 100,000,000 minor units (1,000,000 BDT).
- Transfer and withdrawal `amount` > 0; `fromWalletId` != `toWalletId`.
- `Idempotency-Key` header: required on the three `POST`s, 1 to 200 characters.

### Business rules (`409`)

- Not enough **available** balance for a transfer or withdrawal (nothing is stored).
- The (fake) card gateway declined the top-up; it always approves today.
- Another request changed the wallet at the same moment (optimistic concurrency on `wallets.version`, or a racing
  request with the same idempotency key). Retry with the same key.
- A request with the same idempotency key is still in progress (`Retry-After`). Retry with the same key.

## Idempotency

Every `POST` takes an `Idempotency-Key` header (required, 1 to 200 characters; a new one per new request). The three
`POST`s are the only endpoints that change anything: there is no `PUT`, `PATCH` or `DELETE`, and wallets are opened by
Wallet.Worker, not over HTTP. The key is scoped to the operation and the wallet the money leaves from
(`top-up:{walletId}:{key}`, `transfer:{fromWalletId}:{key}`, `withdrawal:{walletId}:{key}`), and stored in
`idempotency_keys` (write database) with a SHA-256 hash of the request, the id of what it created (top-up, transfer
or withdrawal id) and the response.

- Same key, same body: the stored status and body are returned again with header `Idempotency-Replayed: true`;
  nothing is charged, held or published twice.
- Same key, different body: `422` problem details; nothing changes.
- Same key while the first request is still running: `409` problem details with `Retry-After`; retry with the same key.
  (Two requests that store the same key at the same moment: one wins, the other gets `409`.)
- Ownership is checked first: another user's key never replays the owner's answer (`403`).
- Keys expire **24 hours** after they were stored (`Idempotency:KeyLifetime`). An expired key answers nothing: the same
  key is then a new request. Don't retry a request later than that. Wallet.API deletes expired keys every 15 minutes
  (`Idempotency:Cleanup:Interval`, `BatchSize`; `Enabled=false` in Testing), a plain `BackgroundService`.

**Transfers and withdrawals** store the key and response in the same transaction as the hold, the saga row and the
outbox event.

**Top-ups** call the card gateway, which is outside the database, so they take three steps:

1. Commit the key **in flight** with a new top-up id and a lease (`Idempotency:InFlightLease`, 30 seconds).
2. Charge the card, keyed by the top-up id (the gateway is idempotent by it).
3. One transaction: the credit, the ledger posting, the key completed with the `201` response, `wallet.topped-up.v1`.

A retry within the lease gets `409` "in progress". A retry after the lease (the first request died after step 1 or 2)
resumes with the **same top-up id**, so the gateway charges once. If step 3 loses a race (the wallet changed), the
answer is `409` and the lease is ended at once, so the retry resumes immediately. A declined card frees the key.

The fake gateway (`FakeCardGateway`) approves every charge and remembers it by top-up id: the same id again returns the
first answer without taking money, the same id with another amount is declined (`idempotency-key-mismatch`). A real
gateway would get `POST /charges` with `Idempotency-Key: wallet-top-up-{topUpId}` and the amount, a timeout shorter
than the lease, retries on timeouts, connection errors and 5xx with the same key, and no retry on a decline. A top-up
left in flight for longer than the gateway keeps its keys needs reconciliation against the gateway's report (not built).

## Sagas and consistency## Sagas and consistency

`POST /api/transfers` and `POST /api/withdrawals` answer `202` once the hold is placed and the request is in the
outbox; the outcome arrives later (Screening, then Payout, through Kafka). Poll `GET /api/transfers/{id}` or
`GET /api/withdrawals/{id}`, or listen for Notification. While a hold is open the money is not in `availableBalance`
but is still in `balance`; on completion the hold is captured and the ledger posted, on rejection or failure it is
released.
