# Roadmap

## Done
- KYC service with a rich domain model, CQRS, an event store and Kafka integration events
- Full test pyramid in CI: unit, API, integration, end-to-end and load tests
- .NET 10, central package management, `.slnx` solutions
- **Transactional outbox** for reliable, ordered integration events
- **PostgreSQL write side** behind PgBouncer, alongside SQL Server
- **PostgreSQL job queue** (`SKIP LOCKED`, `LISTEN/NOTIFY`, idempotency keys) replacing Hangfire
- **Elasticsearch** full-text customer search
- **ClickHouse** analytics for the verification funnel
- **OpenTelemetry** traces, metrics and logs with Jaeger, Prometheus, Loki and Grafana
- A root `devops/` folder with composable Docker Compose files per technology

## Next
- Drive the MongoDB and Elasticsearch projections from the outbox, so they are retried too
- Migrate from MediatR to [Mehedi.Mediator](https://www.nuget.org/packages/Mehedi.Mediator)
- **A digital wallet** around KYC, kept to six core cases
  ([storyline](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md)):
  1. Event contract (`docs/events.md`), the Kafka consumer fix and an inbox in KYC
  2. **Wallet**: wallets for verified customers, top-up
  3. **Notification**: idempotent inbox, retries, dead-letter topic
  4. **Screening** (AML): onboarding screening, then the P2P transfer saga in Wallet
  5. **Payout**: the withdrawal saga with compensation when the fake bank fails
  6. A storyline E2E test through compose
- **Identity** with [Chabi](https://github.com/rabbicse/chabi): done for Wallet, Screening and Payout; KYC and an API gateway (YARP) next
