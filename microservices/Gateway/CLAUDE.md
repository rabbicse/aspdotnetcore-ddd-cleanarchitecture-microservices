# CLAUDE.md: Gateway

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Gateway` is the API gateway: one YARP project (`Gateway.slnx`, `src/Gateway.API`, tests, `gateway-ci.yml`),
routes and clusters from config (`ReverseProxy`): `/kyc`, `/wallet`, `/screening`, `/payout`, `/analytics`, `/accounting`,
`/realtime` (WebSockets), prefix stripped (`/wallet/api/wallets/me` → `/api/wallets/me`), `Location` rewritten back, a
missing service is a 502/503 problem. Money-moving POSTs have their own routes (`wallet-top-ups`, `wallet-transfers`,
`wallet-withdrawals`; `Order: -1`, `RateLimiterPolicy: strict`, `Idempotency:RequiredOn` → 400 without a key);
`wallet-activity` (`GET .../wallets/{walletId}/activity`, `Order: -1`) is a read on the normal tier;
back-office routes use `AuthorizationPolicy: operator` (role `operator`, enforced only with edge auth on).

Replicas: `ReplicaDestinationResolver` (an `IDestinationResolver`; YARP's own DNS resolver fails the whole config on
one unresolvable name) expands each host name to one destination per address every 10 s (`ServiceDiscovery:Dns:*`);
clusters use `PowerOfTwoChoices`, active checks on `/health/ready`, passive `TransportFailureRate`,
`HealthyAndUnknown` (`wallet`: `HealthyOrPanic`, a second line of defence: Wallet's readiness now stays up while one
shard answers, but a replica that is not ready for another reason must not empty the cluster; `NoReadyReplicaTests`). `SafeRetryMiddleware` retries once on another destination for `ForwarderError.Request` or a connect
timeout (`RequestTimedOut` wrapping a `TimeoutException`; `Retries:ConnectTimeout` 2 s, set on the forwarder's
handler) only, and only for GET/HEAD or a POST with `Idempotency-Key` (body buffered). `RequestTimeouts:Policies` are the routes'
`TimeoutPolicy` (504 problem; `/realtime` `Disable`).

Edge: trusted forwarded headers (`ForwardedHeaders:*`, own middleware `TrustedForwardedHeadersMiddleware`:
`KnownProxies`/`KnownNetworks`/`KnownProxyHosts`, never ASP.NET's `UseForwardedHeaders`), `X-Correlation-Id`, W3C
trace context, security headers, rate limits (`RateLimiting/`): in-memory flood guard per address → normal tier per
`sub`/address in Redis/Valkey (`TokenBucketStore`, one Lua script; local fallback at `limit / ExpectedReplicas`, logged
and metered, never fail open) → concurrency per client (not on `/realtime`) → route policies `strict` / `sockets`.
`EdgeRateLimiter.AttemptAcquire` returns a deferred (failed, side-effect-free) lease on purpose: the middleware then
calls `AcquireAsync`, where all counting happens once; keep it that way. `Limits:MaxRequestBodySize`,
`Cors:AllowedOrigins` (exposes `X-Read-After`), `/health/ready` from YARP's active health checks, OpenTelemetry.
It forwards `Authorization`, `Idempotency-*` and `X-Read-After` unchanged; `Auth:*` (same shape as the APIs, off in
Development/Docker/Testing) adds an edge token check, `/realtime` stays anonymous there. Overlay `gateway` (:18090, in
`all`; `gateway-limits` Valkey, `compose.gateway.{identity,observability,scale}.yml`; `scale`: 2 replicas behind
HAProxy `gateway-lb`, `devops/gateway/haproxy.cfg`). Tests run the gateway on Kestrel in front of fake services
(`dotnet test Gateway.slnx`; `SharedRateLimitTests` is `Integration`, Valkey via Testcontainers). All client traffic
goes through it: the web proxy sends `/backend/kyc` and `/backend/wallet` to `{GATEWAY_URL}/kyc|/wallet` with the
browser's address as `X-Forwarded-For` (and turns the rewritten `Location` into `/backend/...`), the browser's and the
app's WebSocket use `/realtime/ws`, the mobile app derives every API from `GATEWAY_URL`. The message sandbox (a dev
tool) and Chabi stay direct; `KYC_API_URL` / `WALLET_API_URL` bypass the gateway per service.
