# Distributed Cache 
## Setup Redis Stack on docker
The service is started by the shared compose base file [`devops/compose/compose.yml`](../../../../../devops/compose/compose.yml) at the repository root (see [`devops/README.md`](../../../../../devops/README.md)).
To start the dependencies without the API, run from the repository root (Docker Engine on Linux or Docker Desktop on Windows/macOS):

```
devops/scripts/up.sh -- up -d redis
```

Redis is then reachable from the host on `localhost:16379` (`KYC_REDIS_PORT`).
