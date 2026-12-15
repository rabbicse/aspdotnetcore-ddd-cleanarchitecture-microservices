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

## Publishing to Kafka

Integration events are published only after the SQL commit, so a rolled-back write is never announced. Today a broker
outage is logged rather than failing a request that already succeeded
([ADR 0003](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0003-integration-event-publishing.md)). That is *at-most-once* delivery.

## Next: the transactional outbox

The next step, already under way, makes delivery reliable:

1. The integration event is written to an `OutboxMessages` table **in the same transaction** as the aggregate.
2. A background relay claims pending rows, publishes them to Kafka in order, and marks them published.
3. Failures retry with exponential backoff and are dead-lettered after a maximum number of attempts.

Events get versioned wire names such as `kyc.customer-verified.v1` and are partitioned by customer id, so a consumer
sees each customer's events in order. Personal data such as date of birth or address never leaves the KYC service.
