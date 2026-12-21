# Realtime: live updates over WebSocket

A small Go service that pushes each signed-in user a notification when something happens to **their own** customer
or wallet: KYC verified or rejected, wallet opened, top-up credited, transfer completed or rejected, withdrawal
completed or failed. The web and mobile clients re-read the wallet when a push arrives instead of polling every few
seconds. Polling stays as the fallback, so the clients work the same without this service.

```text
kyc.customers ──┬─ group "realtime" (indexer) ──► realtime.owners (compacted: customerId → owner sub)
                │                                        │
                │                         loader (every replica, from the start)
                │                                        ▼
                └─ dispatcher (every replica, ──► owner index ──► hub ──► GET /ws (WebSocket) ──► browser, app
wallet.events ───  from the end, no group)
```

## What a client receives

A JSON text frame per notification. Ids and statuses only: never names, amounts, balances, reason codes, owner ids
or bank references. The client re-reads the resource through the API (which checks ownership as usual).

```json
{"type":"wallet.topped-up","event":"wallet.topped-up.v1","eventId":"0193c1a2-…","occurredOn":"2026-12-16T09:30:00Z",
 "status":"Completed","walletId":"1a2b…","customerId":"6b1d…","topUpId":"6f70…"}
```

| `type` | `status` | ids | from |
|---|---|---|---|
| `hello` | | `scope`: `owner`, `all` or `filtered` | sent first on every connection |
| `kyc.customer-verified` / `kyc.customer-rejected` | `Verified` / `Rejected` | `customerId` | `kyc.customers` |
| `wallet.opened` | `Opened` | `walletId`, `customerId` | `wallet.events` |
| `wallet.topped-up` | `Completed` | `walletId`, `customerId`, `topUpId` | `wallet.events` |
| `wallet.top-up-declined` | `Declined` | `walletId`, `customerId`, `topUpId` | `wallet.events` |
| `wallet.transfer-completed` | `Completed` | `transferId`, `senderWalletId`, `recipientWalletId` (sent to sender and recipient) | `wallet.events` |
| `wallet.transfer-rejected` | `Rejected` | `transferId`, `senderWalletId` | `wallet.events` |
| `wallet.withdrawal-completed` / `-failed` | `Completed` / `Failed` | `withdrawalId`, `walletId`, `customerId` | `wallet.events` |

Other events (`kyc.customer-created/updated.v1`, which carry the name, documents, …) are not pushed; their payloads
are not decoded beyond the ids. The payload type has no field for a name or an amount.

## Delivery semantics

**Best effort, to the socket.** A notification goes to the connections open at that moment; nothing is stored or
replayed. A client that was disconnected (network, restart, token expiry) misses what happened meanwhile, so clients
**re-read their state on every (re)connect** (the `hello` frame says "connected"). The dispatcher reads from the end of
the topics and commits nothing: a notification nobody was connected for is not worth replaying. Events can arrive
twice (the outbox delivers at least once); a push only triggers a re-read, so a duplicate is harmless.

That is why there is no inbox and no dead-letter topic: Realtime changes no business state. An event that breaks the
contract is logged and skipped (its owning consumers dead-letter it).

Slow clients are dropped: each connection has a bounded send buffer (`REALTIME_SEND_BUFFER`, 32); a client that falls
further behind is closed with `1013 Try Again Later` and reconnects.

## Ownership: event → Chabi `sub`

Wallet events carry `customerId` (`senderCustomerId`/`recipientCustomerId` for transfers), never the user. Only
`kyc.customer-verified.v1` carries the owner (`ownerId`, the Chabi `sub` that registered the customer; docs/events.md).
Realtime keeps an index **customerId → owner** and publishes each notification under the keys `owner:<sub>` of every
customer it concerns.

The index must outlive restarts *and* Kafka's 7-day retention (a customer verified a month ago still gets pushes), so
it is kept in a **compacted Kafka topic, `realtime.owners`** (key: customer id, value `{"ownerId":"…"}`, a tombstone
when `kyc.customer-deleted.v1` arrives):

- the **indexer** (consumer group `realtime`, `kyc.customers` from the earliest offset) writes the topic, then commits:
  at least once, and the writes are idempotent (same key, same value);
- the **loader** (every replica, no group) reads the topic from the start on boot, then follows it. The service is
  ready (`/health/ready`) once it has caught up;
- the **dispatcher** also applies verifications and deletions it sees directly, so a wallet event right after the
  verification reaches the owner without waiting for the round trip through `realtime.owners`.

Why not the alternatives: rebuilding from the earliest offset of `kyc.customers` loses every customer verified more
than 7 days ago; a database (a new PostgreSQL database, or a file on a volume) would be a second store to run and
back up for a few bytes per customer, and a volume pins the service to one instance. The compacted topic is Kafka's
own key-value log: no new infrastructure, any number of replicas, kept forever (`retention.ms=-1`). It is Realtime's
private state, not part of the event contract (like Screening's CDC topics); `kafka-init` creates it
(`devops/kafka/topics.txt`) and the service creates it too when it is missing.

Limits of the bootstrap: on its very first start the indexer sees only what `kyc.customers` still retains (7 days).
Customers verified before that have no owner in the index until their next `kyc.customer-verified.v1`; their owners
miss pushes (and fall back to polling) until then.

A first rejection is not pushed. The owner is learnt only from `kyc.customer-verified.v1`, so a customer who was
rejected before ever being verified (the usual rejection) has no owner in the index, and the `Rejected` push for them
is dropped. The client sees the status on its next read of `GET /api/customers/me`. A fix would put the nullable
`ownerId` on `kyc.customer-rejected.v1` as well, which is a change to the personal-data rule in docs/events.md, so it
is left as a decision for the contract owner.

**Scaling out.** The dispatcher and loader read without a consumer group, so every replica sees every event and
reaches the connections it holds; the indexer's group shares the writing. Run as many replicas as needed behind the
gateway (sticky sessions are not required).

## The endpoint: `GET /ws`

Container port 8080 (`REALTIME_HTTP_ADDR`); the compose overlay publishes `127.0.0.1:18086`; the gateway routes
`/realtime/ws` to `http://realtime:8080/ws`. The server selects subprotocol `realtime.v1` (clients offer it).

**Auth on** (`REALTIME_AUTH_ENABLED=true`, the `identity` overlay): a Chabi access token, verified like the .NET
APIs and the Analytics API (RS512 only, JWKS from `{authority}/.well-known/jwks.json`, iss, aud, exp/nbf with skew,
`token_use: access`). The token may come, in this order, as:

1. `Authorization: Bearer <jwt>` (mobile and other non-browser clients);
2. a second subprotocol `access_token.<jwt>`: browsers cannot set headers on a WebSocket, so they offer
   `["realtime.v1", "access_token.<jwt>"]` (a JWT is base64url and dots, valid in a subprotocol). The server answers
   with `realtime.v1` only, so the token is not echoed;
3. `?access_token=<jwt>` as a last resort (URLs end up in proxy logs; Realtime never logs them).

Then:

| Caller | Receives | Filters |
|---|---|---|
| A customer (any valid token) | their own events: `owner:<sub>` | `?customerId=`/`?walletId=` refused (`403`) |
| `realtime:read` (granted to the `operator` role by `identity-init`) | everything | optional `?customerId=` / `?walletId=` (comma-separated or repeated, up to 20) |

The connection is closed (`1008`, "token expired") when the token expires; the client reconnects with a fresh one.
No token or a bad one: `401`.

**Auth off** (default, like the other APIs in the compose stack): anyone may listen, to everything, or filtered with
`?customerId=` / `?walletId=` (that is what the clients do in `AUTH_MODE=none`). Development only.

Also:

- **Origin check**: a browser request's `Origin` must be the request's own host or match `REALTIME_ALLOWED_ORIGINS`
  (host patterns: `localhost:13080,*.example.com`); otherwise `403`. Requests without `Origin` (mobile, curl) are not
  browsers and pass.
- **Limits**: `REALTIME_MAX_CONNECTIONS` (10000 per replica, then `503`) and `REALTIME_MAX_CONNECTIONS_PER_USER` (10 per
  token subject, then `429`; not applied with auth off, where every client behind a gateway shares its address).
- **Keepalive**: a ping every `REALTIME_PING_INTERVAL` (25 s); no pong within `REALTIME_WRITE_TIMEOUT` (10 s) closes the
  connection. Clients only listen: a data frame from a client closes the connection. Read limit 1 KiB.
- **Shutdown**: open connections are closed with `1001 Going Away` before the server stops.
- `GET /health/live` (process up) and `GET /health/ready` (owner index loaded and a broker answers). The image is
  distroless; the container health check runs `/realtime healthcheck`.

Try it with auth off:

```bash
devops/scripts/up.sh postgres wallet realtime        # or "all"
websocat 'ws://localhost:18086/ws?walletId=<wallet id>' --protocol realtime.v1
# top up that wallet (POST /api/wallets/{id}/top-ups on :18081) and watch the push arrive
```

## Configuration

| Variable | Default | Meaning |
|---|---|---|
| `REALTIME_HTTP_ADDR` | `:8080` | listen address |
| `REALTIME_KAFKA_BROKERS` | `localhost:29092` | bootstrap brokers (compose: `kafka:9092`) |
| `REALTIME_KAFKA_GROUP_ID` | `realtime` | the indexer's consumer group |
| `REALTIME_KAFKA_CUSTOMERS_TOPIC` / `_WALLET_TOPIC` / `_OWNERS_TOPIC` | `kyc.customers` / `wallet.events` / `realtime.owners` | topics |
| `REALTIME_KAFKA_CLIENT_ID` | `realtime` | client id prefix |
| `REALTIME_AUTH_ENABLED` | `false` | require Chabi tokens |
| `REALTIME_AUTH_AUTHORITY` | | Chabi as Realtime reaches it (`http://chabi:8080`); required with auth |
| `REALTIME_AUTH_ISSUER` | the authority | expected `iss` (`CHABI_ISSUER`) |
| `REALTIME_AUTH_AUDIENCES` | | accepted `aud` (the `wallet-app` client id); required with auth |
| `REALTIME_AUTH_CLOCK_SKEW` | `5s` | tolerance on `exp`/`nbf` |
| `REALTIME_ALLOWED_ORIGINS` | (own host only) | extra browser origins, host patterns |
| `REALTIME_MAX_CONNECTIONS`, `REALTIME_MAX_CONNECTIONS_PER_USER` | `10000`, `10` | limits |
| `REALTIME_SEND_BUFFER` | `32` | queued notifications per connection before it is dropped |
| `REALTIME_PING_INTERVAL`, `REALTIME_WRITE_TIMEOUT` | `25s`, `10s` | keepalive and write deadline |
| `REALTIME_LOG_LEVEL` | `info` | `debug` logs every push |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset (no tracing) | traces over OTLP/gRPC; each push continues the event's `traceparent` |

## Clients

Both clients connect through the API gateway's `/realtime/ws` route (`ws://localhost:18090/realtime/ws` on the local
stack; anonymous at the edge, this service checks the handshake's token).

- Web (`clients/web`): `lib/client/use-realtime.ts` asks the Next.js route `/api/realtime` for the socket URL
  (`REALTIME_PUBLIC_URL`, default `ws://localhost:18090/realtime/ws`; an absolute URL such as `ws://localhost:18086/ws`
  goes direct, empty turns it off) and, signed in, the access token. Next.js route handlers cannot upgrade a
  connection, so the `/backend` proxy cannot carry the WebSocket: the browser connects to the gateway itself and sends
  the token as a subprotocol. The wallet screen re-reads balance and ledger on each push and polls every 60 s instead
  of 5 s while connected.
- Mobile (`clients/mobile`): `lib/features/realtime` (`web_socket_channel`), `walletPushesProvider`; the URL is
  derived from `--dart-define=GATEWAY_URL` (`ws://10.0.2.2:18090/realtime/ws` by default); `REALTIME_URL` overrides it
  (e.g. `ws://10.0.2.2:18086/ws`), defined but empty turns it off.

Both reconnect with backoff (1 s doubling to 30 s, with jitter) and fetch a fresh token for each attempt.

## Code

```text
cmd/realtime/          main: config, the three Kafka readers, the hub, HTTP (/ws, /health/*)
internal/push/         event → notification (route.go), customer → owner index (owners.go), fan-out hub (hub.go)
internal/ws/           the WebSocket endpoint: handshake auth, limits, origin check, writer, ping, token expiry
internal/kafka/        indexer, loader and dispatcher (franz-go)
internal/auth/         Chabi RS512 verification (same rules as Analytics) and token extraction; authtest for tests
internal/config/       REALTIME_* variables
internal/platform/     logging, startup retries, HTTP server, container health check
internal/telemetry/    OpenTelemetry tracing over OTLP
```

## Tests

```bash
go test ./...                                     # unit: routing, hub, auth, the endpoint over real sockets
go test -tags integration ./internal/...          # Testcontainers Kafka: owner index, restart, push, tombstone
```

CI: [`.github/workflows/realtime-ci.yml`](../../.github/workflows/realtime-ci.yml) (gofmt, vet, unit tests with `-race`,
integration tests, image build).
