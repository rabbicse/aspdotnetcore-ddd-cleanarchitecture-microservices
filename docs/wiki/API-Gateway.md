# API Gateway

One public entry point: a [YARP](https://github.com/dotnet/yarp) reverse proxy on .NET 10. No state, no database.

- **Code and docs:** [microservices/Gateway](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Gateway) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Gateway/README.md)
- **Host:** Gateway.API (`:18090`, overlay `gateway`, part of `all`)

## Routes

- Prefixes `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`, `/realtime` (WebSockets), from
  configuration (`ReverseProxy`).
- The prefix is stripped: `/wallet/api/wallets/me` → Wallet.API `/api/wallets/me`; `Location` is rewritten back.
- A service that is not running answers `502` with a problem body naming it.

## Edge concerns

- `X-Correlation-Id` and W3C trace context
- Token-bucket rate limit per verified `sub`, else per client address (`RateLimiting:*`)
- Request body limit (`Limits:MaxRequestBodySize`), CORS (`Cors:AllowedOrigins`)
- `/health/ready` from YARP's active health checks; OpenTelemetry
- `Authorization` and `Idempotency-*` pass through unchanged: idempotency stays with the services

## Auth

- The services verify every token themselves; with `Auth:Enabled` the gateway also checks it at the edge (`401` before
  forwarding). Permissions and ownership (`403`) stay with the services.
- Off in Development, Docker and Testing; on with the `identity` overlay. `/realtime` and `/health/*` stay anonymous
  at the edge.

## Clients

- All client traffic goes through the gateway: the web proxy sends `/backend/kyc` and `/backend/wallet` to
  `{GATEWAY_URL}/kyc` and `/wallet` (a rewritten `Location` becomes `/backend/...` again), the browser and the mobile
  app open live updates at `/realtime/ws`, and the mobile app derives every API from one `GATEWAY_URL`.
- The message sandbox (a dev tool) and Chabi stay direct; `KYC_API_URL` / `WALLET_API_URL` bypass the gateway for one
  service. README, "Clients".

```bash
cd microservices/Gateway && dotnet test Gateway.slnx   # Kestrel in front of fake services, no Docker
```
