using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// Raised when a pending customer passes verification. <paramref name="OwnerId"/> is the customer's owner (the token's
/// <c>sub</c> that registered it, null without authentication): the Wallet service opens the wallet for that user.
/// </summary>
public sealed record CustomerVerifiedDomainEvent(Guid Id, DateTime OccurredOn, string? OwnerId = null)
    : DomainEvent(Id, OccurredOn);
