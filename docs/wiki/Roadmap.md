# Roadmap

The working list is [docs/development-todo.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/development-todo.md);
this page is its summary.

## Done

**KYC (the reference service)**
- Rich `Customer` aggregate, Clean Architecture, CQRS (writes to PostgreSQL behind PgBouncer or SQL Server, reads from
  MongoDB behind DistCache or Redis)
- Transactional outbox and inbox (Mehedi.EventBus); KYC.Worker drives every read model from `kyc.customers`
- [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator) instead of MediatR; a PostgreSQL job queue
  (`SKIP LOCKED`, `LISTEN/NOTIFY`) instead of Hangfire
- Elasticsearch search, ClickHouse analytics, MinIO documents with presigned URLs
- Chabi tokens, ownership by `sub`, `GET /api/customers/me`; `Idempotency-Key` on every creating POST
- Domain events appended to EventStoreDB after the commit (a side log; see *In progress*)

**The digital wallet: all six core cases** ([design](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md))
- [[Wallet Service]]: wallets, top-ups, transfer and withdrawal sagas, double-entry ledger, idempotency key expiry
- [[Screening Service]]: sanctions table with an admin API, fuzzy matching on Elasticsearch fed by Debezium CDC,
  transfer rules, 30-day name purge
- [[Payout Service]]: fake bank, retries with backoff and jitter, durable partner idempotency, stuck-payout alert
- [[Notification Service]]: emails through the Go message sandbox, never sent twice
- Event contract [docs/events.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/events.md);
  topics created up front by `kafka-init`
- Storyline E2E of all six cases against the compose stack (`storyline-e2e.yml`)

**Around the wallet**
- [[Accounting Service]]: general ledger from the events, trial balance, reconciliation, reversals
- [[Audit Service]] (Go): envelope-only audit trail on ClickHouse
- [[Analytics Service]] (Go): business analytics from the events, Grafana *Wallet business*
- [[Realtime Service]] (Go): WebSocket push of a user's own events
- [[API Gateway]] (YARP): routes every API and the WebSocket, rate limits, edge auth; the web and mobile clients
  reach the services only through it
- Identity with [Chabi](https://github.com/rabbicse/chabi): every API verifies its tokens (overlay `identity`)
- Clients: Next.js web and Flutter mobile (Android and iOS in CI)
- One compose stack (`up.sh all`), observability for every service, one CI workflow per service

## In progress

- **KYC: full event sourcing on EventStoreDB** (to-do section 13). Today `Customer` lives in PostgreSQL / SQL Server and
  EventStoreDB only receives the events after the commit; nothing reads the stream back. The plan:
  - ADR 0006; `Customer` rehydrates from its events
  - an event-sourced repository with expected revisions (`409` on a conflict)
  - a catch-up subscription publishing the same integration events, so `docs/events.md` stays byte-compatible
  - an owner reservation stream instead of the unique index; an import of existing rows

## Next

- Regenerate the system-design diagrams (gateway and Realtime still drawn as planned, and the clients still drawn
  calling KYC and Wallet directly; add Accounting and Analytics)
- Screening: erase the name on `kyc.customer-deleted.v1`; a real sanctions list import and phonetic matching
- Payout: retention for `fake_bank.payments`; an Alertmanager and a manual-review state
- Accounting: `amount` + `currency` on `payout.succeeded.v1`, a card settlement event, a daily close
- Audit: metrics, a Grafana panel, an optional retention TTL
- Storyline: a k6 scenario for transfers; one trace across every service in Jaeger
- An Analytics page for operators in the web client
- Release chores for the `Mehedi.*` packages (keys, trusted publishing)
