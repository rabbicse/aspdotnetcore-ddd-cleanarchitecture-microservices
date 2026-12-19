# CLAUDE.md: Realtime

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Realtime` (**Go**, own `go.mod`, README, `realtime-ci.yml`; same test commands) pushes live updates over
WebSocket (`GET /ws`, :18086; the gateway's `/realtime/ws`): ids and statuses of a user's own KYC and wallet events,
never names or amounts; clients re-read through the API (best effort, nothing replayed; re-read on reconnect). It maps
events to the Chabi `sub` through a customer → owner index kept in the compacted topic `realtime.owners` (group
`realtime` writes it from `kyc.customer-verified.v1`, every replica reads it on start; no database); the dispatcher
reads `kyc.customers` and `wallet.events` from the end without a group. Auth (RS512, token as `Authorization`,
subprotocol `access_token.<jwt>` or `?access_token=`) is off by default, on with `identity`; `realtime:read` sees
everything. Clients connect through the gateway's `/realtime/ws`: web `lib/client/use-realtime.ts` (URL from
`/api/realtime`, `REALTIME_PUBLIC_URL`, default `ws://localhost:18090/realtime/ws`), mobile `lib/features/realtime`
(derived from `GATEWAY_URL`; `REALTIME_URL` dart-define overrides, empty turns it off).
