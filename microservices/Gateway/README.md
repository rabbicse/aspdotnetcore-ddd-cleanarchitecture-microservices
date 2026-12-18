# Gateway

The API gateway: a [YARP](https://github.com/dotnet/yarp) reverse proxy on .NET 10 that gives the platform one public
entry point. It routes by path prefix to the services, strips the prefix, and handles the edge concerns: correlation
ids and trace context, per-client rate limits, request size limits, forwarded headers, CORS, health checks,
OpenTelemetry, and optionally a check of the Chabi token at the edge. It holds no state and has no database.

```text
client ──► gateway :18090 ──► /kyc/**        → api:8080             (KYC.API)
                         ├──► /wallet/**     → wallet-api:8080      (Wallet.API)
                         ├──► /screening/**  → screening-api:8080   (Screening.API)
                         ├──► /payout/**     → payout-api:8080      (Payout.API)
                         ├──► /analytics/**  → analytics-api:8080   (Analytics API, Go)
                         ├──► /accounting/** → accounting-api:8080  (Accounting API)
                         └──► /realtime/**   → realtime:8080        (push service, WebSockets: /realtime/ws → /ws)
```

## Routes

Routes and clusters are configuration (`appsettings.json`, section `ReverseProxy`), one route and one cluster per
service. The prefix is removed before forwarding, so the path the service sees is its own:

| Through the gateway | Reaches |
|---|---|
| `GET /kyc/api/customers/me` | KYC.API `GET /api/customers/me` |
| `GET /wallet/api/wallets/me` | Wallet.API `GET /api/wallets/me` |
| `POST /wallet/api/wallets/{id}/top-ups` | Wallet.API `POST /api/wallets/{id}/top-ups` |
| `GET /screening/api/screenings` | Screening.API `GET /api/screenings` |
| `GET /payout/api/payouts` | Payout.API `GET /api/payouts` |
| `GET /analytics/api/analytics/overview` | Analytics API `GET /api/analytics/overview` |
| `/accounting/...` | Accounting API, same path without `/accounting` |
| `ws://…/realtime/ws` | the push service's WebSocket `/ws` |
| `GET /{service}/health/ready` | that service's own readiness |

- **A service that is not running answers `502`** with an RFC 9457 problem body naming it (`"service": "payout"`);
  a timeout answers `504`. The gateway starts and serves the other routes whatever subset of the stack runs.
- **`Location` headers point back through the gateway.** A service's `201`/`202` `Location` of `/api/transfers/9`, or
  `http://wallet-api:8080/api/transfers/9` (as `CreatedAtAction` writes it), reaches the client as
  `/wallet/api/transfers/9`. Locations on other hosts are left alone.
- The service receives `X-Forwarded-For`, `-Proto`, `-Host` and `X-Forwarded-Prefix: /wallet` (the gateway overwrites
  any a client sent). The services don't use them yet; a service that builds absolute links can.
- Unmatched paths are `404` from the gateway itself.

### Adding a route

Add a route and a cluster with the same name to `ReverseProxy` (or as environment variables, e.g.
`ReverseProxy__Clusters__wallet__Destinations__primary__Address`), copying an existing pair:
`Match.Path` `/{name}/{**catch-all}`, transform `PathRemovePrefix: /{name}`, and the cluster's `HealthCheck` block.
Prefix routes get the forwarded headers and the `Location` rewrite automatically (`LocationRewriteTransformProvider`).

## Edge concerns

| Concern | How | Settings |
|---|---|---|
| Correlation id | `X-Correlation-Id`: the caller's when it is 1–128 chars of `[A-Za-z0-9._:-]`, else a new one (the request's trace id). Forwarded, returned on the response, tagged on the span, in the log scope. | — |
| Trace context | W3C `traceparent`/`tracestate` propagated by the forwarder: the service's span is a child of the gateway's (or of the caller's when the gateway does not trace). | `Observability:*` |
| Rate limits | A token bucket per client, partitioned by the **verified** token's `sub` when edge auth is on, else by client address (an unverified token is never trusted for this). `429` with `Retry-After` and a problem body. `/health/*` is never limited. | `RateLimiting:Enabled`, `TokenLimit` (burst, 100), `TokensPerPeriod` (50), `ReplenishmentPeriod` (1 s), `QueueLimit` (0) |
| Body size | `413` with a problem body when `Content-Length` is over the limit, before anything is forwarded; Kestrel cuts off a chunked body at the same limit. 1 MiB: the APIs take small JSON, documents go to object storage by presigned URL. | `Limits:MaxRequestBodySize` |
| CORS | One policy for the browser origins listed; exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`; allows `Authorization`, `Content-Type`, `Idempotency-Key`, `X-Correlation-Id`, trace headers. No credentials (tokens travel in a header). Preflights are answered at the edge. | `Cors:AllowedOrigins` |
| Forwarded headers | The gateway is the edge and ignores incoming `X-Forwarded-*`. Behind a TLS terminator, trust it explicitly. | `ForwardedHeaders:Enabled`, `KnownProxies`, `KnownNetworks` |
| Health | `/health/live`: the process. `/health/ready`: YARP's **active health checks** (each cluster's `/health/live` every 15 s), as `{"status":"Degraded","services":{"kyc":"healthy","payout":"unhealthy",…}}`; `200` while the gateway can serve (`Healthy`/`Degraded`), `503` only when a cluster in `Health:RequiredClusters` is down. Cluster names only, never addresses. | `Health:RequiredClusters`, each cluster's `HealthCheck` |
| Telemetry | OpenTelemetry like KYC: ASP.NET Core and HttpClient spans, YARP's activity source, rate-limiter and runtime metrics, logs with trace ids, over OTLP. Off in `Testing`. | `Observability:*`, `OTEL_EXPORTER_OTLP_*` |

Clusters use `AvailableDestinationsPolicy: HealthyOrPanic`: with one destination per service, a destination the active
check marked down is still tried (so a missing service is a clear `502`, not a `503` "no destinations"), and with
several destinations traffic avoids the unhealthy ones.

On the local stack every host client reaches the gateway from Docker's bridge address, so anonymous callers share one
bucket; the defaults (burst 100, 50/s) are sized for that. With edge auth on, each signed-in user has their own.

`Idempotency-Key` and `Idempotency-Replayed` pass through untouched in both directions: idempotency stays with the
services ([docs/idempotency.md](../../docs/idempotency.md)).

## Auth

The services verify every Chabi token themselves (defence in depth): the gateway forwards `Authorization` unchanged and
never mints or exchanges tokens. With `Auth:Enabled=true` it also checks the token at the edge, with the same `Auth:*`
settings and checks as the APIs ([docs/identity.md](../../docs/identity.md)): RS512 signature against Chabi's JWKS,
issuer, audience, lifetime, `token_use=access`. A request without a valid token is `401` and never reaches a service.
Permissions and ownership (`403`) stay with the services.

- Off in `Development`, `Docker` and `Testing`; on in compose with the identity overlay
  (`devops/compose/compose.gateway.identity.yml`).
- The **`/realtime` route is anonymous at the edge** (`AuthorizationPolicy: Anonymous`): a browser cannot put a header
  on a WebSocket, so the push service checks the token in its own handshake.
- `/health/*` stays anonymous.

## Run

```bash
cd microservices/Gateway
dotnet run --project src/Gateway.API          # Development: http://localhost:5190, routes to the host ports (8080, 18081, ...)
dotnet test Gateway.slnx                      # in-process tests, no Docker
```

In compose: overlay `gateway` (part of `all`), on <http://localhost:18090>:

```bash
devops/scripts/up.sh postgres wallet gateway
curl -i http://localhost:18090/wallet/api/wallets/me
curl -s http://localhost:18090/health/ready
```

`appsettings.Development.json` points the clusters at the host ports of the compose stack (KYC 8080, Wallet 18081,
Screening 18082, Payout 18083, Analytics 18085, Realtime 18086, Accounting 18087).

## Clients

All client traffic to the platform's services goes through the gateway:

| Client | How | Settings |
|---|---|---|
| Web (`clients/web`) | Its server-side proxy sends `/backend/kyc/...` to `{GATEWAY_URL}/kyc/...` and `/backend/wallet/...` to `{GATEWAY_URL}/wallet/...` (compose: `http://gateway:8080`), with the Chabi token as `Authorization` in Chabi mode. A `Location` the gateway rewrote (`/wallet/api/transfers/9`) is turned into the app's own path (`/backend/wallet/api/transfers/9`). The browser opens the live-updates WebSocket at `ws://localhost:18090/realtime/ws`. | `GATEWAY_URL`, `REALTIME_PUBLIC_URL` (compose: `WEB_GATEWAY_URL`, `WEB_REALTIME_URL`) |
| Mobile (`clients/mobile`) | One base URL; KYC is `{GATEWAY_URL}/kyc`, Wallet `{GATEWAY_URL}/wallet`, live updates `ws://…/realtime/ws`. | `--dart-define=GATEWAY_URL` (default `http://10.0.2.2:18090`, the Android emulator's host) |

Two things stay outside it on purpose: the **message sandbox** (`tools/message-sandbox`, a dev tool that shows the
emails Notification sent; not a platform service, so no route) and **Chabi**, the identity provider (sign-in and token
refresh). `KYC_API_URL` / `WALLET_API_URL` (web env, mobile dart-defines) still point one client straight at a service
when it runs on its own, without the stack.

In compose, the `web` service depends on the gateway being healthy, and the helper scripts add the `gateway` overlay
whenever `web` is asked for. `Cors:AllowedOrigins` lists the web origins (`http://localhost:13080`,
`http://127.0.0.1:13080`) for pages that would call the gateway from the browser; the web client itself calls it only
server-side, and the WebSocket handshake is not subject to CORS (Realtime checks the `Origin` itself,
`REALTIME_ALLOWED_ORIGINS`). Without edge auth, the rate-limit bucket is per client address, so every request the web
server forwards shares one bucket (the web container's address); with the `identity` overlay each signed-in user has
their own (`sub`).

## Tests

`tests/Gateway.API.Tests` hosts the real gateway on Kestrel (`WebApplicationFactory.UseKestrel`) in front of fake
services on loopback ports: routing and prefix stripping, header pass-through (`Authorization`, `Idempotency-Key`,
`Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`), forwarded-header spoofing, `Location` rewriting, `502` for a
service that is not running, `413`, `429` with `Retry-After`, CORS preflight, a WebSocket echo through `/realtime/ws`,
health, and edge auth with a test RSA key (valid, wrong audience, ID token, expired, anonymous realtime, per-`sub`
buckets). CI: `.github/workflows/gateway-ci.yml` (build, tests, image, and a smoke run of the image).

## Layout

```text
src/Gateway.API/
  Program.cs                       pipeline: forwarded headers → correlation id → CORS → authentication → rate limiter
                                   → authorization → WebSockets → health / reverse proxy
  Edge/                            correlation id, rate limits, body size, CORS and forwarded-header options
  Proxy/                           Location rewrite + forwarded headers per prefix route, problem bodies for 502/503/504
  Health/UpstreamHealthCheck.cs    readiness from YARP's active health checks
  Authentication/                  optional Chabi token check (same Auth:* as the APIs)
  Observability/                   OpenTelemetry (as in Wallet and KYC)
tests/Gateway.API.Tests/           in-process tests with fake services
```
