# KYC.Cache.Redis.Infrastructure

The cache-aside layer on [Redis](https://redis.io), the alternative to the default
[DistCache](../KYC.Cache.DistCache.Infrastructure/README.md). The cache logic itself lives in
[`KYC.Cache.Infrastructure`](../KYC.Cache.Infrastructure); this project only registers it against Redis.

Select it with `Cache:Provider=Redis` and point `ConnectionStrings:CacheConnection` at the server, for example
`localhost:16380,abortConnect=false`.

## Run it

From the repository root, add the `redis` overlay to any stack:

```bash
devops/scripts/up.sh all redis          # Windows: .\devops\scripts\up.ps1 all redis
```

The overlay starts `redis:7-alpine` and switches the API to it (`Cache__Provider=Redis`). From the host Redis listens on
`localhost:16380` (`KYC_REDIS_PORT`).
