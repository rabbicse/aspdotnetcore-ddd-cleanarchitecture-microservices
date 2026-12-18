using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// A customer event that carries the customer's details after the change (name, date of birth, address, status), so
/// the aggregate and the projections can be rebuilt from it. <see cref="DomainEvent.AggregateId"/> is the customer id
/// and <see cref="DomainEvent.MessageType"/> the concrete event name (the event type in the customer's stream).
/// </summary>
public abstract record CustomerBaseDomainEvent : DomainEvent
{
    protected CustomerBaseDomainEvent(
        Guid id, string firstName, string lastName, DateOnly dob, Address address, KYCStatus status, DateTime occurredOn)
        : base(id, occurredOn)
    {
        ArgumentNullException.ThrowIfNull(firstName);
        ArgumentNullException.ThrowIfNull(lastName);
        ArgumentNullException.ThrowIfNull(address);
        FirstName = firstName;
        LastName = lastName;
        Dob = dob;
        Address = address;
        Status = status;
    }

    /// <summary>The customer id (same as <see cref="DomainEvent.AggregateId"/>).</summary>
    public Guid Id => AggregateId;

    public string FirstName { get; }

    public string LastName { get; }

    public DateOnly Dob { get; }

    public Address Address { get; }

    /// <summary>The verification status after the change.</summary>
    public KYCStatus Status { get; }
}
