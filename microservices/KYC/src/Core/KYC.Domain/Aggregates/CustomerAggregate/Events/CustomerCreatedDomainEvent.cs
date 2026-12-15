namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a customer is registered. The customer starts pending verification.</summary>
public sealed record CustomerCreatedDomainEvent : CustomerBaseDomainEvent
{
    internal CustomerCreatedDomainEvent(Customer customer, DateTime occurredOn) : base(customer, occurredOn)
    {
    }
}
