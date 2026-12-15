using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a pending customer fails verification.</summary>
/// <param name="Reason">Why the customer was rejected.</param>
public sealed record CustomerRejectedDomainEvent(Guid Id, string Reason, DateTime OccurredOn) : DomainEvent(Id, OccurredOn);
