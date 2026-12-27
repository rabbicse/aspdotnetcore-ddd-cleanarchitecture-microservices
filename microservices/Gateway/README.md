# Gateway

The API gateway: a [YARP](https://github.com/dotnet/yarp) reverse proxy on .NET 10 that gives the platform one public
entry point. It routes by path prefix to the services, strips the prefix, spreads each route over the service's
replicas, and handles the edge concerns: correlation ids and trace context, rate limits shared by every gateway
replica, safe retries, per-route timeouts, request size limits, the `Idempotency-Key` requirement on money-moving
POSTs, trusted forwarded headers, security headers, CORS, health checks, OpenTelemetry, and optionally a check of the
Chabi token (and the `operator` role on the back-office routes) at the edge. It has no database; the only shared
state is the rate-limit buckets in a small Valkey (`gateway-limits`).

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

- **A service that is not running answers `502`** with an RFC 9457 problem body naming it (`"service": "payout"`),
  or `503` once the readiness probe has marked its last replica down; a route timeout answers `504`. The gateway
  starts and serves the other routes whatever subset of the stack runs.
- **`Location` headers point back through the gateway.** A service's `201`/`202` `Location` of `/api/transfers/9`, or
  `http://wallet-api:8080/api/transfers/9` (as `CreatedAtAction` writes it), reaches the client as
  `/wallet/api/transfers/9`. Locations on other hosts are left alone.
- The service receives `X-Forwarded-For`, `-Proto`, `-Host` and `X-Forwarded-Prefix: /wallet` (the gateway overwrites
  any a client sent). The services don't use them yet; a service that builds absolute links can.
- Unmatched paths are `404` from the gateway itself.

### Adding a route

Add a route and a cluster with the same name to `ReverseProxy` (or as environment variables, e.g.
`ReverseProxy__Clusters__wallet__Destinations__primary__Address`), copying an existing pair:
`Match.Path` `/{name}/{**catch-all}`, transform `PathRemovePrefix: /{name}`, `TimeoutPolicy: standard`, and the
cluster's `LoadBalancingPolicy` and `HealthCheck` blocks. Prefix routes get the forwarded headers and the `Location`
rewrite automatically (`LocationRewriteTransformProvider`). A back-office service adds `AuthorizationPolicy: operator`;
a money-moving `POST` gets its own route (same cluster, `Methods: [POST]`, `Order: -1`, `RateLimiterPolicy: strict`)
and, if its clients send the key, an `Idempotency:RequiredOn` entry.

### Routes with their own policies

| Route | Match | Policies |
|---|---|---|
| `wallet-top-ups` | `POST /wallet/api/wallets/{walletId}/top-ups` | `strict` rate limit, `Idempotency-Key` required |
| `wallet-transfers` | `POST /wallet/api/transfers` | `strict`, `Idempotency-Key` required |
| `wallet-withdrawals` | `POST /wallet/api/withdrawals` | `strict`, `Idempotency-Key` required |
| `screening`, `payout`, `analytics`, `accounting` | their prefix | `operator` (with edge auth on); `analytics` has the longer `reports` timeout |
| `payout-writes`, `accounting-reversals` | any write on `/payout`, `POST /accounting/api/journal-entries/{id}/reversal` | `operator`, `strict` |
| `realtime` | `/realtime/**` | `Anonymous`, `sockets` (open WebSockets per client), `TimeoutPolicy: Disable` |

The web and mobile clients send `Idempotency-Key` on exactly the three wallet POSTs (`clients/web/lib/api/wallet.ts`,
`clients/mobile/lib/features/wallet/data/wallet_api.dart`); KYC's creating POSTs take an optional key, so the gateway
does not require one there.

## Edge concerns

| Concern | How | Settings |
|---|---|---|
| Client identity | The gateway is the edge: incoming `X-Forwarded-*` are ignored and overwritten, except from a **trusted proxy** (`KnownProxies`, `KnownNetworks`, or `KnownProxyHosts` re-resolved every 15 s). From one, `X-Forwarded-For` is walked from the right to the first untrusted address, which becomes the client (and the `X-Forwarded-For` the service sees); `X-Forwarded-Proto` sets the scheme. In compose the trusted proxies are the web app (`web`, which sends the browser's address) and, with `scale`, the HAProxy (`gateway-lb`). | `ForwardedHeaders:Enabled` (compose: on), `KnownProxies`, `KnownNetworks`, `KnownProxyHosts`, `HostRefreshPeriod`, `ForwardLimit` (2) |
| Correlation id | `X-Correlation-Id`: the caller's when it is 1–128 chars of `[A-Za-z0-9._:-]`, else a new one (the request's trace id). Forwarded, returned on the response, tagged on the span, in the log scope. | — |
| Trace context | W3C `traceparent`/`tracestate` propagated by the forwarder: the service's span is a child of the gateway's (or of the caller's when the gateway does not trace). | `Observability:*` |
| Rate limits | See [Rate limits](#rate-limits). `429` with `Retry-After` and a problem body; `/health/*` is never limited. | `RateLimiting:*` |
| Retries | One more attempt on **another** destination when forwarding failed before any response (connection refused or reset, or no connection within `Retries:ConnectTimeout`, 2 s: a stopped container's address does not refuse, it stays silent): only `GET`/`HEAD` or a `POST` with `Idempotency-Key` (its body buffered, at most `Limits:MaxRequestBodySize`). Never a keyless `POST`, other methods, a response timeout or a WebSocket. | `Retries:Enabled`, `MaxRetries` (1), `ConnectTimeout` (2 s) |
| Timeouts | Named ASP.NET Core request timeouts the routes pick (`TimeoutPolicy`): `standard` 30 s, `reports` 60 s (analytics); `/realtime` none. A timeout cancels the forwarded call and answers `504` with a problem body. | `RequestTimeouts:Policies:{name}` |
| Idempotency-Key | Required on the routes and methods listed (the three wallet money movements): a missing or blank key is `400` with a problem body, before forwarding. The service still validates and stores it. | `Idempotency:RequiredOn` (`Route`, `Method`) |
| Body size | `413` with a problem body when `Content-Length` is over the limit, before anything is forwarded; Kestrel cuts off a chunked body at the same limit. 1 MiB: the APIs take small JSON, documents go to object storage by presigned URL. | `Limits:MaxRequestBodySize` |
| Security headers | Every response: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` unless the service set one, no `Server` / `X-Powered-By`; `Strict-Transport-Security` only on a request that came over TLS (directly or as a trusted proxy's `X-Forwarded-Proto: https`). | `SecurityHeaders:Enabled`, `HstsMaxAge` (365 days) |
| CORS | One policy for the browser origins listed; exposes `Location`, `Retry-After`, `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`, `X-Read-After`; allows `Authorization`, `Content-Type`, `Idempotency-Key`, `If-Match`, `X-Read-After`, `X-Correlation-Id`, trace headers. No credentials (tokens travel in a header). Preflights are answered at the edge. | `Cors:AllowedOrigins` |
| Read-your-writes | `X-Read-After` passes through unchanged both ways (Wallet returns one after a write; a client sends it on the next read). | — |
| Health | `/health/live`: the process. `/health/ready`: YARP's **active health checks** (each destination's `/health/ready` every 10 s), as `{"status":"Degraded","services":{"kyc":"healthy","payout":"unhealthy",…}}`; `200` while the gateway can serve (`Healthy`/`Degraded`), `503` only when a cluster in `Health:RequiredClusters` is down. Cluster names only, never addresses. | `Health:RequiredClusters`, each cluster's `HealthCheck` |
| Telemetry | OpenTelemetry like KYC: ASP.NET Core and HttpClient spans, YARP's activity source, rate-limiter metrics (`Microsoft.AspNetCore.RateLimiting`, `Gateway.RateLimiting`), runtime metrics, logs with trace ids, over OTLP. Off in `Testing`. | `Observability:*`, `OTEL_EXPORTER_OTLP_*` |

`Idempotency-Key` and `Idempotency-Replayed` pass through untouched in both directions: idempotency stays with the
services ([docs/idempotency.md](../../docs/idempotency.md)); the gateway only refuses a keyless money movement and
retries a keyed one.

### Rate limits

In order, per proxied request:

1. **Flood guard**: an in-memory token bucket per client address and replica (burst 400, 200/s), checked first, with
   no network hop.
2. **Normal tier**: a token bucket per client, the verified token's `sub` when edge auth is on, else the client
   address (an unverified token is never trusted for this). **Shared by every gateway replica** through Redis/Valkey:
   one Lua script refills and takes a token atomically, on the server's clock (`gw:rl:normal:{client}`).
3. **Concurrent requests** per client and replica (32), except on the WebSocket route.
4. **Route policies** (YARP `RateLimiterPolicy`): `strict`, a second, much smaller shared bucket on the money-moving
   routes (burst 20, 10 per minute); `sockets`, open WebSockets per client and replica (10) on `/realtime`.

Without `RateLimiting:Redis:Configuration`, or while the store is unreachable, slow (`Redis:Timeout`, 250 ms) or
failing, each replica decides locally with `limit / ExpectedReplicas` of every bucket, so the fleet stays near the
configured limit. It never fails open: the transition is logged once (`The shared rate-limit store (Redis) is
unreachable or failing ...`), every local decision while degraded is counted (`gateway.rate_limit.fallback_decisions`,
gauge `gateway.rate_limit.shared_store_available`), and Redis is tried again after `Redis:RetryAfterFailure` (2 s).

| Setting | Default |
|---|---|
| `RateLimiting:Enabled` | `true` |
| `RateLimiting:TokenLimit`, `TokensPerPeriod`, `ReplenishmentPeriod` (normal tier) | `100`, `50`, `00:00:01` |
| `RateLimiting:Strict:TokenLimit`, `TokensPerPeriod`, `ReplenishmentPeriod` | `20`, `10`, `00:01:00` |
| `RateLimiting:FloodGuard:Enabled`, `TokenLimit`, `TokensPerPeriod`, `ReplenishmentPeriod` | `true`, `400`, `200`, `00:00:01` |
| `RateLimiting:ConcurrentRequestsPerClient`, `WebSocketsPerClient` (0: off) | `32`, `10` |
| `RateLimiting:ExpectedReplicas` | `1` (the scale overlay: `2`) |
| `RateLimiting:Redis:Configuration`, `KeyPrefix`, `Timeout`, `RetryAfterFailure` | none (compose: `gateway-limits:6379,abortConnect=false`), `gw:rl:`, `00:00:00.250`, `00:00:02` |

Behind the web app every browser now has its own address bucket (the web proxy sends `X-Forwarded-For`); host clients
of the local stack still share Docker's bridge address. With edge auth each signed-in user has their own bucket.

### Replicas and load balancing

Each destination address with a host name is resolved through DNS every 10 s (`ReplicaDestinationResolver`) into one
destination per address: with three `wallet-api` replicas, `primary` becomes `primary[172.18.0.7]`, … each sent with
`Host: wallet-api:8080`. A name that does not resolve (the service is not running) is kept as configured, so only its
own route fails. (YARP 2.3's `AddDnsDestinationResolver` does the same expansion but fails the whole proxy
configuration when any one name does not resolve, so the gateway would not start with a partial stack.)

Every cluster: `LoadBalancingPolicy: PowerOfTwoChoices`; active checks on `/health/ready` (10 s, timeout 5 s,
`ConsecutiveFailures`); passive `TransportFailureRate` (a destination whose transport failures pass the rate is taken
out for 30 s); `AvailableDestinationsPolicy: HealthyAndUnknown`, so traffic goes only to replicas not known to be down,
and a cluster with none left answers `503`. Except `wallet`: `HealthyOrPanic`, which sends to every replica when none
is ready. When the drill "one shard's primary down" (`devops/drills`) first ran, Wallet's readiness failed on any one
shard, so every replica was not ready although the other shard's customers could still be served, and with
`HealthyAndUnknown` the gateway answered `503` for 83 % of the first shard's reads. Wallet's readiness now stays up
while one shard answers (`/health/shards` names a shard that does not); `HealthyOrPanic` stays as the second line of
defence.

| Setting | Default |
|---|---|
| `ServiceDiscovery:Dns:Enabled`, `RefreshPeriod`, `AddressFamily` | `true`, `00:00:10`, `InterNetwork` |
| `Retries:Enabled`, `MaxRetries`, `ConnectTimeout` | `true`, `1`, `00:00:02` |
| `RequestTimeouts:Policies:standard`, `reports` | `00:00:30`, `00:01:00` |

### Several gateway replicas

`devops/scripts/up.sh ... gateway scale` adds `devops/compose/compose.gateway.scale.yml`: two gateway replicas without a
host port, behind **HAProxy** (`gateway-lb`, `haproxy:3.4.10-alpine`, config `devops/gateway/haproxy.cfg`) on
`:18090`. HAProxy finds the replicas through Docker's DNS (`resolvers docker`, `server-template`), round-robins, checks
each on `/health/ready`, drops any `X-Forwarded-For` the client sent and adds its own; the gateway trusts it
(`ForwardedHeaders:KnownProxyHosts`). The replicas share the rate-limit buckets in `gateway-limits` and set
`ExpectedReplicas=2` for the fallback. The web app keeps calling `http://gateway:8080`, which Docker's DNS spreads over
the replicas.

## Auth

The services verify every Chabi token themselves (defence in depth): the gateway forwards `Authorization` unchanged and
never mints or exchanges tokens. With `Auth:Enabled=true` it also checks the token at the edge, with the same `Auth:*`
settings and checks as the APIs ([docs/identity.md](../../docs/identity.md)): RS512 signature against Chabi's JWKS,
issuer, audience, lifetime, `token_use=access`. A request without a valid token is `401` and never reaches a service.
Permissions and ownership (`403`) stay with the services.

- Off in `Development`, `Docker` and `Testing`; on in compose with the identity overlay
  (`devops/compose/compose.gateway.identity.yml`).
- The back-office routes (`/screening`, `/payout`, `/analytics`, `/accounting`) need Chabi's **`operator` role**
  (`AuthorizationPolicy: operator`, the token's `roles` claim): a customer's token is `403` there and never forwarded.
  The services still check their own permissions (`screening:read`, `accounting:adjust`, ...). With auth off the policy
  allows everyone, like every other route.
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
`REALTIME_ALLOWED_ORIGINS`). The web proxy sends the browser's address as `X-Forwarded-For` and the gateway trusts the
web container, so without edge auth each browser has its own address bucket; with the `identity` overlay each
signed-in user has their own (`sub`). Next.js fills `X-Forwarded-For` only when the request has none, so a browser
talking to the web app directly could set its own: in a public deployment put a proxy that overwrites it in front of
the web app (`WEB_TRUSTED_PROXY_HOPS=1`) or turn edge auth on.

## Tests

`tests/Gateway.API.Tests` hosts the real gateway on Kestrel (`WebApplicationFactory.UseKestrel`) in front of fake
services on loopback ports:

- `ProxyTests`: routing and prefix stripping, header pass-through (`Authorization`, `Idempotency-Key`,
  `Idempotency-Replayed`, `X-Correlation-Id`, `traceparent`), forwarded-header spoofing, `Location` rewriting,
  `502`/`503` for a service that is not running, `413`, CORS preflight, a WebSocket echo through `/realtime/ws`, health;
- `EdgeTests`: trusted proxies (two clients behind one proxy, two buckets; spoofed `X-Forwarded-For` from an untrusted
  peer ignored; HSTS only over TLS), security headers, `X-Read-After` both ways, the `Idempotency-Key` requirement, the
  `strict` tier, per-client concurrency (an open WebSocket does not count), the socket cap, `504` on a route timeout and
  none on `/realtime`;
- `ReplicaTests`: two replicas both get traffic and a dead one sends everything to the survivor; retries (a `GET` and
  a keyed `POST` with its body retried, a keyless `POST` and a `PUT` not); DNS expansion of destinations;
- `RateLimitTests`, `AuthTests`: `429` with `Retry-After`; edge auth with a test RSA key (valid, wrong audience, ID
  token, expired, anonymous realtime and health, the `operator` role, per-`sub` buckets);
- `SharedRateLimitTests` (`[Trait("Category", "Integration")]`, Docker): two gateway instances on one Valkey
  (Testcontainers) share one budget; and, without Docker, an unreachable store falls back to `limit / ExpectedReplicas`.

`dotnet test Gateway.slnx` runs everything (Docker for the integration test); `--filter "Category!=Integration"` skips
it. CI: `.github/workflows/gateway-ci.yml` (build, tests, image, a smoke run of the image, `haproxy -c` on the HAProxy
config).

## Layout

```text
src/Gateway.API/
  Program.cs                       pipeline: trusted forwarded headers → correlation id → security headers → CORS →
                                   authentication → rate limiter → authorization → request timeouts → WebSockets →
                                   health / reverse proxy (size guard → Idempotency-Key guard → problem bodies →
                                   retries → load balancing → passive health)
  Edge/                            client identity, trusted proxies, correlation id, body size, Idempotency-Key guard,
                                   security headers, CORS and options
  RateLimiting/                    flood guard, shared token buckets (Redis/Valkey Lua, local fallback), tiers
  Proxy/                           Location rewrite + forwarded headers per prefix route, problem bodies for
                                   502/503/504, safe retries, replica (DNS) discovery, request timeouts
  Health/UpstreamHealthCheck.cs    readiness from YARP's active health checks
  Authentication/                  optional Chabi token check (same Auth:* as the APIs)
  Observability/                   OpenTelemetry (as in Wallet and KYC)
tests/Gateway.API.Tests/           in-process tests with fake services
```
