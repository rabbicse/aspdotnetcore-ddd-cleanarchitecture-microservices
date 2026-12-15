# EventStore Infrastructure with EventStoreDB

## Prrequisites
- EventStoreDB
- Docker (For local environment)

## EventStoreDB Installation
The service is started by the shared compose base file [`devops/compose/compose.yml`](../../../../../devops/compose/compose.yml) at the repository root (see [`devops/README.md`](../../../../../devops/README.md)).
To start the dependencies without the API, run from the repository root (Docker Engine on Linux or Docker Desktop on Windows/macOS):

```
devops/scripts/up.sh -- up -d eventstore
```

## References
- [EventSourcing.NetCore](https://github.com/oskardudycz/EventSourcing.NetCore/tree/main/Core.EventStoreDB)
