using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a customer is deleted (soft delete). Carries the customer's last details and status.</summary>
public sealed record CustomerDeletedDomainEvent : CustomerBaseDomainEvent
{
    public CustomerDeletedDomainEvent(
        Guid id, string firstName, string lastName, DateOnly dob, Address address, KYCStatus status, DateTime occurredOn)
        : base(id, firstName, lastName, dob, address, status, occurredOn)
    {
    }
}
