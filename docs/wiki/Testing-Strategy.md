# Testing Strategy

```text
            ▲  few, slow     k6 load tests · end-to-end against the compose stack
           ╱ ╲
          ╱   ╲              Integration: real PostgreSQL, SQL Server, MongoDB, DistCache, Elasticsearch, ClickHouse via Testcontainers
         ╱     ╲
        ╱       ╲            API: the whole HTTP pipeline in memory, fakes for I/O
       ╱         ╲
      ▼ many, fast           Unit: domain, application and infrastructure logic
```

| Level | Needs Docker | Proves |
|---|---|---|
| Domain unit tests | no | Aggregate invariants, lifecycle transitions, value objects, events |
| Application unit tests | no | Validators, handlers, cache-aside queries, the validation pipeline |
| Infrastructure unit tests | no | Projections, DI wiring, **EF model matches the migrations** |
| API tests | no | Status codes, problem details, OpenAPI, content negotiation |
| Integration tests | yes | EF mapping, Mongo queries and DistCache behaviour against real servers |
| End-to-end tests | stack | Black-box flows through the running containers |
| k6 load tests | stack | Latency and error-rate thresholds (smoke, load, stress, spike) |

```bash
dotnet test KYC.slnx --filter "Category!=Integration&Category!=E2E"   # seconds, no Docker
dotnet test tests/KYC.Infrastructure.IntegrationTests                  # Docker required
```

Conventions: xUnit and NSubstitute, a `FixedTimeProvider` instead of the clock, and Docker-dependent classes tagged
`[Trait("Category", "Integration")]` so the fast filter skips them. CI runs every level on each change.

Deep dive: [testing guide](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/testing.md)
