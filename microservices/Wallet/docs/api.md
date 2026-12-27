# Wallet HTTP API

The contract the web and mobile clients build against. `Wallet.API.Tests/WalletApiTests.cs` pins it. The OpenAPI
document is at `/openapi/v1.json`.

- Amounts are `long` **minor units** (poisha) of **BDT**; the currency is always `"BDT"`.
- Ids are GUIDs; times are UTC ISO 8601.
- Errors are RFC 9457 problem details (`application/problem+json`); validation failures carry an `errors` map.
- `GET`s may read a standby: send back a write's `X-Read-After` to see it ("Reading your own writes").
- `503` with `Retry-After` (seconds) when the database of the wallet's shard cannot be reached (its primary stopped or
  restarting): nothing is wrong with the request; send it again later, a write with the same `Idempotency-Key`. A
  transfer to a wallet on such a shard is still accepted when that shard's standby can be read (the credit follows
  once the shard is back). `GET`s keep working from the standby.
- `/health/ready` is `200` while at least one shard answers (`Degraded` in the body when one does not);
  `/health/shards` is `503` while any shard does not, and names each one `up` or `down`.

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

| Caller | Reads (wallet, ledger, history, top-up, transfer, withdrawal) | Moves money (top-up, transfer, withdrawal) |
|---|---|---|
| The wallet's owner (token `sub` = `ownerId`) | yes | yes |
| An operator with `wallet:read` | any wallet | only their own |
| An operator with `wallet:operate` | any wallet | any wallet |
| Any other signed-in user | `403` | `403` |
| Anyone, with auth off (`Development`, `Docker`, `Testing`) | yes | yes |

- `GET /api/wallets/{id}`, `.../ledger`, `.../transfers`, `.../withdrawals`, `POST .../top-ups` and
  `GET /api/top-ups/{id}`: the wallet's owner (or an operator, as above). The recipient of a transfer sees it in its
  own wallet's `.../transfers`, not through the sender's.
- `POST /api/transfers`: the owner of `fromWalletId`. The recipient can be anyone's wallet.
- `GET /api/transfers/{id}`: the owner of the sender's **or** of the recipient's wallet, so both sides can follow it.
- `POST /api/withdrawals` and `GET /api/withdrawals/{id}`: the wallet's owner.
- `GET /api/wallets/me` (asked of every shard, the owner id is not the shard key): the caller's own live wallet (the one whose owner is the token's `sub`, not `Closed`; an
  `Active` one before a `Suspended` one, then the newest); `404` until KYC has verified the customer the caller
  registered, after that customer was deleted (until a new registration is verified), and always `404` with auth off
  (there is no user).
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
| `GET /api/wallets/{walletId}/transfers?limit=50&offset=0` | `200` TransferResponse[] sent **and** received (newest first; received once credited or refused) | `400` limit outside 1..500 or offset < 0, `403`, `404` |
| `GET /api/wallets/{walletId}/withdrawals?limit=50&offset=0` | `200` WithdrawalResponse[] (newest first) | `400` limit outside 1..500 or offset < 0, `403`, `404` |
| `GET /api/wallets/{walletId}/activity?limit=50&pageState=` | `200` `{ items: ActivityItem[], nextPageState }` (newest first) | `400` limit outside 1..500 or a bad `pageState`, `403`, `404`, `503` feed off or its store down |
| `POST /api/wallets/{walletId}/top-ups` | `202` `{ topUpId, status: "Pending" }` + `Location: /api/top-ups/{topUpId}` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/top-ups/{topUpId}` | `200` TopUpResponse | `403`, `404` |
| `POST /api/transfers` | `202` `{ transferId, status: "Screening" }` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/transfers/{transferId}` | `200` TransferResponse | `403`, `404` |
| `POST /api/withdrawals` | `202` `{ withdrawalId, status: "PayoutPending" }` + `Location` | `400`, `403`, `404`, `409`, `422` |
| `GET /api/withdrawals/{withdrawalId}` | `200` WithdrawalResponse | `403`, `404` |

**History** (`.../transfers`, `.../withdrawals`): the wallet's withdrawals and the transfers it sent in every state,
and the transfers it received once they reached it, ordered by `createdOn` then id, both descending. A received
transfer is read from its receipt, on the recipient's own shard (the transfer itself lives on the sender's, which may
be another database): `Completed` when the wallet was credited, `Rejected` with `rejectionReason`
`recipient-unavailable` when it could not receive it, and `createdOn` = `updatedOn` = when that was decided. One still
being screened or settling is not in the recipient's list yet; the sender follows it in its own (indexes
`transfers (from_wallet_id, created_on)`, `transfer_receipts (recipient_wallet_id, decided_on)`,
`withdrawals (wallet_id, created_on)`). Paged like the ledger with `limit` (default 50, at most 500)
plus `offset` (how many of the newest to skip); a page shorter than `limit` is the last. Offset paging: a transfer
that arrives between two requests shifts the next page by one, so a client that pages deep re-reads from `offset=0`
or drops duplicates by id. In a transfer, the wallet is the sender when `fromWalletId` is its id and the recipient
when `toWalletId` is.

**Activity feed** (`.../activity`): everything that happened to the wallet in one list, newest first: `opened`,
`topped-up`, `top-up-declined`, `transfer-sent`, `transfer-received`, `transfer-rejected`, `withdrawal-completed`,
`withdrawal-failed`. It is a read model on ScyllaDB (compose overlay `scylla`; docs/wallet/README.md, "Activity
feed"), projected by Wallet.Worker from Wallet's own events on `wallet.events`, so it trails the ledger by the
projection's lag (seconds: measured below 5 s at p99 on the test server) and ignores `X-Read-After`. Paged by an opaque token: send
`nextPageState` back as `pageState`; `null` ends the feed. A page may hold fewer than `limit` items (even none)
before the end, and a token is valid only for the wallet that issued it (`400` otherwise). The owner check is the
ledger's (owner or `wallet:read`, `403` otherwise), read from PostgreSQL. Without the feed (`WalletActivity:Enabled`
false, the default) the answer is `503` with the title "The activity feed is turned off." and no `Retry-After`;
`503` "temporarily unavailable" when no ScyllaDB replica answers in time.

```jsonc
// ActivityItem. amount is the operation's (positive); balanceChange its signed effect (+ credit, - debit, 0 when
// nothing moved: declined, rejected, failed, opened). referenceId: top-up, transfer or withdrawal id (the wallet id
// for "opened"). counterpartyWalletId only on transfers; balanceAfter only on top-ups; reasonCode only on failures.
{ "eventId": "0193…", "occurredAt": "2026-12-22T10:15:04.123Z", "kind": "transfer-sent", "referenceId": "…",
  "counterpartyWalletId": "…", "amount": 2500, "balanceChange": -2500, "currency": "BDT", "balanceAfter": null,
  "reasonCode": null }
```

The sum of `balanceChange` over the whole feed is the wallet's balance, and its money entries (`balanceChange` not 0)
are the wallet's ledger lines one for one (same reference ids, same signed amounts).

There is no endpoint to open a wallet: Wallet.Worker opens one when KYC publishes `kyc.customer-verified.v1` (case 1).
A client that just got verified polls `GET /api/wallets/me` (or `GET /api/wallets?customerId=`) until it answers `200`.

### Bodies

```jsonc
// WalletResponse. balance is what the wallet holds; availableBalance = balance minus open holds.
// status: Active | Suspended (KYC sent the customer back to Pending, or rejected them) | Closed (the customer was
// deleted); statusReason: null | kyc-pending | kyc-rejected | customer-deleted.
{ "walletId": "...", "customerId": "...", "balance": 650000, "availableBalance": 550000,
  "currency": "BDT", "version": 9, "openedOn": "2026-12-16T14:33:51.99Z", "status": "Active", "statusReason": null }

// WalletSummary: GET /api/wallets?customerId= for a caller who neither owns the wallet nor is an operator.
{ "walletId": "...", "customerId": "...", "currency": "BDT" }

// LedgerEntryResponse: the wallet's own entries, signed (+ credit, - debit). kind: TopUp | Transfer | Withdrawal.
// postingId is the top-up, transfer or withdrawal id; the other leg of each posting is another wallet or an
// external account (card gateway, bank), and every posting sums to zero.
{ "entryId": "...", "postingId": "...", "kind": "Transfer", "amount": -250000, "createdOn": "..." }

// POST /api/wallets/{walletId}/top-ups      body { "amount": 1000000 }
// 202 TopUpAcceptedResponse, Location: /api/top-ups/{topUpId}. Nothing is credited yet: the card gateway answers later.
{ "topUpId": "...", "status": "Pending" }

// GET  /api/top-ups/{id}; status: Pending | Completed | Declined; declineReason is the card gateway's reason code.
{ "topUpId": "...", "walletId": "...", "amount": 1000000, "currency": "BDT",
  "status": "Declined", "declineReason": "insufficient-funds", "createdOn": "...", "updatedOn": "..." }

// POST /api/transfers                       body { "fromWalletId": "...", "toWalletId": "...", "amount": 250000 }
// GET  /api/transfers/{id}; status: Screening | Settling | Completed | Rejected (Settling: the sender is debited and
// the recipient's credit is on its way; it ends Completed, or Rejected with the sender refunded). rejectionReason is
// Screening's reason code, "screening-timeout" when Screening did not answer within Sagas:TransferTimeout (10 minutes),
// or "recipient-unavailable" when the recipient was suspended or closed before the money reached it.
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
- The wallet is not `Active` (suspended or closed): no top-up, transfer out or withdrawal; and no transfer **to** a
  wallet that is not `Active`. What was accepted before still settles (an approved top-up is credited, a cleared
  transfer reaches its recipient, a hold is captured or released). The next `kyc.customer-verified.v1` reactivates a
  suspended wallet; a closed one stays closed.
- Another request changed the wallet at the same moment (optimistic concurrency on `wallets.version`, or a racing
  request with the same idempotency key). Retry with the same key.

A declined card is not a `409`: the top-up was accepted (`202`) and ends `Declined` (`GET /api/top-ups/{id}`).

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
- Two requests with the same key at the same moment: one stores it, the other gets `409`; retry with the same key
  (it then replays).
- Ownership is checked first: another user's key never replays the owner's answer (`403`).
- Keys expire **24 hours** after they were stored (`Idempotency:KeyLifetime`). An expired key answers nothing: the same
  key is then a new request. Don't retry a request later than that. Wallet.API deletes expired keys every 15 minutes
  (`Idempotency:Cleanup:Interval`, `BatchSize`; `Enabled=false` in Testing), a plain `BackgroundService`.

All three store the key and the response in the **same transaction** as their change: the pending top-up and
`wallet.card-charge-requested.v1`, or the hold, the saga row and the outbox event. There is no in-flight state. A
top-up's replay always answers the original `202` (`status: "Pending"`), even after the card gateway answered: read
`GET /api/top-ups/{id}` (the `Location`) for the outcome.

The card gateway gets one `wallet.card-charge-requested.v1` per top-up on `partners.card-charge-requests`, keyed by,
and carrying, the top-up id, and dedupes on it; its answer (`partners.card-charge-approved.v1` or `-declined.v1` on
`partners.card-charge-results`) passes Wallet.Worker's inbox, and a finished top-up ignores any later answer.

## Sagas and consistency

`POST /api/wallets/{id}/top-ups`, `POST /api/transfers` and `POST /api/withdrawals` answer `202` once the request is
in the outbox (and, for transfers and withdrawals, the hold is placed); the outcome arrives later (the card gateway,
Screening, Payout, through Kafka). Poll `GET /api/top-ups/{id}`, `GET /api/transfers/{id}` or
`GET /api/withdrawals/{id}`, or listen on Realtime (`wallet.topped-up` / `wallet.top-up-declined`, then re-read), or for
Notification. While a hold is open the money is not in `availableBalance`
but is still in `balance`; on completion the hold is captured and the ledger posted, on rejection or failure it is
released.

Timeouts: a transfer still in `Screening` after `Sagas:TransferTimeout` (10 minutes) is rejected with
`rejectionReason: "screening-timeout"` and its hold released. Top-ups and withdrawals are never ended on a timer (the
card gateway or the bank may still move the money); one waiting longer than `Sagas:Monitoring:TopUpStuckAfter` (5
minutes) or `WithdrawalStuckAfter` (30 minutes) raises an operator alert (`TopUpsStuckPending`,
`WithdrawalsStuckPending`), and the client keeps seeing `Pending` / `PayoutPending`.

## Reading your own writes

With a read connection configured (`ConnectionStrings:WalletReadConnection`, a streaming PostgreSQL standby; the
`ha` compose overlay sets it), every `GET` reads the standby, which can be a little behind the primary the `POST`s
write to. To read what you just wrote:

- Every successful write (a `2xx` answer to a `POST`, replays included) carries **`X-Read-After: <shard>:<lsn>`**,
  the shard and its primary's log position after the commit (for example `wallet:0/16B3748`; a bare `0/16B3748` is
  still accepted and means the first shard). Without PostgreSQL (SQLite in tests) there is
  no header.
- Send it back on the next `GET` (**`X-Read-After: wallet:0/16B3748`**). Positions of different shards do not
  compare: keep the newest per shard and send them all, comma separated
  (**`X-Read-After: wallet:0/16B3748, wallet_02:0/2A1F00`**, at most 16, one per shard); each is waited for on its
  shard's standby. Wallet.API first waits until the standby has
  replayed that far (`WAIT FOR LSN`, up to `Wallet:ReadConsistency:WaitTimeout`, 2 s by default), then reads it; if
  the standby is still behind after the timeout, or the wait fails, the read goes to the primary instead. Either
  way the answer shows the write. Keep the newest position you got and send it with every read that must see it.
- A value whose parts are not each exactly one position (`hex/hex`, at most 8 hex digits each side, optionally after
  a shard name and `:`), or that names one shard twice, is **`400`** problem details; an unknown shard name reads the primary;
  a `GET` without the header reads the standby as it is (may lag by a few milliseconds, more under load).
- Never a false `404`: a `GET` of one resource (a wallet, top-up, transfer or withdrawal by id, a wallet by customer
  or `me`) that the standby does not have yet is asked again on the primary, header or not, so the `GET` of what a
  `POST` just created finds it. Lists are not: a list read without the header may lack the newest item.
- Results that arrive through Kafka (a top-up approved, a transfer screened, a payout paid) are written by
  Wallet.Worker, not by your request, so no header names them: keep polling, or re-read after Realtime's push (the
  push can, rarely, reach you before the standby has the change; the next poll sees it).
- Through the gateway the header passes both ways and is exposed to browsers (CORS `Access-Control-Expose-Headers`).

Without a read connection (development, tests, the default stack) the `GET`s read the primary, the header is still
returned and accepted, and nothing waits.
