# Events and Messaging

There are two kinds of events, and keeping them apart is one of the most useful habits in DDD.

| | Domain events | Integration events |
|---|---|---|
| Audience | The same service | Other services |
| Transport | In-process, after the commit | Apache Kafka |
| Shape | Whatever the domain needs | A versioned, public contract |
| Personal data | May carry it | Carries only what consumers need |

## Event store

Every domain event is also appended to **EventStoreDB**, one stream per aggregate (`customer-{id}`), giving a full,
replayable history of each customer.

## Publishing to Kafka: the transactional outbox

Integration events are never published straight from a request. Instead:

1. The integration event is written to an `outbox_messages` table **in the same transaction** as the aggregate
   ([Mehedi.EventBus.Outbox](https://github.com/rabbicse/mehedi.eventbus.outbox)).
2. A background relay claims pending rows, publishes them to Kafka in order per key, and marks them published.
3. Failures retry with exponential backoff and are dead-lettered after a maximum number of attempts.

A rolled-back write is never announced, and a committed one is never lost: a broker outage only delays events. Delivery
is *at least once*, so consumers dedupe on the `event-id` header. The `traceparent` header continues the request's
trace, so one trace spans the HTTP call, the outbox and Kafka
([ADR 0003](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0003-integration-event-publishing.md)).

Events get versioned wire names such as `kyc.customer-verified.v1` and are partitioned by customer id, so a consumer
sees each customer's events in order. Personal data such as date of birth or address never leaves the KYC service.

## Consuming: the inbox

KYC consumes its own events too: **KYC.Worker** keeps the read models (MongoDB, Elasticsearch, ClickHouse, the cache)
in step with the write model. Each message passes an **inbox** filter first, which records the event id in an
`inbox_messages` table in the same transaction as the handler's work and skips an event it has already handled. Because
events carry no personal data, the worker reloads the customer's current state and projects that, so a late or repeated
event changes nothing. A message that keeps failing is retried with backoff and then parked on `kyc.customers.dlq`
([ADR 0005](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0005-projections-from-the-outbox.md)).
