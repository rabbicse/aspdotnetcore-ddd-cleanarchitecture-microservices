# Gateway: low-level design

Service folder: [`microservices/Gateway`](../../../microservices/Gateway/README.md). See also the wiki page
[API Gateway](../../wiki/API-Gateway.md).

## 1. Purpose and boundaries

The gateway is the platform's single public HTTP and WebSocket entry point: a YARP reverse proxy on .NET 10 that routes
by path prefix and handles edge concerns.

- **Owns**: routing configuration (`ReverseProxy`), edge policies (correlation id, rate limits, body size, CORS,
  forwarded headers), readiness across upstreams, and an optional edge token check.
- **Never**: holds state or a database, consumes or publishes events, mints or exchanges tokens, decides permissions
  or ownership (`403` stays with the services), or handles idempotency (`Idempotency-Key` and `Idempotency-Replayed`
  pass through unchanged).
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
| `Edge/` | `CorrelationIdMiddleware`, `RequestSizeGuardMiddleware`, `EdgeExtensions` (rate limiter, CORS, forwarded headers, body limit), `EdgeOptions` |
| `Proxy/` | `LocationRewriteTransformProvider` (forwarded headers and `Location` rewrite per prefix route), `ProxyErrorMiddleware` (problem bodies for 502/503/504) |
| `Health/` | `UpstreamHealthCheck`, `GatewayHealthOptions` |
| `Authentication/` | `AuthOptions`, `EdgeAuthenticationExtensions` (optional Chabi token check) |
| `Observability/` | OpenTelemetry setup |

## 3. Domain model

Not applicable: the gateway has no domain. Its "model" is configuration: one YARP route and one cluster per service.

| Route / cluster | Path match | Upstream (compose) |
|---|---|---|
| `kyc` | `/kyc/{**catch-all}` | `api:8080` (KYC.API) |
| `wallet` | `/wallet/{**catch-all}` | `wallet-api:8080` |
| `screening` | `/screening/{**catch-all}` | `screening-api:8080` |
| `payout` | `/payout/{**catch-all}` | `payout-api:8080` |
| `analytics` | `/analytics/{**catch-all}` | `analytics-api:8080` (Go) |
| `accounting` | `/accounting/{**catch-all}` | `accounting-api:8080` |
| `realtime` | `/realtime/{**catch-all}` | `realtime:8080` (WebSockets; `AuthorizationPolicy: Anonymous`) |

Every route has the transform `PathRemovePrefix: /{name}`. Every cluster has an active health check (`/health/live`,
every 15 s, timeout 5 s, `ConsecutiveFailures`), `AvailableDestinationsPolicy: HealthyOrPanic` and an
`HttpRequest.ActivityTimeout` of 100 s.

## 4. Application layer

Not applicable: no use cases. The request pipeline in `Program.cs`, in order:

1. `UseTrustedForwardedHeaders` (incoming `X-Forwarded-*` ignored unless `ForwardedHeaders:Enabled`)
2. `CorrelationIdMiddleware`
3. exception handler and status-code pages (RFC 9457 bodies for the gateway's own errors)
4. routing, CORS (before authentication: a preflight carries no token)
5. authentication, then the rate limiter (partitions by verified `sub`), then authorization
6. WebSockets
7. `/health/live`, `/health/ready`, and the reverse proxy with `RequestSizeGuardMiddleware`,
   `ProxyErrorMiddleware`, session affinity, load balancing and passive health checks

## 5. API

The gateway exposes the services' APIs under their prefixes (`/wallet/api/wallets/me` → Wallet.API
`/api/wallets/me`) plus its own endpoints:

| Method | Route | Auth | Responses |
|---|---|---|---|
| any | `/{service}/{**path}` | edge check when `Auth:Enabled` (except `/realtime`) | the service's answer; `401` invalid token at the edge; `413` body too large; `429` rate limited (`Retry-After`); `502` service not running (problem body names the service); `504` timeout; `404` unmatched path |
| GET | `/health/live` | anonymous | `200` while the process runs |
| GET | `/health/ready` | anonymous | `{"status":..., "services":{...}}`; `200` when Healthy or Degraded, `503` when a cluster in `Health:RequiredClusters` is down |

Responses keep the services' bodies. A `Location` pointing at the service (relative `/api/...` or the upstream's
absolute address) is rewritten to go back through the prefix; other hosts are left alone. Details:
[README, Routes](../../../microservices/Gateway/README.md#routes).

## 6. Messaging

Not applicable: the gateway neither consumes nor publishes events.

## 7. Persistence

Not applicable: stateless, no database. Rate-limit buckets are in process memory, per replica.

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
    G->>S: forward (HealthyOrPanic still tries the one destination)
    S--xG: connection refused
    G->>G: ProxyErrorMiddleware logs the forwarder error
    G-->>C: 502 problem details {"service":"payout"}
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

YARP's active health checks probe each cluster's `/health/live` every 15 s; `UpstreamHealthCheck` reads their state
through `IProxyStateLookup`. Nothing else runs in the background.

## 10. Configuration

| Key | Default | Notes |
|---|---|---|
| `ReverseProxy:Routes:*`, `ReverseProxy:Clusters:*` | seven routes and clusters | addresses overridable by env, e.g. `ReverseProxy__Clusters__wallet__Destinations__primary__Address` |
| `RateLimiting:Enabled`, `TokenLimit`, `TokensPerPeriod`, `ReplenishmentPeriod`, `QueueLimit` | `true`, `100`, `50`, `00:00:01`, `0` | `/health/*` never limited |
| `Limits:MaxRequestBodySize` | `1048576` (1 MiB) | `413` on `Content-Length`; Kestrel cuts a chunked body at the same limit |
| `Cors:AllowedOrigins` | `http://localhost:13080` | no credentials; exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id` |
| `ForwardedHeaders:Enabled`, `KnownProxies`, `KnownNetworks` | `false` | enable only behind a trusted TLS terminator |
| `Health:RequiredClusters` | empty | clusters whose outage makes readiness `503` |
| `Auth:Enabled`, `Authority`, `Issuer`, `Audiences`, `Algorithms`, `ClockSkew`, `RequireHttpsMetadata` | `Enabled` false in Development, Docker and Testing; `RS512`; `00:00:05` | same shape as the APIs; on with `compose.gateway.identity.yml` |
| `Observability:*`, `OTEL_EXPORTER_OTLP_*` | service name `gateway` | |

`appsettings.Development.json` points the clusters at the compose host ports (KYC 8080, Wallet 18081, Screening
18082, Payout 18083, Analytics 18085, Realtime 18086, Accounting 18087). Compose overlay `gateway` publishes `:18090`.

## 11. Error handling and resilience

- A missing or failing upstream gives `502` (or `504` on timeout, `503` when YARP has no destination) with an
  RFC 9457 body naming the service; the gateway keeps serving the other routes, whatever subset of the stack runs.
- `HealthyOrPanic`: with one destination per service a destination marked down is still tried (a clear `502`, not
  "no destinations"); with several, traffic avoids unhealthy ones. Passive health checks are on.
- Rate limiting: token bucket per verified `sub` when edge auth is on, else per client address; an unverified token is
  never used as a partition key. Rejections are `429` with `Retry-After` and a problem body.
- `X-Correlation-Id` is accepted only when it is 1–128 characters of `[A-Za-z0-9._:-]`; otherwise a new one (the trace
  id) is issued. Incoming `X-Forwarded-*` are overwritten.
- An ID token is refused at the edge (`token_use` must be `access`).

## 12. Observability

OpenTelemetry over OTLP: ASP.NET Core and HttpClient spans, YARP's activity source, rate-limiter, ASP.NET Core,
HttpClient and runtime metrics, logs with trace ids and the correlation id in the log scope. W3C `traceparent` /
`tracestate` are propagated, so the service's span is a child of the gateway's. Off in `Testing`. Overlays
`compose.gateway.observability.yml` (and `compose.gateway.identity.yml` for auth). Readiness reports cluster names
only, never addresses.

## 13. Testing

`tests/Gateway.API.Tests` (no Docker) hosts the real gateway on Kestrel (`WebApplicationFactory.UseKestrel`) in front
of fake services on loopback ports (`GatewayFixture`, `FakeService`):

- `ProxyTests`: routing and prefix stripping, header pass-through (`Authorization`, `Idempotency-Key`,
  `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`), forwarded-header spoofing, `Location` rewriting, `502`,
  `413`, CORS preflight, a WebSocket echo through `/realtime/ws`, health;
- `RateLimitTests`: `429` with `Retry-After` and a problem body;
- `AuthTests`: edge auth with a test RSA key (valid, wrong audience, ID token, expired, anonymous realtime, anonymous
  health, per-`sub` rate-limit buckets);
- `UnitTests`: `Location` rewriting and correlation-id acceptance.

Run: `dotnet test Gateway.slnx`. CI: `.github/workflows/gateway-ci.yml` (build, tests, image, smoke run of the image).

## 14. Known limitations

- On the local stack all host clients reach the gateway from Docker's bridge address, and every request of the web
  client comes from the web server's address, so anonymous callers share one rate-limit bucket (per `sub` with edge
  auth).
- Rate-limit state is per replica, not shared.
- Forwarded headers sent to the services (`X-Forwarded-*`, `X-Forwarded-Prefix`) are not used by them yet.
- One destination per cluster in the shipped configuration.
