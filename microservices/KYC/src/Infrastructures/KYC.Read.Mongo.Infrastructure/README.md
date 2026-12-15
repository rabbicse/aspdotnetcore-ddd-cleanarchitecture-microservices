# Read Infrastructure with MongoDB

## Prrequisites
- MongoDB
- Docker (For local environment)

## MongoDB Installation
The service is started by the shared compose base file [`devops/compose/compose.yml`](../../../../../devops/compose/compose.yml) at the repository root (see [`devops/README.md`](../../../../../devops/README.md)).
To start the dependencies without the API, run from the repository root (Docker Engine on Linux or Docker Desktop on Windows/macOS):

```
devops/scripts/up.sh -- up -d mongo
```

## References
- [ASP.NET-Core-Clean-Architecture-CQRS-Event-Sourcing](https://github.com/jeangatto/ASP.NET-Core-Clean-Architecture-CQRS-Event-Sourcing/tree/main/src/Shop.Query)
