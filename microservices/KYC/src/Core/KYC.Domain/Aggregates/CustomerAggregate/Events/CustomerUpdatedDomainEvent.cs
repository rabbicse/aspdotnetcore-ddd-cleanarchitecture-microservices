namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a customer's details change. A verified or rejected customer goes back to pending.</summary>
public sealed record CustomerUpdatedDomainEvent : CustomerBaseDomainEvent
{
    internal CustomerUpdatedDomainEvent(Customer customer, DateTime occurredOn) : base(customer, occurredOn)
    {
    }
}
