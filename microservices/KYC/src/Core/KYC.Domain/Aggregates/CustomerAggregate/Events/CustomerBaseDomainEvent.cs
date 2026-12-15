using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// The state every customer domain event carries. <see cref="DomainEvent.AggregateId"/> is the customer id and
/// <see cref="DomainEvent.MessageType"/> the concrete event name (used as the EventStoreDB event type).
/// </summary>
public abstract record CustomerBaseDomainEvent : DomainEvent
{
    protected CustomerBaseDomainEvent(
        Guid id,
        string firstName,
        string lastName,
        DateTime dob,
        Address address,
        DateTime occurredOn)
        : base(id, occurredOn)
    {
        FirstName = firstName;
        LastName = lastName;
        Dob = dob;
        Address = address;
    }

    /// <summary>The customer id (same as <see cref="DomainEvent.AggregateId"/>).</summary>
    public Guid Id => AggregateId;

    public string FirstName { get; }

    public string LastName { get; }

    public DateTime Dob { get; }

    public Address Address { get; }
}
