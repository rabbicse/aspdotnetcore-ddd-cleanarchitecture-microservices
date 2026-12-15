# KYC.Cache.DistCache.Infrastructure

The cache-aside layer in front of the MongoDB read model, backed by
[DistCache](https://github.com/rabbicse/distcache): a multi-threaded in-memory server written in Go that speaks the
Redis protocol. Because the protocol is the same, the client is the standard
`Microsoft.Extensions.Caching.StackExchangeRedis` `IDistributedCache`; only the endpoint and password change.

It is the default cache (`Cache:Provider=DistCache`); the alternative is
[`KYC.Cache.Redis.Infrastructure`](../KYC.Cache.Redis.Infrastructure/README.md). The cache logic (`ICacheService`,
`CacheOptions`) lives in the shared [`KYC.Cache.Infrastructure`](../KYC.Cache.Infrastructure). Settings:

| Setting | Example |
|---|---|
| `Cache:Provider` | `DistCache` (default) or `Redis` |
| `ConnectionStrings:CacheConnection` | `localhost:16379,password=<DISTCACHE_PASSWORD>,abortConnect=false` |
| `CacheOptions:AbsoluteExpirationInHours` | `1` |
| `CacheOptions:SlidingExpirationInSeconds` | `60` |

## Run it

The `distcache` service is part of the shared Compose base file
[`devops/compose/compose.yml`](../../../../../devops/compose/compose.yml). To start it without the API, from the
repository root:

```bash
devops/scripts/up.sh -- up -d distcache
```

It is reachable from the host on `localhost:16379` (`KYC_DISTCACHE_PORT`) with the password `DISTCACHE_PASSWORD` from
`devops/.env`. Any Redis tool works against it, for example `redis-cli -p 16379 -a <password> ping`, or the
`distcache-cli` inside the container.
