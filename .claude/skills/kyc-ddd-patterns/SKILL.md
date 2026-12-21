---
name: kyc-ddd-patterns
description: Use when adding or changing an aggregate, value object, domain event, command, consumer, integration event or repository in any .NET service of this repo (KYC, Wallet, Screening, Payout, Partners, Notification, Accounting), when a handler starts making business decisions, or when asked whether a service is as domain-driven as KYC.
---

# KYC DDD patterns

## Overview

KYC (`microservices/KYC`) is the reference for how domain logic is shaped here. **The aggregate is the only place
that decides; handlers load, ask, save.** The other .NET services keep their own differences by design (EF + outbox
instead of event sourcing, `Mehedi.Core.SharedKernel` under a thin local SeedWork); everything else below applies to
them as it does to KYC.

Read the service's own `CLAUDE.md` first; this skill is the rule set, not the service's design.

## The rules

1. **The aggregate decides.** Every business rule (limits, allowed transitions, "the gateway approved another amount",
   "a passed deadline means timed out", which accounts a posting hits) is a method on the aggregate, a value object or
   a domain service in the Domain project. If a handler has an `if` about business state, move it.
2. **Every state change raises a domain event**, built by the behaviour. KYC: `Apply(event)` → `Mutate`. Slim
   services: change state, then `AddDomainEvent(...)`. No public mutator changes state without an event
   (`Credit(money)` that any caller can use is the anti-pattern).
3. **Transitions are idempotent by state.** The same transition again is a no-op with no event (`Verify` on a verified
   customer, `Reject` with the same reason). A *different* outcome on a finished aggregate throws `DomainException`
   (→ 409), or returns a typed outcome when a consumer must only log it. Duplicate absorption never lives in handlers.
4. **Value objects validate themselves** and throw `DomainException`: `PersonName.Create`, `Money.Of`. A `Restore`
   factory (internal) rebuilds already-validated values from storage. No silent truncation or clamping. Amounts are
   `Money`, not `long` + `string`; reason codes, references and keys are value objects or enums when they carry rules.
   KYC derives from `ValueObject`; a slim service without that base uses a `sealed record` with a private
   constructor and the same `Create`/`Restore` pair.
   An outcome that already left the service (a published `*.failed.v1`) is never silently reopened: a correction is
   a new, explicit event the consumers handle.
5. **Ports for aggregates live in the Domain**, next to the aggregate (`ICustomerRepository`,
   `IPayoutRepository`). Write ports return aggregates only; lists, checksums and DTO reads go to query ports in
   Application (`UseCases/<Feature>/Queries` or `Repositories`).
6. **Optimistic concurrency on every aggregate**: a `Version` the aggregate bumps on each change, mapped
   `IsConcurrencyToken()` (or `xmin`). A lease or Kafka partitioning is not a concurrency guarantee.
   `ConcurrencyConflictException` (KYC: Domain SeedWork) → `409`.
7. **Time is passed in.** Domain methods take `TimeProvider clock` (KYC, Wallet) or `DateTime now` (Payout); never
   `DateTime.UtcNow` in the domain. Tests use `FixedTimeProvider`.
8. **Domain events are not integration events.** `IIntegrationEventMapper.Map(domainEvent)` decides what leaves the
   service (`null` = stays internal), the topic and the key (the aggregate id, so one aggregate is ordered). The unit
   of work stages mapped events in `IOutbox` in the same transaction as the change. Carry the domain event's id and
   time over. Ids, statuses and times only (personal-data rule in the root `CLAUDE.md`).
9. **Expected failures are `Result<T>`, not exceptions**: `NotFound` 404, `Forbidden` 403, `Conflict` 409 (a
   `DomainException` or a concurrency conflict), `Invalid` 400. FluentValidation runs first through
   `ValidationBehavior`; validators reuse the domain's constants and rules (`Customer.MaxRejectionReasonLength`), never
   re-implement them.
10. **Ownership is decided in the use case** through `ICurrentCaller` and an `IsOwnedBy` on the aggregate.
11. **Consumers are thin**: map the message to a command and `Send` it. An invalid message that can never succeed must
    end in a terminal domain outcome (for example a failed payout) so the saga upstream can compensate, not in a DLQ
    that leaves a hold open forever.

## Where things go

| Concern | Place |
|---|---|
| Aggregate, entity, value object, domain event, repository port, domain service, policy | `src/Core/<S>.Domain/<Aggregate>/` |
| Command / query + validator + handler (one file per use case is fine) | `src/Application/<S>.Application/UseCases/<Feature>/{Commands,Queries,DTOs}` |
| Integration events, mapper, topics | `Application/IntegrationEvents` (KYC: `UseCases/Customers/IntegrationEvents`) |
| Repository, unit of work, EF configuration, migrations | `src/Infrastructures/<S>.Infrastructure/Persistence` |
| HTTP: controller, `Idempotency-Key`, `Result` → status | `src/Presentation/<S>.API` (`Http/ResultExtensions.cs`) |
| Kafka consumers behind the inbox | `<S>.Worker` / Application `IntegrationEvents/Consumed` |

## The shapes

Aggregate transition (KYC `Customer.Reject`, trimmed):

```csharp
public void Reject(string reason, TimeProvider clock)
{
    ArgumentNullException.ThrowIfNull(clock);
    EnsureNotDeleted();                                   // rule: deleted accepts nothing

    var trimmed = reason?.Trim() ?? string.Empty;
    if (Status == KYCStatus.Rejected && RejectionReason == trimmed)
        return;                                           // same decision again: no-op, no event

    EnsurePending("rejected");                            // another outcome on a finished customer: DomainException → 409
    if (trimmed.Length is 0 or > MaxRejectionReasonLength)
        throw new DomainException("...");

    Apply(new CustomerRejectedDomainEvent(Id, trimmed, Now(clock)));   // slim services: set state + AddDomainEvent
}
```

Handler (KYC `CustomerChange.ApplyAsync`): load → `NotFound` → ownership `Forbidden` → call the aggregate inside
`try/catch (DomainException) → Conflict` → `unitOfWork.SaveChangesAsync` inside
`try/catch (ConcurrencyConflictException) → Conflict`. Nothing else. A creating command adds the idempotency key
(`docs/idempotency.md`) and stores the answer with the change.

## Checklist for a change

- [ ] Rule lives in the Domain; the handler has no business `if`.
- [ ] New state change raises an event; mapper updated (or `_ => null` on purpose); `docs/events.md` updated if a
      published event or field changed.
- [ ] Same transition twice is a no-op; contradicting transition is a `DomainException` or typed outcome.
- [ ] New concept with rules is a value object with `Create`/`Restore` and tests.
- [ ] Concurrency token covers the aggregate; EF migration added (`dotnet ef migrations add ... --output-dir Persistence/Migrations`; KYC needs both write providers).
- [ ] Validator reuses domain constants.
- [ ] Domain unit tests: happy path, each refusal, idempotent repeat, events raised. API test for the status codes.
- [ ] `dotnet test <S>.slnx --filter "Category!=Integration&Category!=E2E"` green; `DomainDependencyTests` still green.

## Common mistakes

| Mistake seen in this repo | Fix |
|---|---|
| Handler checks `IsFinished` and compares outcomes before calling the aggregate | Transition returns early or returns an outcome enum |
| Public `Credit`/`TopUp` callable without the owning aggregate or event | `internal` + a named behaviour that raises the event |
| Repository port in Application, mixing DTO reads into it | Port in Domain, reads in a query port |
| Bulk `ExecuteUpdate` duplicating an aggregate rule | Load and call the method, or test both paths against the same data |
| No concurrency token because "Kafka partitions it" | `Version` / `xmin` concurrency token |
| Invalid inbound message dead-lettered, upstream saga stuck | Record a terminal failure the saga reacts to |
| `long Amount` + `string Currency` with a private regex | `Money` value object |
