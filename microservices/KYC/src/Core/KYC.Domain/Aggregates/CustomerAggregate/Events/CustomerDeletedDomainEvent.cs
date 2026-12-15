namespace KYC.Domain.Aggregates.CustomerAggregate.Events;

/// <summary>Raised when a customer is deleted. Carries the customer's last state.</summary>
public sealed record CustomerDeletedDomainEvent : CustomerBaseDomainEvent
{
    internal CustomerDeletedDomainEvent(Customer customer, DateTime occurredOn) : base(customer, occurredOn)
    {
    }
}
