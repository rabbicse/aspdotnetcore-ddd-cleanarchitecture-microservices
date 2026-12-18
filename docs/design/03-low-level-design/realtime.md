# Realtime: low-level design

Service folder: [`microservices/Realtime`](../../../microservices/Realtime/README.md) (Go, own `go.mod`). See also the
wiki page [Realtime Service](../../wiki/Realtime-Service.md).

## 1. Purpose and boundaries

Realtime pushes each signed-in user a notification over WebSocket when something happens to their own customer or
wallet, so clients re-read through the API instead of polling every few seconds.

- **Owns**: the WebSocket endpoint `GET /ws`, the in-memory connection hub, and the customer → owner index, kept in
  its private compacted topic `realtime.owners`.
- **Reads**: `kyc.customers` and `wallet.events`.
- **Never**: sends names, amounts, balances, reason codes, owner ids or bank references (ids and statuses only),
  stores or replays notifications (best effort), changes business state, runs a database, has an inbox or a
  dead-letter topic, or logs tokens. Clients keep polling as a fallback, so they work without it.

## 2. Project structure

| Package | Contents |
|---|---|
| `cmd/realtime` | `main`: config, the three Kafka readers (indexer, loader, dispatcher), the hub, HTTP (`/ws`, `/health/*`), `healthcheck` subcommand |
| `internal/push` | `route.go` (`Decode`: event → `Notification`, `Routed`, `OwnerChange`), `owners.go` (`Owners` index, subscription keys), `hub.go` (`Hub`, `Client`, `Limits`) |
| `internal/ws` | `Handler`: handshake auth, filters, limits, origin check, writer, ping, token expiry |
| `internal/kafka` | `Indexer`, `Loader`, `Dispatcher`, `EnsureOwnersTopic`, `ToMessage` (franz-go) |
| `internal/auth` | `Authenticator` (Chabi RS512 verification), `TokenFrom`, `Subprotocol`; `authtest` for tests |
| `internal/config`, `internal/platform`, `internal/telemetry` | `REALTIME_*` variables; logging, startup retries, HTTP server, container health check; OTLP tracing |
| `internal/testsupport` | Testcontainers Kafka |

Dependencies: `cmd → ws / kafka → push`, `ws → auth`; `push` depends on nothing in the service.

## 3. Domain model

Go types in `internal/push`:

| Type | Meaning |
|---|---|
| `Message` | one event as read: `Topic`, `Key`, `Headers`, `Value` |
| `Notification` | the frame sent: `type` (name without version), `event`, `eventId`, `occurredOn`, `status`, and optional `customerId`, `walletId`, `topUpId`, `transferId`, `senderWalletId`, `recipientWalletId`, `withdrawalId` |
| `Routed` | a notification and whom it concerns: `Customers`, `Wallets` |
| `OwnerChange` | `CustomerID` and `OwnerID` (empty: forget the customer) |
| `Decoded` | `Push *Routed` and/or `Owner *OwnerChange` |
| `Owners` | thread-safe map customer id → owner `sub` (`Owner`, `Apply`, `Len`) |
| `Hub`, `Client`, `Limits` | registered connections by subscription key; `MaxConnections`, `MaxConnectionsPerOwner`, `SendBuffer` |

Events read (everything else is skipped): `kyc.customer-verified.v1`, `kyc.customer-rejected.v1`,
`kyc.customer-deleted.v1`, `wallet.opened.v1`, `wallet.topped-up.v1`, `wallet.transfer-completed.v1`,
`wallet.transfer-rejected.v1`, `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1`.
`kyc.customer-verified.v1` with an `ownerId` produces an `OwnerChange`; `kyc.customer-deleted.v1` produces a
forgetting change. An event with bad headers or ids is `ErrInvalid` and skipped.

Subscription keys: `*` (`KeyAll`), `owner:<sub>`, `customer:<id>`, `wallet:<id>`. `Routed.Keys` publishes each
notification under `*`, every concerned customer, each customer's owner when the index knows it, and every wallet.

| Notification `type` | `status` | ids |
|---|---|---|
| `hello` (first frame) | | `scope`: `owner`, `all` or `filtered` |
| `kyc.customer-verified` / `kyc.customer-rejected` | `Verified` / `Rejected` | `customerId` |
| `wallet.opened` | `Opened` | `walletId`, `customerId` |
| `wallet.topped-up` | `Completed` | `walletId`, `customerId`, `topUpId` |
| `wallet.transfer-completed` | `Completed` | `transferId`, `senderWalletId`, `recipientWalletId` (to sender and recipient) |
| `wallet.transfer-rejected` | `Rejected` | `transferId`, `senderWalletId` |
| `wallet.withdrawal-completed` / `-failed` | `Completed` / `Failed` | `withdrawalId`, `walletId`, `customerId` |

## 4. Application layer

Not applicable as a separate layer: the use cases are small functions.

- `push.Decode(Message)`: validates headers and ids and maps the event to `Decoded`.
- `kafka.Dispatch(message, owners, hub, log, span)`: applies an owner change to the index first (so a wallet event
  right after a verification reaches the owner without waiting for `realtime.owners`), then `hub.Publish` under
  `Routed.Keys`.
- `kafka.OwnerRecords(records, ownersTopic, log)`: maps a batch of `kyc.customers` records to `realtime.owners`
  records, in order (key: customer id; value `{"ownerId":"..."}`, or a tombstone).
- `ws.Handler.authorize`: decides the subscription (see section 5).

## 5. API

| Method | Route | Auth | Responses |
|---|---|---|---|
| GET | `/ws` (WebSocket, subprotocol `realtime.v1`) | token when `REALTIME_AUTH_ENABLED` | `101`; `400` bad filter; `401` no or bad token (`WWW-Authenticate: Bearer`); `403` filter without `realtime:read`, or disallowed `Origin`; `429` too many connections for this user; `503` too many connections (both with `Retry-After: 5`) |
| GET | `/health/live` | anonymous | process up |
| GET | `/health/ready` | anonymous | owner index loaded and a broker answers |

Container port 8080, host `127.0.0.1:18086`; the gateway routes `/realtime/ws` → `/ws` anonymously at the edge.

Token sources, in order: `Authorization: Bearer`, a second subprotocol `access_token.<jwt>` (browsers; the server
answers with `realtime.v1` only), `?access_token=`. Verification: RS512, JWKS from `{authority}/.well-known/jwks.json`,
`iss`, `aud`, `exp`/`nbf` with skew, `token_use` = `access`.

| Caller | Receives | Filters (`?customerId=`, `?walletId=`, up to 20) |
|---|---|---|
| customer (valid token) | `owner:<sub>` | refused (`403`) |
| `realtime:read` (operator) | everything, or the filtered ids | allowed |
| auth off (development) | everything, or the filtered ids | allowed |

Connection rules: clients only listen (a data frame closes the connection; read limit 1 KiB); ping every 25 s, no
pong within the write timeout closes; token expiry closes with `1008`; a slow client is closed with `1013`; shutdown
closes with `1001`. Browser `Origin` must be the request's host or match `REALTIME_ALLOWED_ORIGINS`.

## 6. Messaging

| Reader | Topics | Group | Start | Commits |
|---|---|---|---|---|
| Indexer | `kyc.customers` → produces `realtime.owners` | `realtime` | earliest | after producing |
| Loader | `realtime.owners` | none (every replica) | from the start, then follows | no |
| Dispatcher | `kyc.customers`, `wallet.events` | none (every replica) | the end | no |

- `realtime.owners`: compacted, 3 partitions, `retention.ms=-1`, key customer id. It is private state, not part of
  the event contract. `kafka-init` creates it (`devops/kafka/topics.txt`) and `EnsureOwnersTopic` creates it if
  missing.
- No inbox and no DLQ: duplicates only cause a harmless extra re-read; invalid events are logged and skipped (the
  owning consumers dead-letter them).
- Order: per customer key on `kyc.customers` and `realtime.owners`, so the last owner write per customer wins.

## 7. Persistence

No database. State:

- `realtime.owners` (compacted Kafka topic): customer id → `{"ownerId":"<sub>"}`, tombstone on deletion. Survives
  restarts and Kafka's 7-day retention of `kyc.customers`.
- In memory per replica: the `Owners` map (rebuilt by the loader on start) and the hub's connections and send buffers.

## 8. Key sequences

### Owner index and push

```mermaid
sequenceDiagram
    participant KC as kyc.customers
    participant IX as Indexer (group realtime)
    participant RO as realtime.owners
    participant LD as Loader (each replica)
    participant DP as Dispatcher (each replica)
    participant OW as Owners index
    participant HB as Hub
    participant B as Browser (owner:<sub>)
    KC->>IX: kyc.customer-verified.v1 (ownerId)
    IX->>RO: produce key customerId, {"ownerId"}
    IX->>KC: commit
    RO->>LD: record
    LD->>OW: Apply
    KC->>DP: kyc.customer-verified.v1
    DP->>OW: Apply (no wait for the round trip)
    DP->>HB: Publish verified under *, customer:<id>, owner:<sub>
    HB->>B: frame
    Note over DP: later, wallet.events: wallet.topped-up.v1 (customerId)
    DP->>OW: Owner(customerId) = sub
    DP->>HB: Publish under owner:<sub>, wallet:<id>, ...
    HB->>B: frame; client re-reads the wallet through the API
```

### Connect with auth on

```mermaid
sequenceDiagram
    participant B as Browser
    participant H as ws.Handler
    participant A as auth.Authenticator
    participant HB as Hub
    B->>H: GET /ws, subprotocols realtime.v1, access_token.<jwt>
    H->>A: Verify(token)
    A-->>H: claims (sub, permissions, exp)
    H->>H: subscription: owner:<sub> (no realtime:read)
    H->>HB: Register(principal, keys)
    alt over a limit
        HB-->>H: ErrTooManyForOwner / ErrTooManyConnections
        H-->>B: 429 / 503, Retry-After 5
    else
        H-->>B: 101 realtime.v1
        H-->>B: hello {scope: owner}
        Note over B: re-read state on every (re)connect
    end
```

## 9. Background processing

Three goroutine loops per replica: the indexer (consumer group, produce then commit), the loader (marks the service
ready once it reaches the end offsets read at start, or after an idle poll of 2 s), and the dispatcher. Per connection:
a writer, a ping ticker and a token-expiry timer.

## 10. Configuration

| Variable | Default |
|---|---|
| `REALTIME_HTTP_ADDR` | `:8080` |
| `REALTIME_KAFKA_BROKERS` | `localhost:29092` (compose `kafka:9092`) |
| `REALTIME_KAFKA_GROUP_ID` | `realtime` |
| `REALTIME_KAFKA_CUSTOMERS_TOPIC` / `_WALLET_TOPIC` / `_OWNERS_TOPIC` | `kyc.customers` / `wallet.events` / `realtime.owners` |
| `REALTIME_KAFKA_CLIENT_ID` | `realtime` |
| `REALTIME_AUTH_ENABLED` | `false` (on with `compose.realtime.identity.yml`) |
| `REALTIME_AUTH_AUTHORITY`, `REALTIME_AUTH_AUDIENCES` | required with auth |
| `REALTIME_AUTH_ISSUER` | the authority |
| `REALTIME_AUTH_CLOCK_SKEW` | `5s` |
| `REALTIME_ALLOWED_ORIGINS` | own host only |
| `REALTIME_MAX_CONNECTIONS`, `REALTIME_MAX_CONNECTIONS_PER_USER` | `10000`, `10` |
| `REALTIME_SEND_BUFFER` | `32` |
| `REALTIME_PING_INTERVAL`, `REALTIME_WRITE_TIMEOUT` | `25s`, `10s` |
| `REALTIME_LOG_LEVEL` | `info` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset: no tracing |

Clients connect through the gateway's `/realtime/ws` (anonymous at the edge; the handshake carries the token): web
`clients/web/lib/client/use-realtime.ts` (URL from the Next.js route `/api/realtime`, `REALTIME_PUBLIC_URL`, default
`ws://localhost:18090/realtime/ws`), mobile `clients/mobile/lib/features/realtime` (derived from `GATEWAY_URL`;
`REALTIME_URL` dart-define overrides).

## 11. Error handling and resilience

- Best effort to the socket: a notification reaches only the connections open at that moment; clients re-read on
  every (re)connect and reconnect with backoff (1 s doubling to 30 s, with jitter).
- Slow clients: a full send buffer closes the connection with `1013 Try Again Later`.
- Indexer: at least once; writes are idempotent (same key, same value); a failed commit just re-reads the batch.
- Invalid events: logged and skipped by all three readers.
- Scale-out: the loader and dispatcher read without a group, so every replica sees every event; no sticky sessions
  needed. Limits apply per replica.
- Readiness is withheld until the owner index has caught up, so a new replica does not miss owners.

## 12. Observability

OTLP tracing (W3C propagator): each push continues the event's `traceparent`, with `realtime.delivered` and
`realtime.dropped` span attributes; health requests are traced through `otelhttp`. Structured logs never contain
tokens or URLs with tokens; `REALTIME_LOG_LEVEL=debug` logs every push. No custom metrics. Overlay
`compose.realtime.observability.yml`. The distroless image's health check runs `/realtime healthcheck`.

## 13. Testing

```bash
go test ./...                              # unit: routing, hub, auth, config, the endpoint over real sockets
go test -tags integration ./internal/...   # Testcontainers Kafka: owner index, restart, push, tombstone
```

Unit tests: `route_test.go` (decoding and keys), `hub_test.go` (limits, slow clients), `auth_test.go`,
`config_test.go`, `handler_test.go` (real WebSocket connections, auth with `authtest` keys). CI:
`.github/workflows/realtime-ci.yml` (gofmt, vet, unit tests with `-race`, integration tests, image build).

## 14. Known limitations

- Nothing is stored or replayed; a disconnected client misses pushes and must re-read.
- First start: the indexer sees only what `kyc.customers` retains (7 days); customers verified earlier have no owner
  until their next `kyc.customer-verified.v1`, and their users fall back to polling.
- With auth off anyone can listen to everything (development only); the per-user limit is not applied then.
- `?access_token=` can end up in proxy logs; it is the last-resort token source.
- Connection limits and the owner index are per replica (the index is rebuilt in memory on every start).
