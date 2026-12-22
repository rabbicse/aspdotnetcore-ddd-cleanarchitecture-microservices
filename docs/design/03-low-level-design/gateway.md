# Gateway: low-level design

Service folder: [`microservices/Gateway`](../../../microservices/Gateway/README.md). See also the wiki page
[API Gateway](../../wiki/API-Gateway.md).

## 1. Purpose and boundaries

The gateway is the platform's single public HTTP and WebSocket entry point: a YARP reverse proxy on .NET 10 that routes
by path prefix and handles edge concerns.

- **Owns**: routing configuration (`ReverseProxy`), replica discovery and load balancing, edge policies (client
  identity behind trusted proxies, correlation id, rate limits shared by its replicas, safe retries, per-route
  timeouts, body size, the `Idempotency-Key` requirement on money-moving POSTs, security headers, CORS), readiness
  across upstreams, and an optional edge token check (plus the `operator` role on back-office routes).
- **Never**: holds a database, consumes or publishes events, mints or exchanges tokens, decides fine permissions or
  ownership (the services do; the gateway only refuses a non-operator on back-office routes), or stores idempotency
  keys (`Idempotency-Key` and `Idempotency-Replayed` pass through unchanged; a keyless money movement is refused, a
  keyed one may be retried). Its only shared state is the rate-limit buckets in Valkey (`gateway-limits`).
- **Clients**: all client traffic goes through it. The web client's server-side proxy sends `/backend/kyc/...` and
  `/backend/wallet/...` to `{GATEWAY_URL}/kyc/...` and `/wallet/...` (compose: `http://gateway:8080`) and maps a
  rewritten `Location` back to its own `/backend/...` path; the browser opens live updates at `/realtime/ws`
  (`REALTIME_PUBLIC_URL`). The mobile app derives `/kyc`, `/wallet` and `/realtime/ws` from one `GATEWAY_URL`
  (`--dart-define`). Only the message sandbox (a dev tool) and Chabi are reached directly
  ([README, Clients](../../../microservices/Gateway/README.md#clients)).

## 2. Project structure

One project, `src/Gateway.API` (solution `Gateway.slnx`), plus `tests/Gateway.API.Tests`.

| Folder | Contents |
|---|---|
| `Program.cs` | the pipeline and endpoint mapping |
| `Edge/` | `TrustedProxies` (`TrustedProxySet`, refresher, `TrustedForwardedHeadersMiddleware`), `ClientIdentity`, `CorrelationIdMiddleware`, `SecurityHeadersMiddleware`, `RequestSizeGuardMiddleware`, `IdempotencyKeyGuardMiddleware`, `EdgeExtensions` (wiring, CORS, body limit), `EdgeOptions` |
| `RateLimiting/` | `EdgeRateLimiter` (global: flood guard, normal tier, concurrency), `StrictRateLimiterPolicy`, `SocketsRateLimiterPolicy`, `TokenBucketStore` (Redis/Valkey Lua bucket, local fallback, metrics), `RateLimitingOptions` |
| `Proxy/` | `LocationRewriteTransformProvider` (forwarded headers and `Location` rewrite per prefix route), `ProxyErrorMiddleware` (problem bodies for 502/503/504), `SafeRetryMiddleware`, `ReplicaDestinationResolver` (DNS → one destination per replica), `RequestTimeoutExtensions` |
| `Health/` | `UpstreamHealthCheck`, `GatewayHealthOptions` |
| `Authentication/` | `AuthOptions`, `EdgeAuthenticationExtensions` (optional Chabi token check) |
| `Observability/` | OpenTelemetry setup |

## 3. Domain model

Not applicable: the gateway has no domain. Its "model" is configuration: one YARP cluster per service, one catch-all
route per service, and extra routes for requests with their own policies.

| Route / cluster | Path match | Upstream (compose) |
|---|---|---|
| `kyc` | `/kyc/{**catch-all}` | `api:8080` (KYC.API) |
| `wallet` | `/wallet/{**catch-all}` | `wallet-api:8080` |
| `screening` | `/screening/{**catch-all}` | `screening-api:8080` |
| `payout` | `/payout/{**catch-all}` | `payout-api:8080` |
| `analytics` | `/analytics/{**catch-all}` | `analytics-api:8080` (Go) |
| `accounting` | `/accounting/{**catch-all}` | `accounting-api:8080` |
| `realtime` | `/realtime/{**catch-all}` | `realtime:8080` (WebSockets; `AuthorizationPolicy: Anonymous`, `RateLimiterPolicy: sockets`, `TimeoutPolicy: Disable`) |
| `wallet-top-ups`, `wallet-transfers`, `wallet-withdrawals` | `POST` on `/wallet/api/wallets/{walletId}/top-ups`, `/wallet/api/transfers`, `/wallet/api/withdrawals` (`Order: -1`) | cluster `wallet`; `RateLimiterPolicy: strict`; `Idempotency-Key` required (`Idempotency:RequiredOn`) |
| `payout-writes`, `accounting-reversals` | any write on `/payout`; `POST /accounting/api/journal-entries/{entryId}/reversal` | `strict` |
| `wallet-activity` | `GET` on `/wallet/api/wallets/{walletId}/activity` (`Order: -1`) | cluster `wallet`; the normal tier (no `RateLimiterPolicy`), `TimeoutPolicy: standard`; its own route so the feed's reads can get their own limits and metrics without touching `/wallet` |

`screening`, `payout`, `analytics` and `accounting` (and their write routes) have `AuthorizationPolicy: operator`.
Every route has the transform `PathRemovePrefix: /{name}` and a `TimeoutPolicy` (`standard` 30 s, `analytics`
`reports` 60 s). Every cluster has `LoadBalancingPolicy: PowerOfTwoChoices`, an active health check (`/health/ready`,
every 10 s, timeout 5 s, `ConsecutiveFailures`), a passive one (`TransportFailureRate`, reactivation after 30 s),
`AvailableDestinationsPolicy: HealthyAndUnknown` and an `HttpRequest.ActivityTimeout` of 100 s. Its one configured
destination (`primary`, e.g. `http://wallet-api:8080/`) is expanded at runtime into one destination per replica
address (`ReplicaDestinationResolver`, every 10 s).

## 4. Application layer

Not applicable: no use cases. The request pipeline in `Program.cs`, in order:

1. `TrustedForwardedHeadersMiddleware` when `ForwardedHeaders:Enabled` (the client address behind a trusted proxy;
   from anyone else incoming `X-Forwarded-*` are ignored)
2. `CorrelationIdMiddleware`, `SecurityHeadersMiddleware` (headers set when the response starts)
3. exception handler and status-code pages (RFC 9457 bodies for the gateway's own errors)
4. routing, CORS (before authentication: a preflight carries no token)
5. authentication, then the rate limiter (global `EdgeRateLimiter` and the route policies), then authorization
   (fallback: authenticated; `operator` on back-office routes)
6. request timeouts (the route's `TimeoutPolicy`), WebSockets
7. `/health/live`, `/health/ready`, and the reverse proxy with `RequestSizeGuardMiddleware`,
   `IdempotencyKeyGuardMiddleware`, `ProxyErrorMiddleware`, `SafeRetryMiddleware`, then (inside the retry loop)
   session affinity, load balancing and passive health checks

## 5. API

The gateway exposes the services' APIs under their prefixes (`/wallet/api/wallets/me` → Wallet.API
`/api/wallets/me`) plus its own endpoints:

| Method | Route | Auth | Responses |
|---|---|---|---|
| any | `/{service}/{**path}` | edge check when `Auth:Enabled` (except `/realtime`); `operator` role on screening, payout, analytics, accounting | the service's answer; `400` money-moving `POST` without `Idempotency-Key`; `401` invalid token at the edge; `403` not an operator on a back-office route; `413` body too large; `429` rate limited (`Retry-After`); `502` service unreachable, `503` no healthy replica (problem body names the service); `504` route timeout; `404` unmatched path |
| GET | `/health/live` | anonymous | `200` while the process runs |
| GET | `/health/ready` | anonymous | `{"status":..., "services":{...}}`; `200` when Healthy or Degraded, `503` when a cluster in `Health:RequiredClusters` is down |

Responses keep the services' bodies. A `Location` pointing at the service (relative `/api/...` or the upstream's
absolute address) is rewritten to go back through the prefix; other hosts are left alone. Details:
[README, Routes](../../../microservices/Gateway/README.md#routes).

## 6. Messaging

Not applicable: the gateway neither consumes nor publishes events.

## 7. Persistence

No database. The normal and strict rate-limit buckets live in Valkey (`gateway-limits`, compose: in memory only,
`noeviction`, no host port), one hash per tier and client (`gw:rl:{tier}:{sub:… | ip:…}` with `tokens` and `ts`),
expiring once the bucket would be full again. The Lua script reads Valkey's `TIME`, refills, takes a token and
answers `{granted, retry-after ms}` atomically. The flood guard, the concurrency and socket limits and the fallback
buckets are in process memory, per replica.

## 8. Key sequences

### Proxied request with edge auth on

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway
    participant J as Chabi JWKS
    participant S as Wallet.API
    C->>G: GET /wallet/api/wallets/me (Authorization, X-Correlation-Id?)
    G->>G: correlation id (keep valid, else trace id)
    G->>J: signing keys (cached)
    G->>G: RS512, iss, aud, lifetime, token_use=access
    G->>G: token bucket for sub
    G->>S: GET /api/wallets/me (Authorization unchanged, traceparent, X-Forwarded-*, X-Forwarded-Prefix: /wallet)
    S->>S: verifies the token again, checks ownership
    S-->>G: 200
    G-->>C: 200 (X-Correlation-Id)
```

### Service not running

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway
    participant S as payout-api (down)
    C->>G: GET /payout/api/payouts
    G->>S: forward (its destination is not known to be down yet)
    S--xG: connection refused
    G->>G: no other destination to retry on; ProxyErrorMiddleware logs the forwarder error
    G-->>C: 502 problem details {"service":"payout"}
    Note over G: once the readiness probe marked it down: 503 (no available destination)
```

### A replica dies under a GET

```mermaid
sequenceDiagram
    participant C as Client
    participant G as Gateway
    participant W1 as wallet-api #1 (gone)
    participant W2 as wallet-api #2
    participant V as Valkey
    C->>G: GET /wallet/api/wallets/me
    G->>V: EVAL bucket (normal tier, client)
    V-->>G: granted
    G->>W1: forward (power of two choices picked #1)
    W1--xG: connection refused (no response)
    G->>G: GET is safe to repeat: retry on a destination not tried yet
    G->>W2: forward
    W2-->>G: 200
    G-->>C: 200
    Note over G: passive health takes #1 out; the next DNS refresh drops its address
```

### WebSocket to Realtime

```mermaid
sequenceDiagram
    participant B as Browser
    participant G as Gateway
    participant R as Realtime
    B->>G: GET /realtime/ws (Upgrade, subprotocols realtime.v1, access_token.<jwt>)
    Note over G: route policy Anonymous: no edge token check
    G->>R: GET /ws (Upgrade)
    R->>R: verifies the token in its handshake
    R-->>G: 101 Switching Protocols (realtime.v1)
    G-->>B: 101, frames proxied both ways
```

## 9. Background processing

YARP's active health checks probe each destination's `/health/ready` every 10 s; `UpstreamHealthCheck` reads their
state through `IProxyStateLookup`. `ReplicaDestinationResolver`'s change token makes YARP resolve the destinations
again every 10 s. `TrustedProxyRefresher` re-resolves `ForwardedHeaders:KnownProxyHosts` every 15 s. The
StackExchange.Redis multiplexer reconnects to Valkey in the background.

## 10. Configuration

| Key | Default | Notes |
|---|---|---|
| `ReverseProxy:Routes:*`, `ReverseProxy:Clusters:*` | seven routes and clusters | addresses overridable by env, e.g. `ReverseProxy__Clusters__wallet__Destinations__primary__Address` |
| `RateLimiting:Enabled`; normal tier `TokenLimit`, `TokensPerPeriod`, `ReplenishmentPeriod` | `true`, `100`, `50`, `00:00:01` | shared through Redis; `/health/*` never limited |
| `RateLimiting:Strict:*` | `20`, `10`, `00:01:00` | route policy `strict` |
| `RateLimiting:FloodGuard:*` | `true`, `400`, `200`, `00:00:01` | in memory, per address and replica |
| `RateLimiting:ConcurrentRequestsPerClient`, `WebSocketsPerClient` | `32`, `10` | per replica; 0 turns one off |
| `RateLimiting:ExpectedReplicas` | `1` (scale overlay `2`) | local fallback holds `limit / ExpectedReplicas` |
| `RateLimiting:Redis:Configuration`, `KeyPrefix`, `Timeout`, `RetryAfterFailure` | none (compose `gateway-limits:6379,abortConnect=false`), `gw:rl:`, 250 ms, 2 s | |
| `ServiceDiscovery:Dns:Enabled`, `RefreshPeriod`, `AddressFamily` | `true`, `00:00:10`, `InterNetwork` | |
| `Retries:Enabled`, `MaxRetries`, `ConnectTimeout` | `true`, `1`, 2 s | the forwarder's connect timeout; a connect timeout (YARP `RequestTimedOut` with a `TimeoutException`) is retried like a refused connection, a slow response is not |
| `RequestTimeouts:Policies:*` | `standard` 30 s, `reports` 60 s | the routes' `TimeoutPolicy` |
| `Idempotency:RequiredOn` | the three wallet money routes, `POST` | `Route`, `Method` pairs |
| `Limits:MaxRequestBodySize` | `1048576` (1 MiB) | `413` on `Content-Length`; Kestrel cuts a chunked body at the same limit; bounds the retry buffer |
| `Cors:AllowedOrigins` | `http://localhost:13080` | no credentials; exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`, `X-Read-After` |
| `SecurityHeaders:Enabled`, `HstsMaxAge` | `true`, 365 days | HSTS only over TLS |
| `ForwardedHeaders:Enabled`, `KnownProxies`, `KnownNetworks`, `KnownProxyHosts`, `HostRefreshPeriod`, `ForwardLimit` | `false` (compose: on, host `web`; scale adds `gateway-lb`), 15 s, 2 | |
| `Health:RequiredClusters` | empty | clusters whose outage makes readiness `503` |
| `Auth:Enabled`, `Authority`, `Issuer`, `Audiences`, `Algorithms`, `ClockSkew`, `RequireHttpsMetadata` | `Enabled` false in Development, Docker and Testing; `RS512`; `00:00:05` | same shape as the APIs; on with `compose.gateway.identity.yml` |
| `Observability:*`, `OTEL_EXPORTER_OTLP_*` | service name `gateway` | |

`appsettings.Development.json` points the clusters at the compose host ports (KYC 8080, Wallet 18081, Screening
18082, Payout 18083, Analytics 18085, Realtime 18086, Accounting 18087). Compose overlay `gateway` publishes `:18090`
and adds `gateway-limits`; with `scale`, `compose.gateway.scale.yml` runs two replicas behind HAProxy (`gateway-lb`,
`devops/gateway/haproxy.cfg`: Docker DNS `server-template`, round robin, checks on `/health/ready`, its own
`X-Forwarded-For`), which keeps `:18090`.

## 11. Error handling and resilience

- A missing or failing upstream gives `502` (unreachable), `503` (no replica left that is healthy or not yet probed)
  or `504` (route timeout) with an RFC 9457 body naming the service; the gateway keeps serving the other routes,
  whatever subset of the stack runs. An unresolvable destination name stays configured (only its route fails).
- `HealthyAndUnknown`: replicas marked down by the active (`/health/ready`) or passive (`TransportFailureRate`) check
  get no traffic; new ones (unknown) do.
- Retries: one, on another destination, for a failure before any response, only for `GET`/`HEAD` or a `POST` with an
  `Idempotency-Key`, so a repeat never runs a side effect twice (the service replays the first answer).
- Rate limiting: flood guard per address, then shared buckets per verified `sub` or client address, then
  concurrency; an unverified token is never a partition key. Rejections are `429` with `Retry-After` and a problem
  body. A Valkey outage degrades to local buckets at `limit / ExpectedReplicas` (logged once, metered), never to no
  limit.
- `X-Correlation-Id` is accepted only when it is 1–128 characters of `[A-Za-z0-9._:-]`; otherwise a new one (the trace
  id) is issued. Incoming `X-Forwarded-*` are overwritten, and believed only from trusted proxies.
- An ID token is refused at the edge (`token_use` must be `access`).

## 12. Observability

OpenTelemetry over OTLP: ASP.NET Core and HttpClient spans, YARP's activity source, rate-limiter, ASP.NET Core,
HttpClient and runtime metrics, `Gateway.RateLimiting` (`gateway.rate_limit.fallback_decisions`,
`gateway.rate_limit.shared_store_available`), logs with trace ids and the correlation id in the log scope. W3C `traceparent` /
`tracestate` are propagated, so the service's span is a child of the gateway's. Off in `Testing`. Overlays
`compose.gateway.observability.yml` (and `compose.gateway.identity.yml` for auth). Readiness reports cluster names
only, never addresses.

## 13. Testing

`tests/Gateway.API.Tests` hosts the real gateway on Kestrel (`WebApplicationFactory.UseKestrel`) in front of fake
services on loopback ports (`GatewayFixture`, `FakeService`):

- `ProxyTests`: routing and prefix stripping, header pass-through, forwarded-header spoofing, `Location` rewriting,
  `502`/`503`, `413`, CORS preflight, a WebSocket echo through `/realtime/ws`, health;
- `EdgeTests`: trusted proxies (two buckets behind one; spoofing from an untrusted peer ignored; HSTS only over TLS),
  security headers, `X-Read-After`, the `Idempotency-Key` requirement, the `strict` tier, concurrency (an open
  WebSocket does not count), the socket cap, route timeouts;
- `ReplicaTests`: two replicas share traffic and a dead one sends everything to the survivor; safe retries (GET and
  keyed POST retried with the body, keyless POST and PUT not); DNS expansion;
- `RateLimitTests`, `AuthTests`: `429` with `Retry-After`; edge auth with a test RSA key, the `operator` role,
  per-`sub` buckets;
- `SharedRateLimitTests` (`Integration`, Valkey via Testcontainers): two gateway instances share one budget; the
  fallback test (no Docker) checks `limit / ExpectedReplicas` with the store unreachable;
- `UnitTests`: `Location` rewriting and correlation-id acceptance.

Run: `dotnet test Gateway.slnx` (Docker for the integration test). CI: `.github/workflows/gateway-ci.yml` (build,
tests, image, smoke run of the image, `haproxy -c`).

## 14. Known limitations

- Host clients of the local stack reach the gateway (or HAProxy) from Docker's bridge address, so anonymous host
  callers share one address bucket; browsers behind the web app have their own (per `sub` with edge auth).
- Next.js fills `X-Forwarded-For` only when it is missing, so a browser that talks to the web app directly can choose
  its own address bucket; a public deployment puts a proxy that overwrites it in front (`WEB_TRUSTED_PROXY_HOPS`) or
  turns edge auth on.
- Concurrency, socket caps and the flood guard are per gateway replica, not shared.
- Forwarded headers sent to the services (`X-Forwarded-*`, `X-Forwarded-Prefix`) are not used by them yet.
