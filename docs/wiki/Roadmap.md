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
- **Ordering** service consuming KYC events ("only verified customers can order")
- **Payments** with a saga, then **Notifications**
- **Identity** with [Chabi](https://github.com/rabbicse/chabi) and an API gateway (YARP)
