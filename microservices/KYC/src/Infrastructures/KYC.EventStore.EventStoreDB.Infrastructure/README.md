# EventStore Infrastructure with EventStoreDB

The customers' write model ([ADR 0006](../../../docs/adr/0006-event-sourced-customer.md)): `KurrentEventStreamStore`
implements `IEventStreamStore` (`KYC.Write.Infrastructure/EventSourcing`) on EventStoreDB through the maintained
[KurrentDB.Client](https://www.nuget.org/packages/KurrentDB.Client), which speaks to EventStoreDB 24.10 servers and
accepts `esdb://` and `kurrentdb://` connection strings.

- One stream per customer (`customer-{id}`) and per owner reservation (`customerowner-{ownerId}`).
- Appends carry the expected revision (`StreamState.NoStream` for a new stream); a mismatch becomes
  `WrongExpectedRevisionException`, which the unit of work turns into a `409`.
- The publisher's subscription is a catch-up subscription to `$all` with a server-side stream-prefix filter
  (`customer-`), so no system projection is needed.

`AddEventStoreInfrastructureServices(config)` registers the client (singleton) and the store; both hosts call it, and
`ConnectionStrings:EventStoreDbConnection` is required.

## EventStoreDB

The server is started by the shared compose base file [`devops/compose/compose.yml`](../../../../../devops/compose/compose.yml)
at the repository root (see [`devops/README.md`](../../../../../devops/README.md)). To start it alone, from the repository
root:

```
devops/scripts/up.sh -- up -d eventstore
```

The integration tests (`KurrentEventStreamStoreTests`, `WriteSideTests`) start their own container
(`eventstore/eventstore:24.10.17`, override with `KYC_TEST_EVENTSTORE_IMAGE`).

## References
- [EventSourcing.NetCore](https://github.com/oskardudycz/EventSourcing.NetCore/tree/main/Core.EventStoreDB)
