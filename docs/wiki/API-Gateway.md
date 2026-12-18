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

## Not done yet

- The web and mobile clients still call KYC and Wallet directly; README, "Moving the clients to the gateway".

```bash
cd microservices/Gateway && dotnet test Gateway.slnx   # Kestrel in front of fake services, no Docker
```
