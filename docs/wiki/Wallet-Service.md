# Wallet Service

Owns the money: opens a wallet for every verified customer, credits top-ups and orchestrates the two sagas that move
money out. C# on .NET 10.

- **Code and docs:** [microservices/Wallet](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Wallet) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Wallet/README.md) ·
  [HTTP contract](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Wallet/docs/api.md) ·
  [wallet design](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md)
- **Hosts:** Wallet.API (`:18081`, overlay `wallet`; runs the outbox relay and the idempotency key cleanup) and
  Wallet.Worker (consumers)
- **Patterns:** invariants, holds, double-entry ledger, idempotency keys, optimistic concurrency, **orchestrated saga**
- **Owns:** `Wallet` (with `Hold`s, `Money` in BDT minor units), `Transfer`, `Withdrawal`, `LedgerEntry` (database `wallet`)

## Core cases

- **1 Onboarding:** `kyc.customer-verified.v1` → open a wallet with a zero balance, owned by the event's `ownerId`
  → `wallet.opened.v1`.
- **3 Top-up:** `POST /api/wallets/{id}/top-ups` with `Idempotency-Key`; the key is committed in flight with the top-up
  id before the fake card gateway is charged, so a retry charges once.
- **4–5 Transfer saga:** `POST /api/transfers` places a hold, asks Screening, answers `202`; cleared → capture and
  credit the recipient; flagged → release the hold (compensation).
- **6 Withdrawal saga:** `POST /api/withdrawals` places a hold, asks Payout; succeeded → capture; failed → release.

## Guarantees

- Available balance never goes negative (domain invariant).
- Every change bumps `wallets.version` (optimistic concurrency); conflicts are `409` or a consumer retry.
- Ledger postings sum to zero; `(posting_id, wallet_id)` is unique.
- `Idempotency-Key` per operation and wallet: replay with `Idempotency-Replayed: true`, `422` on another body, `409`
  in flight; keys expire after 24 h (`Idempotency:KeyLifetime`) and `IdempotencyKeyCleanupService` deletes them.
- Ownership via `ICurrentCaller`: the owner, or `wallet:read` / `wallet:operate` for operators; `GET /api/wallets/me`.

## Events

- **Produces:** `wallet.events` (opened, topped-up, transfer completed/rejected, withdrawal completed/failed),
  `screening.requests`, `payout.requests`
- **Consumes:** `kyc.customers` (verified), `screening.results` (transfer results), `payout.results`
- Dead letters: `wallet.dlq`

```bash
cd microservices/Wallet && dotnet test Wallet.slnx
```
