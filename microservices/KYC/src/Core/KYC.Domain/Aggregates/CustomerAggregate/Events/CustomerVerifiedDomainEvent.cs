using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a pending customer passes verification.</summary>
public sealed record CustomerVerifiedDomainEvent(Guid Id, DateTime OccurredOn) : DomainEvent(Id, OccurredOn);
