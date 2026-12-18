using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// Raised when a customer is registered. The customer starts pending verification. <see cref="OwnerId"/> is the user who
/// registered it (the token's <c>sub</c>, null without authentication); it stays in KYC's own stream: the only
/// integration event that carries the owner is <c>kyc.customer-verified.v1</c>.
/// </summary>
public sealed record CustomerCreatedDomainEvent : CustomerBaseDomainEvent
{
    public CustomerCreatedDomainEvent(
        Guid id, string firstName, string lastName, DateOnly dob, Address address, DateTime occurredOn, string? ownerId)
        : base(id, firstName, lastName, dob, address, KYCStatus.Pending, occurredOn) =>
        OwnerId = ownerId;

    /// <summary>The owning user's id, or null. Events stored before it was recorded lack it.</summary>
    public string? OwnerId { get; }
}
