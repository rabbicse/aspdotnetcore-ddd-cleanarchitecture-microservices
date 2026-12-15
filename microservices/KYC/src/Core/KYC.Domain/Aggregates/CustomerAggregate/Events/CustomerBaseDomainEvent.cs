using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>
/// A customer event that carries the customer's full state after the change, so projections can be rebuilt from it.
/// <see cref="DomainEvent.AggregateId"/> is the customer id and <see cref="DomainEvent.MessageType"/> the concrete
/// event name (the EventStoreDB event type). Values are flattened to primitives: events are a published record.
/// </summary>
public abstract record CustomerBaseDomainEvent : DomainEvent
{
    protected CustomerBaseDomainEvent(Customer customer, DateTime occurredOn)
        : base(customer.Id, occurredOn)
    {
        FirstName = customer.Name.FirstName;
        LastName = customer.Name.LastName;
        Dob = customer.DateOfBirth.Value;
        Address = customer.Address;
        Status = customer.Status;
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
