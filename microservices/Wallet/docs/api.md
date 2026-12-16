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

**Known gap (TODO(wallet): ownership).** The token's `sub` is not yet matched to the wallet's customer: any
authenticated caller can read, top up, transfer out of or withdraw from any wallet. The same gap exists in KYC. The fix
needs a mapping from the Chabi user to the KYC customer (a claim, or a lookup) and a check in each use case; it is
deliberately left for a follow-up.

## Endpoints

| Method and path | Success | Errors |
|---|---|---|
| `GET /api/wallets?customerId={id}` | `200` WalletResponse | `400` empty id, `404` no wallet |
| `GET /api/wallets/{walletId}` | `200` WalletResponse | `404` |
| `GET /api/wallets/{walletId}/ledger?limit=50` | `200` LedgerEntryResponse[] (newest first) | `400` limit outside 1..500, `404` |
| `POST /api/wallets/{walletId}/top-ups` | `201` TopUpResponse | `400`, `404`, `409`, `422` |
| `POST /api/transfers` | `202` `{ transferId, status: "Screening" }` + `Location` | `400`, `404`, `409`, `422` |
| `GET /api/transfers/{transferId}` | `200` TransferResponse | `404` |
| `POST /api/withdrawals` | `202` `{ withdrawalId, status: "PayoutPending" }` + `Location` | `400`, `404`, `409`, `422` |
| `GET /api/withdrawals/{withdrawalId}` | `200` WithdrawalResponse | `404` |

There is no endpoint to open a wallet: Wallet.Worker opens one when KYC publishes `kyc.customer-verified.v1` (case 1).
A client that just got verified polls `GET /api/wallets?customerId=` until it answers `200`.

### Bodies

```jsonc
// WalletResponse. balance is what the wallet holds; availableBalance = balance minus open holds.
{ "walletId": "...", "customerId": "...", "balance": 650000, "availableBalance": 550000,
  "currency": "BDT", "version": 9, "openedOn": "2026-12-16T14:33:51.99Z" }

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

## Idempotency

Every `POST` that moves money takes an `Idempotency-Key` header, scoped to the operation and the wallet the money
leaves from (`top-up:{walletId}:{key}`, `transfer:{fromWalletId}:{key}`, `withdrawal:{walletId}:{key}`). The key, a
SHA-256 hash of the request and the response are stored in `idempotency_keys` in the same transaction as the change.

- Same key, same body: the stored status and body are returned again with header `Idempotency-Replayed: true`;
  nothing is charged, held or published twice.
- Same key, different body: `422` problem details; nothing changes.
- Two requests with the same key at the same moment: one wins, the other gets `409` (unique key) and can retry to
  get the replay.
- A top-up's id is derived from its scoped key, so the card charge is idempotent too.

Keys are kept forever for now; an expiry job is a follow-up.

## Sagas and consistency

`POST /api/transfers` and `POST /api/withdrawals` answer `202` once the hold is placed and the request is in the
outbox; the outcome arrives later (Screening, then Payout, through Kafka). Poll `GET /api/transfers/{id}` or
`GET /api/withdrawals/{id}`, or listen for Notification. While a hold is open the money is not in `availableBalance`
but is still in `balance`; on completion the hold is captured and the ledger posted, on rejection or failure it is
released.
