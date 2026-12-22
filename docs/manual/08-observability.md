# 8. Observability

Every service emits **traces, metrics and logs** with OpenTelemetry and exports them over **OTLP** to a collector.
The `observability` overlay runs the backends:

```text
service --OTLP/gRPC--> otel-collector --+--> Jaeger v2 (traces)
                                        +--> Prometheus exporter :8889 <-- Prometheus scrape (metrics)
                                        +--> Loki /otlp (logs, native OTLP)
Grafana: Prometheus + Jaeger + Loki datasources, dashboards "KYC API overview" and "Wallet services";
         with analytics: ClickHouse datasource "Analytics", dashboard "Wallet business"
Prometheus: alerting rules from observability/alerts/*.rules.yml (no Alertmanager)
```

| Component | Image | Host port |
|---|---|---|
| OpenTelemetry Collector (contrib) | `otel/opentelemetry-collector-contrib:0.167.0` | OTLP gRPC `14317`, HTTP `14318` |
| Jaeger v2 | `jaegertracing/jaeger:2.23.0` | UI `16686` |
| Prometheus | `prom/prometheus:v3.17.0` | `19090` |
| Loki 3 | `grafana/loki:3.7.11` | `13100` |
| Grafana | `grafana/grafana:13.3.3` | `13000` (anonymous read-only; `admin` / `GRAFANA_ADMIN_PASSWORD` to edit) |

Configuration lives in `devops/observability/` (`otel-collector.yaml`, `prometheus.yml`, `loki.yaml`, Grafana
provisioning and dashboards, `alerts/`).

## 8.1 Wiring

- The .NET services turn it on with one line (`builder.AddObservability()`), configured by `Observability:*`:
  `Enabled` (`false` in `Testing`), `ServiceName`, `Otlp:Endpoint` and `Otlp:Protocol` (the standard
  `OTEL_EXPORTER_OTLP_ENDPOINT` / `OTEL_EXPORTER_OTLP_PROTOCOL` win when set), `Traces:SamplingRatio` (1.0,
  parent-based), `Traces:RecordSqlText` (false), `Traces:DropOrphanClientSpans` (true), `Traces:Npgsql` (false).
- In compose, `compose.<svc>.observability.yml` sets `Observability__Enabled=true`,
  `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`, `OTEL_SERVICE_NAME` (the container name, e.g.
  `wallet-api`) and `service.namespace` (the service). Prometheus `job` labels are therefore
  `service.namespace/service.name`: `kyc/kyc-api`, `payout/payout-worker` and so on.
- The Go services (Audit, Analytics, Realtime) export traces when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; the gateway
  exports traces, metrics and logs like the .NET APIs.
- Code that records telemetry needs no OpenTelemetry package: KYC's spans and metrics use plain .NET
  `ActivitySource` and `Meter` (both named `KYC`); the observability project subscribes to them. The Domain stays
  dependency-free.
- Keep the OpenTelemetry packages on **1.20.x**: newer ones pull in a .NET 11 `System.Diagnostics.DiagnosticSource`.

## 8.2 Traces: one trace from request to read model

| Source | Spans |
|---|---|
| ASP.NET Core | One server span per request, except `/health/*` |
| HttpClient | Outgoing HTTP (including EventStoreDB's gRPC client) |
| EF Core / Npgsql | Database commands, without SQL text by default |
| MongoDB, StackExchange.Redis | KYC's read model and cache commands |
| Elasticsearch | Screening's searches and indexing |
| MailKit | Notification's SMTP sends |
| `Mehedi.EventBus` | The relay's `publish <event-name>` producer spans and the consumers' `process <event-name>` spans |
| Payout | One `payout attempt` span per bank attempt |
| KYC.BackgroundJobs | One span per job attempt, parented to the `traceparent` stored when the job was queued |

How the trace survives the asynchronous hops:

1. When the unit of work stages an integration event, the outbox stores the current span's W3C context in
   `outbox_messages.TraceParent` / `TraceState`.
2. The relay starts a **producer span as its child** (`publish kyc.customer-created.v1`, attributes
   `messaging.system=kafka`, `messaging.destination.name`, `messaging.message.id`, partition and offset), so the
   publish appears under the original request.
3. The producer writes the `traceparent` Kafka header; each consumer starts a `process …` **consumer span as its
   child** (`messaging.consumer.group.name`), and the handler's database work nests under it.
4. The Go consumers continue the same trace (Audit: span `process <event-name>`).

Noise control: the relay polls the outbox every half second; `DropOrphanClientSpans` drops client spans (database,
cache, HTTP) that start a trace of their own, so polling does not create one-span traces.

In Jaeger (<http://localhost:16686>) pick `kyc-api` and open a `POST /api/customers` trace: the EF Core insert, the
EventStoreDB append, the `publish` span, then `kyc-worker`'s `process` span with the projection's database calls, and
the other consumers' spans.

## 8.3 Metrics

| Instrument (Prometheus name) | Meaning |
|---|---|
| `kyc.customers.registered` / `.verified` / `.rejected` (`kyc_customers_*_total`) | Lifecycle counters, counted from domain events after the commit |
| `outbox.messages.published` / `.failed` / `.dead_lettered` | Relay outcomes, by event name and topic |
| `outbox.publish.duration` | Time to publish one message |
| `outbox.messages.pending` (`outbox_messages_pending`) | Messages waiting to be published |
| `outbox.messages.dead_lettered.current` | Dead-lettered rows in the outbox table (need an operator) |
| `outbox.oldest_pending.age` | Age of the oldest waiting message: the end-to-end publish lag |
| `payout.pending.count`, `payout.pending.stuck.count`, `payout.pending.outcome_unknown.count` | Payout.Worker's pending payouts (`payout_pending_*`) |
| `payout.pending.oldest.age`, `payout.pending.stuck.threshold` | Age of the oldest pending payout; the configured threshold |
| `http.server.request.duration`, `http.client.request.duration`, `dotnet.*` | ASP.NET Core, HttpClient and .NET runtime |

The collector's Prometheus exporter turns dots into underscores and adds unit suffixes (`outbox.publish.duration` →
`outbox_publish_duration_seconds_bucket`). Example query: `sum(rate(kyc_customers_registered_total[5m]))`.

The outbox backlog, the outbox's dead-lettered rows, dead-letter topics and consumer-group lag are alerted on
(`messaging.rules.yml`, section 8.6); the Kafka side comes from `kafka-exporter` (`danielqsj/kafka-exporter`, job
`kafka-exporter`: `kafka_topic_partition_current_offset`, `kafka_consumergroup_current_offset_sum`,
`kafka_consumergroup_lag_sum`). Still worth adding: `outbox.oldest_pending.age` above a minute and a rising
`outbox.messages.failed` rate.

## 8.4 Logs

`Microsoft.Extensions.Logging` goes to OTLP as well as the console; Loki receives it natively over OTLP. Records carry
the trace and span id, so a log line links to its trace and traces link to logs. **Log messages never contain personal
data**: identifiers only, never names, birth dates, addresses, beneficiary references or rejection reasons. In Grafana
Explore, query `{service_name="kyc-api"}` and follow `trace_id` to Jaeger. The Go services log JSON on stdout.

## 8.5 Grafana dashboards

| Dashboard | URL | Shows |
|---|---|---|
| KYC API overview | <http://localhost:13000/d/kyc-overview> | Request rate by route, latency p50/p95/p99, 5xx ratio, outbox pending, `kyc.customers.*` counters, runtime (per *Service* variable = Prometheus `job`) |
| Wallet services | <http://localhost:13000/d/wallet-services> | Payout's stuck-payout gauges and the firing alerts on top; request rate, p95 latency, outbox backlog, database commands, memory and exceptions per service |
| Wallet business | <http://localhost:13000/d/wallet-business> | From ClickHouse (`analytics` overlay): registrations, verified rate, wallets, top-up volume, transfer rejection rate, payout success, daily volumes, KYC funnel, payouts with attempts and latency |

The *Wallet business* dashboard needs the `grafana-clickhouse-datasource` plugin, installed on the first start
(`GF_PLUGINS_PREINSTALL_SYNC`, needs internet once) when both `analytics` and `observability` are on. Grafana runs
with the `jaegerEnableGrpcEndpoint` feature toggle, because Jaeger 2 serves only its `api/v3` query API.

## 8.6 Alerts: stuck sagas, onboarding and messaging

Prometheus loads `devops/observability/alerts/*.rules.yml`. **There is no Alertmanager**: firing alerts show at
<http://localhost:19090/alerts>, in Grafana (*Wallet services*, panel *Firing alerts*, and Alerting → Alert rules) and
as the `ALERTS` series, but are not sent anywhere. To route them, add an Alertmanager service and an
`alerting.alertmanagers` block to `prometheus.yml`.

| Alert | Expression | For | Meaning |
|---|---|---|---|
| `PayoutsStuckPending` (severity `warning`) | `max(payout_pending_stuck_count) > 0` | 2m | A payout has been pending longer than `PAYOUT_STUCK_AFTER` (`Payout:Monitoring:StuckAfter`, 15 min): usually the bank keeps timing out, or payout-worker is not processing. Its Wallet hold stays open. |
| `TopUpsStuckPending` (severity `warning`) | `max(wallet_topups_pending_stuck_count) > 0` | 2m | A top-up has waited for the card gateway's answer longer than `WALLET_TOPUP_STUCK_AFTER` (`Sagas:Monitoring:TopUpStuckAfter`, 5 min). Wallet never fails it on a timer; look at partners-worker and the `partners.card-charge-*` topics. |
| `WithdrawalsStuckPending` (severity `warning`) | `max(wallet_withdrawals_pending_stuck_count) > 0` | 2m | A withdrawal has been `PayoutPending` longer than `WALLET_WITHDRAWAL_STUCK_AFTER` (`Sagas:Monitoring:WithdrawalStuckAfter`, 30 min); usually `PayoutsStuckPending` fires too. |
| `CustomersStuckPending` (severity `warning`) | `max(kyc_customers_pending_stuck_count) > 0` | 5m | A customer has been Pending longer than `KYC_PENDING_STUCK_AFTER` (`Monitoring:PendingCustomers:StuckAfter`, 15 min), counted by kyc-worker from the MongoDB read model: Screening's result is not arriving. |
| `VerifiedCustomersWithoutWallet` (severity `warning`) | `max(analytics_onboarding_verified_without_wallet_count) > 0` | 5m | A customer was verified longer ago than `ANALYTICS_ONBOARDING_STUCK_AFTER` (15 min) with no `wallet.opened.v1`. Computed by analytics-api from the event facts, because Wallet never sees a verification that did not reach it. |
| `MessagesDeadLettered` (severity `critical`) | `sum by (topic) (delta(kafka_topic_partition_current_offset{topic=~".+[.]dlq"}[15m])) > 0` | - | A consumer dead-lettered a message to its `<service>.dlq` (or `kyc.customers.dlq`); fires at once and clears 15 minutes after the last one. Nothing reads a dead-letter topic: inspect, fix, replay (chapter 11.4). |
| `ConsumerGroupStalled` (severity `warning`) | lag `> 0` on a topic `unless` the group's committed offset moved in 10m | 5m | A service's consumer group (`kyc-projections`, `kyc-screening`, `screening`, `screening-indexer`, `wallet`, `payout`, `partners`, `notification`, `accounting`, `audit-trail`, `analytics`) has unread messages and commits nothing: worker down or stuck retrying. |
| `ConsumerGroupLagHigh` (severity `warning`) | `kafka_consumergroup_lag_sum > 1000` per group and topic | 10m | The group consumes but stays far behind its producers. |
| `OutboxRelayStuck` (severity `warning`) | `outbox_messages_pending > 0` `unless` `increase(outbox_messages_published_total[10m]) > 0`, per job | 5m | Messages wait in a service's outbox and nothing was published for 10 minutes: Kafka unreachable, relay off, every row failing. |
| `OutboxBacklogGrowing` (severity `warning`) | `outbox_messages_pending > 100` `and` `delta(outbox_messages_pending[10m]) > 0`, per job | 10m | The relay publishes, but slower than the service stages events. |
| `OutboxMessagesDeadLettered` (severity `critical`) | `max by (job) (outbox_messages_dead_lettered_current) > 0` | - | The relay gave up on rows after `Messaging:Outbox:MaxAttempts`; they stay in `outbox_messages` until an operator re-arms them. |

The threshold lives in the service (`StuckAfter`), not in the rule; `max`, not `sum`, because every worker replica
reports the same table. The rules are unit-tested with promtool, and Prometheus reloads them through its lifecycle API:

```bash
cd devops/observability/alerts
docker run --rm -v "$PWD":/alerts -w /alerts --entrypoint promtool prom/prometheus:v3.17.0 test rules \
  analytics.rules.test.yml kyc.rules.test.yml messaging.rules.test.yml payout.rules.test.yml wallet.rules.test.yml
curl -X POST http://localhost:19090/-/reload
```

What to do when it fires is in chapter 11.

## 8.7 Health endpoints

| Service | `/health/live` | `/health/ready` checks |
|---|---|---|
| KYC.API | process up | write database, job store PostgreSQL, EventStoreDB, MongoDB, Kafka, cache server (each with a timeout) |
| KYC.Worker | process up | write database (inbox), EventStoreDB, MongoDB, Kafka, cache server |
| Wallet, Payout, Notification, Partners (API and worker hosts) | process up | their database (`AddDbContextCheck`) |
| Screening.Worker | process up | database and `sanctions-index` (the index has caught up with the table) |
| Audit, Analytics | process up | ClickHouse answers and the tables exist |
| Realtime | process up | owner index loaded and a broker answers |
| Gateway | process up | YARP's active health checks per service (`Degraded` while optional ones are down) |
| Message sandbox | `GET /healthz` | PostgreSQL store when configured |
