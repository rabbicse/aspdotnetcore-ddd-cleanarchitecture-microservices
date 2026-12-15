# CQRS and Read Models

Writes and reads have different shapes and different load, so they use different stores.

```mermaid
flowchart LR
    cmd([Command]) --> agg[Customer aggregate] --> sql[(PostgreSQL or SQL Server)]
    sql -. domain events .-> proj[Projection handlers] --> mongo[(MongoDB)]
    proj -. invalidate .-> cache[(DistCache)]
    qry([Query]) --> cache
    cache -. miss .-> mongo
```

## Write side

A command handler loads or creates the aggregate, calls a behaviour method, and saves through the unit of work in one
EF Core transaction. After the commit, the unit of work dispatches the aggregate's domain events.

## Read side

Projection handlers subscribe to the domain events and upsert a denormalized document in MongoDB, shaped exactly like
the API response, then invalidate the matching DistCache keys. Queries **never touch the write database**: they read DistCache first
and fall back to MongoDB on a miss, populating the cache.

## Eventual consistency, stated honestly

The read model is updated just after the write commits, so a read can briefly lag a write. If a projection fails, the
error is logged and the write still stands; it is never rolled back to hide the failure. This trade-off is recorded in
[ADR 0004](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/adr/0004-read-model-consistency.md), and the repair path is the transactional
outbox described in [[Events and Messaging]].
