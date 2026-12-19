# CLAUDE.md: Wallet

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Wallet** (cases 1, 3, 4–5, 6): opens a wallet on `kyc.customer-verified.v1`; top-ups are asynchronous (`POST
.../top-ups` → `202` Pending + `wallet.card-charge-requested.v1`; the card gateway in Partners answers over Kafka and
Wallet.Worker credits it or marks it Declined, `wallet.top-up-declined.v1`; `GET /api/top-ups/{id}`);
transfer saga (hold → Screening) and withdrawal saga (hold → Payout) with compensation; a transfer Screening has not
answered within `Sagas:TransferTimeout` is rejected (`screening-timeout`, hold released); stuck top-ups and
withdrawals are never failed on a timeout but reported (gauges, alerts `TopUpsStuckPending` /
`WithdrawalsStuckPending`); double-entry ledger,
`wallets.version` concurrency, idempotency keys per operation and wallet (expire after 24 h, `Idempotency:KeyLifetime`,
deleted by Wallet.API's `IdempotencyKeyCleanupService`; a top-up commits its key, the Pending top-up and the charge
request in one transaction, and the top-up id is the gateway's idempotency key; ledger `(posting_id, wallet_id)` is
unique). HTTP contract `microservices/Wallet/docs/api.md`.
Ownership: the wallet's owner is the `ownerId` (token `sub`) from `kyc.customer-verified.v1`; `ICurrentCaller` checks
it (owner, or `wallet:read` to read / `wallet:operate` to move money on any wallet; 403 otherwise); `GET /api/wallets/me`;
history `GET /api/wallets/{id}/transfers` (sent and received) and `.../withdrawals` (newest first, `limit`/`offset`).
