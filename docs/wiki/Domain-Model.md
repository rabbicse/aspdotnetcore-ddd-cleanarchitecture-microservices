# Domain Model

KYC ("Know Your Customer") is the process of registering a customer and verifying their identity before they may do
business. It is small enough to read in one sitting and rich enough to show real DDD.

## The Customer aggregate

`Customer` is the only aggregate and the **sole authority** on what is valid. Use cases ask it to do things; they never
set its fields.

```mermaid
stateDiagram-v2
    [*] --> Pending: Register
    Pending --> Verified: Verify
    Pending --> Rejected: Reject(reason)
    Verified --> Pending: UpdateDetails
    Rejected --> Pending: UpdateDetails
    Pending --> Pending: UpdateDetails
    Pending --> Deleted: Delete
    Verified --> Deleted: Delete
    Rejected --> Deleted: Delete
```

Any other transition is refused with a `DomainException`, which the API reports as `409 Conflict`. Changing a
verified customer's details sends them back to `Pending`, because the verification no longer applies.

## Value objects that validate themselves

| Value object | Rules |
|---|---|
| `PersonName` | First and last name required, at most 100 characters each |
| `DateOfBirth` | A calendar `DateOnly` between 1900-01-01 and today |
| `Address` | Street, city, state, country, zip code; all optional |

An invalid value object cannot be constructed, so the aggregate only guards rules that involve its own state.

## Domain events

Every state change raises exactly one event: `CustomerCreated`, `CustomerUpdated`, `CustomerVerified`,
`CustomerRejected`, `CustomerDeleted`. Created, updated and deleted events carry the full state, so the read model
can be rebuilt from them.

## Design choices worth copying

- **A dependency-free domain.** The domain has its own small seed work (`AggregateRoot`, `Entity`, `ValueObject`,
  `IDomainEvent`, `IUnitOfWork`) and no NuGet references, not even a mediator.
- **Time is a dependency.** Domain code takes a `TimeProvider`, so "today" is deterministic in tests.
- **Soft delete** is a domain operation, and a global EF Core query filter hides deleted customers.
- **Persistence ignorance.** EF Core maps the value objects as complex and owned types; the aggregate never knows.

Deep dive: [architecture guide, domain model](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/KYC/docs/architecture.md#domain-model)
