using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// Raised when a customer's details change. A verified or rejected customer goes back to pending, and its rejection
/// reason is cleared. The time of the event is when the new details were submitted.
/// </summary>
public sealed record CustomerUpdatedDomainEvent : CustomerBaseDomainEvent
{
    public CustomerUpdatedDomainEvent(
        Guid id, string firstName, string lastName, DateOnly dob, Address address, DateTime occurredOn)
        : base(id, firstName, lastName, dob, address, KYCStatus.Pending, occurredOn)
    {
    }
}
