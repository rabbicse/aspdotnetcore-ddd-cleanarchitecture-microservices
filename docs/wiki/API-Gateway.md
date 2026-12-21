# API Gateway

One public entry point: a [YARP](https://github.com/dotnet/yarp) reverse proxy on .NET 10. No database; its rate-limit
buckets live in a small Valkey (`gateway-limits`) shared by its replicas.

- **Code and docs:** [microservices/Gateway](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Gateway) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Gateway/README.md)
- **Host:** Gateway.API (`:18090`, overlay `gateway`, part of `all`; with `scale`, two replicas behind HAProxy `gateway-lb`)

## Routes

- Prefixes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`, `/realtime` (WebSockets), from
  configuration (`ReverseProxy`).
- The prefix is stripped: `/wallet/api/wallets/me` → Wallet.API `/api/wallets/me`; `Location` is rewritten back.
- A service that is not running answers `502` (or `503` once its readiness probe failed) with a problem body naming it.
- Each service name resolves (Docker DNS, every 10 s) to one destination per replica: power of two choices, active
  checks on `/health/ready`, passive health; a failed `GET`/`HEAD` or keyed `POST` is retried once on another replica.

## Edge concerns

- `X-Correlation-Id` and W3C trace context
- Client address from `X-Forwarded-For` of trusted proxies only (the web app, HAProxy)
- Rate limits (`RateLimiting:*`): in-memory flood guard, token bucket per verified `sub` or client address shared by all
  replicas in Valkey (local fallback, never fail open), concurrency per client, a `strict` bucket on money movements,
  open WebSockets per client
- `Idempotency-Key` required on top-ups, transfers and withdrawals (`400`); per-route timeouts (`504`); security headers
- Request body limit (`Limits:MaxRequestBodySize`), CORS (`Cors:AllowedOrigins`)
- `/health/ready` from YARP's active health checks; OpenTelemetry
- `Authorization`, `Idempotency-*` and `X-Read-After` pass through unchanged: idempotency stays with the services

## Auth

- The services verify every token themselves; with `Auth:Enabled` the gateway also checks it at the edge (`401` before
  forwarding), and the `operator` role on `/screening`, `/payout`, `/analytics`, `/accounting`. Finer permissions and
  ownership stay with the services.
- Off in Development, Docker and Testing; on with the `identity` overlay. `/realtime` and `/health/*` stay anonymous
  at the edge.

## Clients

- All client traffic goes through the gateway: the web proxy sends `/backend/kyc` and `/backend/wallet` to
  `{GATEWAY_URL}/kyc` and `/wallet` (a rewritten `Location` becomes `/backend/...` again), the browser and the mobile
  app open live updates at `/realtime/ws`, and the mobile app derives every API from one `GATEWAY_URL`.
- The message sandbox (a dev tool) and Chabi stay direct; `KYC_API_URL` / `WALLET_API_URL` bypass the gateway for one
  service. README, "Clients".

```bash
cd microservices/Gateway && dotnet test Gateway.slnx   # Kestrel in front of fake services (Docker only for the Valkey test)
```
