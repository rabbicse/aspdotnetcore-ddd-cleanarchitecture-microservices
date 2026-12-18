# Realtime Service

Live updates over WebSocket: pushes each signed-in user a notification when something happens to **their own**
customer or wallet. **Go**, no database.

- **Code and docs:** [microservices/Realtime](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Realtime) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Realtime/README.md)
- **Endpoint:** `GET /ws` (`:18086`, overlay `realtime`; through the gateway `/realtime/ws`)

## What a client receives

- Ids and statuses of KYC verified / rejected and the six wallet events: never names, amounts, balances, reason codes
  or owner ids.
- The client re-reads the resource through the API, which checks ownership as usual.
- **Best effort:** nothing is stored or replayed; clients re-read on every (re)connect, and polling stays as the
  fallback.

## How it works

- Events carry `customerId`, not the user. Group `realtime` keeps a customer → owner index in the compacted topic
  `realtime.owners` from `kyc.customer-verified.v1`; every replica loads it on start.
- The dispatcher reads `kyc.customers` and `wallet.events` from the end, without a group, on every replica.
- No inbox and no dead-letter topic: it changes no business state.

## Auth

- Off by default, on with the `identity` overlay (RS512 Chabi token).
- Token as `Authorization`, subprotocol `access_token.<jwt>` (browsers) or `?access_token=`.
- `realtime:read` sees everything.

## Clients

- Both connect through the gateway's `/realtime/ws` (`ws://localhost:18090/realtime/ws` on the local stack)
- Web: `clients/web/lib/client/use-realtime.ts` (URL from `/api/realtime`, `REALTIME_PUBLIC_URL`)
- Mobile: `clients/mobile/lib/features/realtime` (derived from `GATEWAY_URL`; `REALTIME_URL` dart-define overrides)

```bash
cd microservices/Realtime
go test ./...
go test -tags integration ./internal/...
```
