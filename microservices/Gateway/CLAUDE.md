# CLAUDE.md: Gateway

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Gateway` is the API gateway: one YARP project (`Gateway.slnx`, `src/Gateway.API`, tests, `gateway-ci.yml`),
routes and clusters from config (`ReverseProxy`): `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`,
`/realtime` (WebSockets), prefix stripped (`/wallet/api/wallets/me` → `/api/wallets/me`), `Location` rewritten back, a
missing service is a 502 problem. Edge: `X-Correlation-Id`, W3C trace context, token bucket per verified `sub` or client
address (`RateLimiting:*`), `Limits:MaxRequestBodySize`, `Cors:AllowedOrigins`, `/health/ready` from YARP's active
health checks, OpenTelemetry. It forwards `Authorization` and `Idempotency-*` unchanged; `Auth:*` (same shape as the
APIs, off in Development/Docker/Testing) adds an edge token check, `/realtime` stays anonymous there. Overlay `gateway`
(:18090, in `all`; `compose.gateway.{identity,observability}.yml`). Tests run the gateway on Kestrel in front of fake
services (`dotnet test Gateway.slnx`, no Docker). All client traffic goes through it: the web proxy sends `/backend/kyc`
and `/backend/wallet` to `{GATEWAY_URL}/kyc|/wallet` (and turns the rewritten `Location` into `/backend/...`), the
browser's and the app's WebSocket use `/realtime/ws`, the mobile app derives every API from `GATEWAY_URL`. The
message sandbox (a dev tool) and Chabi stay direct; `KYC_API_URL` / `WALLET_API_URL` bypass the gateway per service.
