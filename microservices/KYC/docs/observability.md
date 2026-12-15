# Observability

The KYC API emits **traces, metrics and logs** with OpenTelemetry and exports all three over **OTLP** to a collector.
The setup lives in `src/Infrastructures/KYC.Observability.Infrastructure` (one project per technology, like the other
infrastructure), and `Program.cs` turns it on with one line: `builder.AddObservability();`.

Code that *records* telemetry needs no OpenTelemetry package: KYC's spans and metrics use plain .NET
(`System.Diagnostics.ActivitySource` and `Meter`, both named `KYC`, see `KycDiagnostics` in `KYC.Application`), and the
observability project subscribes to them. The Domain stays dependency-free.

## Contract with the collector

| What | Value |
|---|---|
| Collector service name (compose network) | `otel-collector` |
| OTLP gRPC | port `4317` (default protocol) |
| OTLP HTTP | port `4318` (`http/protobuf`) |
| Signals | traces, metrics and logs, all on the same endpoint |
| Resource | `service.name=kyc-api`, `service.version`, `service.instance.id`, `deployment.environment(.name)`, `host.name` |

In Docker the API needs only `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317` (or
`Observability__Otlp__Endpoint`). Without a collector the exporter fails quietly in the background; the API keeps working.

## Configuration

| Key | Default | Notes |
|---|---|---|
| `Observability:Enabled` | `true` | `false` in `Testing`: nothing is registered (no providers, no exporter), so the API tests export nothing |
| `Observability:ServiceName` | `kyc-api` | `service.name` |
| `Observability:Otlp:Endpoint` | `http://localhost:4317` (gRPC), `http://localhost:4318` (HTTP) | `OTEL_EXPORTER_OTLP_ENDPOINT` wins when set |
| `Observability:Otlp:Protocol` | `grpc` | or `http/protobuf`; `OTEL_EXPORTER_OTLP_PROTOCOL` wins when set. For HTTP give the base URL, the `/v1/traces` etc. paths are appended |
| `Observability:Traces:SamplingRatio` | `1.0` | `ParentBased(TraceIdRatio(ratio))`: a span whose parent was sampled is always kept |
| `Observability:Traces:RecordSqlText` | `false` | EF Core SQL on spans (`db.query.text`/`db.statement`). Values are parameters either way |
| `Observability:Traces:DropOrphanClientSpans` | `true` | Drops client spans (database, cache, HTTP) that start their own trace; see below |
| `Observability:Traces:Npgsql` | `false` | Subscribes to Npgsql's `Npgsql` source (mostly the job store's raw SQL) |
| `Messaging:Outbox:MetricsInterval` | `00:00:15` | How often the relay counts the backlog for the outbox gauges, only while they are collected |

The other standard `OTEL_*` variables (`OTEL_RESOURCE_ATTRIBUTES`, `OTEL_EXPORTER_OTLP_HEADERS`, ...) work as usual.

## Traces

| Source | Spans |
|---|---|
| ASP.NET Core | one server span per request, except `/health/*` (probes) |
| HttpClient | outgoing HTTP (including the EventStoreDB gRPC client) |
| EF Core | SQL Server commands, without SQL text by default |
| MongoDB (`MongoDB.Driver.Core.Extensions.DiagnosticSources`) | read-model commands, without command text |
| DistCache via StackExchange.Redis (`OpenTelemetry.Instrumentation.StackExchangeRedis`) | cache commands; the cache's connection is registered with the instrumentation when `RedisCache` creates it |
| `KYC` | the outbox relay's publish spans (below) |

### One trace from request to Kafka

The transactional outbox decouples the request from the publish: the message is written in the request's SQL
transaction and a background relay publishes it later. To keep that one story:

1. When the unit of work stages an integration event, `OutboxMessage.From` stores the current span's W3C context in
   the new `OutboxMessages.TraceParent` / `TraceState` columns (migration `OutboxTraceContext`). Outside any trace
   (a test, a job whose request carried no trace) both stay `NULL`.
2. The relay starts one span per message, **as a child of that stored context**, so it appears under the original
   request in the same trace:

   | Attribute | Value |
   |---|---|
   | span name | `publish kyc.customers` |
   | span kind | `Producer` |
   | `messaging.system` | `kafka` |
   | `messaging.operation.type` / `messaging.operation.name` | `send` / `publish` |
   | `messaging.destination.name` | the topic, `kyc.customers` |
   | `messaging.message.id` | the event id |
   | `kyc.event.name` | the wire name, e.g. `kyc.customer-created.v1` |
   | `kyc.outbox.attempt` | 1 for the first attempt |
   | on failure | status `Error`, `error.type`, and an `exception` event |

3. `KafkaMessagePublisher` writes the `traceparent` (and `tracestate`) **Kafka headers** from the publish span, so a
   consumer that extracts them continues the trace as a child of the producer span. Without a span (tracing off) it
   forwards the stored context unchanged.

### Noise control

The relay polls the outbox every second. Each poll is a database query with no parent span, which would otherwise be a
one-span trace every second. `DropOrphanClientSpans` drops **client** spans that start a trace of their own; server,
producer and every span inside a request or a relay publish are unaffected. Each background job attempt is its own span (source `KYC.BackgroundJobs`), parented to the
`traceparent` stored when the job was queued, so the database work a job does is kept and shows up under the request
that queued it.

## Metrics

| Instrument | Type | Unit | Attributes | Meaning |
|---|---|---|---|---|
| `kyc.customers.registered` | counter | `{customer}` | | customers registered |
| `kyc.customers.verified` | counter | `{customer}` | | customers that passed verification |
| `kyc.customers.rejected` | counter | `{customer}` | | customers that failed verification |
| `kyc.outbox.published` | counter | `{message}` | `kyc.event.name`, `messaging.destination.name` | messages the broker accepted |
| `kyc.outbox.publish.failures` | counter | `{message}` | as above + `error.type` | failed publish attempts |
| `kyc.outbox.publish.duration` | histogram | `s` | as above (+ `error.type` on failure) | time to publish one message |
| `kyc.outbox.pending` | gauge | `{message}` | | messages waiting to be published |
| `kyc.outbox.dead_lettered` | gauge | `{message}` | | messages given up on (need an operator) |
| `kyc.outbox.oldest_pending.age` | gauge | `s` | | age of the oldest waiting message: the end-to-end publish lag |

The customer counters are incremented by `CustomerMetricsHandler` (Application) through the `IKycMetrics` port, from
the domain events the unit of work dispatches **after** the commit, so a rolled-back change is never counted. With
observability off the port is a no-op. The outbox gauges are measured by the relay (one count query) at most every
`Messaging:Outbox:MetricsInterval`, and only while something collects them.

Plus the standard instruments: ASP.NET Core (`http.server.request.duration`, ...), HttpClient
(`http.client.request.duration`, ...) and .NET runtime (`dotnet.gc.*`, `dotnet.thread_pool.*`, ...).

Alerts worth having: `kyc.outbox.oldest_pending.age` above a minute, `kyc.outbox.dead_lettered` above zero, and a rising
`kyc.outbox.publish.failures` rate.

## Logs

`Microsoft.Extensions.Logging` goes to OTLP as well as the console. Records carry the trace and span id of the active
span (so a log line links to its trace), the formatted message and the logging scopes. Log messages never contain
personal data: identifiers only, never names, birth dates, addresses or rejection reasons.

## Viewing it

The collector and the backends are run by the compose stack (another piece of work); with the usual Grafana stack:

- **Traces** (Tempo or Jaeger): search for service `kyc-api`. A `POST /api/customers` trace shows the EF Core insert,
  the MongoDB projection, the cache invalidation, the EventStoreDB append and, a moment later, the
  `publish kyc.customers` producer span. In Grafana, Explore → Tempo → `{ resource.service.name = "kyc-api" }`; in
  Jaeger, pick `kyc-api` in the service list.
- **Metrics** (Prometheus/Mimir): the collector's Prometheus exporter turns the dots into underscores and adds unit
  suffixes, so `kyc.outbox.pending` becomes `kyc_outbox_pending` and `kyc.outbox.publish.duration` becomes
  `kyc_outbox_publish_duration_seconds_bucket`. Example: `sum(rate(kyc_customers_registered_total[5m]))`.
- **Logs** (Loki): `{service_name="kyc-api"}`; from a log line, follow its `trace_id` to the trace.

To try it without the stack, run a Jaeger all-in-one with OTLP enabled and point the API at it:

```bash
docker run --rm -p 16686:16686 -p 4317:4317 -p 4318:4318 jaegertracing/all-in-one
# then run the API with Observability:Otlp:Endpoint=http://localhost:4317 and open http://localhost:16686
```

## Packages and versions

All versions live in `Directory.Packages.props` (`ItemGroup Label="Observability"`).

- OpenTelemetry core is held at **1.20.x** (`OpenTelemetry`, `.Extensions.Hosting`, `.Exporter.OpenTelemetryProtocol`
  1.20.1; ASP.NET Core and HttpClient instrumentation 1.20.2; runtime 1.20.1; EF Core 1.20.2-beta.1; StackExchange.Redis
  1.20.1-beta.1). `OpenTelemetry.Api` 1.21 and later depends on `System.Diagnostics.DiagnosticSource` **11.0.0** for
  `net10.0`, which this solution does not take (10.0.x only). Move up when the solution moves to .NET 11.
- `MongoDB.Driver.Core.Extensions.DiagnosticSources` **1.5.0** is the line for MongoDB.Driver 2.28–2.x (2.0+ needs driver 3).
- **`Npgsql.OpenTelemetry` is not used**: EF Core instrumentation already traces the write store, and Npgsql already publishes the `Npgsql` activity source, which
  `Observability:Traces:Npgsql=true` subscribes to without any package.

## Tests

`KYC.Infrastructure.UnitTests`:

- `EventDriven/TraceContextPropagationTests`: the trace context is captured into the outbox message and written to the
  Kafka headers (substituted `IProducer`).
- `EventDriven/OutboxRelayTelemetryTests`: the relay's producer span and its attributes and parent (`ActivityListener`),
  and the outbox counters, histogram and gauges (`MeterListener`).
- `EventDriven/EfOutboxStoreTests`: the trace context round-trips through the table; the backlog query.
- `Observability/ObservabilityTests`: disabled registers nothing that exports; enabled registers the providers and wires
  the cache (StackExchange.Redis) connection; OTLP endpoint and protocol precedence; the
  orphan-span sampler; EF Core spans without SQL text by default; the customer counters.

`KYC.Application.UnitTests/CustomerMetricsHandlerTests`: committed lifecycle events are counted.
